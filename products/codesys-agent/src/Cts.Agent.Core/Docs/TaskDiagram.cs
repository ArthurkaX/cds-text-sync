using System;
using System.Collections.Generic;
using System.Linq;
using Cts.Analysis;

namespace Cts.Docs
{
    // What the tasks share, as a mermaid flowchart: each task on the left, on
    // the right each GVL with a variable one task writes and another of the
    // same application reads or writes, a line per task and GVL saying how
    // many such variables it writes and reads, and each program two tasks
    // run or whose block instance two call. A variable every task only reads passes nothing between them. What the Concurrency
    // rules report is red and counted, not what the configuration, a
    // cts:ignore-file directive, a suppression or the baseline hides from
    // them. Given an earlier version too, the drawing is both:
    // what is gone dotted and grey, what is new thick, the counts as they
    // were, and the hazards fixed and the new ones listed.
    internal static class TaskDiagram
    {
        sealed class Node
        {
            internal string Label, Shape, Application;
            internal int Hazards;
        }

        sealed class Edge
        {
            internal string Task, Node;
            internal readonly HashSet<string> Writes = new HashSet<string>(StringComparer.OrdinalIgnoreCase), Reads = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                Calls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal bool Runs, Variable;
            internal int Hazards;
        }

        // One version of the project as the drawing sees it.
        sealed class Version
        {
            internal readonly Dictionary<string, Node> Nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
            internal readonly Dictionary<string, Edge> Edges = new Dictionary<string, Edge>(StringComparer.Ordinal);
            // Each hazard by what it is about: what it says and the node it is on.
            internal readonly Dictionary<string, KeyValuePair<string, string>> Hazards = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.Ordinal);
            // The tasks the edges start at, by Key.
            internal readonly Dictionary<string, PlcTask> Tasks = new Dictionary<string, PlcTask>(StringComparer.Ordinal);
        }

