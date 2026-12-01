using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Cts.Agent;

namespace Cts.Analysis
{
    // One place where code of one object names another: a call, a global
    // variable, a variable of a program, or a type it declares a variable
    // of, extends or implements.
    internal sealed class FolderReference
    {
        internal const string Call = "calls", Global = "globals", Variable = "program variables", Type = "types";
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

        // The two folders in either order.
        internal string Pair => string.CompareOrdinal(Few, Many) < 0 ? Few + "\n" + Many : Many + "\n" + Few;
    }

    // Objects moved into one folder (Shared: a new folder of shared types),
    // and what that does to the loops of their application.
    internal sealed class FolderMove
    {
        internal List<Unit> Objects;
        internal string Into;
        internal bool Shared;
        internal List<FolderLoop> Undone;
        // Uses between two folders it adds, less those it takes away.
        internal int Added;
    }

    // The project's folders as its parts, and what ties them: each object
    // belongs to the folder it lies in right below its application (the
    // folder of the task configuration's parent), an object in the
    // application itself to the application. Every reference from code of
    // one object to another is kept, within a folder too: what a move
    // would make cross. A global list's variable of another object's type
    // stores that object's data, as the application does, and ties nothing.
    internal sealed class ProjectStructure
    {
        static readonly Regex TypeName = new Regex(@"^(?:\s*(?:ARRAY\s*\[[^\]]*\]\s*OF|POINTER\s+TO|REFERENCE\s+TO)\s+)*\s*(?<name>[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)", RegexOptions.IgnoreCase);
        static readonly Regex Heritage = new Regex(@"\b(?:EXTENDS|IMPLEMENTS)\s+(?<names>[A-Za-z_][\w.]*(?:\s*,\s*[A-Za-z_][\w.]*)*)", RegexOptions.IgnoreCase);
        static readonly Regex ProgramMember = new Regex(@"\b(?<program>[A-Za-z_]\w*)\s*\.\s*(?<member>[A-Za-z_]\w*)");
        static readonly HashSet<string> TypeKinds = new HashSet<string> { Kinds.FunctionBlock, Kinds.Interface, Kinds.Struct, Kinds.Enum, Kinds.Union, Kinds.Alias };

        readonly List<string> _applications;
        readonly Dictionary<string, string> _folders = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly List<FolderReference> _references = new List<FolderReference>();
        // Each reference once by its key, what moves are weighed on.
        readonly List<FolderReference> _distinct;
        readonly Dictionary<string, int> _sizes = new Dictionary<string, int>(StringComparer.Ordinal);
        // The programs tasks run: where the code starts, and uses go down from.
        readonly HashSet<Unit> _started;
        List<FolderLoop> _loops;

