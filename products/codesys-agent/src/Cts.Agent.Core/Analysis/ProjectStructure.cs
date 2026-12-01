using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Cts.Agent;

namespace Cts.Analysis
{
    // One place where code of one folder names something another folder
    // holds: a call, a global variable, or a type it declares a variable of,
    // extends or implements.
    internal sealed class FolderReference
    {
        internal const string Call = "calls", Global = "globals", Type = "types";
        internal Unit From, To;
        // The objects that move with them: a method's or action's block or program.
        internal Unit Holder, Target;
        internal string Kind, Name;
        internal int Offset;

        // What is referred to, once per unit that refers to it.
        internal string Key => From.Id + "|" + Kind + "|" + Name.ToLowerInvariant();
    }

    // Two folders whose code refers to each other: Back the side with fewer
    // references (by Key), Forth the other.
    internal sealed class FolderLoop
    {
        internal string Few, Many;
        internal List<FolderReference> Back, Forth;

        internal string Key => Few.ToLowerInvariant() + "|" + Many.ToLowerInvariant();
    }

    // The project's folders as its parts, and what ties them: each object
    // belongs to the folder it lies in right below its application (the
    // folder of the task configuration's parent), an object in the
    // application itself to the application. Every reference from code of
    // one folder to an object of another is kept.
    internal sealed class ProjectStructure
    {
        static readonly Regex TypeName = new Regex(@"^(?:\s*(?:ARRAY\s*\[[^\]]*\]\s*OF|POINTER\s+TO|REFERENCE\s+TO)\s+)*\s*(?<name>[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)", RegexOptions.IgnoreCase);
        static readonly Regex Heritage = new Regex(@"\b(?:EXTENDS|IMPLEMENTS)\s+(?<names>[A-Za-z_][\w.]*(?:\s*,\s*[A-Za-z_][\w.]*)*)", RegexOptions.IgnoreCase);
        static readonly HashSet<string> TypeKinds = new HashSet<string> { Kinds.FunctionBlock, Kinds.Interface, Kinds.Struct, Kinds.Enum, Kinds.Union, Kinds.Alias };

        readonly List<string> _applications;
        readonly Dictionary<string, string> _folders = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly List<FolderReference> _references = new List<FolderReference>();
        readonly Dictionary<string, int> _sizes = new Dictionary<string, int>(StringComparer.Ordinal);

