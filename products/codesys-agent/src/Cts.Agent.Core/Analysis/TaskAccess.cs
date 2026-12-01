using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Cts.Agent;
using System.Xml;
using System.Xml.Linq;

namespace Cts.Analysis
{
    // One task of the view's task configuration: what the task object's XML
    // file says, and the project units its programs reach.
    internal sealed class PlcTask
    {
        internal string Name, Kind, Interval, Event, Application, File;
        internal int? Priority;
        internal List<string> Programs = new List<string>();
        // Lower-case qualified names of the units the task runs: its programs
        // and everything their calls reach.
        internal HashSet<string> Reached = new HashSet<string>(StringComparer.Ordinal);
        // Moves made: the unit keys the task runs besides its programs, and
        // those it no longer runs, whoever calls them.
        internal List<string> Moved = new List<string>();
        internal HashSet<string> Away = new HashSet<string>(StringComparer.Ordinal);

        // The task as its XML has it, before what it reaches is worked out.
        internal PlcTask Copy() => new PlcTask
        {
            Name = Name, Kind = Kind, Interval = Interval, Event = Event, Application = Application, File = File,
            Priority = Priority, Programs = new List<string>(Programs),
            Moved = new List<string>(Moved), Away = new HashSet<string>(Away, StringComparer.Ordinal),
        };

        // "Fast (cyclic 10 ms, priority 1)".
        internal string Describe()
        {
            var rhythm = Rhythm();
            return rhythm.Length == 0 ? Name : Name + " (" + rhythm + ")";
        }

        // "cyclic 10 ms, priority 1", "event bStart", or "" when the XML says neither.
        internal string Rhythm()
        {
            var parts = new List<string>();
            var kind = (Kind ?? "").ToLowerInvariant();
            if (kind.Length > 0) parts.Add(kind == "cyclic" && !string.IsNullOrEmpty(Interval) ? "cyclic " + Interval : kind == "event" && !string.IsNullOrEmpty(Event) ? "event " + Event : kind);
            if (Priority.HasValue) parts.Add("priority " + Priority.Value.ToString(CultureInfo.InvariantCulture));
            return string.Join(", ", parts);
        }
    }

    // A project global and who reaches it from which task: the accesses of
    // the units each task runs, grouped by task.
    internal sealed class SharedGlobal
    {
        internal Unit Gvl;
        internal VarMember Member;
        internal readonly Dictionary<PlcTask, List<GlobalAccess>> ByTask = new Dictionary<PlcTask, List<GlobalAccess>>();

        internal string Path => Snapshot.LastSegment(Gvl.QualifiedName) + "." + Member.Name;
        internal IEnumerable<PlcTask> Writers => With(access => access.Write);

        // The tasks with an access that matches, the most urgent first.
        internal IEnumerable<PlcTask> With(Func<GlobalAccess, bool> which) =>
            ByTask.Where(pair => pair.Value.Any(which)).Select(pair => pair.Key).OrderBy(task => task.Priority ?? int.MaxValue).ThenBy(task => task.Name, StringComparer.OrdinalIgnoreCase);

        // "'Fast' (MAIN) and 'Slow' (FB_Log.Save)": each task and the code
        // that makes its matching accesses.
        internal string Sites(IEnumerable<PlcTask> tasks, Func<GlobalAccess, bool> which) =>
            TaskAccess.List(tasks.Select(task =>
            {
                var code = ByTask[task].Where(which).Select(access => access.Unit.Display()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return "'" + task.Name + "' (" + string.Join(", ", code.Take(3)) + (code.Count > 3 ? " and " + (code.Count - 3) + " more" : "") + ")";
            }));
    }

    // Something the tasks of one application share that goes wrong when one
    // interrupts another; each Concurrency rule reports one kind.
    internal sealed class TaskHazard
    {
        //: Kind: a global two tasks write (CTS0102); a structure, array or
        //: string one writes and another reads (CTS0103); a program two run,
        //: a GVL's block instance two call (CTS0104).
        internal const string Written = "written", Torn = "torn", Program = "program", Instance = "instance";
        internal string Kind;
        // The GVL the global is in, or the program.
        internal Unit Unit;
        // The global; null for a program.
        internal SharedGlobal Shared;
        // The tasks that write, call or run it; for Torn the one that writes.
        internal List<PlcTask> Tasks;
        // Torn: the tasks that read it, and "a structure", "an array" or "a string".
        internal List<PlcTask> Readers = new List<PlcTask>();
        internal string What;
        // The accesses that make Tasks what they are; Torn: and Readers.
        internal Func<GlobalAccess, bool> Which, Reads;

