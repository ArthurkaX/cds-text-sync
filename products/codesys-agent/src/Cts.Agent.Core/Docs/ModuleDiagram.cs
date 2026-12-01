using System;
using System.Collections.Generic;
using System.Linq;
using Cts.Analysis;

namespace Cts.Docs
{
    // The folders of the project and what ties them, as a mermaid
    // flowchart: a node per folder right below its application (and the
    // application for what lies in it), a line from the folder whose code
    // refers to another's objects, saying how many calls, globals, program
    // variables and types.
    // Two folders that use each other are red. One folder named: its objects
    // in the middle, the folders that use them on the left, those they use
    // on the right (a folder both ways is on both sides), red the few
    // references that close a loop. Given an earlier version too,
    // the drawing is both: what is gone dotted and grey, what is new thick,
    // the counts as they were, and the loops undone and the new ones listed.
    internal static class ModuleDiagram
    {
        sealed class Edge
        {
            internal string From, To;
            internal readonly Dictionary<string, HashSet<string>> Kinds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            internal bool Loop;
        }

        // One version of the project as the drawing sees it.
        sealed class Version
        {
            // Each node: its label, its application, and whether it is an application or an object.
            internal readonly Dictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.Ordinal);
            internal readonly Dictionary<string, string> Applications = new Dictionary<string, string>(StringComparer.Ordinal);
            internal readonly Dictionary<string, string> Shapes = new Dictionary<string, string>(StringComparer.Ordinal);
            internal readonly Dictionary<string, Edge> Edges = new Dictionary<string, Edge>(StringComparer.Ordinal);
            // Each loop by its two folders: how it reads.
            internal readonly Dictionary<string, string> Loops = new Dictionary<string, string>(StringComparer.Ordinal);
            // The folders drawn, by path: one folder can be two nodes.
            internal readonly HashSet<string> Folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        // The folders of the project *now*; with *name* (a folder) that
        // folder's objects and the folders around them. With *then* (the
        // same project earlier), both versions in one drawing. Null when
        // *name* names no folder.
        internal static Dictionary<string, object> Render(ProjectStructure now, ProjectStructure then, string name)
        {
            var folder = string.IsNullOrEmpty(name) ? null : Named(now, name) ?? (then == null ? null : Named(then, name));
            if (!string.IsNullOrEmpty(name) && folder == null) return null;
            var drawn = Read(now, folder);
            var was = then == null ? null : Read(then, folder);

            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            string Id(string key) => ids.TryGetValue(key, out var id) ? id : ids[key] = "n" + (ids.Count + 1);
            string Of(Dictionary<string, string> table, Dictionary<string, string> earlier, string key) => table.TryGetValue(key, out var value) ? value : earlier[key];
            Edge EdgeOf(string key) => drawn.Edges.TryGetValue(key, out var edge) ? edge : was.Edges[key];
            var edgeKeys = drawn.Edges.Keys.Concat(was?.Edges.Keys ?? Enumerable.Empty<string>()).Distinct().ToList();
            var used = new HashSet<string>(edgeKeys.SelectMany(key => new[] { EdgeOf(key).From, EdgeOf(key).To }), StringComparer.Ordinal);
            string Label(string key) => Of(drawn.Labels, was?.Labels, key);
            string Shape(string key) => Of(drawn.Shapes, was?.Shapes, key);
            string Application(string key) => Of(drawn.Applications, was?.Applications, key);
            var nodes = used.OrderBy(key => Shape(key) == "application" ? 0 : Shape(key) == "object" ? 1 : 2).ThenBy(key => Label(key), StringComparer.OrdinalIgnoreCase).ToList();
            var applications = nodes.Select(Application).Distinct(StringComparer.Ordinal).OrderBy(each => each, StringComparer.OrdinalIgnoreCase).ToList();

            var lines = new List<string> { "flowchart LR" };
            var classes = new List<string>();
            void Node(string key, string indent)
            {
                var text = Quote(Label(key));
                var shape = Shape(key);
                lines.Add(indent + Id(key) + (shape == "object" ? "[\"" + text + "\"]" : shape == "application" ? "[[\"" + text + "\"]]" : "[/\"" + text + "\"/]"));
                if (was != null && !drawn.Labels.ContainsKey(key)) classes.Add("    class " + Id(key) + " gone");
                else if (was != null && !was.Labels.ContainsKey(key)) classes.Add("    class " + Id(key) + " fresh");
            }
            foreach (var application in applications)
            {
                var indent = applications.Count > 1 ? "        " : "    ";
                if (applications.Count > 1) lines.Add("    subgraph " + Id("app " + application) + "[\"" + Quote(ProjectStructure.Name(application)) + "\"]");
                var mine = nodes.Where(key => Application(key) == application).ToList();
                var objects = mine.Where(key => Shape(key) == "object").ToList();
                foreach (var key in mine.Where(key => key.StartsWith("folder|in|", StringComparison.Ordinal))) Node(key, indent);
                if (objects.Count > 0)
                {
                    lines.Add(indent + "subgraph " + Id("folder " + folder) + "[\"" + Quote(ProjectStructure.Name(folder)) + "\"]");
                    foreach (var key in objects) Node(key, indent + "    ");
                    lines.Add(indent + "end");
                }
                foreach (var key in mine.Where(key => Shape(key) != "object" && !key.StartsWith("folder|in|", StringComparison.Ordinal))) Node(key, indent);
                if (applications.Count > 1) lines.Add("    end");
            }
            var red = new List<int>();
            var grey = new List<int>();
            var index = 0;
            foreach (var key in edgeKeys.OrderBy(key => nodes.IndexOf(EdgeOf(key).From)).ThenBy(key => nodes.IndexOf(EdgeOf(key).To)))
            {
                drawn.Edges.TryGetValue(key, out var edge);
                Edge earlier = null;
                was?.Edges.TryGetValue(key, out earlier);
                var shown = edge ?? earlier;
                var text = edge == null ? "was " + Describe(earlier) : Describe(edge);
                if (edge != null && earlier != null && Describe(earlier) != text) text += " (was " + Describe(earlier) + ")";
                var arrow = edge == null ? " -.->" : was != null && earlier == null ? " ==>" : " -->";
                lines.Add("    " + Id(shown.From) + arrow + "|\"" + Quote(text) + "\"| " + Id(shown.To));
                if (edge == null) grey.Add(index);
                else if (edge.Loop) red.Add(index);
                index++;
            }
            if (red.Count > 0) lines.Add("    linkStyle " + string.Join(",", red) + " stroke:#c62828,stroke-width:2px");
            if (grey.Count > 0) lines.Add("    linkStyle " + string.Join(",", grey) + " stroke:#9e9e9e,stroke-dasharray:4 3");
            if (classes.Count > 0)
            {
                lines.Add("    classDef gone stroke:#9e9e9e,stroke-dasharray:4 3,color:#9e9e9e");
                lines.Add("    classDef fresh stroke:#2e7d32,stroke-width:2px");
            }
            lines.AddRange(classes);

            var data = new Dictionary<string, object>
            {
                ["folders"] = folder == null ? now.Folders().Count(pair => !now.IsApplication(pair.Key)) : drawn.Folders.Count,
                ["links"] = drawn.Edges.Count,
                ["loops"] = drawn.Loops.Count,
                ["loop"] = drawn.Loops.Values.Select(each => (object)each).ToList(),
                ["mermaid"] = edgeKeys.Count > 0 ? string.Join("\n", lines) : "",
            };
            if (folder != null) data["objects"] = drawn.Shapes.Values.Count(shape => shape == "object");
            if (was != null)
            {
                data["loops_before"] = was.Loops.Count;
                data["fixed"] = was.Loops.Where(pair => !drawn.Loops.ContainsKey(pair.Key)).Select(pair => (object)pair.Value).ToList();
                data["new"] = drawn.Loops.Where(pair => !was.Loops.ContainsKey(pair.Key)).Select(pair => (object)pair.Value).ToList();
            }
            return data;
        }

