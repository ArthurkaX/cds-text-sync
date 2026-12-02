using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Cts.Docs;
using Xunit;

namespace Cts.Agent.Tests
{
    // CTS0107 and the module diagram: what ties two folders, and the move
    // each finding names.
    public class C107Tests
    {
        const string Application = "Device/PLC Logic/Application/";

        static Snapshot Build(string root, Dictionary<string, string> files, string[] programs)
        {
            if (programs.Length > 0) AnalyzeTests.WriteTask(root, "TaskMain", 1, programs);
            return Snapshot.Build(root, files.ToDictionary(pair => Application + pair.Key, pair => pair.Value)).Built();
        }

        // The CTS0107 messages with few=3 and many=2.
        static List<string> Find(Dictionary<string, string> files, params string[] programs)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-c107-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "cds-text-sync.json"), "{\"analyze\": {\"rules\": {\"CTS0107\": {\"options\": {\"few\": 3, \"many\": 2}}}}}");
                var rule = RuleCatalog.All.Single(each => each.Id == "CTS0107");
                var context = new RuleContext(Build(root, files, programs), AnalyzeConfig.Load(root, RuleCatalog.Ids)) { Active = rule };
                return rule.Check(context).Select(finding => finding.Message).ToList();
            }
            finally { Directory.Delete(root, true); }
        }

        static string Function(string name, string body, string inputs = "    n : INT;\n") =>
            "FUNCTION " + name + " : INT\nVAR_INPUT\n" + inputs + "END_VAR\n// --- implementation ---\n" + body + "\n";

        static string Block(string name, string vars, string body) =>
            "FUNCTION_BLOCK " + name + "\nVAR\n" + vars + "END_VAR\n// --- implementation ---\n" + body + "\n";

        [Fact]
        public void A_program_variable_used_from_another_folder_ties_it_to_the_program_folder()
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-c107-" + Guid.NewGuid().ToString("N"));
            try
            {
                var snapshot = Build(root, new Dictionary<string, string>
                {
                    ["Main/PRG_Main.st"] = "PROGRAM PRG_Main\nVAR\n    fbAxis : FB_Axis;\n    nCount : INT;\nEND_VAR\n// --- implementation ---\nfbAxis();\n",
                    ["Axis/FB_Axis.st"] = Block("FB_Axis", "    x : BOOL;\n", "x := TRUE;") + "\nMETHOD Stop : BOOL\n// --- implementation ---\nStop := TRUE;\n",
                    // Three ways in, and a local of the same name that is no program.
                    ["Panel/FB_Panel.st"] = Block("FB_Panel", "    n : INT;\n", "PRG_Main.fbAxis();\nPRG_Main.fbAxis.Stop();\nn := PRG_Main.nCount;"),
                    ["Panel/FB_Other.st"] = Block("FB_Other", "    PRG_Main : FB_Axis;\n", "PRG_Main.Stop();"),
                }, new[] { "PRG_Main" });
                var structure = ModuleDiagram.Structure(snapshot);
                var used = structure.References().Where(reference => reference.Kind == FolderReference.Variable)
                    .Select(reference => reference.From.Display() + " " + reference.Name).OrderBy(each => each, StringComparer.Ordinal).ToList();
                Assert.Equal(new[] { "FB_Panel PRG_Main.fbAxis", "FB_Panel PRG_Main.fbAxis", "FB_Panel PRG_Main.nCount" }, used);
                Assert.Equal(2, ProjectStructure.Distinct(structure.References().Where(reference => reference.Kind == FolderReference.Variable)));
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [Fact]
        public void A_property_used_from_another_folder_ties_it_to_the_folder_of_its_block()
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-c107-" + Guid.NewGuid().ToString("N"));
            try
            {
                var snapshot = Build(root, new Dictionary<string, string>
                {
                    ["Main/PRG_Main.st"] = "PROGRAM PRG_Main\nVAR\n    fbAxis : FB_Axis;\nEND_VAR\n// --- implementation ---\nfbAxis();\n",
                    ["Axis/FB_Axis.st"] = Block("FB_Axis", "    n : INT;\n", "n := 1;") + "END_FUNCTION_BLOCK\n\nPROPERTY P_Speed : INT\nGET\n// --- implementation ---\nP_Speed := n;\nEND_GET\nSET\n// --- implementation ---\nn := P_Speed;\nEND_SET\nEND_PROPERTY\n",
                    ["Panel/FB_Panel.st"] = Block("FB_Panel", "    n : INT;\n", "n := PRG_Main.fbAxis.P_Speed;\nPRG_Main.fbAxis.P_Speed := 2;"),
                }, new[] { "PRG_Main" });
                var calls = ModuleDiagram.Structure(snapshot).References().Where(reference => reference.Kind == FolderReference.Call && reference.From.Display() == "FB_Panel")
                    .Select(reference => reference.To.Display()).OrderBy(each => each, StringComparer.Ordinal).ToList();
                Assert.Equal(new[] { "FB_Axis.P_Speed.Get", "FB_Axis.P_Speed.Set" }, calls);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [Fact]
        public void A_program_variable_is_handed_in_by_the_program_that_calls_the_function()
        {
            var messages = Find(new Dictionary<string, string>
            {
                ["Main/PRG_Main.st"] = "PROGRAM PRG_Main\nVAR\n    nSpeed, n : INT;\nEND_VAR\n// --- implementation ---\nn := F_Speed(1) + F_Limit(2);\n",
                ["Common/F_Speed.st"] = Function("F_Speed", "F_Speed := n * PRG_Main.nSpeed;"),
                ["Common/F_Limit.st"] = Function("F_Limit", "F_Limit := n;"),
            }, "PRG_Main");
            Assert.Equal(new[]
            {
                "folder 'Common' uses 'Main' only here (uses the program variable 'PRG_Main.nSpeed'), while 'Main' uses 'Common' in 2 places: the two folders depend on each other; "
                    + "move 'F_Speed' into 'Main', or 'Main', which calls it, hands in 'PRG_Main.nSpeed' through an input or a VAR_IN_OUT",
            }, messages);
        }

        [Fact]
        public void A_property_used_from_another_folder_is_named_as_the_property()
        {
            var messages = Find(new Dictionary<string, string>
            {
                ["Main/PRG_Main.st"] = "PROGRAM PRG_Main\nVAR\n    nSpeed, n : INT;\nEND_VAR\n// --- implementation ---\nn := F_Speed(1) + F_Limit(2);\nEND_PROGRAM\n\n"
                    + "PROPERTY P_Speed : INT\nGET\n// --- implementation ---\nP_Speed := nSpeed;\nEND_GET\nSET\n// --- implementation ---\nnSpeed := P_Speed;\nEND_SET\nEND_PROPERTY\n",
                ["Common/F_Speed.st"] = Function("F_Speed", "PRG_Main.P_Speed := n;\nF_Speed := PRG_Main.P_Speed;"),
                ["Common/F_Limit.st"] = Function("F_Limit", "F_Limit := n;"),
            }, "PRG_Main");
            Assert.Equal(new[]
            {
                "folder 'Common' uses 'Main' in 2 places (uses the property 'PRG_Main.P_Speed'), while 'Main' uses 'Common' in 2 places: the two folders depend on each other; "
                    + "move 'F_Speed' into 'Main', or 'Main', which calls it, hands in 'PRG_Main.P_Speed' through an input or a VAR_IN_OUT",
            }, messages);
        }

        [Fact]
        public void A_program_a_task_runs_is_where_uses_start_and_ties_nothing_by_its_own_few()
        {
            var messages = Find(new Dictionary<string, string>
            {
                ["Main/PRG_Main.st"] = "PROGRAM PRG_Main\nVAR\n    fbLine : FB_Line;\n    nSpeed : INT;\nEND_VAR\n// --- implementation ---\nfbLine();\n",
                ["Line/FB_Line.st"] = Block("FB_Line", "    n : INT;\n", "n := PRG_Main.nSpeed;"),
                ["Line/FB_Belt.st"] = Block("FB_Belt", "    n : INT;\n", "n := PRG_Main.nSpeed;"),
                ["Line/FB_Gate.st"] = Block("FB_Gate", "    n : INT;\n", "n := PRG_Main.nSpeed;"),
                ["Line/FB_Lamp.st"] = Block("FB_Lamp", "    n : INT;\n", "n := PRG_Main.nSpeed;"),
            }, "PRG_Main");
            Assert.Empty(messages);
        }

        [Fact]
        public void A_type_several_folders_use_goes_into_a_folder_of_shared_types_and_is_never_handed_in()
        {
            var messages = Find(new Dictionary<string, string>
            {
                ["Line/ST_Cmd.st"] = "TYPE ST_Cmd :\nSTRUCT\n    xStart : BOOL;\n    eMode : E_Mode;\nEND_STRUCT\nEND_TYPE\n",
                ["Line/E_Mode.st"] = "TYPE E_Mode :\n(\n    Auto,\n    Manual\n);\nEND_TYPE\n",
                ["Line/FB_Line.st"] = Block("FB_Line", "    stCmd : ST_Cmd;\n    n : INT;\n", "n := F_Twice(1);"),
                ["Line/FB_Belt.st"] = Block("FB_Belt", "    stCmd : ST_Cmd;\n    n : INT;\n", "n := F_Check(2);"),
                ["Panel/FB_Panel.st"] = Block("FB_Panel", "    stCmd : ST_Cmd;\n", ""),
                // F_Check stays in Common: what Line uses of Common uses it too.
                ["Common/F_Check.st"] = Function("F_Check", "F_Check := n;", "    n : INT;\n    stCmd : ST_Cmd;\n"),
                ["Common/F_Twice.st"] = Function("F_Twice", "F_Twice := F_Check(n) * 2;"),
            });
            Assert.Equal(new[]
            {
                "folder 'Common' uses 'Line' only here (uses the type 'ST_Cmd'), while 'Line' uses 'Common' in 2 places: the two folders depend on each other; "
                    + "move the types 'ST_Cmd' and 'E_Mode' out of 'Line' into a folder of shared types: 3 folders use them",
            }, messages);
        }

        [Fact]
        public void A_block_whose_move_unties_several_loops_says_so_once_per_loop()
        {
            var messages = Find(new Dictionary<string, string>
            {
                ["Common/FB_Core.st"] = Block("FB_Core", "    n : INT;\n", "n := F_Fill(1) + F_Drain(2);"),
                ["Common/F_Util.st"] = Function("F_Util", "F_Util := n;"),
                ["Fill/F_Fill.st"] = Function("F_Fill", "F_Fill := n;"),
                ["Fill/FB_Fill.st"] = Block("FB_Fill", "    n : INT;\n", "n := F_Util(1);"),
                ["Fill/FB_Valve.st"] = Block("FB_Valve", "    n : INT;\n", "n := F_Util(2);"),
                ["Drain/F_Drain.st"] = Function("F_Drain", "F_Drain := n;"),
                ["Drain/FB_Drain.st"] = Block("FB_Drain", "    n : INT;\n", "n := F_Util(1);"),
                ["Drain/FB_Pump.st"] = Block("FB_Pump", "    n : INT;\n", "n := F_Util(2);"),
            });
            Assert.Equal(new[]
            {
                "folder 'Common' uses 'Drain' only here (calls 'F_Drain'), while 'Drain' uses 'Common' in 2 places: the two folders depend on each other; "
                    + "move 'FB_Core' into 'Drain'; that also unties 'Common' from 'Fill', or its caller hands in what 'F_Drain' gives through an input or a VAR_IN_OUT",
                "folder 'Common' uses 'Fill' only here (calls 'F_Fill'), while 'Fill' uses 'Common' in 2 places: the two folders depend on each other; "
                    + "move 'FB_Core' out of 'Common', best into 'Drain'; that also unties 'Common' from 'Drain', or its caller hands in what 'F_Fill' gives through an input or a VAR_IN_OUT",
            }, messages.OrderBy(message => message, StringComparer.Ordinal));
        }

        [Fact]
        public void A_block_and_its_methods_make_one_finding_a_type_only_they_use_moves_to_them_and_what_is_not_built_ties_nothing()
        {
            var files = new Dictionary<string, string>
            {
                ["Common/FB_Log.st"] = Block("FB_Log", "    n : INT;\n", "n := 1;") + "END_FUNCTION_BLOCK\n\nMETHOD M_Write : BOOL\nVAR\n    stCmd : ST_Cmd;\nEND_VAR\n// --- implementation ---\nM_Write := TRUE;\nEND_METHOD\n"
                    + "\nMETHOD M_Clear : BOOL\nVAR\n    stCmd : ST_Cmd;\nEND_VAR\n// --- implementation ---\nM_Clear := TRUE;\nEND_METHOD\n",
                ["Common/F_Util.st"] = Function("F_Util", "F_Util := n;"),
                ["Line/ST_Cmd.st"] = "TYPE ST_Cmd :\nSTRUCT\n    xStart : BOOL;\nEND_STRUCT\nEND_TYPE\n",
                ["Line/FB_Line.st"] = Block("FB_Line", "    n : INT;\n", "n := F_Util(1);"),
                ["Line/FB_Belt.st"] = Block("FB_Belt", "    n : INT;\n", "n := F_Util(2);"),
                ["Line/FB_Old.st"] = "(* cds-text-sync: ExcludeFromBuild *)\n" + Block("FB_Old", "    n : INT;\n", "n := F_Util(3);") + "END_FUNCTION_BLOCK\n",
            };
            var messages = Find(files);
            Assert.Equal(new[]
            {
                "folder 'Common' uses 'Line' in 2 places (uses the type 'ST_Cmd'), while 'Line' uses 'Common' in 2 places: the two folders depend on each other; move the type 'ST_Cmd' into 'Common', which alone uses it",
            }, messages);
            // The diagram counts what the rule counts.
            var root = Path.Combine(Path.GetTempPath(), "cts-c107-" + Guid.NewGuid().ToString("N"));
            try
            {
                var loop = ModuleDiagram.Structure(Build(root, files, Array.Empty<string>())).Loops().Single();
                Assert.Equal((2, 2), (ProjectStructure.Distinct(loop.Back), ProjectStructure.Distinct(loop.Forth)));
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }
}