        // What the hazard is about, whichever tasks it is between: the same
        // key before and after a change means the hazard stayed.
        internal string Key => Kind + "|" + Tasks[0].Application.ToLowerInvariant() + "|" + Name.ToLowerInvariant();

        // "GVL.nCount", or the program's name.
        internal string Name => Shared != null ? Shared.Path
            : Unit.Header.Success ? Unit.Header.Groups["name"].Value : Snapshot.LastSegment(Unit.QualifiedName);
    }

    // Code run by one task alone among the tasks of its application: a
    // program, a block, a method or a function, with all it calls, whoever
    // calls it now. When the search proposes it, also what that fixes and adds.
    internal sealed class TaskMove
    {
        // As code names it: PRG_Main, FB_Log, FB_Log.Save.
        internal string Code, Task;
        // Null: the application of the first task so named.
        internal string Application;
        internal List<PlcTask> From;
        internal PlcTask To;
        internal List<TaskHazard> Fixed, Added;
        // How many units the move takes out of a task, theirs and what they call.
        internal int Taken;

        // "FB_Log.Save=TaskSlow", or null when the text is not that.
        internal static TaskMove Parse(string text)
        {
            var at = (text ?? "").IndexOf('=');
            if (at <= 0 || at == text.Length - 1) return null;
            return new TaskMove { Code = text.Substring(0, at).Trim(), Task = text.Substring(at + 1).Trim() };
        }

        public override string ToString() => Code + "=" + Task;
    }

    // The tasks of the view and what their code shares. Tasks of different
    // applications never share memory, so every question is asked within one
    // application. Edges are by type: what an FB instance call runs is the
    // block's code, whichever instance it is.
    internal sealed class TaskAccess
    {
        readonly List<PlcTask> Tasks;
        readonly Snapshot _snapshot;
        readonly ExecutionGraph _graph;
        readonly GlobalAccessIndex _globals;
        // The globals each unit reaches, worked out once for the project and
        // every move tried on it: only which tasks run a unit changes.
        readonly Dictionary<Unit, List<GlobalAccess>> _accesses;
        List<SharedGlobal> _shared;
        List<TaskHazard> _hazards;

        internal TaskAccess(Snapshot snapshot, ExecutionGraph graph, GlobalAccessIndex globals) : this(snapshot, graph, globals, new Dictionary<Unit, List<GlobalAccess>>(), Read(snapshot.Root)) { }

        TaskAccess(Snapshot snapshot, ExecutionGraph graph, GlobalAccessIndex globals, Dictionary<Unit, List<GlobalAccess>> accesses, List<PlcTask> tasks)
        {
            _snapshot = snapshot;
            _graph = graph;
            _globals = globals;
            _accesses = accesses;
            Tasks = tasks;
            foreach (var task in Tasks)
            {
                var queue = new Queue<string>();
                foreach (var key in task.Programs.Select(program => graph.Resolve(program) ?? Program(snapshot, task, program)).Concat(task.Moved))
                    if (key != null && (!task.Away.Contains(key) || task.Moved.Contains(key)) && task.Reached.Add(key)) queue.Enqueue(key);
                while (queue.Count > 0)
                    if (graph.Calls.TryGetValue(queue.Dequeue(), out var callees))
                        foreach (var callee in callees.Where(callee => !task.Away.Contains(callee) && task.Reached.Add(callee))) queue.Enqueue(callee);
            }
        }

