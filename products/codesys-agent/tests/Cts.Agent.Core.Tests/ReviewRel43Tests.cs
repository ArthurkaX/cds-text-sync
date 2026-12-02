using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Cts.Docs;
using Xunit;

namespace Cts.Agent.Tests
{
    // What the task and structure rules see in code the first take on them
    // read wrong: a comma inside brackets, recursion through VAR_IN_OUT, a
    // local named like a program, a literal written another way, the types
    // a type is made of, and a move that changes nothing.
    public class ReviewRel43Tests
    {
        static readonly (string, string[])[] Two = { ("TaskFast", new[] { "Fast" }), ("TaskSlow", new[] { "Slow" }) };

        static List<string> Find(string rule, Dictionary<string, string> files, params (string task, string[] programs)[] tasks)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-review-" + Guid.NewGuid().ToString("N"));
            try
            {
                var priority = 1;
                foreach (var (task, programs) in tasks.Length > 0 ? tasks : Two) AnalyzeTests.WriteTask(root, task, priority++, programs);
                var active = RuleCatalog.All.Single(each => each.Id == rule);
                var context = new RuleContext(Snapshot.Build(root, files).Built(), new AnalyzeConfig()) { Active = active };
                return (active.PerUnit ? context.Units.SelectMany(unit => active.Check(unit, context)) : active.Check(context)).Select(finding => finding.Message).ToList();
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        static Dictionary<string, string> Programs(string gvl, string fast, string slow, params (string, string)[] more)
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n" + gvl + "END_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\nVAR\n    x : INT;\nEND_VAR\n// --- implementation ---\n" + fast,
                ["Slow.st"] = "PROGRAM Slow\nVAR\n    x : INT;\nEND_VAR\n// --- implementation ---\n" + slow,
            };
            foreach (var (name, text) in more) files[name] = text;
            return files;
        }

        static (string, string) InOut(string name, string body, string type = "INT", string inputs = "") =>
            (name + ".st", "FUNCTION " + name + " : BOOL\nVAR_IN_OUT\n    io : " + type + ";\nEND_VAR\n" + (inputs.Length > 0 ? "VAR_INPUT\n" + inputs + "END_VAR\n" : "") + "// --- implementation ---\n" + body + "\n");

        [Fact]
        public void A_comma_inside_brackets_parts_no_arguments()
        {
            // An element of a two-dimensional array handed to a VAR_IN_OUT, named or not.
            Assert.Single(Find("CTS0102", Programs("    aGrid : ARRAY[1..2, 1..2] OF INT;\n", "F_Set(io := GVL.aGrid[1, 2]);\n", "GVL.aGrid[1, 2] := 2;\n", InOut("F_Set", "io := 1;"))));
            // A positional argument after it keeps its own parameter.
            var found = Find("CTS0102", Programs("    aGrid : ARRAY[1..2, 1..2] OF INT;\n    nOther : INT;\n", "F_Pair(GVL.aGrid[1, 2], GVL.nOther);\n", "GVL.nOther := 2;\n",
                ("F_Pair.st", "FUNCTION F_Pair : BOOL\nVAR_INPUT\n    nIn : INT;\nEND_VAR\nVAR_IN_OUT\n    io : INT;\nEND_VAR\n// --- implementation ---\nio := nIn;\n")));
            Assert.Single(found);
            Assert.StartsWith("'GVL.nOther'", found[0]);
        }

        [Fact]
        public void An_element_whose_index_holds_brackets_is_still_a_variable_handed_on()
        {
            Assert.Single(Find("CTS0102", Programs("    aItems : ARRAY[0..9] OF INT;\n", "F_Set(io := GVL.aItems[aIdx[0]]);\n", "GVL.aItems[0] := 2;\n", InOut("F_Set", "io := 1;"))
                .ToDictionary(pair => pair.Key, pair => pair.Key == "Fast.st" ? pair.Value.Replace("    x : INT;", "    aIdx : ARRAY[0..1] OF INT;") : pair.Value)));
        }

        const string Command = "TYPE ST_Cmd :\nSTRUCT\n    xStart : BOOL;\n    xStop : BOOL;\nEND_STRUCT\nEND_TYPE\n";

        static readonly (string, string[])[] Three = { ("TaskFast", new[] { "A_Fast" }), ("TaskSlow", new[] { "B_Slow" }), ("TaskOther", new[] { "C_Other" }) };

        static string Program(string name, string body) => "PROGRAM " + name + "\n// --- implementation ---\n" + body + "\n";

