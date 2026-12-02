using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Xunit;

namespace Cts.Agent.Tests
{
    // A program's variable is reached by its own code by name and by any
    // other code as PROG.x; a property's accessor runs in the task of the
    // code that reads or writes the property.
    public class ProgramAccessTests
    {
        static List<string> Find(string rule, Dictionary<string, string> files)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-program-access-" + Guid.NewGuid().ToString("N"));
            try
            {
                AnalyzeTests.WriteTask(root, "TaskFast", 1, new[] { "Fast" });
                AnalyzeTests.WriteTask(root, "TaskSlow", 2, new[] { "Slow" });
                var active = RuleCatalog.All.Single(each => each.Id == rule);
                var context = new RuleContext(Snapshot.Build(root, files).Built(), new AnalyzeConfig()) { Active = active };
                return (active.PerUnit ? context.Units.SelectMany(unit => active.Check(unit, context)) : active.Check(context)).Select(finding => finding.Message).ToList();
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        static Dictionary<string, string> Files(string fastVars, string fast, string slow, params (string, string)[] more)
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\n    aBuf : ARRAY[0..9] OF INT;\n    aOther : ARRAY[0..9] OF INT;\nEND_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\nVAR\n" + fastVars + "END_VAR\n// --- implementation ---\n" + fast + "END_PROGRAM\n",
                ["Slow.st"] = "PROGRAM Slow\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\n" + slow,
            };
            foreach (var (name, text) in more) files[name] = text;
            return files;
        }

        static string Name(string message) => message.Split('\'')[1];

        [Fact]
        public void A_program_variable_written_by_its_body_and_by_another_task_is_written_by_two_tasks()
        {
            const string vars = "    nSpeed : INT;\n    nTemp : INT;\n";
            var found = Find("CTS0102", Files(vars, "nSpeed := nSpeed + 1;\n", "Fast.nSpeed := 0;\n"));
            Assert.Equal("Fast.nSpeed", Name(Assert.Single(found)));
            Assert.Contains("'TaskFast' (Fast) and 'TaskSlow' (Slow)", found[0]);
            // Another variable, or the variable only read, races nothing.
            Assert.Empty(Find("CTS0102", Files(vars, "nSpeed := nSpeed + 1;\n", "Fast.nTemp := 0;\n")));
            Assert.Empty(Find("CTS0102", Files(vars, "nSpeed := nSpeed + 1;\n", "n := Fast.nSpeed;\n")));
            // Its VAR_TEMP is made anew on each call.
            Assert.Empty(Find("CTS0102", Files("    nSpeed : INT;\nEND_VAR\nVAR_TEMP\n    nWork : INT;\n", "nWork := 1;\n", "Fast.nWork := 0;\n")));
        }

        [Fact]
        public void A_program_action_or_method_names_the_program_variable_unless_it_hides_it()
        {
            const string action = "\n\nACTION Count\n// --- implementation ---\nnSpeed := nSpeed + 1;\nEND_ACTION\n";
            var files = Files("    nSpeed : INT;\n", "Count();\n", "Fast.nSpeed := 0;\n");
            files["Fast.st"] += action;
            Assert.Equal("Fast.nSpeed", Name(Assert.Single(Find("CTS0102", files))));
            files["Fast.st"] = files["Fast.st"].Replace(action, "\n\nMETHOD Count\nVAR\n    nSpeed : INT;\nEND_VAR\n// --- implementation ---\nnSpeed := nSpeed + 1;\nEND_METHOD\n");
            Assert.Empty(Find("CTS0102", files));
        }

        [Fact]
        public void A_structure_of_a_program_read_by_another_task_is_torn()
        {
            var st = ("ST_Pos.st", "TYPE ST_Pos :\nSTRUCT\n    x : INT;\n    y : INT;\nEND_STRUCT\nEND_TYPE\n");
            var found = Find("CTS0103", Files("    stPos : ST_Pos;\n", "stPos.x := stPos.x + 1;\nstPos.y := stPos.y + 1;\n", "n := Fast.stPos.x + Fast.stPos.y;\n", st));
            Assert.Equal("Fast.stPos", Name(Assert.Single(found)));
        }