        // The same project with each move made. Throws InvalidOperationException
        // naming a task no task is named, or code no task of its application runs.
        internal TaskAccess With(IEnumerable<TaskMove> moves)
        {
            var tasks = Tasks.Select(task => task.Copy()).ToList();
            foreach (var move in moves)
            {
                var to = tasks.FirstOrDefault(task => task.Name.Equals(move.Task, StringComparison.OrdinalIgnoreCase)
                    && (move.Application == null || task.Application.Equals(move.Application, StringComparison.OrdinalIgnoreCase)))
                    ?? throw new InvalidOperationException("no task is named " + move.Task);
                var mates = Tasks.Where(task => task.Application.Equals(to.Application, StringComparison.OrdinalIgnoreCase)).ToList();
                var key = _snapshot.Units.Where(unit => Kinds.IsCallable(unit.Kind)
                        && (unit.Display().Equals(move.Code, StringComparison.OrdinalIgnoreCase) || unit.QualifiedName.Equals(move.Code, StringComparison.OrdinalIgnoreCase)))
                    .Select(unit => ExecutionGraph.Key(unit.QualifiedName)).FirstOrDefault(found => mates.Any(task => task.Reached.Contains(found)))
                    ?? throw new InvalidOperationException("no task of " + to.Name + "'s application runs " + move.Code);
                foreach (var task in tasks.Where(task => task.Application.Equals(to.Application, StringComparison.OrdinalIgnoreCase)))
                {
                    task.Moved.Remove(key);
                    task.Away.Add(key);
                }
                to.Away.Remove(key);
                to.Moved.Add(key);
            }
            return new TaskAccess(_snapshot, _graph, _globals, _accesses, tasks);
        }

        // Each move of code that makes a hazard, from one task of the hazard to
        // another, that leaves fewer hazards: the code with the accesses, the
        // program running it, or the program two tasks run. Those that add
        // none first, the most taken away first, then the least code moved; a move another does with less
        // code, fixing as much and adding no more, is left out. Only hazards
        // are weighed: whether the code may run at the other task's interval
        // and priority is the reader's call.
        internal List<TaskMove> Moves()
        {
            Dictionary<string, TaskHazard> ByKey(TaskAccess access) => access.Hazards.GroupBy(hazard => hazard.Key).ToDictionary(group => group.Key, group => group.First());
            var before = ByKey(this);
            var moves = new List<TaskMove>();
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var hazard in Hazards)
            {
                var involved = hazard.Tasks.Concat(hazard.Readers).Distinct().ToList();
                foreach (var from in involved)
                {
                    var code = hazard.Shared == null ? new List<Unit> { hazard.Unit } : hazard.Shared.ByTask[from].Select(access => access.Unit).ToList();
                    // The task's programs as its reach finds them (MAIN__1a2b3c4d by its header).
                    var programs = new HashSet<string>(from.Programs.Select(program => _graph.Resolve(program) ?? Program(_snapshot, from, program)).Where(key => key != null), StringComparer.Ordinal);
                    code.AddRange(_snapshot.Units.Where(unit => unit.Kind == Kinds.Program && programs.Contains(ExecutionGraph.Key(unit.QualifiedName))));
                    foreach (var unit in code.Distinct())
                        foreach (var to in involved.Where(task => task != from && tried.Add(task.Application + "\n" + unit.Id + "\n" + task.Name)))
                        {
                            var move = new TaskMove { Code = unit.Display(), Task = to.Name, Application = to.Application, To = to };
                            var moved = With(new[] { move });
                            var after = ByKey(moved);
                            move.Fixed = before.Where(pair => !after.ContainsKey(pair.Key)).Select(pair => pair.Value).ToList();
                            move.Added = after.Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value).ToList();
                            if (move.Fixed.Count <= move.Added.Count) continue;
                            var key = ExecutionGraph.Key(unit.QualifiedName);
                            move.From = Tasks.Where(task => task != to && task.Application.Equals(to.Application, StringComparison.OrdinalIgnoreCase) && task.Reached.Contains(key)).ToList();
                            move.Taken = Tasks.Zip(moved.Tasks, (was, now) => was.Reached.Count(each => !now.Reached.Contains(each))).Sum();
                            moves.Add(move);
                        }
                }
            }
            moves = moves.OrderBy(move => move.Added.Count > 0).ThenByDescending(move => move.Fixed.Count - move.Added.Count).ThenBy(move => move.Taken)
                .ThenBy(move => move.Code, StringComparer.OrdinalIgnoreCase).ThenBy(move => move.Task, StringComparer.OrdinalIgnoreCase).ToList();
            IEnumerable<string> Keys(List<TaskHazard> hazards) => hazards.Select(hazard => hazard.Key);
            return moves.Where(move => !moves.Any(other => other.Taken < move.Taken
                && !Keys(move.Fixed).Except(Keys(other.Fixed)).Any() && !Keys(other.Added).Except(Keys(move.Added)).Any())).ToList();
        }