        internal ProjectStructure(Snapshot snapshot, ExecutionGraph graph, GlobalAccessIndex globals, IEnumerable<PlcTask> tasks)
        {
            _applications = tasks.Select(task => Parent(Parent(task.File))).Distinct(StringComparer.Ordinal).OrderByDescending(folder => folder.Length).ToList();
            if (_applications.Count == 0) _applications.Add(Common(snapshot.Units.Where(unit => unit.Kind != Kinds.Unknown).Select(unit => Parent(unit.SourcePath))));
            foreach (var unit in snapshot.Units)
            {
                var folder = _folders[unit.Id] = Place(unit.SourcePath);
                if (unit.Kind != Kinds.Unknown && unit.OwnerName == null) _sizes[folder] = (_sizes.TryGetValue(folder, out var count) ? count : 0) + 1;
            }

            var units = new Dictionary<string, Unit>(StringComparer.Ordinal);
            foreach (var unit in snapshot.Units.Where(unit => unit.Kind != Kinds.Unknown))
                if (!units.ContainsKey(ExecutionGraph.Key(unit.QualifiedName))) units[ExecutionGraph.Key(unit.QualifiedName)] = unit;
            foreach (var unit in snapshot.Units.Where(unit => unit.Kind != Kinds.Unknown))
            {
                foreach (var site in graph.CallSites(unit))
                    if (units.TryGetValue(site.Item1, out var callee)) Add(snapshot, unit, callee, FolderReference.Call, callee.Display(), site.Item2);
                foreach (var access in globals.AccessesFor(unit)) Add(snapshot, unit, access.Global, FolderReference.Global, Snapshot.LastSegment(access.Global.QualifiedName) + "." + access.Member.Name, access.Offset);
                void Typed(string text, int offset)
                {
                    var type = Resolve(snapshot, TypeName.Match(text ?? "").Groups["name"].Value);
                    if (type != null && type != unit) Add(snapshot, unit, type, FolderReference.Type, type.QualifiedName, offset);
                }
                foreach (var member in unit.Members().Where(member => member.Name.Length > 0))
                    Typed(member.Type, unit.MemberOffset(member) ?? unit.DeclarationSection.At(0));
                var declaration = StText.Blank(unit.Declaration ?? "");
                // A structure's fields, an alias's type, a function's result.
                if (unit.Dut != null)
                {
                    foreach (var field in unit.Dut.Fields.Where(field => !string.IsNullOrEmpty(field.Name)))
                    {
                        var at = Regex.Match(declaration, @"\b" + Regex.Escape(field.Name) + @"\s*:");
                        Typed(field.Type, unit.DeclarationSection.At(at.Success ? at.Index : 0));
                    }
                    if (unit.Kind == Kinds.Alias) Typed(unit.Dut.Base, unit.DeclarationSection.At(0));
                }
                else if (unit.Header.Success && unit.Header.Groups["type"].Success)
                    Typed(unit.Header.Groups["type"].Value, unit.DeclarationSection.At(unit.Header.Groups["type"].Index));
                // EXTENDS A IMPLEMENTS I1, I2: each.
                foreach (Match heritage in Heritage.Matches(declaration))
                    foreach (var name in heritage.Groups["names"].Value.Split(','))
                    {
                        var type = Resolve(snapshot, name.Trim());
                        if (type != null) Add(snapshot, unit, type, FolderReference.Type, type.QualifiedName, unit.DeclarationSection.At(heritage.Index));
                    }
            }
        }

        void Add(Snapshot snapshot, Unit from, Unit to, string kind, string name, int offset)
        {
            if (Folder(from) != Folder(to))
                _references.Add(new FolderReference { From = from, To = to, Holder = snapshot.InstanceOwner(from) ?? from, Target = snapshot.InstanceOwner(to) ?? to, Kind = kind, Name = name, Offset = offset });
        }

        static Unit Resolve(Snapshot snapshot, string name)
        {
            if (name.Length == 0) return null;
            var found = snapshot.ByName(Snapshot.LastSegment(name)).Where(unit => TypeKinds.Contains(unit.Kind)).ToList();
            return found.Count == 1 ? found[0] : null;
        }

        // The folder a unit belongs to, by its path in the view.
        internal string Folder(Unit unit) => _folders.TryGetValue(unit.Id, out var folder) ? folder : Place(unit.SourcePath);

        // Whether folder is an application itself rather than a folder in one.
        internal bool IsApplication(string folder) => _applications.Contains(folder);

        // The application a folder lies in (itself for an application).
        internal string ApplicationOf(string folder) => _applications.FirstOrDefault(each => Within(folder, each)) ?? folder;

        // Each folder with objects, and how many: programs, blocks, functions,
        // types and global lists, not their methods.
        internal IEnumerable<KeyValuePair<string, int>> Folders() => _sizes;

        // A folder's name as the project shows it: its last segment.
        internal static string Name(string folder) => folder.Length == 0 ? "(project)" : folder.Substring(folder.LastIndexOf('/') + 1);

        // Every reference from code of one folder to an object of another.
        internal IEnumerable<FolderReference> References() => _references;