        internal ProjectStructure(Snapshot snapshot, ExecutionGraph graph, GlobalAccessIndex globals, IEnumerable<PlcTask> tasks)
        {
            var all = tasks.ToList();
            _applications = all.Select(task => Parent(Parent(task.File))).Distinct(StringComparer.Ordinal).OrderByDescending(folder => folder.Length).ToList();
            var run = new HashSet<string>(all.SelectMany(task => task.Programs), StringComparer.OrdinalIgnoreCase);
            _started = new HashSet<Unit>(snapshot.Units.Where(unit => unit.Kind == Kinds.Program && (run.Contains(unit.QualifiedName) || unit.Header.Success && run.Contains(unit.Header.Groups["name"].Value))));
            if (_applications.Count == 0) _applications.Add(Common(snapshot.Units.Where(unit => unit.Kind != Kinds.Unknown).Select(unit => Parent(unit.SourcePath))));
            foreach (var unit in snapshot.Units)
            {
                var folder = _folders[unit.Id] = Place(unit.SourcePath);
                if (unit.Kind != Kinds.Unknown && unit.OwnerName == null) _sizes[folder] = (_sizes.TryGetValue(folder, out var count) ? count : 0) + 1;
            }

            var units = new Dictionary<string, Unit>(StringComparer.Ordinal);
            foreach (var unit in snapshot.Units.Where(unit => unit.Kind != Kinds.Unknown))
                if (!units.ContainsKey(ExecutionGraph.Key(unit.QualifiedName))) units[ExecutionGraph.Key(unit.QualifiedName)] = unit;
            foreach (var unit in snapshot.Units.Where(unit => unit.Kind != Kinds.Unknown && !Kinds.IsGlobals(unit.Kind)))
            {
                foreach (var site in graph.CallSites(unit))
                    if (units.TryGetValue(site.Item1, out var callee)) Add(snapshot, unit, callee, FolderReference.Call, callee.Display(), site.Item2);
                foreach (var access in globals.AccessesFor(unit)) Add(snapshot, unit, access.Global, FolderReference.Global, Snapshot.LastSegment(access.Global.QualifiedName) + "." + access.Member.Name, access.Offset);
                // PROG.x, PROG.fbAxis(), PROG.fbAxis.Stop(): another program's variable.
                if (Kinds.IsCallable(unit.Kind) && !unit.Body.IsEmpty)
                {
                    var locals = new HashSet<string>(snapshot.MembersSeenBy(unit).Select(member => member.Name), StringComparer.OrdinalIgnoreCase);
                    var text = unit.Body.Text;
                    foreach (Match match in ProgramMember.Matches(text))
                    {
                        if (StBlocks.Before(text, match.Index) == '.' || locals.Contains(match.Groups["program"].Value)) continue;
                        var programs = snapshot.ByName(match.Groups["program"].Value).Where(found => found.Kind == Kinds.Program).ToList();
                        var member = programs.Count == 1 ? programs[0].Members().FirstOrDefault(each => each.Name.Equals(match.Groups["member"].Value, StringComparison.OrdinalIgnoreCase)) : null;
                        if (member != null) Add(snapshot, unit, programs[0], FolderReference.Variable, programs[0].Display() + "." + member.Name, unit.Body.At(match.Index));
                    }
                }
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
            _distinct = _references.GroupBy(reference => reference.Key, StringComparer.Ordinal).Select(group => group.First()).ToList();
        }

        void Add(Snapshot snapshot, Unit from, Unit to, string kind, string name, int offset)
        {
            var reference = new FolderReference { From = from, To = to, Holder = snapshot.InstanceOwner(from) ?? from, Target = snapshot.InstanceOwner(to) ?? to, Kind = kind, Name = name, Offset = offset };
            // A block's method using the block moves with it.
            if (reference.Holder != reference.Target) _references.Add(reference);
        }

        static Unit Resolve(Snapshot snapshot, string name)
        {
            if (name.Length == 0) return null;
            var found = snapshot.ByName(Snapshot.LastSegment(name)).Where(unit => TypeKinds.Contains(unit.Kind)).ToList();
            return found.Count == 1 ? found[0] : null;
        }

        // Whether a task runs the program unit.
        internal bool Started(Unit unit) => _started.Contains(unit);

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
        internal IEnumerable<FolderReference> References() => _references.Where(reference => Folder(reference.From) != Folder(reference.To));

        // Each pair of folders in one application (not the application
        // itself) whose code refers to each other, the most lopsided first.
        internal List<FolderLoop> Loops() => _loops ?? (_loops = Loops(_references, (unit, owner) => Folder(unit)));

        // The loops with each object in the folder *place* gives it and its owner.
        List<FolderLoop> Loops(IEnumerable<FolderReference> references, Func<Unit, Unit, string> place)
        {
            var between = references.Select(reference => new { reference, from = place(reference.From, reference.Holder), to = place(reference.To, reference.Target) })
                .Where(each => each.from != each.to && !IsApplication(each.from) && !IsApplication(each.to))
                .GroupBy(each => each.from + "\n" + each.to).ToDictionary(group => group.Key, group => group.Select(each => each.reference).ToList(), StringComparer.Ordinal);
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

        // The move that unties holder's part of loop, ties no two folders
        // anew and adds to no other loop, with the fewest loops left, then
        // the fewest references closing them, then the fewest new uses
        // between folders: holder into a folder it uses or that uses it, or
        // what it uses of the other folder into its own. A plain type goes
        // there only when that folder uses it most, else into a folder of
        // shared types, with the plain types it is made of. Null when no
        // move does.
        internal FolderMove Untie(FolderLoop loop, Unit holder)
        {
            var part = new HashSet<string>(loop.Back.Where(reference => reference.Holder == holder).Select(reference => reference.Key), StringComparer.Ordinal);
            var targets = loop.Back.Where(reference => reference.Holder == holder).Select(reference => reference.Target).Distinct().ToList();
            bool Plain(Unit unit) => Kinds.Type.Contains(unit.Kind);
            // A plain type takes the plain types of its folder it is made of along.
            for (var index = 0; index < targets.Count; index++)
                if (Plain(targets[index]))
                    targets.AddRange(_distinct.Where(reference => reference.Holder == targets[index] && Plain(reference.Target) && Folder(reference.Target) == loop.Many && !targets.Contains(reference.Target))
                        .Select(reference => reference.Target).Distinct().ToList());
            var application = ApplicationOf(loop.Few);
            // In the order of their names, so that each loop holder is in gets the same move.
            var candidates = References().Where(reference => reference.Holder == holder || reference.Target == holder)
                .Select(reference => Folder(reference.Holder == holder ? reference.To : reference.From))
                .Where(folder => folder != loop.Few && !IsApplication(folder) && ApplicationOf(folder) == application)
                .Distinct(StringComparer.Ordinal).OrderBy(folder => folder, StringComparer.Ordinal)
                .Select(folder => new FolderMove { Objects = new List<Unit> { holder }, Into = folder }).ToList();
            // Who uses target most, per folder, once the targets are in the
            // holder's folder: its own folder's uses count too.
            bool Most(Unit target, string folder) => _distinct.Where(reference => reference.Target == target)
                .GroupBy(reference => targets.Contains(reference.Holder) ? loop.Few : Folder(reference.From), StringComparer.Ordinal)
                .OrderByDescending(group => group.Count()).ThenBy(group => group.Key != folder).First().Key == folder;
            // A program a task runs stays where it is: the rest is used from it.
            // What only the holder's folder uses goes there before all else.
            if (targets.All(target => !_started.Contains(target) && (!Plain(target) || Most(target, loop.Few))))
                candidates.Insert(FoldersUsing(targets) == 1 ? 0 : candidates.Count, new FolderMove { Objects = targets, Into = loop.Few });
            if (targets.All(Plain))
                candidates.Add(new FolderMove { Objects = targets, Into = application + "/(shared types)", Shared = true });

            var before = Loops();
            var pairs = new HashSet<string>(before.Select(each => each.Pair), StringComparer.Ordinal);
            var crossing = _distinct.Count(reference => Folder(reference.From) != Folder(reference.To));
            // What of the few side is left: none of holder's part, nothing new.
            IEnumerable<string> Back(Func<Unit, Unit, string> place) => _distinct.Where(reference => place(reference.From, reference.Holder) == loop.Few && place(reference.To, reference.Target) == loop.Many).Select(reference => reference.Key);
            var back = new HashSet<string>(Back((unit, owner) => Folder(unit)).Where(key => !part.Contains(key)), StringComparer.Ordinal);
            // The references that close loops: the few side of each.
            int Closing(List<FolderLoop> loops) => loops.Sum(each => Distinct(each.Back));
            var closing = Closing(before);
            FolderMove best = null;
            int left = 0, rest = 0;
            foreach (var move in candidates)
            {
                var moved = new HashSet<Unit>(move.Objects);
                string Place(Unit unit, Unit owner) => moved.Contains(owner) ? move.Into : Folder(unit);
                var after = Loops(_distinct, Place);
                var still = new HashSet<string>(after.Select(each => each.Pair), StringComparer.Ordinal);
                if (still.Contains(loop.Pair) && !Back(Place).All(back.Contains)) continue;
                // A move that ties two other folders, or only shifts the uses
                // onto another loop, unties nothing.
                var closes = Closing(after);
                if (after.Any(each => !pairs.Contains(each.Pair)) || closes > closing - part.Count) continue;
                move.Undone = before.Where(each => !still.Contains(each.Pair)).ToList();
                move.Added = _distinct.Count(reference => Place(reference.From, reference.Holder) != Place(reference.To, reference.Target)) - crossing;
                if (best == null || after.Count < left || after.Count == left && (closes < rest || closes == rest && move.Added < best.Added)) { best = move; left = after.Count; rest = closes; }
            }
            return best;
        }

        // How many folders use the units, their own among them; the units'
        // uses of each other do not count.
        internal int FoldersUsing(ICollection<Unit> units) => _distinct.Where(reference => units.Contains(reference.Target) && !units.Contains(reference.Holder))
            .Select(reference => Folder(reference.From)).Distinct(StringComparer.Ordinal).Count();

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