        // Every global the code of a task reads or writes.
        internal List<SharedGlobal> Globals => _shared ?? (_shared = Share());

        // What the tasks share that can go wrong, in unit order.
        internal List<TaskHazard> Hazards => _hazards ?? (_hazards = Find());

        List<TaskHazard> Find()
        {
            var hazards = new List<TaskHazard>();
            foreach (var program in _snapshot.Units.Where(unit => unit.Kind == Kinds.Program))
                foreach (var tasks in ByApplication(Running(program)).Where(group => group.Count > 1))
                    hazards.Add(new TaskHazard { Kind = TaskHazard.Program, Unit = program, Tasks = tasks });
            var blocks = ProjectLookup.FunctionBlockTypes(_snapshot.Units);
            foreach (var shared in Globals)
            {
                // Tasks that write different fields of a structure share
                // nothing: only the parts two accesses both reach count.
                var parts = shared.ByTask.Values.SelectMany(list => list).Distinct().ToDictionary(access => access, access => Reach(shared.Member.Type, access.Field ?? ""));
                bool Meet(GlobalAccess a, GlobalAccess b) => GlobalAccessIndex.Overlap(parts[a].Item1, parts[b].Item1);
                var written = false;
                foreach (var tasks in ByApplication(shared.With(access => true)))
                {
                    var writes = new HashSet<GlobalAccess>();
                    foreach (var a in tasks)
                        foreach (var b in tasks.Where(b => b != a))
                            foreach (var write in shared.ByTask[a].Where(access => access.Write))
                                if (shared.ByTask[b].Any(other => other.Write && Meet(write, other))) writes.Add(write);
                    var writers = tasks.Where(task => shared.ByTask[task].Any(writes.Contains)).ToList();
                    // One program several tasks run is the program's hazard.
                    var code = writes.Select(access => access.Unit).Distinct().ToList();
                    if (writers.Count < 2 || code.Count == 1 && code[0].Kind == Kinds.Program) continue;
                    written = true;
                    hazards.Add(new TaskHazard { Kind = TaskHazard.Written, Unit = shared.Gvl, Shared = shared, Tasks = writers, Which = writes.Contains });
                }
                // Two writers are the Written hazard.
                if (!written)
                    foreach (var tasks in ByApplication(shared.With(access => true)))
                    {
                        // A read sees a mix when the writer changes several
                        // parts it reads, or one too big to write at once:
                        // a read of one INT, or a write of one, sees it whole.
                        var torn = new HashSet<GlobalAccess>();
                        // A function both run puts its reads under both: the
                        // tasks come from the pairs, not from the accesses.
                        var writers = new List<PlcTask>();
                        var readers = new List<PlcTask>();
                        bool Many(List<GlobalAccess> accesses) => accesses.Any(access => Structured(parts[access].Item2) != null)
                            || accesses.Select(access => access.Field ?? "").Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
                        foreach (var a in tasks)
                            foreach (var b in tasks.Where(b => b != a))
                            {
                                var writes = shared.ByTask[a].Where(write => write.Write && shared.ByTask[b].Any(read => !read.Write && GlobalAccessIndex.Overlap(write.Field ?? "", read.Field ?? ""))).ToList();
                                var reads = shared.ByTask[b].Where(read => !read.Write && writes.Any(write => GlobalAccessIndex.Overlap(write.Field ?? "", read.Field ?? ""))).ToList();
                                if (!Many(writes) || !Many(reads)) continue;
                                torn.UnionWith(writes);
                                torn.UnionWith(reads);
                                if (!writers.Contains(a)) writers.Add(a);
                                if (!readers.Contains(b)) readers.Add(b);
                            }
                        if (torn.Count == 0) continue;
                        var what = Structured(shared.Member.Type) ?? "a structure";
                        writers = tasks.Where(writers.Contains).ToList();
                        readers = tasks.Where(readers.Contains).ToList();
                        hazards.Add(new TaskHazard { Kind = TaskHazard.Torn, Unit = shared.Gvl, Shared = shared, Tasks = writers, Readers = readers, What = what,
                            Which = access => access.Write && torn.Contains(access), Reads = access => !access.Write && torn.Contains(access) });
                    }
                if (MayBeBlock(shared.Member.Type, blocks))
                    foreach (var callers in ByApplication(shared.With(IsCall)).Where(group => group.Count > 1))
                    {
                        // One program several tasks run is the program's hazard.
                        var code = callers.SelectMany(task => shared.ByTask[task].Where(IsCall).Select(access => access.Unit)).Distinct().ToList();
                        if (code.Count == 1 && code[0].Kind == Kinds.Program) continue;
                        hazards.Add(new TaskHazard { Kind = TaskHazard.Instance, Unit = shared.Gvl, Shared = shared, Tasks = callers, Which = IsCall });
                    }
            }
            return hazards;
        }