        [Fact]
        public void What_a_callee_does_with_a_VAR_IN_OUT_is_the_same_whoever_asks_first()
        {
            // Mutual recursion: F_B hands io to F_A, which writes xStart after the call.
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    stCmd : ST_Cmd;\nEND_VAR\n",
                ["ST_Cmd.st"] = Command,
                ["F_A.st"] = InOut("F_A", "IF n > 0 THEN F_B(io := io, n := n - 1); END_IF;\nio.xStart := TRUE;", "ST_Cmd", "    n : INT;\n").Item2,
                ["F_B.st"] = InOut("F_B", "IF n > 0 THEN F_A(io := io, n := n - 1); END_IF;\nio.xStop := TRUE;", "ST_Cmd", "    n : INT;\n").Item2,
                ["A_Fast.st"] = Program("A_Fast", "F_A(io := GVL.stCmd, n := 1);"),
                ["B_Slow.st"] = Program("B_Slow", "F_B(io := GVL.stCmd, n := 1);"),
                ["C_Other.st"] = Program("C_Other", "GVL.stCmd.xStart := FALSE;"),
            };
            var found = Find("CTS0102", files, Three);
            Assert.Single(found);
            Assert.Contains("'TaskSlow' (B_Slow)", found[0]);
            // A chain deeper than one walk follows: its end, asked first from the
            // top, is no less written when asked for on its own.
            files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\nEND_VAR\n",
                ["A_Fast.st"] = Program("A_Fast", "F_0(io := GVL.nCount);"),
                ["B_Slow.st"] = Program("B_Slow", "F_9(io := GVL.nCount);"),
                ["C_Other.st"] = Program("C_Other", "GVL.nCount := 0;"),
            };
            for (var step = 0; step < 9; step++) files["F_" + step + ".st"] = InOut("F_" + step, "F_" + (step + 1) + "(io := io);").Item2;
            files["F_9.st"] = InOut("F_9", "io := 5;").Item2;
            found = Find("CTS0102", files, Three);
            Assert.Single(found);
            Assert.Contains("'TaskSlow' (B_Slow)", found[0]);
        }

        const string Axis = "FUNCTION_BLOCK FB_Axis\nVAR\n    nStep : INT;\nEND_VAR\n// --- implementation ---\nnStep := nStep + 1;\n";

        [Fact]
        public void A_local_named_like_a_program_or_its_instance_is_no_call_of_the_program_instance()
        {
            // Slow's own variable named Fast, of a block with an fbAxis of its own.
            var files = new Dictionary<string, string>
            {
                ["FB_Axis.st"] = Axis,
                ["FB_Wrap.st"] = "FUNCTION_BLOCK FB_Wrap\nVAR\n    fbAxis : FB_Axis;\nEND_VAR\n// --- implementation ---\nfbAxis();\n",
                ["Fast.st"] = "PROGRAM Fast\nVAR\n    fbAxis : FB_Axis;\nEND_VAR\n// --- implementation ---\nfbAxis();\n",
                ["Slow.st"] = "PROGRAM Slow\nVAR\n    Fast : FB_Wrap;\nEND_VAR\n// --- implementation ---\nFast.fbAxis();\n",
            };
            Assert.Empty(Find("CTS0104", files));
            // A method of the program with its own fbAxis, which Slow calls;
            // Third, beside Fast in TaskFast, calls the program's.
            files["Fast.st"] += "END_PROGRAM\n\nMETHOD M_Step : BOOL\nVAR\n    fbAxis : FB_Axis;\nEND_VAR\n// --- implementation ---\nfbAxis();\nEND_METHOD\n";
            files["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nFast.M_Step();\n";
            files["Third.st"] = "PROGRAM Third\n// --- implementation ---\nFast.fbAxis();\n";
            var tasks = new[] { ("TaskFast", new[] { "Fast", "Third" }), ("TaskSlow", new[] { "Slow" }) };
            Assert.Empty(Find("CTS0104", files, tasks));
            // Without its own, the method calls the program's: one instance, two tasks.
            files["Fast.st"] = files["Fast.st"].Replace("METHOD M_Step : BOOL\nVAR\n    fbAxis : FB_Axis;\nEND_VAR\n", "METHOD M_Step : BOOL\n");
            Assert.Single(Find("CTS0104", files, tasks));
        }

        [Fact]
        public void One_value_written_two_ways_is_the_same_value()
        {
            foreach (var (one, other) in new[] { ("16#0F", "15"), ("16#F", "16#0F"), ("1_000", "1000"), ("0", "+0"), ("2#1111", "15"), ("INT#15", "15"), ("8#17", "16#F"), ("1.0", "1"), ("2.50", "2.5"), ("1E3", "1000"), ("16#0f", "15"), ("true", "TRUE"), ("BOOL#TRUE", "1"), ("FALSE", "0") })
                Assert.Empty(Find("CTS0102", Programs("    nMode : INT;\n", "GVL.nMode := " + one + ";\n", "GVL.nMode := " + other + ";\n")));
            foreach (var (one, other) in new[] { ("16#10", "10"), ("1.5", "2"), ("TRUE", "2"), ("-1", "1") })
                Assert.Single(Find("CTS0102", Programs("    nMode : INT;\n", "GVL.nMode := " + one + ";\n", "GVL.nMode := " + other + ";\n")));
        }

        [Fact]
        public void A_callee_storing_one_value_written_two_ways_stores_one_literal()
        {
            var files = Programs("    nMode : INT;\n", "F_Zero(io := GVL.nMode);\n", "GVL.nMode := 0;\n",
                InOut("F_Zero", "IF io > 5 THEN\n    io := 0;\nELSE\n    io := 16#0;\nEND_IF"));
            Assert.Empty(Find("CTS0102", files));
            files["F_Zero.st"] = files["F_Zero.st"].Replace("16#0", "1");
            Assert.Single(Find("CTS0102", files));
        }

        [Fact]
        public void A_handshake_sees_a_flag_however_its_value_is_written()
        {
            var files = Programs("    xCall : BOOL;\n", "IF GVL.xCall THEN\n    GVL.xCall := BOOL#0;\nEND_IF\n", "IF x > 0 THEN\n    GVL.xCall := 16#1;\nEND_IF\n");
            Assert.Empty(Find("CTS0102", files));
            // A computed value is no flag set.
            files["Slow.st"] = files["Slow.st"].Replace("16#1", "x > 1");
            Assert.Single(Find("CTS0102", files));
        }

        const string Application = "Device/PLC Logic/Application/";

        // The CTS0107 messages with few=3 and many=2.
        static List<string> Structure(Dictionary<string, string> files)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-review-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "cds-text-sync.json"), "{\"analyze\": {\"rules\": {\"CTS0107\": {\"options\": {\"few\": 3, \"many\": 2}}}}}");
                var rule = RuleCatalog.All.Single(each => each.Id == "CTS0107");
                var snapshot = Snapshot.Build(root, files.ToDictionary(pair => Application + pair.Key, pair => pair.Value)).Built();
                var context = new RuleContext(snapshot, AnalyzeConfig.Load(root, RuleCatalog.Ids)) { Active = rule };
                return rule.Check(context).Select(finding => finding.Message).ToList();
            }
            finally { Directory.Delete(root, true); }
        }

        static string Block(string name, string vars, string body) => "FUNCTION_BLOCK " + name + "\nVAR\n" + vars + "END_VAR\n// --- implementation ---\n" + body + "\n";

        [Fact]
        public void A_type_goes_with_the_types_it_is_made_of_to_the_folder_that_alone_uses_it()
        {
            var messages = Structure(new Dictionary<string, string>
            {
                ["Line/E_Mode.st"] = "TYPE E_Mode :\n(\n    Auto,\n    Manual\n);\nEND_TYPE\n",
                ["Line/ST_Cmd.st"] = "TYPE ST_Cmd :\nSTRUCT\n    eMode : E_Mode;\nEND_STRUCT\nEND_TYPE\n",
                ["Line/FB_Line.st"] = Block("FB_Line", "    n : INT;\n", "n := F_Util(1);"),
                ["Line/FB_Belt.st"] = Block("FB_Belt", "    n : INT;\n", "n := F_Util(2);"),
                ["Common/F_Util.st"] = "FUNCTION F_Util : INT\nVAR_INPUT\n    n : INT;\nEND_VAR\n// --- implementation ---\nF_Util := n;\n",
                ["Common/FB_Log.st"] = Block("FB_Log", "    stCmd : ST_Cmd;\n", ""),
                ["Common/FB_Other.st"] = Block("FB_Other", "    fbLog : FB_Log;\n", ""),
            });
            Assert.Equal(new[]
            {
                "folder 'Common' uses 'Line' only here (uses the type 'ST_Cmd'), while 'Line' uses 'Common' in 2 places: the two folders depend on each other; "
                    + "move the types 'ST_Cmd' and 'E_Mode' into 'Common', which alone uses them",
            }, messages);
        }

        // A task of the Application every *time* ms at *priority*.
        static void Task(string root, string name, int priority, string time, params string[] programs)
        {
            var folder = Path.Combine(root, "Device", "PLC Logic", "Application", "Task Configuration");
            Directory.CreateDirectory(folder);
            var pous = string.Concat(programs.Select(program => "<Single><Single Name=\"Name\" Type=\"string\">" + program + "</Single></Single>"));
            File.WriteAllText(Path.Combine(folder, name + ".xml"),
                "<Single><Single Name=\"MetaObject\"><Single Name=\"Name\" Type=\"string\">" + name + "</Single></Single><Single Name=\"Object\">"
                + "<Single Name=\"Kindoftask\">Cyclic</Single><Single Name=\"Priority\" Type=\"string\">" + priority + "</Single>"
                + "<Single Name=\"Interval\"><Single Name=\"Time\" Type=\"string\">" + time + "</Single><Single Name=\"Unit\" Type=\"string\">ms</Single></Single>"
                + "<List Name=\"PouList\">" + pous + "</List></Single>"
                + "<Array Name=\"Path\"><Single>Device</Single><Single>PLC Logic</Single><Single>Application</Single><Single>Task Configuration</Single></Array></Single>");
        }

        static T With<T>(Action<string> tasks, Dictionary<string, string> files, Func<TaskAccess, T> ask)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-review-" + Guid.NewGuid().ToString("N"));
            try
            {
                tasks(root);
                return ask(TaskDiagram.Access(Snapshot.Build(root, files).Built()));
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [Fact]
        public void A_move_of_code_into_the_one_task_that_runs_it_is_refused()
        {
            var files = new Dictionary<string, string> { ["PRG_Fast.st"] = "PROGRAM PRG_Fast\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\nn := n + 1;\n" };
            var refused = With(root => Task(root, "TaskFast", 1, "10", "PRG_Fast"), files,
                access => Assert.Throws<InvalidOperationException>(() => access.With(new[] { TaskMove.Parse("PRG_Fast=TaskFast") })).Message);
            Assert.Equal("PRG_Fast already runs in TaskFast alone: there is nothing to move", refused);
        }

        [Fact]
        public void A_move_with_less_code_is_left_out_only_when_it_changes_the_rhythm_no_more()
        {
            // FB_W writes nCount in all three tasks; moved into TaskB it takes
            // less along (F_Help stays in TaskA), into TaskA it changes the interval less.
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\nEND_VAR\n",
                ["FB_W.st"] = "FUNCTION_BLOCK FB_W\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\nn := F_Help(n);\nGVL.nCount := n;\n",
                ["F_Help.st"] = "FUNCTION F_Help : INT\nVAR_INPUT\n    n : INT;\nEND_VAR\n// --- implementation ---\nF_Help := n + 1;\n",
                ["PA.st"] = "PROGRAM PA\nVAR\n    fbW : FB_W;\n    n : INT;\nEND_VAR\n// --- implementation ---\nfbW();\nn := F_Help(n);\n",
                ["PB.st"] = "PROGRAM PB\nVAR\n    fbW : FB_W;\nEND_VAR\n// --- implementation ---\nfbW();\n",
                ["PC.st"] = "PROGRAM PC\nVAR\n    fbW : FB_W;\nEND_VAR\n// --- implementation ---\nfbW();\n",
            };
            var moves = With(root =>
            {
                Task(root, "TaskA", 1, "12", "PA");
                Task(root, "TaskB", 1, "10", "PB");
                Task(root, "TaskC", 1, "14", "PC");
            }, files, access => access.Moves(hazard => false).Select(move => move.ToString()).ToList());
            Assert.Equal(new[] { "FB_W=TaskA", "FB_W=TaskB", "FB_W=TaskC" }, moves);
        }

        [Fact]
        public void A_program_whose_instance_two_tasks_call_is_drawn_and_listed_as_the_program()
        {
            var files = new Dictionary<string, string>
            {
                ["FB_Axis.st"] = Axis,
                ["Fast.st"] = "PROGRAM Fast\nVAR\n    fbAxis : FB_Axis;\nEND_VAR\n// --- implementation ---\nfbAxis();\n",
                ["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nFast.fbAxis();\n",
            };
            var (entries, mermaid) = With(root =>
            {
                Task(root, "TaskFast", 1, "10", "Fast");
                Task(root, "TaskSlow", 2, "20", "Slow");
            }, files, access => (TaskDiagram.Entries(access, hazard => false).Cast<Dictionary<string, object>>().Select(entry => entry["name"] + " " + entry["kind"]).ToList(),
                (string)TaskDiagram.Render(access, null, null, hazard => false)["mermaid"]));
            Assert.Equal(new[] { "TaskFast TASK", "TaskSlow TASK", "Fast PROGRAM" }, entries);
            Assert.Contains("[[\"Fast<br>1 hazard\"]]", mermaid);
        }
    }
}
