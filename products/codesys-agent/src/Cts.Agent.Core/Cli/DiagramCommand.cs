using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Cts.Agent;
using Cts.Analysis;
using Cts.Docs;
using Cts.Visu;
using static Cts.Agent.JsonMap;

namespace Cts.Cli
{
    // `cts diagram classes|calls|tasks|modules|view`: mermaid diagrams of
    // the sync folder's project, offline, from what `cts docs` reads: the
    // class structure around a block, who calls whom from a task down, what
    // the tasks share and which folders use which, each with how it changed,
    // and a page that browses them all with the state machines.
    internal static class DiagramCommand
    {
        const int ClassDepth = DiagramView.ClassDepth;
        const int CallDepth = DiagramView.CallDepth;
        //: Mermaid's defaults, maxTextSize and maxEdges: a larger diagram is not drawn.
        const int MermaidLimit = 50000;
        const int MermaidEdges = 500;

        static readonly Regex Unsafe = new Regex(@"[^A-Za-z0-9_.\-]+");
        static readonly Regex Arrow = new Regex(@" (?:<\|--|<\|\.\.|\*--|-->|-\.->|==>)[ |]");
        static readonly CliOption Workspace = CliOption.Text("--workspace", "workspace", "DIR", "The sync folder or its project-view (default: the one around the current folder)");