        // Whether a variable of the type may be a block instance: a block of
        // the project or a standard one, or a type the project does not
        // declare (a library's, NBS.TCP_Client): a call then tells.
        bool MayBeBlock(string type, HashSet<string> blocks)
        {
            // A block of the project without variables keeps nothing between calls.
            var block = _snapshot.ByName(Snapshot.LastSegment((type ?? "").Trim())).FirstOrDefault(unit => unit.Kind == Kinds.FunctionBlock);
            if (block != null) return Stateful(block, 0);
            if (ProjectLookup.IsFunctionBlockType(type, blocks)) return true;
            var shape = StDeclarations.ClassifyType(type ?? "");
            if (shape.Kind != "ref" || string.IsNullOrEmpty(shape.Name)) return false;
            return !_snapshot.ByName(Snapshot.LastSegment(shape.Name)).Any(unit => Kinds.Type.Contains(unit.Kind) || Kinds.IsGlobals(unit.Kind));
        }

        static readonly Regex Literal = new Regex(@"^(?:T|TIME|LT|LTIME)#(?<n>\d+)(?<unit>ms|us|ns|s|m|h)$", RegexOptions.IgnoreCase);

        static readonly Regex Extends = new Regex(@"\bEXTENDS\s+(?<name>[A-Za-z_][\w.]*)", RegexOptions.IgnoreCase);

        bool Stateful(Unit block, int depth)
        {
            if (block.Members().Any(member => member.Name.Length > 0 && !member.Scope.Equals("VAR_TEMP", StringComparison.OrdinalIgnoreCase))) return true;
            var heritage = Extends.Match(StText.Blank(block.Declaration ?? ""));
            if (!heritage.Success) return false;
            var parent = _snapshot.ByName(Snapshot.LastSegment(heritage.Groups["name"].Value)).FirstOrDefault(unit => unit.Kind == Kinds.FunctionBlock);
            return parent == null || depth < 8 && Stateful(parent, depth + 1);
        }