        // Each pair of folders in one application (not the application
        // itself) whose code refers to each other, the most lopsided first.
        // A global list's variable of another folder's type stores that
        // folder's data, as the application does, and ties nothing.
        internal List<FolderLoop> Loops()
        {
            var between = _references.Where(reference => !Kinds.IsGlobals(reference.From.Kind) && !IsApplication(Folder(reference.From)) && !IsApplication(Folder(reference.To)))
                .GroupBy(reference => Folder(reference.From) + "\n" + Folder(reference.To)).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            var loops = new List<FolderLoop>();
            foreach (var pair in between)
            {
                var ends = pair.Key.Split('\n');
                // Applications do not call each other; a name alike is no loop.
                var one = _applications.FirstOrDefault(each => Within(ends[0], each));
                var other = _applications.FirstOrDefault(each => Within(ends[1], each));
                if (one != null && other != null && one != other) continue;
                if (string.CompareOrdinal(ends[0], ends[1]) > 0 || !between.TryGetValue(ends[1] + "\n" + ends[0], out var back)) continue;
                var there = pair.Value;
                var fewer = Distinct(back) < Distinct(there) || Distinct(back) == Distinct(there) && string.CompareOrdinal(ends[1], ends[0]) < 0;
                loops.Add(fewer
                    ? new FolderLoop { Few = ends[1], Many = ends[0], Back = back, Forth = there }
                    : new FolderLoop { Few = ends[0], Many = ends[1], Back = there, Forth = back });
            }
            return loops.OrderBy(loop => Distinct(loop.Back) * 1000 / Math.Max(1, Distinct(loop.Forth))).ThenBy(loop => loop.Key, StringComparer.Ordinal).ToList();
        }

        // How many different things references refer to, once per unit.
        internal static int Distinct(IEnumerable<FolderReference> references) => references.Select(reference => reference.Key).Distinct(StringComparer.Ordinal).Count();

        // The folder of path right below its application, else the application.
        string Place(string path)
        {
            var folder = Parent(path);
            var application = _applications.FirstOrDefault(each => Within(folder, each));
            if (application == null) return folder;
            if (folder.Length == application.Length) return application;
            var rest = folder.Substring(application.Length).TrimStart('/');
            return (application.Length == 0 ? "" : application + "/") + rest.Split('/')[0];
        }

        static bool Within(string folder, string application) => application.Length == 0 || folder.Equals(application, StringComparison.Ordinal) || folder.StartsWith(application + "/", StringComparison.Ordinal);

        static string Parent(string path)
        {
            var text = (path ?? "").Replace('\\', '/');
            var slash = text.LastIndexOf('/');
            return slash < 0 ? "" : text.Substring(0, slash);
        }

        static string Common(IEnumerable<string> folders)
        {
            string common = null;
            foreach (var folder in folders)
            {
                if (common == null) { common = folder; continue; }
                while (!Within(folder, common)) common = Parent(common);
            }
            return common ?? "";
        }
    }

    // How hard a unit's code is to follow: each IF, CASE and loop counts as
    // deep as it is nested, each ELSIF and ELSE, of an IF or a CASE, once
    // more. A CASE's labels are rows of one table and add nothing, so a flat
    // CASE of a hundred labels counts one; what an arm holds is nested one
    // deeper than the CASE, as in an IF's branch.
    internal sealed class Complexity
    {
        // The unit's own closing line (END_FUNCTION_BLOCK, END_METHOD) is no
        // code to follow; END_IF and the other block ends are.
        static readonly Regex Closing = new Regex(@"^\s*END_(?:" + string.Join("|", Cts.Sync.StPragma.EndKeywords) + @")\b", RegexOptions.IgnoreCase);

        internal int Score, Depth, Lines;

        internal static Complexity Of(Unit unit)
        {
            var blocks = unit.Tree.Descendants().ToList();
            return new Complexity
            {
                Score = blocks.Sum(block => block.Depth + (block.Kind == "IF" ? block.Branches.Count - 1 : block.Branches.Count(branch => branch.Label == "ELSE"))),
                Depth = blocks.Count == 0 ? 0 : blocks.Max(block => block.Depth),
                Lines = unit.Body.Text.Split('\n').Count(line => line.Trim().Length > 0 && !Closing.IsMatch(line)),
            };
        }
    }
}
