using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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

        // "Fast (cyclic 10 ms, priority 1)".
        internal string Describe()
        {
            var parts = new List<string>();
            var kind = (Kind ?? "").ToLowerInvariant();
            if (kind.Length > 0) parts.Add(kind == "cyclic" && !string.IsNullOrEmpty(Interval) ? "cyclic " + Interval : kind == "event" && !string.IsNullOrEmpty(Event) ? "event " + Event : kind);
            if (Priority.HasValue) parts.Add("priority " + Priority.Value.ToString(CultureInfo.InvariantCulture));
            return parts.Count == 0 ? Name : Name + " (" + string.Join(", ", parts) + ")";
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
        internal IEnumerable<PlcTask> Readers => With(access => !access.Write);

        // The tasks with an access that matches, the most urgent first.
        internal IEnumerable<PlcTask> With(Func<GlobalAccess, bool> which) =>
            ByTask.Where(pair => pair.Value.Any(which)).Select(pair => pair.Key).OrderBy(task => task.Priority ?? int.MaxValue).ThenBy(task => task.Name, StringComparer.OrdinalIgnoreCase);

        // "'Fast' (MAIN) and 'Slow' (FB_Log.Save)": each task and the code
        // that makes its matching accesses.
        internal string Sites(IEnumerable<PlcTask> tasks, Func<GlobalAccess, bool> which) =>
            TaskAccess.List(tasks.Select(task =>
            {
                var code = ByTask[task].Where(which).Select(access => TaskAccess.Display(access.Unit)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return "'" + task.Name + "' (" + string.Join(", ", code.Take(3)) + (code.Count > 3 ? " and " + (code.Count - 3) + " more" : "") + ")";
            }));
    }

    // The tasks of the view and what their code shares. Tasks of different
    // applications never share memory, so every question is asked within one
    // application. Edges are by type: what an FB instance call runs is the
    // block's code, whichever instance it is.
    internal sealed class TaskAccess
    {
        internal readonly List<PlcTask> Tasks;
        readonly Snapshot _snapshot;
        readonly GlobalAccessIndex _globals;
        List<SharedGlobal> _shared;

        internal TaskAccess(Snapshot snapshot, ExecutionGraph graph, GlobalAccessIndex globals)
        {
            _snapshot = snapshot;
            _globals = globals;
            Tasks = Read(snapshot.Root);
            foreach (var task in Tasks)
            {
                var queue = new Queue<string>();
                foreach (var program in task.Programs)
                {
                    var key = graph.Resolve(program) ?? Program(snapshot, task, program);
                    if (key != null && task.Reached.Add(key)) queue.Enqueue(key);
                }
                while (queue.Count > 0)
                    if (graph.Calls.TryGetValue(queue.Dequeue(), out var callees))
                        foreach (var callee in callees.Where(task.Reached.Add)) queue.Enqueue(callee);
            }
        }

        // Every global the code of a task reads or writes.
        internal List<SharedGlobal> Globals => _shared ?? (_shared = Share());

        List<SharedGlobal> Share()
        {
            var shared = new List<SharedGlobal>();
            var byKey = new Dictionary<string, SharedGlobal>(StringComparer.OrdinalIgnoreCase);
            foreach (var unit in _snapshot.Units.Where(unit => Kinds.IsCallable(unit.Kind)))
            {
                var running = Running(unit);
                if (running.Count == 0) continue;
                foreach (var access in _globals.AccessesFor(unit))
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

        // The tasks that run unit.
        internal List<PlcTask> Running(Unit unit) => Tasks.Where(task => task.Reached.Contains(ExecutionGraph.Key(unit.QualifiedName))).ToList();

        // A unit as code names it: FB_Log, FB_Log.Save.
        internal static string Display(Unit unit) =>
            unit.OwnerName != null ? Snapshot.LastSegment(unit.OwnerName) + "." + Snapshot.LastSegment(unit.QualifiedName) : Snapshot.LastSegment(unit.QualifiedName);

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
                // "200" and "ms", or a literal of its own ("t#10ms").
                Interval = string.IsNullOrEmpty(time) ? null : time.Contains("#") ? time : (time + " " + Field(interval, "Unit")).Trim(),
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
