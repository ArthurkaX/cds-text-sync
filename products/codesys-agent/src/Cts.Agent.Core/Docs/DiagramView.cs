using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Agent;
using Cts.Analysis;

namespace Cts.Docs
{
    // The page `cts diagram view` writes: one HTML file that holds the viewer,
    // mermaid and every call, class, task and FSM drawing of the project, so
    // it opens offline and travels as one file.  The viewer only lays the
    // drawings out; cts decides what each one shows (CallDiagram,
    // ClassDiagram, TaskDiagram, ModuleDiagram, FsmSvg).
    internal static class DiagramView
    {
        //: The depths the diagram commands draw by default, where the page opens too.
        internal const int CallDepth = 3, ClassDepth = 1;
        //: The depths the page offers.
        static readonly int[] CallDepths = { 2, CallDepth, 5 }, ClassDepths = { ClassDepth, 2 };
        static readonly string[] ClassKinds = { "FUNCTION_BLOCK", "INTERFACE", "STRUCT", "UNION", "PROGRAM" };
        static readonly string[] CallerKinds = { "PROGRAM", "FUNCTION_BLOCK", "FUNCTION" };

        // *template* (the viewer) with *mermaid* (mermaid.min.js) and *model* put in.
        internal static string Page(string template, string mermaid, Dictionary<string, object> model)
        {
            // "<" escaped: no string in the data can close the script it sits in.
            var data = Json.Serialize(model).Replace("<", "\\u003c");
            return template.Replace("/*cts:mermaid*/", mermaid).Replace("/*cts:data*/null", data);
        }

        // What the page shows of the project *project*: its classes and the
        // objects that call, each drawn at each depth, what its tasks share
        // with the hazards the rules report (none *hidden* leaves out) and
        // each move that leaves fewer of them drawn before and after,
        // which folders use which, and its machines.
        internal static Dictionary<string, object> Model(string project, List<DocSymbol> symbols, Dictionary<string, List<string>> tasks, TaskAccess access, Func<TaskHazard, bool> hidden, ProjectStructure structure, List<KeyValuePair<string, string>> machines)
        {
            var diagrams = new Dictionary<string, object>(StringComparer.Ordinal);
            diagrams["classes||0"] = ClassDiagram.Render(symbols, null, 1)["mermaid"];
            var classes = new List<object>();
            foreach (var symbol in Unique(symbols.Where(symbol => ClassKinds.Contains(symbol.Kind))))
            {
                var relations = 0;
                foreach (var depth in ClassDepths)
                {
                    var drawing = ClassDiagram.Render(symbols, symbol.Label, depth);
                    if (depth == ClassDepths[0]) relations = (int)drawing["relations"];
                    diagrams["classes|" + symbol.Label + "|" + depth] = drawing["mermaid"];
                }
                classes.Add(new Dictionary<string, object> { ["name"] = symbol.Label, ["kind"] = symbol.Kind, ["relations"] = relations });
            }
            var roots = new List<object>();
            foreach (var depth in CallDepths) diagrams["calls||" + depth] = CallDiagram.Render(symbols, tasks, null, depth)["mermaid"];
            foreach (var task in tasks.Keys.OrderBy(task => task, StringComparer.OrdinalIgnoreCase))
            {
                roots.Add(new Dictionary<string, object> { ["name"] = task, ["kind"] = "TASK", ["calls"] = tasks[task].Count });
                foreach (var depth in CallDepths) diagrams["calls|" + task + "|" + depth] = CallDiagram.Render(symbols, tasks, task, depth)["mermaid"];
            }
            // An object that calls only library code draws as itself alone: not listed.
            foreach (var symbol in Unique(symbols.Where(symbol => CallerKinds.Contains(symbol.Kind) && symbol.Calls.Count > 0 && !tasks.ContainsKey(symbol.Label))))
            {
                var calls = (int)CallDiagram.Render(symbols, tasks, symbol.Label, 1)["calls"];
                if (calls == 0) continue;
                roots.Add(new Dictionary<string, object> { ["name"] = symbol.Label, ["kind"] = symbol.Kind, ["calls"] = calls });
                foreach (var depth in CallDepths) diagrams["calls|" + symbol.Label + "|" + depth] = CallDiagram.Render(symbols, tasks, symbol.Label, depth)["mermaid"];
            }
            diagrams["tasks||0"] = TaskDiagram.Render(access, null, null, hidden)["mermaid"];
            var shared = TaskDiagram.Entries(access, hidden);
            foreach (Dictionary<string, object> entry in shared) diagrams["tasks|" + entry["name"] + "|0"] = TaskDiagram.Render(access, null, (string)entry["name"], hidden)["mermaid"];
            var moves = new List<object>();
            foreach (var move in access.Moves(hidden))
            {
                moves.Add(TaskDiagram.Entry(move));
                diagrams["tasks|" + move + "|0"] = TaskDiagram.Render(access.With(new[] { move }), access, null, hidden)["mermaid"];
            }
            diagrams["folders||0"] = ModuleDiagram.Render(structure, null, null)["mermaid"];
            var folders = ModuleDiagram.Entries(structure);
            foreach (Dictionary<string, object> entry in folders) diagrams["folders|" + entry["name"] + "|0"] = ModuleDiagram.Render(structure, null, (string)entry["name"])["mermaid"];
            return new Dictionary<string, object>
            {
                ["project"] = project,
                ["made"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                ["depths"] = new Dictionary<string, object> { ["calls"] = CallDepths.Cast<object>().ToList(), ["classes"] = ClassDepths.Cast<object>().ToList() },
                ["opens"] = new Dictionary<string, object> { ["calls"] = CallDepth, ["classes"] = ClassDepth },
                ["classes"] = classes,
                ["roots"] = roots,
                ["tasks"] = shared,
                ["moves"] = moves,
                ["folders"] = folders,
                ["fsm"] = machines.Select(machine => (object)new Dictionary<string, object> { ["name"] = machine.Key, ["svg"] = machine.Value }).ToList(),
                ["diagrams"] = diagrams,
            };
        }

        static IEnumerable<DocSymbol> Unique(IEnumerable<DocSymbol> symbols) => symbols.Where(symbol => !symbol.Excluded)
            .GroupBy(symbol => symbol.Label, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).OrderBy(symbol => symbol.Label, StringComparer.OrdinalIgnoreCase);

        internal const string Assets = "assets", MermaidFile = "mermaid.min.js";

        // mermaid.min.js in an assets folder at or above this cts.exe: the
        // install's products/codesys-agent/assets beside dist, or the copy
        // `cts install` puts beside the agent; null when there is none.
        internal static string Mermaid()
        {
            for (var folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); folder != null; folder = folder.Parent)
            {
                var candidate = Path.Combine(folder.FullName, Assets, MermaidFile);
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }
    }
}