        [Fact]
        public void A_program_variable_still_counts_for_folders_and_not_as_a_global_written_from_many_places()
        {
            // Written by four programs, it is no GVL variable for CTS0106.
            var others = new[] { "A", "B" }.Select(name => (name + ".st", "PROGRAM " + name + "\n// --- implementation ---\nFast.nSpeed := 2;\nEND_PROGRAM\n")).ToArray();
            Assert.Empty(Find("CTS0106", Files("    nSpeed : INT;\n", "nSpeed := 1;\n", "Fast.nSpeed := 0;\n", others)));
        }

        const string Axis = "FUNCTION_BLOCK FB_Axis\nVAR_IN_OUT\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\n"
            + "PROPERTY P_Speed : INT\nSET\n// --- implementation ---\naBuf[0] := P_Speed;\nGVL.nCount := P_Speed;\nEND_SET\nEND_PROPERTY\n\n"
            + "PROPERTY P_Reads : INT\nGET\n// --- implementation ---\nGVL.nCount := GVL.nCount + 1;\nP_Reads := GVL.nCount;\nEND_GET\nEND_PROPERTY\n";

        [Fact]
        public void A_property_written_or_read_through_an_instance_runs_its_accessor_in_that_task()
        {
            var axis = ("FB_Axis.st", Axis);
            const string fb = "    fb : FB_Axis;\n";
            Assert.Contains("'TaskSlow' (FB_Axis.P_Speed.Set)", Assert.Single(Find("CTS0102", Files(fb, "fb(aBuf := GVL.aOther);\nGVL.nCount := 1;\n", "Fast.fb.P_Speed := 5;\n", axis))));
            Assert.Contains("'TaskSlow' (FB_Axis.P_Reads.Get)", Assert.Single(Find("CTS0102", Files(fb, "fb(aBuf := GVL.aOther);\nGVL.nCount := 1;\n", "n := Fast.fb.P_Reads;\n", axis))));
            // A read runs no Set, and no task uses the property: nothing runs.
            Assert.Empty(Find("CTS0102", Files(fb, "fb(aBuf := GVL.aOther);\nGVL.nCount := 1;\n", "n := Fast.fb.P_Speed;\n", axis)));
        }