        internal static IEnumerable<CliCommand> Commands => new[]
        {
            new CliCommand
            {
                Name = "diagram", Sub = "classes", Arguments = "[NAME]", ArgumentLimit = 1,
                ArgumentHelp = "The function block, interface, structure or program in the middle",
                Summary = "Draw the function blocks, interfaces and structures as a mermaid classDiagram (offline)",
                Description = "A mermaid classDiagram of the sync folder's project: what a function block extends and implements, the blocks and "
                    + "structures it holds (composition, the member's name on the line) and the ones it only refers to (a POINTER, REFERENCE, "
                    + "VAR_IN_OUT or interface variable: association). A class lists its inputs, outputs, methods and properties, not its internals. "
                    + "With NAME the classes up to --depth relations away from it (default " + ClassDepth + "), a line only between classes a step apart; "
                    + "without it every class that has a relation. More than eight classes tied to one class alone and the same way print as one list. "
                    + "Library types are not drawn. Needs no IDE; paste the text into a mermaid block of a document or a pull request.",
                Options = new[] { CliOption.Int("--depth", "depth", "Relations away from NAME (default " + ClassDepth + ")"), Workspace },
                LocalExecute = (options, host, work) => Draw(options, work, "classes"), Build = Build,
            },
            new CliCommand
            {
                Name = "diagram", Sub = "calls",
                Summary = "Draw who calls whom from the tasks down as a mermaid flowchart (offline)",
                Description = "A mermaid flowchart of the sync folder's project: each task calls its programs, each program the function blocks, "
                    + "functions, methods and actions its code calls, --depth calls down (default " + CallDepth + "). --from starts at one task or "
                    + "object instead of every task; with no task configuration in the folder, every program no one calls is a start. A node whose "
                    + "callees lie deeper says how many (+N); more than eight objects of one kind a node calls that call nothing drawn are one node "
                    + "listing them. Only the project's own objects are drawn. Needs no IDE.",
                Options = new[]
                {
                    CliOption.Text("--from", "from", "TASK|NAME", "Start at this task or object"),
                    CliOption.Int("--depth", "depth", "Calls down from the start (default " + CallDepth + ")"),
                    Workspace,
                },
                LocalExecute = (options, host, work) => Draw(options, work, "calls"), Build = Build,
            },
            new CliCommand
            {
                Name = "diagram", Sub = "tasks", Arguments = "[NAME]", ArgumentLimit = 1,
                ArgumentHelp = "A task (what it shares), or a GVL or program (its variables one by one)",
                Summary = "Draw what the tasks share as a mermaid flowchart, and how that changed since a commit (offline)",
                Description = "A mermaid flowchart of the sync folder's project: each task, and each GVL whose variables the code of two or more "
                    + "tasks of one application reaches, a line per task and GVL with how many of them the task writes and reads; each program "
                    + "two tasks run or whose block instance two call. What the Concurrency rules report (CTS0102-CTS0104) is red and counted as hazards, not what the baseline, a suppression, a "
                    + "cts:ignore-file directive or the configuration hides. NAME draws what one task "
                    + "shares, or one GVL's or program's variables one by one. --since REF draws the version of a commit, branch or tag in the same picture: "
                    + "what is gone dotted and grey, what is new thick, the counts as they were, and lists the hazards fixed and the new ones; "
                    + "the work tree and git's index stay as they are. --move CODE=TASK draws the project as it would be with CODE run by "
                    + "TASK alone among its application's tasks, against the project as it is (or as --since has it); --moves lists the moves "
                    + "of code that makes a hazard cts analyze reports (the program or function block with the access, else the nearest that calls the function, "
                    + "method or action with it, or the task's program) to another task of that hazard which leave fewer such hazards: those that "
                    + "add none first, then the most fixed, then the mildest warning (less urgent at the same pace, more urgent, a change of interval "
                    + "the graver the larger, a pace that is not an interval; they add up), then the least change of rhythm, then the least code moved, each with what it "
                    + "fixes and adds, and last a move to draw, a shown one that adds nothing, with the mildest warning. CODE is a program of a task's list (it goes into TASK's list) or a function block (a program of TASK calls its "
                    + "instances); it moves with all it calls, for every instance. A function, method or action, or a program no task lists, runs in the task of the code "
                    + "that calls it, so it is never CODE. Each move says how often and how urgently the code runs before and after "
                    + "(runs every 2 ms instead of 50 ms, priority 1 instead of 10) and warns when TASK runs it twice as often or more, half as "
                    + "often or less, at another kind of pace, more urgently, or less urgently at the same pace. The task configuration is not changed. Needs no IDE.",
                Options = new[]
                {
                    CliOption.Text("--since", "since", "REF", "Draw this commit, branch or tag's version in the same picture"),
                    CliOption.Many("--move", "move", "CODE=TASK", "Draw the project with this program or function block run by TASK alone (repeatable)"),
                    CliOption.Switch("--moves", "moves", "List the moves of code to another task that leave fewer hazards, instead of drawing"),
                    Workspace,
                },
                LocalExecute = (options, host, work) => Tasks(options, work), Build = Build,
            },
            new CliCommand
            {
                Name = "diagram", Sub = "modules", Arguments = "[FOLDER]", ArgumentLimit = 1,
                ArgumentHelp = "A folder: its objects, the folders that use them and those they use",
                Summary = "Draw which folders of the project use which as a mermaid flowchart, and how that changed since a commit (offline)",
                Description = "A mermaid flowchart of the sync folder's project: a node per folder right below its application (with all its "
                    + "subfolders) and one for the application itself, a line from a folder whose code refers to another's objects saying how "
                    + "many calls, globals, program variables and types it uses there, each counted once per object that uses it. Two folders that use each other "
                    + "are red and counted as loops (a global list's variable of another folder's type ties nothing); CTS0107 reports the few "
                    + "references that close a lopsided one. FOLDER draws that folder's objects, the folders that use them on the left and those "
                    + "they use on the right (a folder both ways is on both sides), so the references to cut show one by one. --since REF draws the version of a commit, branch or tag in the same picture: what is "
                    + "gone dotted and grey, what is new thick, the counts as they were, and lists the loops undone and the new ones; the work "
                    + "tree and git's index stay as they are. Needs no IDE.",
                Options = new[]
                {
                    CliOption.Text("--since", "since", "REF", "Draw this commit, branch or tag's version in the same picture"),
                    Workspace,
                },
                LocalExecute = (options, host, work) => Modules(options, work), Build = Build,
            },
            new CliCommand
            {
                Name = "diagram", Sub = "view",
                Summary = "Write every diagram of the project into one HTML page and open it (offline)",
                Description = "One HTML file that browses the sync folder's project: the calls from each task and object, the classes around each "
                    + "function block, structure and interface, what the tasks share (as cts diagram tasks draws it), which folders use which (as cts diagram modules draws it), and each state machine as the FSM window draws it, at the depths the other "
                    + "diagram commands take. Pick on the left, drag to move, the wheel zooms, a click on a node goes to it. The page holds mermaid "
                    + "and every drawing, so it opens without a network and travels as one file. Written to --out (default: cts-diagrams in the "
                    + "temporary folder) and opened in the default browser, else Chrome or Edge, unless --no-open. Needs no IDE.",
                Options = new[]
                {
                    CliOption.Text("--out", "out", "FILE", "Write the page here"),
                    CliOption.Switch("--no-open", "no_open", "Only write the page"),
                    Workspace,
                },
                LocalExecute = (options, host, work) => View(options, work), Build = BuildView,
            },
        };