        // Each folder, one per name, with its objects and the loops it is in:
        // what the view lists to draw one by one.
        internal static List<object> Entries(ProjectStructure structure)
        {
            var loops = structure.Loops();
            return structure.Folders().Where(pair => !structure.IsApplication(pair.Key))
                .GroupBy(pair => ProjectStructure.Name(pair.Key), StringComparer.OrdinalIgnoreCase).Select(group => group.First())
                .OrderBy(pair => ProjectStructure.Name(pair.Key), StringComparer.OrdinalIgnoreCase)
                .Select(pair => (object)new Dictionary<string, object>
                {
                    ["name"] = ProjectStructure.Name(pair.Key),
                    ["objects"] = pair.Value,
                    ["loops"] = loops.Count(loop => loop.Few == pair.Key || loop.Many == pair.Key),
                }).ToList();
        }

        // The model of one version, which Render draws: what is built, as
        // CTS0107 counts it.
        internal static ProjectStructure Structure(Snapshot snapshot)
        {
            var built = snapshot.Built();
            var graph = new ExecutionGraph(built);
            return new ProjectStructure(built, graph, new GlobalAccessIndex(built, graph), TaskAccess.Read(built.Root));
        }

        // The folder *name* names: its name, or its path in the view.
        static string Named(ProjectStructure structure, string name) => structure.Folders().Select(pair => pair.Key)
            .Where(each => !structure.IsApplication(each))
            .FirstOrDefault(each => ProjectStructure.Name(each).Equals(name, StringComparison.OrdinalIgnoreCase) || each.Equals(name.Replace('\\', '/').Trim('/'), StringComparison.OrdinalIgnoreCase));