        [Fact]
        public void A_set_writes_what_the_instance_was_given_in_the_task_that_sets_it()
        {
            var axis = ("FB_Axis.st", Axis.Replace("GVL.nCount := P_Speed;\n", ""));
            var found = Find("CTS0102", Files("    fb : FB_Axis;\n", "fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.fb.P_Speed := 5;\n", axis));
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(found));
            // Set by the block's own code, it runs where the instance is called.
            var own = ("FB_Axis.st", Axis.Replace("GVL.nCount := P_Speed;\n", "").Replace("// --- implementation ---\nEND_FUNCTION_BLOCK", "// --- implementation ---\nTHIS^.P_Speed := 1;\nEND_FUNCTION_BLOCK"));
            Assert.Empty(Find("CTS0102", Files("    fb : FB_Axis;\n", "fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "", own)));
            Assert.Contains("'TaskFast' (Fast)", Assert.Single(Find("CTS0102", Files("    fb : FB_Axis;\n", "fb(aBuf := GVL.aBuf);\n", "GVL.aBuf[0] := 1;\n", own))));
        }

        [Fact]
        public void An_accessor_naming_its_own_property_reads_its_value_not_itself()
        {
            var files = Files("    fb : FB_Axis;\n", "fb(aBuf := GVL.aBuf);\n", "n := Fast.fb.P_Reads;\n", ("FB_Axis.st", Axis));
            Assert.Empty(Find("CTS0085", files));
        }

        const string Fill = "FUNCTION_BLOCK FB_Fill\nVAR_IN_OUT\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\n"
            + "METHOD Clear\n// --- implementation ---\naBuf[0] := 0;\nEND_METHOD\n";

        [Fact]
        public void A_method_variable_of_the_name_of_the_block_var_in_out_is_its_own()
        {
            var fill = ("FB_Fill.st", Fill.Replace("METHOD Clear\n", "METHOD Clear\nVAR\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n"));
            Assert.Empty(Find("CTS0102", Files("    fb : FB_Fill;\n", "fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.fb.Clear();\n", fill)));
        }

        [Fact]
        public void A_method_the_block_calls_on_another_instance_reaches_what_that_instance_was_given()
        {
            var files = Files("    fb : FB_Fill;\n    fbOther : FB_Fill;\n", "fbOther(aBuf := GVL.aOther);\nfb(aBuf := GVL.aBuf);\n", "GVL.aBuf[0] := 1;\n",
                ("FB_Fill.st", Fill.Replace("// --- implementation ---\nEND_FUNCTION_BLOCK", "// --- implementation ---\nFast.fbOther.Clear();\nEND_FUNCTION_BLOCK")));
            Assert.Empty(Find("CTS0102", files));
            files["Slow.st"] = files["Slow.st"].Replace("GVL.aBuf[0] := 1;", "GVL.aOther[0] := 1;");
            Assert.Single(Find("CTS0102", files));
        }

        [Fact]
        public void A_method_reaches_what_the_methods_it_calls_do()
        {
            var fill = ("FB_Fill.st", Fill.Replace("aBuf[0] := 0;\nEND_METHOD\n", "ClearAll();\nEND_METHOD\n\nMETHOD ClearAll\n// --- implementation ---\naBuf[0] := 0;\nEND_METHOD\n"));
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(Find("CTS0102", Files("    fb : FB_Fill;\n", "fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.fb.Clear();\n", fill))));
        }

        [Fact]
        public void A_method_of_a_global_instance_reaches_what_it_was_given()
        {
            var files = Files("", "GVL.fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "GVL.fb.Clear();\n", ("FB_Fill.st", Fill));
            files["GVL.st"] = files["GVL.st"].Replace("END_VAR", "    fb : FB_Fill;\nEND_VAR");
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(Find("CTS0102", files)));
        }

        [Fact]
        public void A_method_reading_a_structure_through_an_instance_reads_it_in_the_task_that_calls_it()
        {
            var st = ("ST_Pos.st", "TYPE ST_Pos :\nSTRUCT\n    x : INT;\n    y : INT;\nEND_STRUCT\nEND_TYPE\n");
            var block = ("FB_Show.st", "FUNCTION_BLOCK FB_Show\nVAR_IN_OUT\n    stPos : ST_Pos;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\n"
                + "METHOD Sum : INT\n// --- implementation ---\nSum := stPos.x + stPos.y;\nEND_METHOD\n");
            var files = Files("    fb : FB_Show;\n", "fb(stPos := GVL.stPos);\nGVL.stPos.x := 1;\nGVL.stPos.y := 2;\n", "n := Fast.fb.Sum();\n", st, block);
            files["GVL.st"] = files["GVL.st"].Replace("END_VAR", "    stPos : ST_Pos;\nEND_VAR");
            Assert.Contains("read by 'TaskSlow' (Slow)", Assert.Single(Find("CTS0103", files)));
        }

        [Fact]
        public void A_block_instance_in_a_structure_reaches_what_it_was_given()
        {
            var st = ("ST_Line.st", "TYPE ST_Line :\nSTRUCT\n    fbFill : FB_Fill;\nEND_STRUCT\nEND_TYPE\n");
            var files = Files("    stLine : ST_Line;\n", "stLine.fbFill(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.stLine.fbFill.Clear();\n", st, ("FB_Fill.st", Fill));
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(Find("CTS0102", files)));
        }
    }
}