        static IDictionary<string, object> Tasks(CliOptions options, string work)
        {
            var workspace = Resolve(options, work, "tasks");
            var name = options.Arguments.FirstOrDefault();
            var since = options.Text("since");
            var moves = new List<TaskMove>();
            if (options.Params.TryGetValue("move", out var given))
                foreach (var text in ((IEnumerable<object>)given).Select(each => Convert.ToString(each, CultureInfo.InvariantCulture)))
                    moves.Add(TaskMove.Parse(text) ?? throw Failure("tasks", "--move takes CODE=TASK, not " + text));
            var snapshot = Snapshot.Read(workspace.View);
            var current = TaskDiagram.Access(snapshot);
            TaskAccess now;
            try { now = moves.Count > 0 ? current.With(moves) : current; }
            catch (InvalidOperationException error) { throw Failure("tasks", error.Message); }
            var hidden = Hidden(workspace, snapshot, current, "tasks");
            if (options.Params.ContainsKey("moves"))
            {
                if (name != null || since != null) throw Failure("tasks", "--moves takes no NAME and no --since: it weighs every hazard of the project as it is");
                var found = now.Moves(hidden);
                var listed = new Dictionary<string, object> { ["diagram"] = "tasks", ["hazards"] = now.Hazards.Count(hazard => !hidden(hazard)), ["moves"] = found.Select(move => (object)TaskDiagram.Entry(move)).ToList(), ["project_view"] = workspace.View };
                listed["draw"] = Drawn(found)?.ToString();
                return Moved(listed, moves);
            }
            if (string.IsNullOrEmpty(since)) return Moved(Tasks(TaskDiagram.Render(now, moves.Count > 0 ? current : null, name, hidden), workspace, name), moves);
            var data = Tasks(TaskDiagram.Render(now, Earlier(workspace, since, "tasks", TaskDiagram.Access), name, hidden), workspace, name);
            data["since"] = since;
            return Moved(data, moves);
        }

        static IDictionary<string, object> Modules(CliOptions options, string work)
        {
            var workspace = Resolve(options, work, "modules");
            var name = options.Arguments.FirstOrDefault();
            var since = options.Text("since");
            var now = ModuleDiagram.Structure(Snapshot.Read(workspace.View));
            var data = ModuleDiagram.Render(now, string.IsNullOrEmpty(since) ? null : Earlier(workspace, since, "modules", ModuleDiagram.Structure), name);
            if (data == null) throw Failure("modules", "no folder of the project is named " + name);
            data["diagram"] = "modules";
            data["project_view"] = workspace.View;
            if (!string.IsNullOrEmpty(since)) data["since"] = since;
            return data;
        }

