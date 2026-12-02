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

        // A program by the name code calls it, MAIN in a file named MAIN__1a2b3c4d.
        internal string Path => (Gvl.Kind == Kinds.Program && Gvl.Header.Success ? Gvl.Header.Groups["name"].Value : Snapshot.LastSegment(Gvl.QualifiedName)) + "." + Member.Name;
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
        //: a block instance of a GVL or a program two call (CTS0104).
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

        // The rule that reports it, and the name its finding points at.
        internal string Rule => Kind == Written ? "CTS0102" : Kind == Torn ? "CTS0103" : "CTS0104";
        internal static readonly string[] Rules = { "CTS0102", "CTS0103", "CTS0104" };
        internal string Anchor => Shared != null ? Shared.Member.Name : Name;

        // "GVL.nCount", or the program's name.
        internal string Name => Shared != null ? Shared.Path
            : Unit.Header.Success ? Unit.Header.Groups["name"].Value : Snapshot.LastSegment(Unit.QualifiedName);
    }

    // Code run by one task alone among the tasks of its application: a
    // program or a function block, with all it calls, whoever calls it now.
    // Only these move: a task's list runs a program, a program of the other
    // task calls a block's instance. A function, method or action, and a
    // program no task lists, runs in the task of the code that calls it. When the search proposes a move,
    // also what that fixes and adds.
    internal sealed class TaskMove
    {
        // As code names it: PRG_Main, FB_Log.
        internal string Code, Task;
        // Null: the application of the first task so named.
        internal string Application;
        // The tasks it leaves and the one it goes to, once made.
        internal List<PlcTask> From;
        internal PlcTask To;
        internal List<TaskHazard> Fixed, Added;
        // How many units the move takes out of a task, theirs and what they call.
        internal int Taken;

        // "FB_Log=TaskSlow", or null when the text is not that.
        internal static TaskMove Parse(string text)
        {
            var at = (text ?? "").IndexOf('=');
            if (at <= 0 || at == text.Length - 1) return null;
            return new TaskMove { Code = text.Substring(0, at).Trim(), Task = text.Substring(at + 1).Trim() };
        }

        public override string ToString() => Code + "=" + Task;

        // "runs every 2 ms instead of 50 ms, priority 1 instead of 10": how
        // often and how urgently the code runs after the move and before it.
        internal string Rhythm()
        {
            var parts = new List<string>();
            var now = Pace(To);
            var was = From.Select(Pace).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (now.Length > 0 && was.Count > 0 && was.All(pace => pace.Length > 0))
                parts.Add("runs " + now + (was.Count == 1 && was[0] == now ? " as now"
                    : " instead of " + TaskAccess.List(was.Select(pace => now.StartsWith("every ", StringComparison.Ordinal) && pace.StartsWith("every ", StringComparison.Ordinal) ? pace.Substring(6) : pace))));
            var priorities = From.Select(task => task.Priority).Distinct().ToList();
            if (To.Priority.HasValue && priorities.All(priority => priority.HasValue))
                parts.Add("priority " + Number(To.Priority.Value) + (priorities.Count == 1 && priorities[0] == To.Priority ? " as now"
                    : " instead of " + TaskAccess.List(priorities.Select(priority => Number(priority.Value)))));
            return string.Join(", ", parts);
        }

        // What the move does to the code's rhythm that may not suit it, or
        // null: a task twice as fast or more puts the code's run time into
        // a shorter cycle, one twice as slow or more makes it react later,
        // one of another kind runs it at another pace, a more urgent one
        // makes it hold up the tasks it waited for, and a less urgent one at
        // the same pace makes it wait for the tasks it held up.
        internal string Warning()
        {
            var reasons = Reasons().Values.Select(reason => reason.Item1).ToList();
            return reasons.Count == 0 ? null : string.Join("; ", reasons);
        }

        // How much what Warning says weighs, 0 for nothing: less urgent at
        // the same pace 1, more urgent 2, an interval changed by a factor
        // 2 plus the factor's power of two (3 for twice, near 7 for 25
        // times), another pace that is not an interval 100, more than any
        // interval change, since how often it runs is not known.
        // Several add up: each is one more thing the code has to bear.
        internal double Severity() => Reasons().Values.Sum(reason => reason.Item2);

        // Each thing Warning says and its weight, by what it is about.
        Dictionary<Change, Tuple<string, double>> Reasons()
        {
            var faster = 1.0;
            var slower = 1.0;
            PlcTask other = null;
            var urgent = false;
            var later = false;
            foreach (var from in From)
            {
                var was = Milliseconds(from);
                var now = Milliseconds(To);
                if (was.HasValue && now.HasValue && now > 0 && was > 0)
                {
                    faster = Math.Max(faster, was.Value / now.Value);
                    slower = Math.Max(slower, now.Value / was.Value);
                }
                else if (!Pace(from).Equals(Pace(To), StringComparison.OrdinalIgnoreCase)) other = from;
                urgent |= To.Priority < from.Priority;
                later |= To.Priority > from.Priority && (was.HasValue && was == now || !was.HasValue && Known(from) && Pace(from).Equals(Pace(To), StringComparison.OrdinalIgnoreCase));
            }
            var reasons = new Dictionary<Change, Tuple<string, double>>();
            if (faster >= 2) reasons[Change.Faster] = Tuple.Create("runs " + Times(faster) + " as often: its run time weighs on " + To.Name + "'s " + To.Interval + " cycle", 2 + Math.Log(faster, 2));
            if (slower >= 2) reasons[Change.Slower] = Tuple.Create("runs " + Times(slower) + " less often: it reacts that much later", 2 + Math.Log(slower, 2));
            if (other != null) reasons[Change.Kind] = Tuple.Create("runs " + Described(To) + " instead of " + Described(other) + ": how often it runs changes", 100.0);
            if (urgent) reasons[Change.Urgent] = Tuple.Create("more urgent: it now holds up the tasks it waited for", 2.0);
            if (later) reasons[Change.Later] = Tuple.Create("less urgent at the same pace: it now waits for the tasks it held up", 1.0);
            return reasons;
        }

        enum Change { Faster, Slower, Kind, Urgent, Later }

        // Whether this move changes the rhythm no more than *other* in any
        // way: no warning the other lacks, no larger change of interval, no
        // more priority steps.
        internal bool Calmer(TaskMove other)
        {
            var mine = Shift();
            var theirs = other.Shift();
            return !Reasons().Keys.Except(other.Reasons().Keys).Any() && mine.Item1 <= theirs.Item1 && mine.Item2 <= theirs.Item2;
        }

        // How far the move shifts the code's rhythm: the factor its interval
        // changes by, then the priority steps.
        internal Tuple<double, int> Shift()
        {
            var factor = 0.0;
            var steps = 0;
            foreach (var from in From)
            {
                var was = Milliseconds(from);
                var now = Milliseconds(To);
                factor = Math.Max(factor, was > 0 && now > 0 ? Math.Abs(Math.Log(now.Value) - Math.Log(was.Value)) : Pace(from).Equals(Pace(To), StringComparison.OrdinalIgnoreCase) ? 0 : double.MaxValue);
                if (To.Priority.HasValue && from.Priority.HasValue) steps = Math.Max(steps, Math.Abs(To.Priority.Value - from.Priority.Value));
            }
            return Tuple.Create(factor, steps);
        }

        // "every 10 ms", "on event bStart", "freewheeling", or "".
        static string Pace(PlcTask task)
        {
            var kind = Kind(task);
            if (kind == "cyclic" && !string.IsNullOrEmpty(task.Interval)) return "every " + task.Interval;
            if (kind == "event" && !string.IsNullOrEmpty(task.Event)) return "on event " + task.Event;
            return kind;
        }

        // The task's pace as Pace says it, or "at a pace not known" for a
        // cyclic task without interval or a task of no kind.
        static string Described(PlcTask task) => Known(task) ? Pace(task) : "at a pace not known";

        static string Kind(PlcTask task) => (task.Kind ?? "").ToLowerInvariant();

        // Whether the task's pace says how often it runs: an interval, an
        // event, or as often as it can; not a cyclic task without interval.
        static bool Known(PlcTask task) => Pace(task) != Kind(task) || Kind(task) == "freewheeling";

        // A cyclic task's interval in ms: "200 ms", "1 s" or a literal as
        // written (t#1s500ms); null for another kind or an interval it cannot read.
        static double? Milliseconds(PlcTask task)
        {
            if (Kind(task) != "cyclic" || string.IsNullOrEmpty(task.Interval)) return null;
            var parts = Prefix.Replace(task.Interval.Trim(), "").Replace(" ", "");
            return Parts.IsMatch(parts) ? (double?)IecTypes.Milliseconds(parts, false) : null;
        }

        static readonly Regex Prefix = new Regex(@"^(?:T|TIME|LT|LTIME)#", RegexOptions.IgnoreCase);
        static readonly Regex Parts = new Regex(@"^(?:\d+(?:\.\d+)?(?:ms|us|ns|d|h|m|s))+$", RegexOptions.IgnoreCase);

        // "25 times", "2.5 times".
        static string Times(double factor) => factor.ToString("0.#", CultureInfo.InvariantCulture) + " times";

        static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    }

    // The tasks of the view and what their code shares. Tasks of different
    // applications never share memory, so every question is asked within one
    // application. Edges are by type: what an FB instance call runs is the
    // block's code, whichever instance it is.
    internal sealed class TaskAccess
    {
        readonly List<PlcTask> Tasks;
        // The folders of the tasks' applications, the deepest first.
        readonly List<string> _folders;
        readonly Snapshot _snapshot;
        readonly ExecutionGraph _graph;
        readonly GlobalAccessIndex _globals;
        // The globals each unit reaches, worked out once for the project and
        // every move tried on it: only which tasks run a unit changes.
        readonly Dictionary<Unit, List<GlobalAccess>> _accesses;
        // Reads that only show a value, as _accesses shared by every move.
        readonly DisplayReads _displays;
        List<SharedGlobal> _shared;
        List<TaskHazard> _hazards;

        internal TaskAccess(Snapshot snapshot, ExecutionGraph graph, GlobalAccessIndex globals) : this(snapshot, graph, globals, new Dictionary<Unit, List<GlobalAccess>>(), null, Read(snapshot.Root)) { }

        TaskAccess(Snapshot snapshot, ExecutionGraph graph, GlobalAccessIndex globals, Dictionary<Unit, List<GlobalAccess>> accesses, DisplayReads displays, List<PlcTask> tasks)
        {
            _snapshot = snapshot;
            _graph = graph;
            _globals = globals;
            _accesses = accesses;
            _displays = displays ?? new DisplayReads(snapshot, graph, Accesses, (member, field) => Reach(member.Type, field ?? "").Item1);
            Tasks = tasks;
            _folders = Tasks.Select(Folder).Where(folder => folder.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(folder => folder.Length).ToList();
            foreach (var task in Tasks)
            {
                var queue = new Queue<string>();
                foreach (var key in task.Programs.Select(program => graph.Resolve(program) ?? Program(snapshot, task, program)).Concat(task.Moved))
                    if (key != null && (!task.Away.Contains(key) || task.Moved.Contains(key)) && task.Reached.Add(key)) queue.Enqueue(key);
                // What the units of a name the task can run call, not what
                // another application's unit of that name calls.
                while (queue.Count > 0)
                    foreach (var callee in snapshot.ByName(queue.Dequeue()).Where(unit => Runs(task, unit)).SelectMany(graph.CallSites).Select(site => site.Item1)
                        .Where(callee => !task.Away.Contains(callee) && task.Reached.Add(callee))) queue.Enqueue(callee);
            }
        }

        // The same project with each move made, and each move told the tasks
        // it leaves and the one it goes to. Throws InvalidOperationException
        // naming a task no task is named, code no task of its application
        // runs, code that runs in its callers' tasks, or code the task alone
        // runs already.
        internal TaskAccess With(IEnumerable<TaskMove> moves)
        {
            var tasks = Tasks.Select(task => task.Copy()).ToList();
            foreach (var move in moves)
            {
                var to = tasks.FirstOrDefault(task => task.Name.Equals(move.Task, StringComparison.OrdinalIgnoreCase)
                    && (move.Application == null || task.Application.Equals(move.Application, StringComparison.OrdinalIgnoreCase)))
                    ?? throw new InvalidOperationException("no task is named " + move.Task);
                var mates = Tasks.Where(task => task.Application.Equals(to.Application, StringComparison.OrdinalIgnoreCase)).ToList();
                var listed = Listed(to.Application);
                var run = _snapshot.Units.Where(unit => Kinds.IsCallable(unit.Kind)
                        && (unit.Display().Equals(move.Code, StringComparison.OrdinalIgnoreCase) || unit.QualifiedName.Equals(move.Code, StringComparison.OrdinalIgnoreCase)))
                    .Where(unit => mates.Any(task => task.Reached.Contains(ExecutionGraph.Key(unit.QualifiedName)))).ToList();
                var code = run.FirstOrDefault(unit => Movable(unit, listed)) ?? (run.Count > 0
                    ? throw new InvalidOperationException(move.Code + " is " + (run[0].Kind == Kinds.Action ? "an " : "a ") + run[0].Kind.Replace("_get", "").Replace("_set", "")
                        + (run[0].Kind == Kinds.Program ? " no task lists" : "")
                        + ": it runs in the task of the code that calls it; move a program or function block that calls it")
                    : throw new InvalidOperationException("no task of " + to.Name + "'s application runs " + move.Code));
                var key = ExecutionGraph.Key(code.QualifiedName);
                move.To = mates.First(task => task.Name.Equals(to.Name, StringComparison.OrdinalIgnoreCase));
                move.From = mates.Where(task => task != move.To && task.Reached.Contains(key)).ToList();
                if (move.From.Count == 0) throw new InvalidOperationException(move.Code + " already runs in " + move.To.Name + " alone: there is nothing to move");
                foreach (var task in tasks.Where(task => task.Application.Equals(to.Application, StringComparison.OrdinalIgnoreCase)))
                {
                    task.Moved.Remove(key);
                    task.Away.Add(key);
                }
                to.Away.Remove(key);
                to.Moved.Add(key);
            }
            return new TaskAccess(_snapshot, _graph, _globals, _accesses, _displays, tasks);
        }

        // Each move of code that makes a hazard, from one task of the hazard to
        // another, that leaves fewer hazards: the program or block with the
        // accesses, else the nearest programs and blocks the task runs that
        // call the function, method or action with them, and the programs of
        // a task's list the task runs. Those that add none first,
        // the most taken away first, then the least weighty warning (see
        // TaskMove.Severity), the least change of rhythm, the least code moved; a move another does with less code, fixing as
        // much, adding no more and changing the rhythm no more in any way
        // (warning, interval, priority), is left out.
        // A hazard only a function's calls make, from programs and blocks
        // that each move alone fixes nothing, gets no move. Only the hazards
        // the rules report count: none *hidden* leaves out is moved for,
        // counted as fixed or counted as added.
        internal List<TaskMove> Moves(Func<TaskHazard, bool> hidden)
        {
            Dictionary<string, TaskHazard> ByKey(TaskAccess access) => access.Hazards.GroupBy(hazard => hazard.Key).ToDictionary(group => group.Key, group => group.First());
            var before = ByKey(this);
            var moves = new List<TaskMove>();
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var callers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var pair in _graph.Calls)
                foreach (var callee in pair.Value)
                {
                    if (!callers.TryGetValue(callee, out var list)) callers[callee] = list = new List<string>();
                    list.Add(pair.Key);
                }
            var units = _snapshot.Units.Where(unit => Kinds.IsCallable(unit.Kind)).GroupBy(unit => ExecutionGraph.Key(unit.QualifiedName)).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            foreach (var hazard in Hazards.Where(hazard => !hidden(hazard)))
            {
                var involved = hazard.Tasks.Concat(hazard.Readers).Distinct().ToList();
                foreach (var from in involved)
                {
                    var listed = Listed(from.Application);
                    var code = Movers(hazard.Shared == null ? new List<Unit> { hazard.Unit } : hazard.Shared.ByTask[from].Select(access => access.Unit), from, callers, units, listed);
                    code.AddRange(_snapshot.Units.Where(unit => unit.Kind == Kinds.Program && listed.Contains(ExecutionGraph.Key(unit.QualifiedName)) && from.Reached.Contains(ExecutionGraph.Key(unit.QualifiedName))));
                    foreach (var unit in code.Distinct())
                        foreach (var to in involved.Where(task => task != from && tried.Add(task.Application + "\n" + unit.Id + "\n" + task.Name)))
                        {
                            var move = new TaskMove { Code = unit.Display(), Task = to.Name, Application = to.Application, To = to };
                            var moved = With(new[] { move });
                            var after = ByKey(moved);
                            move.Fixed = before.Where(pair => !after.ContainsKey(pair.Key) && !hidden(pair.Value)).Select(pair => pair.Value).ToList();
                            move.Added = after.Where(pair => !before.ContainsKey(pair.Key) && !hidden(pair.Value)).Select(pair => pair.Value).ToList();
                            if (move.Fixed.Count <= move.Added.Count) continue;
                            move.Taken = Tasks.Zip(moved.Tasks, (was, now) => was.Reached.Count(each => !now.Reached.Contains(each))).Sum();
                            moves.Add(move);
                        }
                }
            }
            var shifts = moves.ToDictionary(move => move, move => move.Shift());
            var severities = moves.ToDictionary(move => move, move => move.Severity());
            moves = moves.OrderBy(move => move.Added.Count > 0).ThenByDescending(move => move.Fixed.Count - move.Added.Count)
                .ThenBy(move => severities[move]).ThenBy(move => shifts[move].Item1).ThenBy(move => shifts[move].Item2).ThenBy(move => move.Taken)
                .ThenBy(move => move.Code, StringComparer.OrdinalIgnoreCase).ThenBy(move => move.Task, StringComparer.OrdinalIgnoreCase).ToList();
            IEnumerable<string> Keys(List<TaskHazard> hazards) => hazards.Select(hazard => hazard.Key);
            return moves.Where(move => !moves.Any(other => other.Taken < move.Taken && other.Calmer(move)
                && !Keys(move.Fixed).Except(Keys(other.Fixed)).Any() && !Keys(other.Added).Except(Keys(move.Added)).Any())).ToList();
        }

        // The programs and blocks that carry *code* in task *from*, each to
        // be moved whole: a program of a task's list, or a block one unit of
        // the task calls. For a function, method or action, a program no
        // task lists, and a block called from all over the task, the nearest
        // such callers.
        static List<Unit> Movers(IEnumerable<Unit> code, PlcTask from, Dictionary<string, List<string>> callers, Dictionary<string, Unit> units, HashSet<string> listed)
        {
            var found = new List<Unit>();
            var queue = new Queue<string>(code.Select(unit => ExecutionGraph.Key(unit.QualifiedName)));
            var seen = new HashSet<string>(queue, StringComparer.Ordinal);
            while (queue.Count > 0)
            {
                var key = queue.Dequeue();
                var calling = callers.TryGetValue(key, out var list) ? list.Where(caller => from.Reached.Contains(caller)).ToList() : new List<string>();
                if (units.TryGetValue(key, out var unit) && Movable(unit, listed) && (listed.Contains(key) || calling.Count <= 1)) { found.Add(unit); continue; }
                foreach (var caller in calling.Where(seen.Add)) queue.Enqueue(caller);
            }
            return found;
        }

        // A program goes in a task's list, a block's instance is called
        // from a program of the task: what a move can take to another task.
        // A program no task lists runs where code calls it, as a function does.
        static bool Movable(Unit unit, HashSet<string> listed) => unit.Kind == Kinds.Program && listed.Contains(ExecutionGraph.Key(unit.QualifiedName)) || unit.Kind == Kinds.FunctionBlock;

        // The programs of the task lists of *application*, as its reach
        // finds them (MAIN__1a2b3c4d by its header).
        HashSet<string> Listed(string application) => new HashSet<string>(Tasks.Where(task => task.Application.Equals(application, StringComparison.OrdinalIgnoreCase)).SelectMany(task => task.Programs.Select(program => _graph.Resolve(program) ?? Program(_snapshot, task, program))).Where(key => key != null), StringComparer.Ordinal);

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
                // A flag where a task's every write stores one value, each
                // under a condition: one task sets a request, the other
                // clears it when served or cancelled, and the last store
                // wins as if the two came in that order. A set while the
                // request is served merges with it, as a flag does.
                bool OneValue(GlobalAccess write, List<GlobalAccess> own) => GlobalAccessIndex.Flag(write.Constant) != null
                    && string.Equals(Resolved(parts[write].Item2)?.Trim(), "BOOL", StringComparison.OrdinalIgnoreCase)
                    && own.Where(other => other.Write && !other.Once && Meet(write, other)).All(other => other.Conditional
                        && other.Field.Equals(write.Field, StringComparison.OrdinalIgnoreCase) && GlobalAccessIndex.Flag(other.Constant) == GlobalAccessIndex.Flag(write.Constant));
                foreach (var tasks in ByApplication(shared.With(access => true)))
                {
                    // A write made once, at start-up, races no other.
                    var writes = new HashSet<GlobalAccess>();
                    foreach (var a in tasks)
                        foreach (var b in tasks.Where(b => b != a))
                            foreach (var write in shared.ByTask[a].Where(access => access.Write && !access.Once))
                                if (shared.ByTask[b].Any(other => other.Write && !other.Once && Meet(write, other) && !Same(write, other)
                                    && !(write.Field.Equals(other.Field, StringComparison.OrdinalIgnoreCase) && OneValue(write, shared.ByTask[a]) && OneValue(other, shared.ByTask[b])))) writes.Add(write);
                    var writers = tasks.Where(task => shared.ByTask[task].Any(writes.Contains)).ToList();
                    if (writers.Count > 1 && !OneProgram(writes, tasks))
                    {
                        hazards.Add(new TaskHazard { Kind = TaskHazard.Written, Unit = shared.Gvl, Shared = shared, Tasks = writers, Which = writes.Contains });
                        continue;
                    }
                    // Else one task writes and others read: a number or a
                    // word's bits are written whole.
                    if (StDeclarations.ClassifyType(Resolved(shared.Member.Type) ?? "").Kind == "scalar" && Structured(shared.Member.Type) == null) continue;
                    var torn = new HashSet<GlobalAccess>();
                    // A function both run puts its reads under both: the
                    // tasks come from the pairs, not from the accesses.
                    var writing = new List<PlcTask>();
                    var readers = new List<PlcTask>();
                    bool Whole(GlobalAccess access) => Structured(parts[access].Item2) != null;
                    // A BOOL flag set or cleared by a literal is an event of
                    // its own (a request, its acknowledgement), not part of
                    // one update: a mix of old and new flags is a state the
                    // events reach in another order. Unless an arm of the
                    // code stores another value in another part the reader
                    // takes too: a mode switched (xAuto := TRUE; xManual :=
                    // FALSE;), or data and the flag that says it is valid.
                    bool Literal(GlobalAccess write) => GlobalAccessIndex.Flag(write.Constant) != null && Boolean(Resolved(parts[write].Item2));
                    string Arm(GlobalAccess write) => write.Unit.Tree.PathTo(write.Offset, write.Unit.Body.At(write.Unit.Body.Text.Length));
                    bool Event(GlobalAccess write, IEnumerable<GlobalAccess> own) => Literal(write) && own.All(other => other == write || Arm(other) != Arm(write)
                        || parts[other].Item1.Equals(parts[write].Item1, StringComparison.OrdinalIgnoreCase) || Literal(other) && GlobalAccessIndex.Flag(other.Constant) == GlobalAccessIndex.Flag(write.Constant));
                    foreach (var a in tasks)
                        foreach (var b in tasks.Where(b => b != a))
                        {
                            var found = new HashSet<GlobalAccess>();
                            foreach (var writer in shared.ByTask[a].Where(access => access.Write).GroupBy(access => access.Unit))
                                foreach (var reader in shared.ByTask[b].Where(access => !access.Write && !_displays.Shown(access)).GroupBy(access => access.Unit))
                                {
                                    var seen = writer.Where(write => reader.Any(read => Meet(write, read))).ToList();
                                    var met = seen.Where(write => !Event(write, seen)).SelectMany(write => reader.Where(read => Meet(write, read)).Select(read => Tuple.Create(write, read))).ToList();
                                    int Parts(IEnumerable<GlobalAccess> accesses) => accesses.Select(access => parts[access].Item1).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                                    // Copied whole, a part takes in all it
                                    // holds of the other side at once.
                                    bool Takes(GlobalAccess access, Func<Tuple<GlobalAccess, GlobalAccess>, GlobalAccess> other) =>
                                        Whole(access) && Parts(met.Where(pair => pair.Item1 == access || pair.Item2 == access).Select(other)) > 1;
                                    // A read sees a mix when one piece of code
                                    // reads several parts another changes in
                                    // one, or a whole structure, array or
                                    // string meets another: flags set by
                                    // different code, or one INT, are seen
                                    // whole.
                                    var several = Parts(met.Select(pair => pair.Item1)) > 1 && Parts(met.Select(pair => pair.Item2)) > 1;
                                    // A value read through a member of a
                                    // union mixes the narrower pieces
                                    // another member writes one by one (two
                                    // bytes of a REAL), or an array or
                                    // structure copied whole.
                                    bool Mixed(GlobalAccess read)
                                    {
                                        var pieces = met.Where(pair => pair.Item2 == read && Under(parts[pair.Item1], parts[read])).Select(pair => pair.Item1).ToList();
                                        return pieces.Any(Whole) || pieces.Select(write => parts[write].Item1 + "\n" + parts[write].Item3).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
                                    }
                                    foreach (var pair in met.Where(pair => several || Whole(pair.Item1) && Whole(pair.Item2)
                                        || Takes(pair.Item1, each => each.Item2) || Takes(pair.Item2, each => each.Item1) || Under(parts[pair.Item1], parts[pair.Item2]) && Mixed(pair.Item2)))
                                    {
                                        found.Add(pair.Item1);
                                        found.Add(pair.Item2);
                                    }
                                }
                            if (found.Count == 0 || OneProgram(found, tasks)) continue;
                            torn.UnionWith(found);
                            if (!writing.Contains(a)) writing.Add(a);
                            if (!readers.Contains(b)) readers.Add(b);
                        }
                    if (torn.Count == 0) continue;
                    hazards.Add(new TaskHazard { Kind = TaskHazard.Torn, Unit = shared.Gvl, Shared = shared, Tasks = tasks.Where(writing.Contains).ToList(), Readers = tasks.Where(readers.Contains).ToList(),
                        What = Structured(shared.Member.Type) ?? "a structure", Which = access => access.Write && torn.Contains(access), Reads = access => !access.Write && torn.Contains(access) });
                }
                if (MayBeBlock(shared.Member.Type, blocks))
                    foreach (var callers in ByApplication(shared.With(IsCall)).Where(group => group.Count > 1))
                    {
                        if (OneProgram(callers.SelectMany(task => shared.ByTask[task].Where(IsCall)), callers)) continue;
                        hazards.Add(new TaskHazard { Kind = TaskHazard.Instance, Unit = shared.Gvl, Shared = shared, Tasks = callers, Which = IsCall });
                    }
            }
            return hazards;
        }

        // Two writes that store one literal in one part leave the same value
        // whichever comes last; a bit set in a word is no value of the word.
        static bool Same(GlobalAccess a, GlobalAccess b) => a.Constant != null && b.Constant != null && GlobalAccessIndex.Value(a.Constant) == GlobalAccessIndex.Value(b.Constant) && a.Field.Equals(b.Field, StringComparison.OrdinalIgnoreCase);

        // One program several tasks of the application of *tasks* run is the
        // program's hazard, not one of the variables its own code (body,
        // actions, methods) reaches; its method or accessor another task
        // calls is no such program, nor is one of the POU pool another
        // application runs too.
        bool OneProgram(IEnumerable<GlobalAccess> accesses, List<PlcTask> tasks)
        {
            var code = accesses.Select(access => Program(access.Unit)).Distinct().ToList();
            return code.Count == 1 && code[0]?.Kind == Kinds.Program && Running(code[0]).Count(task => task.Application.Equals(tasks[0].Application, StringComparison.OrdinalIgnoreCase)) > 1;
        }

        Unit Program(Unit unit) => unit.Kind == Kinds.Program ? unit : _snapshot.InstanceOwner(unit);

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
        // one write takes whole, the type of what the path names (null when
        // unknown), and the piece of a union the path reaches below the
        // union (null outside one): a member of a union is the union, a BIT
        // field or a bit of a word is a write of its structure or word, of
        // type BOOL.
        internal Tuple<string, string, string> Reach(string type, string field)
        {
            var path = "";
            string piece = null;
            foreach (Match step in Step.Matches(field))
            {
                var resolved = Resolved(type);
                var shape = resolved == null ? null : StDeclarations.ClassifyType(resolved);
                if (step.Value[0] == '[')
                {
                    type = shape?.Kind == "array" ? shape.Element : null;
                    if (piece == null) path += step.Value;
                    else piece += step.Value;
                    continue;
                }
                var name = step.Value.Substring(1);
                if (char.IsDigit(name[0])) { type = "BOOL"; break; }
                var named = shape?.Kind == "ref" ? _snapshot.ByName(Snapshot.LastSegment(shape.Name)).FirstOrDefault(unit => unit.Kind == Kinds.Struct || unit.Kind == Kinds.Union) : null;
                // The members of a union are one memory, written as one.
                if (named?.Kind == Kinds.Union && piece == null) piece = "";
                var member = named?.Dut?.Fields.FirstOrDefault(each => each.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (member != null && member.Type.Trim().Equals("BIT", StringComparison.OrdinalIgnoreCase)) { type = "BOOL"; break; }
                type = member?.Type;
                if (piece == null) path += step.Value;
                else piece += step.Value;
            }
            return Tuple.Create(path, type, piece);
        }

        static readonly Regex Step = new Regex(@"\[[^\]]*\]|\.\w+");

        // Whether a write lays a piece of a union under part of a wider
        // read: below the union, in another member or over the read in its
        // own, holding not all the read takes, and narrower than the read
        // or an array or structure written whole. A bit set in a word is no
        // piece, and a single byte is read whole.
        bool Under(Tuple<string, string, string> write, Tuple<string, string, string> read)
        {
            if (write.Item3 == null || write.Item2 == null || Boolean(write.Item2) || Boolean(read.Item2)) return false;
            if (read.Item3 != null && Step.Match(write.Item3).Value.Equals(Step.Match(read.Item3).Value, StringComparison.OrdinalIgnoreCase)
                && (!GlobalAccessIndex.Overlap(write.Item3, read.Item3) || GlobalAccessIndex.Holds(write.Item3, read.Item3))) return false;
            var wide = read.Item2 == null ? null : IecTypes.Bytes(Resolved(read.Item2) ?? "");
            if (wide == 1) return false;
            var narrow = IecTypes.Bytes(Resolved(write.Item2) ?? "");
            return Structured(write.Item2) != null || narrow != null && (wide == null || narrow < wide);
        }

        static bool Boolean(string type) => type != null && type.Trim().Equals("BOOL", StringComparison.OrdinalIgnoreCase);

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

        // The globals and program variables the unit's code reaches.
        List<GlobalAccess> Accesses(Unit unit) =>
            _accesses.TryGetValue(unit, out var known) ? known : _accesses[unit] = _globals.AccessesFor(unit);

        List<SharedGlobal> Share()
        {
            var shared = new List<SharedGlobal>();
            var byKey = new Dictionary<string, SharedGlobal>(StringComparer.OrdinalIgnoreCase);
            foreach (var unit in _snapshot.Units.Where(unit => Kinds.IsCallable(unit.Kind)))
            {
                var running = Running(unit);
                if (running.Count == 0) continue;
                // A variable handed on untouched is shared with no one.
                foreach (var access in Accesses(unit).Where(access => !access.Handed))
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
            if (named.Count > 1) named = named.Where(unit => unit.SourcePath.StartsWith(Folder(task), StringComparison.OrdinalIgnoreCase)).ToList();
            return named.Count == 1 ? ExecutionGraph.Key(named[0].QualifiedName) : null;
        }

        // The folder of the task's application, with its slash
        // ("Device/PLC Logic/Application/"), or "" when its file lies in none.
        static string Folder(PlcTask task)
        {
            var configuration = task.File.LastIndexOf('/');
            var application = configuration < 0 ? "" : task.File.Substring(0, configuration);
            return application.Contains("/") ? application.Substring(0, application.LastIndexOf('/') + 1) : "";
        }

        // Whether the task can run the unit's code: code in an application's
        // folder runs in that application's tasks alone, the POU pool's in
        // any. Two applications may each have a PLC_PRG of their own.
        bool Runs(PlcTask task, Unit unit)
        {
            var home = _folders.FirstOrDefault(folder => unit.SourcePath.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
            return home == null || Folder(task).Equals(home, StringComparison.OrdinalIgnoreCase);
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
        internal List<PlcTask> Running(Unit unit) => Tasks.Where(task => task.Reached.Contains(ExecutionGraph.Key(unit.QualifiedName)) && Runs(task, unit)).ToList();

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