        // What one version holds: per folder, or with *folder* its objects
        // and the folders they touch.
        static Version Read(ProjectStructure structure, string folder)
        {
            // The folder as named, in the case of either version.
            bool Same(string path, string named) => path.Equals(named, StringComparison.OrdinalIgnoreCase);
            var version = new Version();
            var sizes = structure.Folders().ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            var loops = structure.Loops();
            var pairs = new HashSet<string>(loops.SelectMany(loop => new[] { loop.Few + "\n" + loop.Many, loop.Many + "\n" + loop.Few }), StringComparer.Ordinal);
            var back = new HashSet<string>(loops.SelectMany(loop => loop.Back).Select(reference => reference.Key), StringComparer.Ordinal);
            foreach (var loop in loops.Where(loop => folder == null || Same(loop.Few, folder) || Same(loop.Many, folder)))
                version.Loops[loop.Key] = "'" + ProjectStructure.Name(loop.Few) + "' and '" + ProjectStructure.Name(loop.Many) + "' use each other ("
                    + ProjectStructure.Distinct(loop.Back) + " and " + ProjectStructure.Distinct(loop.Forth) + " references)";
            // *side* "in" or "out" with a folder named, so that each neighbour
            // has a node left and one right and the lines all run one way.
            string FolderNode(string path, string side)
            {
                var key = "folder|" + side + "|" + path.ToLowerInvariant();
                var application = structure.IsApplication(path);
                if (!application) version.Folders.Add(path);
                if (!version.Labels.ContainsKey(key))
                {
                    version.Labels[key] = ProjectStructure.Name(path) + (sizes.TryGetValue(path, out var count) ? "<br>" + count + (count == 1 ? " object" : " objects") : "");
                    version.Shapes[key] = application ? "application" : "folder";
                    version.Applications[key] = structure.ApplicationOf(path);
                }
                return key;
            }
            string ObjectNode(Unit unit, string path)
            {
                var key = "object|" + unit.QualifiedName.ToLowerInvariant();
                version.Labels[key] = unit.QualifiedName;
                version.Shapes[key] = "object";
                version.Applications[key] = structure.ApplicationOf(path);
                return key;
            }
            foreach (var reference in structure.References())
            {
                var from = structure.Folder(reference.From);
                var to = structure.Folder(reference.To);
                string start, end;
                bool loop;
                if (folder == null)
                {
                    start = FolderNode(from, "");
                    end = FolderNode(to, "");
                    loop = pairs.Contains(from + "\n" + to);
                }
                else if (Same(from, folder))
                {
                    start = ObjectNode(reference.Holder, from);
                    end = FolderNode(to, "out");
                    loop = back.Contains(reference.Key);
                }
                else if (Same(to, folder))
                {
                    start = FolderNode(from, "in");
                    end = ObjectNode(reference.Target, to);
                    loop = back.Contains(reference.Key);
                }
                else continue;
                var key = start + "\n" + end;
                if (!version.Edges.TryGetValue(key, out var edge)) version.Edges[key] = edge = new Edge { From = start, To = end };
                if (!edge.Kinds.TryGetValue(reference.Kind, out var keys)) edge.Kinds[reference.Kind] = keys = new HashSet<string>(StringComparer.Ordinal);
                keys.Add(reference.Key);
                edge.Loop |= loop;
            }
            return version;
        }

        // "calls 3, globals 12, program variables 1, types 2".
        static string Describe(Edge edge) => string.Join(", ", new[] { FolderReference.Call, FolderReference.Global, FolderReference.Variable, FolderReference.Type }
            .Where(edge.Kinds.ContainsKey).Select(kind => kind + " " + edge.Kinds[kind].Count));

        // Mermaid's quoted label takes no double quote.
        static string Quote(string text) => text.Replace("\"", "#quot;");
    }
}