        // The project as a commit, branch or tag has it, read by *read*
        // while that version is on disk: the tasks are read from their XML.
        // The work tree and git's index stay as they are.
        static T Earlier<T>(AnalyzeWorkspace workspace, string since, string kind, Func<Snapshot, T> read)
        {
            var folder = Path.Combine(Path.GetTempPath(), "cts-diagram-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                var relative = workspace.View.Substring(workspace.Root.TrimEnd('\\', '/').Length).Replace('\\', '/').Trim('/');
                try { GitRepository.Extract(workspace.Root, since, relative, folder); }
                catch (InvalidOperationException error) { throw Failure(kind, error.Message); }
                return read(Snapshot.Read(folder));
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        }

        static IDictionary<string, object> Tasks(Dictionary<string, object> data, AnalyzeWorkspace workspace, string name)
        {
            if (data == null) throw Failure("tasks", "no task and no GVL two tasks share is named " + name);
            data["diagram"] = "tasks";
            data["project_view"] = workspace.View;
            return data;
        }

        // The moves the answer is drawn with, as given, and what each does
        // to the code's rhythm.
        // The move the hint draws: of the shown ones, one that adds nothing if
        // there is one, then the one with the least weighty warning, the first
        // of equals.
        internal static TaskMove Drawn(List<TaskMove> found) =>
            found.Take(MovesShown).OrderBy(move => move.Added.Count > 0).ThenBy(move => move.Severity()).FirstOrDefault();

        static IDictionary<string, object> Moved(IDictionary<string, object> data, List<TaskMove> moves)
        {
            if (moves.Count == 0) return data;
            data["move"] = string.Join(", ", moves);
            data["moved"] = moves.Select(move => (object)TaskDiagram.Entry(move)).ToList();
            return data;
        }

        static IDictionary<string, object> View(CliOptions options, string work)
        {
            var workspace = Resolve(options, work, "view");
            var mermaid = DiagramView.Mermaid();
            if (mermaid == null) throw Failure("view", "assets/mermaid.min.js is not in the install above " + AppDomain.CurrentDomain.BaseDirectory + ": reinstall cts");
            // The name this PC registered the project under, else the sync folder's.
            var id = ProjectInfo.ProjectIdOf(workspace.Root);
            var known = ProjectInfo.Known().FirstOrDefault(entry => entry.Id == id && entry.Name.Length > 0);
            var project = known != null ? known.Name : Path.GetFileName(workspace.Root.TrimEnd('\\', '/'));
            var snapshot = Snapshot.Read(workspace.View);
            var access = TaskDiagram.Access(snapshot);
            var symbols = ProjectDocs.Build(snapshot, name => name);
            var model = DiagramView.Model(project, symbols, ProjectDocs.Roots(snapshot, symbols), access, Hidden(workspace, snapshot, access, "view"), ModuleDiagram.Structure(snapshot), FsmCommand.Drawings(workspace.View));
            var file = Path.GetFullPath(options.Text("out") ?? Path.Combine(Path.GetTempPath(), "cts-diagrams", Unsafe.Replace(project, "_") + ".html"));
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, DiagramView.Page(Template(), File.ReadAllText(mermaid), model), new UTF8Encoding(false));
            var opened = !options.Params.ContainsKey("no_open") && Browser.Open(file);
            return new Dictionary<string, object>
            {
                ["diagram"] = "view", ["file"] = file, ["opened"] = opened, ["project_view"] = workspace.View,
                ["classes"] = ((List<object>)model["classes"]).Count, ["roots"] = ((List<object>)model["roots"]).Count,
                ["machines"] = ((List<object>)model["fsm"]).Count, ["shared"] = ((List<object>)model["tasks"]).Count,
                ["moves"] = ((List<object>)model["moves"]).Count,
                ["folders"] = ((List<object>)model["folders"]).Count, ["kb"] = new FileInfo(file).Length / 1024,
            };
        }

        static Answer BuildView(IDictionary<string, object> data)
        {
            var answer = new Answer();
            foreach (var key in new[] { "classes", "roots", "shared", "moves", "folders", "machines", "kb", "file" }) answer.Add(key, data[key]);
            if (!Equals(data["opened"], true)) answer.Detail("open " + Text(data, "file") + " in a browser");
            return answer;
        }

        static string Template()
        {
            using (var stream = typeof(DiagramCommand).Assembly.GetManifestResourceStream("Cts.Docs.DiagramView.html"))
            using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
        }