        // The tasks of the project *now* and what they share; with *name*
        // (a task or a GVL) what that task shares, or that GVL's variables
        // one by one. With *then* (the same project earlier), both versions
        // in one drawing. A hazard *hidden* leaves out is drawn as what the
        // tasks share, not as a hazard. Null when *name* names neither.
        internal static Dictionary<string, object> Render(TaskAccess now, TaskAccess then, string name, Func<TaskHazard, bool> hidden)
        {
            var gvl = Gvl(now, name) ?? (then == null ? null : Gvl(then, name));
            var task = gvl != null || string.IsNullOrEmpty(name) ? null
                : (now.Task(null, name) ?? then?.Task(null, name))?.Name;
            if (!string.IsNullOrEmpty(name) && gvl == null && task == null) return null;
            var drawn = Read(now, gvl, task, hidden);
            var was = then == null ? null : Read(then, gvl, task, hidden);

            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            string Id(string key) => ids.TryGetValue(key, out var id) ? id : ids[key] = "n" + (ids.Count + 1);
            var tasks = new Dictionary<string, PlcTask>(StringComparer.Ordinal);
            foreach (var each in (was?.Tasks.Values ?? Enumerable.Empty<PlcTask>()).Concat(drawn.Tasks.Values)) tasks[Key(each)] = each;
            Node NodeOf(string key) => drawn.Nodes.TryGetValue(key, out var found) ? found : was.Nodes[key];
            Edge EdgeOf(string key) => drawn.Edges.TryGetValue(key, out var found) ? found : was.Edges[key];
            // Programs first, then the GVLs or variables by name; under each its tasks, the most urgent first.
            var nodes = drawn.Nodes.Keys.Concat(was?.Nodes.Keys ?? Enumerable.Empty<string>()).Distinct()
                .OrderBy(key => NodeOf(key).Shape == "program" ? 0 : 1).ThenBy(key => NodeOf(key).Label, StringComparer.OrdinalIgnoreCase).ToList();
            var order = nodes.Select((key, at) => new { key, at }).ToDictionary(pair => pair.key, pair => pair.at, StringComparer.Ordinal);
            var edges = drawn.Edges.Keys.Concat(was?.Edges.Keys ?? Enumerable.Empty<string>()).Distinct()
                .OrderBy(key => order[EdgeOf(key).Node]).ThenBy(key => tasks[EdgeOf(key).Task].Priority ?? int.MaxValue).ThenBy(key => tasks[EdgeOf(key).Task].Name, StringComparer.OrdinalIgnoreCase).ToList();
            var used = new HashSet<string>(edges.Select(key => EdgeOf(key).Task), StringComparer.Ordinal);
            var applications = used.Select(key => tasks[key].Application).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(each => each, StringComparer.OrdinalIgnoreCase).ToList();

            var lines = new List<string> { "flowchart LR" };
            var classes = new List<string>();
            // A task or node only one version has.
            string Mark(bool inNow, bool inThen) => was == null ? null : !inNow ? "gone" : !inThen ? "fresh" : null;
            foreach (var application in applications)
            {
                var indent = applications.Count > 1 ? "        " : "    ";
                if (applications.Count > 1) lines.Add("    subgraph " + Id("app " + application) + "[\"" + Label(application) + "\"]");
                foreach (var key in used.Where(key => tasks[key].Application.Equals(application, StringComparison.OrdinalIgnoreCase)).OrderBy(key => tasks[key].Priority ?? int.MaxValue).ThenBy(key => tasks[key].Name, StringComparer.OrdinalIgnoreCase))
                {
                    var each = tasks[key];
                    var rhythm = each.Rhythm();
                    lines.Add(indent + Id(key) + "{{\"" + Label(each.Name) + (rhythm.Length > 0 ? "<br>" + Label(rhythm) : "") + "\"}}");
                    var mark = Mark(now.Task(each.Application, each.Name) != null, then?.Task(each.Application, each.Name) != null);
                    if (mark != null) classes.Add("    class " + Id(key) + " " + mark);
                }
                foreach (var key in nodes)
                {
                    var node = NodeOf(key);
                    if (!node.Application.Equals(application, StringComparison.OrdinalIgnoreCase)) continue;
                    var hazards = Count(drawn.Nodes, key, node => node.Hazards);
                    var earlier = was == null ? hazards : Count(was.Nodes, key, node => node.Hazards);
                    var text = Label(node.Label) + (hazards == earlier ? hazards > 0 ? "<br>" + Many(hazards, "hazard") : "" : "<br>" + Many(earlier, "hazard") + " → " + hazards);
                    lines.Add(indent + Id(key) + (node.Shape == "program" ? "[[\"" + text + "\"]]" : node.Shape == "gvl" ? "[(\"" + text + "\")]" : "[\"" + text + "\"]"));
                    var mark = Mark(drawn.Nodes.ContainsKey(key), was != null && was.Nodes.ContainsKey(key));
                    if (mark != null) classes.Add("    class " + Id(key) + " " + mark);
                    if (hazards > 0) classes.Add("    class " + Id(key) + " hazard");
                }
                if (applications.Count > 1) lines.Add("    end");
            }
            var red = new List<int>();
            var grey = new List<int>();
            var index = 0;
            foreach (var key in edges)
            {
                drawn.Edges.TryGetValue(key, out var edge);
                Edge earlier = null;
                was?.Edges.TryGetValue(key, out earlier);
                var shown = edge ?? earlier;
                var text = edge == null ? "was " + Describe(earlier) : Describe(edge);
                if (edge != null && earlier != null && Describe(earlier) != text) text += " (was " + Describe(earlier) + ")";
                var arrow = edge == null ? " -.->" : was != null && earlier == null ? " ==>" : " -->";
                lines.Add("    " + Id(shown.Task) + arrow + "|\"" + Label(text) + "\"| " + Id(shown.Node));
                if (edge == null) grey.Add(index);
                else if (edge.Hazards > 0) red.Add(index);
                index++;
            }
            if (red.Count > 0) lines.Add("    linkStyle " + string.Join(",", red) + " stroke:#c62828,stroke-width:2px");
            if (grey.Count > 0) lines.Add("    linkStyle " + string.Join(",", grey) + " stroke:#9e9e9e,stroke-dasharray:4 3");
            lines.Add("    classDef hazard stroke:#c62828,stroke-width:2px,color:#c62828");
            if (was != null)
            {
                lines.Add("    classDef gone stroke:#9e9e9e,stroke-dasharray:4 3,color:#9e9e9e");
                lines.Add("    classDef fresh stroke:#2e7d32,stroke-width:2px");
            }
            lines.AddRange(classes);

            var data = new Dictionary<string, object>
            {
                ["tasks"] = now.Count,
                ["shared"] = drawn.Nodes.Count,
                ["hazards"] = drawn.Hazards.Count,
                ["mermaid"] = edges.Count > 0 ? string.Join("\n", lines) : "",
            };
            if (was != null)
            {
                data["hazards_before"] = was.Hazards.Count;
                data["fixed"] = was.Hazards.Where(pair => !drawn.Hazards.ContainsKey(pair.Key)).Select(pair => (object)pair.Value.Key).ToList();
                data["new"] = drawn.Hazards.Where(pair => !was.Hazards.ContainsKey(pair.Key)).Select(pair => (object)pair.Value.Key).ToList();
            }
            return data;
        }

        // The task model of one version, which Render and Entries draw from.
        internal static TaskAccess Access(Snapshot snapshot)
        {
            var graph = new ExecutionGraph(snapshot);
            return new TaskAccess(snapshot, graph, new GlobalAccessIndex(snapshot, graph));
        }