        // The part of a variable of the type a field path reaches, as a path
        // one write takes whole, and its type (null when unknown): a BIT
        // field or a bit of a word is a write of its structure or word, of
        // type BOOL to a reader.
        internal Tuple<string, string> Reach(string type, string field)
        {
            var path = "";
            foreach (Match step in Step.Matches(field))
            {
                var resolved = Resolved(type);
                var shape = resolved == null ? null : StDeclarations.ClassifyType(resolved);
                if (step.Value[0] == '[')
                {
                    type = shape?.Kind == "array" ? shape.Element : null;
                    path += step.Value;
                    continue;
                }
                var name = step.Value.Substring(1);
                if (char.IsDigit(name[0])) { type = "BOOL"; break; }
                var named = shape?.Kind == "ref" ? _snapshot.ByName(Snapshot.LastSegment(shape.Name)).FirstOrDefault(unit => unit.Kind == Kinds.Struct || unit.Kind == Kinds.Union) : null;
                var member = named?.Dut?.Fields.FirstOrDefault(each => each.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (member != null && member.Type.Trim().Equals("BIT", StringComparison.OrdinalIgnoreCase)) { type = "BOOL"; break; }
                type = member?.Type;
                path += step.Value;
            }
            return Tuple.Create(path, type);
        }

        static readonly Regex Step = new Regex(@"\[\d*\]|\.\w+");

        // The type an alias stands for, or the type itself.
        string Resolved(string type)
        {
            for (var depth = 0; depth < 8 && !string.IsNullOrWhiteSpace(type); depth++)
            {
                var shape = StDeclarations.ClassifyType(type);
                if (shape.Kind != "ref") return type;
                var alias = _snapshot.ByName(Snapshot.LastSegment(shape.Name)).FirstOrDefault(unit => unit.Kind == Kinds.Alias);
                if (alias == null) return type;
                type = alias.Dut?.Base;
            }
            return null;
        }

        // "a structure", "an array", "a string", or null for a type one
        // access reads or writes whole.
        string Structured(string type)
        {
            for (var depth = 0; depth < 8 && !string.IsNullOrWhiteSpace(type); depth++)
            {
                var shape = StDeclarations.ClassifyType(type);
                if (shape.Kind == "array") return "an array";
                if (shape.Kind == "scalar") return shape.Base == "STRING" || shape.Base == "WSTRING" ? "a string" : null;
                var named = _snapshot.ByName(Snapshot.LastSegment(shape.Name)).FirstOrDefault(unit => Kinds.Type.Contains(unit.Kind));
                if (named == null) return null;
                if (named.Kind == Kinds.Struct || named.Kind == Kinds.Union) return "a structure";
                if (named.Kind != Kinds.Alias) return null;
                type = named.Dut?.Base;
            }
            return null;
        }

        // The access is a call: of the instance or of one of its methods.
        static bool IsCall(GlobalAccess access)
        {
            // Comments are blanked: fbAxis.xDone (* ready *) is no call.
            var text = access.Unit.Body.Text;
            var at = access.EndOffset - access.Unit.Body.Base;
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
            return at < text.Length && text[at] == '(';
        }

        List<SharedGlobal> Share()
        {
            var shared = new List<SharedGlobal>();
            var byKey = new Dictionary<string, SharedGlobal>(StringComparer.OrdinalIgnoreCase);
            foreach (var unit in _snapshot.Units.Where(unit => Kinds.IsCallable(unit.Kind)))
            {
                var running = Running(unit);
                if (running.Count == 0) continue;
                if (!_accesses.TryGetValue(unit, out var accesses)) _accesses[unit] = accesses = _globals.AccessesFor(unit);
                foreach (var access in accesses)
                {
                    var key = access.Global.Id + "\n" + access.Member.Name;
                    if (!byKey.TryGetValue(key, out var global))
                    {
                        byKey[key] = global = new SharedGlobal { Gvl = access.Global, Member = access.Member };
                        shared.Add(global);
                    }
                    foreach (var task in running)
                    {
                        if (!global.ByTask.TryGetValue(task, out var list)) global.ByTask[task] = list = new List<GlobalAccess>();
                        list.Add(access);
                    }
                }
            }
            return shared;
        }

        // A program a name alone leaves open: the one that declares the name
        // in its header (a file named apart from a same-named folder, MAIN__1a2b3c4d),
        // within the task's application when several do.
        static string Program(Snapshot snapshot, PlcTask task, string name)
        {
            var named = snapshot.Units.Where(unit => unit.Kind == Kinds.Program && unit.Header.Success && unit.Header.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            var configuration = task.File.LastIndexOf('/');
            var application = configuration < 0 ? "" : task.File.Substring(0, configuration);
            application = application.Contains("/") ? application.Substring(0, application.LastIndexOf('/') + 1) : "";
            if (named.Count > 1) named = named.Where(unit => unit.SourcePath.StartsWith(application, StringComparison.OrdinalIgnoreCase)).ToList();
            return named.Count == 1 ? ExecutionGraph.Key(named[0].QualifiedName) : null;
        }

        // Each unit key a task reaches, with the name of that task.
        internal IEnumerable<KeyValuePair<string, string>> Reached() =>
            Tasks.SelectMany(task => task.Reached.Select(key => new KeyValuePair<string, string>(key, task.Name)));

        // The task named *name*, in *application* or, null, in any.
        internal PlcTask Task(string application, string name) => Tasks.FirstOrDefault(task =>
            task.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (application == null || task.Application.Equals(application, StringComparison.OrdinalIgnoreCase)));

        // How many tasks the view's task configuration has, whatever they share.
        internal int Count => Tasks.Count;

        // The tasks that run unit.
        internal List<PlcTask> Running(Unit unit) => Tasks.Where(task => task.Reached.Contains(ExecutionGraph.Key(unit.QualifiedName))).ToList();

        // "a", "a and b", "a, b and c".
        internal static string List(IEnumerable<string> items)
        {
            var all = items.ToList();
            return all.Count <= 1 ? string.Join("", all) : string.Join(", ", all.Take(all.Count - 1)) + " and " + all[all.Count - 1];
        }

        // Task sets that can preempt each other: the tasks of each application.
        internal static IEnumerable<List<PlcTask>> ByApplication(IEnumerable<PlcTask> tasks) =>
            tasks.GroupBy(task => task.Application, StringComparer.OrdinalIgnoreCase).Select(group => group.ToList());

        // Each task that calls programs, by name, with the programs.
        internal static Dictionary<string, List<string>> Roots(string root)
        {
            var roots = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var task in Read(root).Where(task => task.Programs.Count > 0)) roots[task.Name] = task.Programs;
            return roots;
        }

        // Every task object among the view's XML files (a PouList), in path order.
        internal static List<PlcTask> Read(string root)
        {
            var tasks = new List<PlcTask>();
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return tasks;
            foreach (var path in Directory.EnumerateFiles(root, "*.xml", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal))
            {
                var relative = path.Substring(root.Length).Replace('\\', '/').TrimStart('/');
                if (relative.Split('/').Reverse().Skip(1).Any(part => part.StartsWith(".", StringComparison.Ordinal))) continue;
                string text;
                try { text = System.IO.File.ReadAllText(path); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { continue; }
                if (!text.Contains("\"PouList\"")) continue;
                var task = Parse(text, relative);
                if (task != null) tasks.Add(task);
            }
            return tasks;
        }

        // The task object's XML: the fields beside its PouList, its name in
        // MetaObject, its place in Path.
        internal static PlcTask Parse(string text, string relative)
        {
            XElement document;
            try { document = XElement.Parse(text); }
            catch (XmlException) { return null; }
            XElement Named(XElement holder, string name) => holder?.Elements().FirstOrDefault(element => (string)element.Attribute("Name") == name);
            string Field(XElement holder, string name) => Named(holder, name)?.Value.Trim();
            var list = document.DescendantsAndSelf().FirstOrDefault(element => (string)element.Attribute("Name") == "PouList");
            if (list == null) return null;
            var body = list.Parent;
            var interval = Named(body, "Interval");
            var time = Field(interval, "Time");
            var path = Named(document, "Path")?.Elements().Select(element => element.Value).ToList();
            var folder = relative.Contains("/") ? relative.Substring(0, relative.LastIndexOf('/')) : "";
            var task = new PlcTask
            {
                Name = Field(Named(document, "MetaObject"), "Name") ?? System.IO.Path.GetFileNameWithoutExtension(relative),
                Kind = Field(body, "Kindoftask"),
                // "200" and "ms", or a literal of its own: t#10ms reads 10 ms,
                // t#1s500ms stays as written.
                Interval = string.IsNullOrEmpty(time) ? null : time.Contains("#") ? Literal.Replace(time.Trim(), m => m.Groups["n"].Value + " " + m.Groups["unit"].Value.ToLowerInvariant()) : (time + " " + Field(interval, "Unit")).Trim(),
                Event = Field(body, "Event"),
                // The application the task belongs to: its object path
                // without the Task Configuration, else its folder's parent.
                Application = path != null && path.Count > 1 ? string.Join("/", path.Take(path.Count - 1)) : folder.Contains("/") ? folder.Substring(0, folder.LastIndexOf('/')) : "",
                File = relative,
                Priority = int.TryParse(Field(body, "Priority"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority) ? priority : (int?)null,
            };
            task.Programs.AddRange(list.Descendants().Where(element => (string)element.Attribute("Name") == "Name").Select(element => element.Value.Trim()).Where(name => name.Length > 0));
            return task;
        }
    }
}