        // Whether `cts analyze` leaves a hazard out: its rule is off or
        // leaves the file out, or a cts:ignore-file directive covers it; for
        // a hazard *access* has now, also a suppression or the baseline. A
        // hazard a move would make is judged by the first three.
        static Func<TaskHazard, bool> Hidden(AnalyzeWorkspace workspace, Snapshot snapshot, TaskAccess access, string kind)
        {
            try
            {
                var config = AnalyzeConfig.Load(workspace.Root, RuleCatalog.Ids);
                var rules = Runner.Select(config, null).Where(rule => TaskHazard.Rules.Contains(rule.Id)).ToList();
                var result = Runner.Run(snapshot, config, rules, (number, count, rule) => { });
                var contexts = result.Findings.GroupBy(finding => finding.RuleId + "\n" + finding.UnitId + "\n" + finding.Anchor).ToDictionary(group => group.Key, group => group.First().Context, StringComparer.Ordinal);
                Runner.Filter(result, workspace.StateDir);
                var shown = new HashSet<string>(result.Findings.Select(finding => finding.Fingerprint), StringComparer.Ordinal);
                // Each hazard's finding by its fingerprint: the findings of
                // one global two applications share differ only by their
                // number, which counts them in the order the rules report
                // them, the hazards' order, and the baseline may hold one.
                var hidden = new HashSet<string>(StringComparer.Ordinal);
                var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var hazard in access.Hazards)
                {
                    var at = hazard.Rule + "\n" + hazard.Unit.Id + "\n" + hazard.Anchor;
                    numbers.TryGetValue(at, out var number);
                    numbers[at] = number + 1;
                    if (!contexts.TryGetValue(at, out var context) || !shown.Contains(Fingerprints.Of(hazard.Rule, hazard.Unit.Id, hazard.Anchor, context, number))) hidden.Add(hazard.Key);
                }
                var on = new HashSet<string>(rules.Select(rule => rule.Id), StringComparer.Ordinal);
                return hazard =>
                {
                    var path = hazard.Unit.SourcePath;
                    return hidden.Contains(hazard.Key) || !on.Contains(hazard.Rule) || config.PathExcluded(path) || config.RulesExcludedFor(path).Contains(hazard.Rule)
                        || snapshot.Directives.TryGetValue(path, out var directives) && (directives.Rules.Contains("*") || directives.Rules.Contains(hazard.Rule));
                };
            }
            catch (AnalyzeException error)
            {
                throw Failure(kind, error.Message);
            }
        }