        // What there is to draw on its own: each task that shares something
        // and each GVL two tasks share, with the hazards each is in that
        // *hidden* does not leave out.
        internal static List<object> Entries(TaskAccess access, Func<TaskHazard, bool> hidden)
        {
            var version = Read(access, null, null, hidden);
            var entries = new List<object>();
            foreach (var name in version.Tasks.Values.Select(task => task.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
                entries.Add(new Dictionary<string, object>
                {
                    ["name"] = name, ["kind"] = "TASK",
                    ["hazards"] = access.Hazards.Count(hazard => !hidden(hazard) && hazard.Tasks.Concat(hazard.Readers).Any(task => task.Name.Equals(name, StringComparison.OrdinalIgnoreCase))),
                });
            // A program with instances two tasks call opens on its variables, as a GVL does.
            foreach (var gvl in version.Nodes.Values.Where(node => node.Shape == "gvl" || node.Shape == "program" && Gvl(access, node.Label) != null)
                .GroupBy(node => node.Label, StringComparer.OrdinalIgnoreCase).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
                entries.Add(new Dictionary<string, object> { ["name"] = gvl.Key, ["kind"] = gvl.First().Shape == "gvl" ? "GVL" : "PROGRAM", ["hazards"] = gvl.Sum(node => node.Hazards) });
            return entries;
        }

        // One move: the tasks it leaves and the one it goes to, how often and
        // how urgently the code runs there, with a warning when that may not
        // suit it, and, once weighed, what it fixes and adds.
        internal static Dictionary<string, object> Entry(TaskMove move)
        {
            var entry = new Dictionary<string, object>
            {
                ["move"] = move.ToString(),
                ["from"] = TaskAccess.List(move.From.Select(task => task.Name)),
                ["to"] = move.To.Name,
                ["rhythm"] = move.Rhythm(),
            };
            var warning = move.Warning();
            if (warning != null) entry["warning"] = warning;
            if (move.Fixed == null) return entry;
            entry["fixed"] = move.Fixed.Select(Describe).ToList();
            entry["new"] = move.Added.Select(Describe).ToList();
            return entry;
        }

        // The GVL *name* names: its name, or its path in the project.
        static Unit Gvl(TaskAccess access, string name) => string.IsNullOrEmpty(name) ? null
            : access.Globals.Select(shared => shared.Gvl).FirstOrDefault(unit => Snapshot.LastSegment(unit.QualifiedName).Equals(name, StringComparison.OrdinalIgnoreCase) || unit.QualifiedName.Equals(name, StringComparison.OrdinalIgnoreCase));

        // What one version shares: per GVL, or with *gvl* per variable of it;
        // with *task* only what that task shares; the hazards *hidden* does
        // not leave out.
        static Version Read(TaskAccess access, Unit gvl, string task, Func<TaskHazard, bool> hidden)
        {
            var version = new Version();
            // A program's instances are the program's: one node with the program two tasks run.
            string NodeOf(SharedGlobal shared, string application)
            {
                var program = gvl == null && shared.Gvl.Kind == Kinds.Program;
                var key = program ? ProgramKey(shared.Gvl, application) : application.ToLowerInvariant() + "|" + (gvl == null ? shared.Gvl.QualifiedName : shared.Path).ToLowerInvariant();
                if (!version.Nodes.ContainsKey(key))
                    version.Nodes[key] = new Node { Label = gvl == null ? Snapshot.LastSegment(shared.Gvl.QualifiedName) : shared.Member.Name, Shape = program ? "program" : gvl == null ? "gvl" : "variable", Application = application };
                return key;
            }
            bool Wanted(SharedGlobal shared) => gvl == null || shared.Gvl.QualifiedName.Equals(gvl.QualifiedName, StringComparison.OrdinalIgnoreCase);
            // One task: what it shares, not what others share in the same GVL.
            bool Mine(IEnumerable<PlcTask> tasks) => task == null || tasks.Any(each => each.Name.Equals(task, StringComparison.OrdinalIgnoreCase));
            Edge EdgeOf(PlcTask each, string node)
            {
                var key = Key(each) + " " + node;
                if (!version.Edges.TryGetValue(key, out var edge)) version.Edges[key] = edge = new Edge { Task = Key(each), Node = node, Variable = gvl != null };
                version.Tasks[Key(each)] = each;
                return edge;
            }
            foreach (var shared in access.Globals.Where(Wanted))
                foreach (var tasks in TaskAccess.ByApplication(shared.ByTask.Keys).Where(group => group.Count > 1 && group.Any(shared.Writers.Contains) && Mine(group)))
                {
                    var node = NodeOf(shared, tasks[0].Application);
                    foreach (var each in tasks)
                    {
                        var edge = EdgeOf(each, node);
                        if (shared.ByTask[each].Any(one => one.Write)) edge.Writes.Add(shared.Member.Name);
                        if (shared.ByTask[each].Any(one => !one.Write)) edge.Reads.Add(shared.Member.Name);
                    }
                }
            foreach (var hazard in access.Hazards.Where(hazard => (hazard.Shared == null ? gvl == null : Wanted(hazard.Shared)) && Mine(hazard.Tasks.Concat(hazard.Readers))))
            {
                var application = hazard.Tasks[0].Application;
                string node;
                if (hazard.Shared != null)
                {
                    // A block instance's calls read it, yet change it.
                    node = NodeOf(hazard.Shared, application);
                    if (hazard.Kind == TaskHazard.Instance) foreach (var each in hazard.Tasks) EdgeOf(each, node).Calls.Add(hazard.Shared.Member.Name);
                }
                else
                {
                    node = ProgramKey(hazard.Unit, application);
                    if (!version.Nodes.ContainsKey(node)) version.Nodes[node] = new Node { Label = hazard.Name, Shape = "program", Application = application };
                    foreach (var each in hazard.Tasks)
                    {
                        var edge = EdgeOf(each, node);
                        edge.Runs = true;
                        edge.Variable = false;
                    }
                }
                if (hidden(hazard)) continue;
                version.Nodes[node].Hazards++;
                foreach (var each in hazard.Tasks.Concat(hazard.Readers)) EdgeOf(each, node).Hazards++;
                version.Hazards[hazard.Key] = new KeyValuePair<string, string>(Describe(hazard), node);
            }
            if (task == null) return version;
            // One task: the nodes it reaches, with every task that shares them.
            var mine = new HashSet<string>(version.Edges.Values.Where(edge => edge.Task.EndsWith("|" + task.ToLowerInvariant(), StringComparison.Ordinal)).Select(edge => edge.Node), StringComparer.Ordinal);
            foreach (var key in version.Edges.Keys.Where(key => !mine.Contains(version.Edges[key].Node)).ToList()) version.Edges.Remove(key);
            foreach (var key in version.Nodes.Keys.Where(key => !mine.Contains(key)).ToList()) version.Nodes.Remove(key);
            foreach (var key in version.Hazards.Keys.Where(key => !mine.Contains(version.Hazards[key].Value)).ToList()) version.Hazards.Remove(key);
            return version;
        }

        static string ProgramKey(Unit program, string application) => application.ToLowerInvariant() + "|program " + program.QualifiedName.ToLowerInvariant();

        // "CTS0102 'GVL.nCount' written by 'Fast' and 'Slow'".
        static string Describe(TaskHazard hazard)
        {
            string Tasks(IEnumerable<PlcTask> tasks) => TaskAccess.List(tasks.Select(task => "'" + task.Name + "'"));
            switch (hazard.Kind)
            {
                case TaskHazard.Written: return hazard.Rule + " '" + hazard.Name + "' written by " + Tasks(hazard.Tasks);
                case TaskHazard.Torn: return hazard.Rule + " '" + hazard.Name + "' (" + hazard.What + ") written by " + Tasks(hazard.Tasks) + ", read by " + Tasks(hazard.Readers);
                case TaskHazard.Program: return hazard.Rule + " PROGRAM '" + hazard.Name + "' run by " + Tasks(hazard.Tasks);
                default: return hazard.Rule + " instance '" + hazard.Name + "' called by " + Tasks(hazard.Tasks);
            }
        }

        // "writes 3, reads 12, calls 1"; for one variable "writes, reads"; "runs".
        static string Describe(Edge edge)
        {
            var parts = new List<string>();
            if (edge.Runs) parts.Add("runs");
            if (edge.Writes.Count > 0) parts.Add(edge.Variable ? "writes" : "writes " + edge.Writes.Count);
            if (edge.Reads.Count > 0) parts.Add(edge.Variable ? "reads" : "reads " + edge.Reads.Count);
            if (edge.Calls.Count > 0) parts.Add(edge.Variable ? "calls" : "calls " + edge.Calls.Count);
            return string.Join(", ", parts);
        }

        static int Count(Dictionary<string, Node> nodes, string key, Func<Node, int> what) => nodes.TryGetValue(key, out var node) ? what(node) : 0;

        static string Key(PlcTask task) => task.Application.ToLowerInvariant() + "|" + task.Name.ToLowerInvariant();

        static string Many(int count, string what) => count + " " + what + (count == 1 ? "" : "s");

        // Mermaid's quoted label takes no double quote.
        static string Label(string text) => text.Replace("\"", "#quot;");
    }
}