        // The label a name given on the command line stands for among the
        // labels of the objects and tasks it may name: itself when it is
        // one, else the one label of that name; refused naming them all
        // where several applications have one.
        static string Label(string kind, IEnumerable<string> labels, string name)
        {
            var all = labels.ToList();
            if (name == null || all.Contains(name, StringComparer.OrdinalIgnoreCase)) return name;
            var named = all.Where(label => ProjectDocs.Named(label).Equals(name, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal).OrderBy(label => label, StringComparer.Ordinal).ToList();
            if (named.Count > 1) throw Failure(kind, "several applications have an object named " + name + ": give " + string.Join(" or ", named));
            return named.Count == 1 ? named[0] : name;
        }

        // The labels of the project's objects and their members.
        static IEnumerable<string> Labels(List<DocSymbol> symbols) => symbols.Concat(symbols.SelectMany(symbol => symbol.Members)).Select(symbol => symbol.Label);

        static AnalyzeWorkspace Resolve(CliOptions options, string work, string kind)
        {
            try
            {
                return AnalyzeWorkspace.Resolve(options.Text("workspace"), null, work);
            }
            catch (AnalyzeException error)
            {
                throw Failure(kind, error.Message);
            }
        }

        static IDictionary<string, object> Draw(CliOptions options, string work, string kind)
        {
            var workspace = Resolve(options, work, kind);
            var snapshot = Snapshot.Read(workspace.View);
            var symbols = ProjectDocs.Build(snapshot, name => name);
            Dictionary<string, object> data;
            if (kind == "classes")
            {
                var name = options.Arguments.FirstOrDefault();
                data = ClassDiagram.Render(symbols, Label(kind, Labels(symbols), name), options.Number("depth", ClassDepth));
                if (data == null) throw Failure(kind, "no function block, interface, structure or program is named " + name);
            }
            else
            {
                var from = options.Text("from");
                var roots = ProjectDocs.Roots(snapshot, symbols);
                data = CallDiagram.Render(symbols, roots, Label(kind, Labels(symbols).Concat(roots.Keys), from), options.Number("depth", CallDepth));
                if (data == null) throw Failure(kind, "no task or object is named " + from);
            }
            data["diagram"] = kind;
            data["project_view"] = workspace.View;
            return data;
        }

        static Answer Build(IDictionary<string, object> data)
        {
            var answer = new Answer();
            foreach (var key in new[] { "classes", "relations", "left_out", "tasks", "folders", "objects", "calls", "cut", "shared", "links", "hazards", "loops", "since", "move", "hazards_before", "loops_before" })
                if (data.ContainsKey(key)) answer.Add(key, data[key]);
            if (data.TryGetValue("moved", out var moved))
                foreach (IDictionary<string, object> move in (List<object>)moved) Rhythm(answer, "moved " + move["move"] + ": ", move);
            if (data.TryGetValue("moves", out var moves)) return Moves(answer, (List<object>)moves, (string)data["draw"]);
            var mermaid = Text(data, "mermaid");
            answer.Whole();
            var kind = Text(data, "diagram");
            foreach (var change in new[] { "loop", "fixed", "new" })
                if (data.TryGetValue(change, out var hazards))
                    foreach (var hazard in (IEnumerable<object>)hazards) answer.Detail(change + ": " + hazard);
            if (mermaid.Length == 0)
                return answer.Detail(kind == "classes" ? "no class extends or implements another: name one (cts diagram classes NAME) to see what it holds and who holds it"
                    : kind == "tasks" ? "no two tasks of one application share a global or run one program"
                    : kind == "modules" ? "no code of one folder refers to an object of another"
                    : "nothing to start from: no task configuration and no program in the folder; --from names an object");
            answer.Detail(mermaid);
            // The lines drawn, a list of forty standing for forty.
            var edges = mermaid.Split('\n').Count(line => Arrow.IsMatch(line));
            if (mermaid.Length > MermaidLimit || edges > MermaidEdges)
                answer.Detail("[WARN] " + mermaid.Length + " characters, " + edges + " lines: mermaid draws " + MermaidLimit + " characters and " + MermaidEdges + " lines by default; "
                    + (kind == "classes" ? "name a class, or lower --depth" : kind == "tasks" ? "name a task or a GVL" : kind == "modules" ? "name a folder" : "start --from one task or object, or lower --depth"));
            return answer;
        }

        // "move PRG_Log=TaskFast: fixes 2, adds 0; from TaskSlow to TaskFast:
        // runs every 10 ms instead of 20 ms, priority 1 instead of 2", its
        // warning, what it fixes and adds under it, and how to draw it.
        static Answer Moves(Answer answer, List<object> moves, string draw)
        {
            answer.Add("moves", moves.Count);
            answer.Whole();
            if (moves.Count == 0) return answer.Detail("no move of a program or function block to another task of its hazard leaves fewer hazards");
            foreach (IDictionary<string, object> move in moves.Take(MovesShown))
            {
                var fixes = (List<string>)move["fixed"];
                var adds = (List<string>)move["new"];
                Rhythm(answer, "move " + move["move"] + ": fixes " + fixes.Count + ", adds " + adds.Count + "; ", move);
                foreach (var hazard in fixes) answer.Detail("  fixed: " + hazard);
                foreach (var hazard in adds) answer.Detail("  new: " + hazard);
            }
            if (moves.Count > MovesShown) answer.Detail("and " + (moves.Count - MovesShown) + " more");
            return answer.Detail("draw one before and after: cts diagram tasks --move " + draw);
        }

        // "from TaskSlow to TaskFast: runs every 10 ms instead of 20 ms, ...",
        // after *head*, and the move's warning under it.
        static void Rhythm(Answer answer, string head, IDictionary<string, object> move)
        {
            var rhythm = Text(move, "rhythm");
            answer.Detail(head + "from " + move["from"] + " to " + move["to"] + (rhythm.Length > 0 ? ": " + rhythm : ""));
            if (move.TryGetValue("warning", out var warning)) answer.Detail("  [WARN] " + warning);
        }

        const int MovesShown = 10;

        static CliFailure Failure(string kind, string message) => new CliFailure("diagram-" + kind, "refused", message, "cts diagram " + kind + " --help", 1);
    }
}
