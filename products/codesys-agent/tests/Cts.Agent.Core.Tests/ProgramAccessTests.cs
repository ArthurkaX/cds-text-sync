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
        static List<string> Find(string rule, Dictionary<string, string> files) =>
            Find(rule, files, ("TaskFast", "Fast", "Application"), ("TaskSlow", "Slow", "Application"));

        static List<string> Find(string rule, Dictionary<string, string> files, params (string task, string program, string application)[] tasks)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-program-access-" + Guid.NewGuid().ToString("N"));
            try
            {
                var priority = 1;
                foreach (var (task, program, application) in tasks) AnalyzeTests.WriteTask(root, task, priority++, new[] { program }, application);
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
        public void A_program_variable_is_no_global_written_from_many_places()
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

        [Fact]
        public void A_variable_of_an_inner_instance_is_the_one_of_the_instance_named()
        {
            var blocks = ("FB_Line.st", "FUNCTION_BLOCK FB_Line\nVAR\n    fbFill : FB_Count;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n");
            var count = ("FB_Count.st", "FUNCTION_BLOCK FB_Count\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n");
            const string two = "    lineA : FB_Line;\n    lineB : FB_Line;\n";
            Assert.Empty(Find("CTS0102", Files(two, "lineA.fbFill.n := 1;\n", "Fast.lineB.fbFill.n := 2;\n", blocks, count)));
            Assert.Equal("Fast.lineA", Name(Assert.Single(Find("CTS0102", Files(two, "lineA.fbFill.n := 1;\n", "Fast.lineA.fbFill.n := 2;\n", blocks, count)))));
        }

        [Fact]
        public void A_method_variable_hides_the_program_instance_of_its_name()
        {
            var other = ("FB_Other.st", "FUNCTION_BLOCK FB_Other\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\nPROPERTY P_Speed : INT\nSET\n// --- implementation ---\nEND_SET\nEND_PROPERTY\n");
            const string work = "\n\nMETHOD Work\nVAR\n    fb : FB_Other;\nEND_VAR\n// --- implementation ---\nfb.P_Speed := 5;\nEND_METHOD\n";
            var files = Files("    fb : FB_Axis;\n", "Work();\n", "GVL.nCount := 1;\n", ("FB_Axis.st", Axis), other);
            files["Fast.st"] += work;
            Assert.Empty(Find("CTS0102", files));
            files["Fast.st"] = files["Fast.st"].Replace("VAR\n    fb : FB_Other;\nEND_VAR\n", "");
            Assert.Contains("'TaskFast' (FB_Axis.P_Speed.Set)", Assert.Single(Find("CTS0102", files)));
        }

        [Fact]
        public void A_name_qualified_by_a_type_of_the_name_of_a_property_is_no_use_of_the_property()
        {
            var machine = ("FB_Machine.st", "FUNCTION_BLOCK FB_Machine\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\nn := Mode.Run;\nEND_FUNCTION_BLOCK\n\n"
                + "PROPERTY Mode : INT\nGET\n// --- implementation ---\nGVL.nCount := GVL.nCount + 1;\nMode := GVL.nCount;\nEND_GET\nEND_PROPERTY\n");
            var mode = ("Mode.st", "TYPE Mode :\n(\n    Run,\n    Stop\n);\nEND_TYPE\n");
            var files = Files("    fb : FB_Machine;\n", "fb();\n", "GVL.nCount := 1;\n", machine, mode);
            Assert.Empty(Find("CTS0102", files));
            // Read bare, or a part of what it gives, the property runs its GET.
            files["FB_Machine.st"] = files["FB_Machine.st"].Replace("n := Mode.Run;", "n := Mode;");
            Assert.Contains("'TaskFast' (FB_Machine.Mode.Get)", Assert.Single(Find("CTS0102", files)));
        }

        [Fact]
        public void A_method_hiding_the_block_var_in_out_reaches_it_through_the_methods_it_calls()
        {
            var fill = ("FB_Fill.st", Fill.Replace("METHOD Clear\n// --- implementation ---\naBuf[0] := 0;\n", "METHOD Clear\nVAR\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\naBuf[0] := 0;\nClearAll();\n")
                + "\nMETHOD ClearAll\n// --- implementation ---\naBuf[0] := 0;\nEND_METHOD\n");
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(Find("CTS0102", Files("    fb : FB_Fill;\n", "fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.fb.Clear();\n", fill))));
        }

        [Fact]
        public void A_property_of_an_instance_named_through_this_runs_its_accessor()
        {
            var holder = ("FB_Holder.st", "FUNCTION_BLOCK FB_Holder\nVAR\n    fbAxis : FB_Axis;\nEND_VAR\n// --- implementation ---\nTHIS^.fbAxis.P_Speed := 5;\nEND_FUNCTION_BLOCK\n");
            Assert.Contains("'TaskFast' (FB_Axis.P_Speed.Set)", Assert.Single(Find("CTS0102", Files("    fb : FB_Holder;\n", "fb();\n", "GVL.nCount := 1;\n", holder, ("FB_Axis.st", Axis)))));
        }

        [Fact]
        public void A_property_of_a_global_instance_named_bare_runs_its_accessor()
        {
            var files = Files("", "GVL.nCount := 1;\n", "fbAxis.P_Speed := 5;\n", ("FB_Axis.st", Axis));
            files["GVL.st"] = files["GVL.st"].Replace("END_VAR", "    fbAxis : FB_Axis;\nEND_VAR");
            Assert.Contains("'TaskSlow' (FB_Axis.P_Speed.Set)", Assert.Single(Find("CTS0102", files)));
        }

        [Fact]
        public void A_method_through_a_program_instance_reaches_what_the_program_of_its_application_gave()
        {
            const string app1 = "Device/PLC Logic/App1/", app2 = "Device/PLC Logic/App2/";
            var files = new Dictionary<string, string>
            {
                [app1 + "Prg.st"] = "PROGRAM Prg\nVAR\n    x : INT;\nEND_VAR\n// --- implementation ---\nx := 1;\n",
                [app2 + "GVL.st"] = "VAR_GLOBAL\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n",
                [app2 + "FB_Fill.st"] = Fill,
                [app2 + "Prg.st"] = "PROGRAM Prg\nVAR\n    fb : FB_Fill;\nEND_VAR\n// --- implementation ---\nfb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n",
                [app2 + "Other.st"] = "PROGRAM Other\n// --- implementation ---\nPrg.fb.Clear();\n",
            };
            var found = Find("CTS0102", files, ("TaskOne", "Prg", "App1"), ("TaskFast", "Prg", "App2"), ("TaskSlow", "Other", "App2"));
            Assert.Contains("'TaskSlow' (Other)", Assert.Single(found));
        }

        const string App1 = "Device/PLC Logic/App1/", App2 = "Device/PLC Logic/App2/";

        [Fact]
        public void Programs_of_one_name_in_two_applications_each_run_their_own_code_and_what_it_calls()
        {
            // Only the second application's PLC_PRG writes, and calls a function that does.
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\n    nOther : INT;\nEND_VAR\n",
                ["Bump.st"] = "FUNCTION Bump : BOOL\n// --- implementation ---\nGVL.nOther := GVL.nOther + 1;\n",
                [App1 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\nn := GVL.nCount;\n",
                [App1 + "Aux.st"] = "PROGRAM Aux\n// --- implementation ---\nGVL.nCount := 1;\nGVL.nOther := 1;\n",
                [App2 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\nGVL.nCount := GVL.nCount + 1;\nBump();\n",
                [App2 + "Other.st"] = "PROGRAM Other\n// --- implementation ---\nGVL.nCount := 0;\n",
            };
            var found = Find("CTS0102", files, ("Main1", "PLC_PRG", "App1"), ("Aux1", "Aux", "App1"), ("Main2", "PLC_PRG", "App2"), ("Other2", "Other", "App2"));
            Assert.Contains("'Main2' (PLC_PRG) and 'Other2' (Other)", Assert.Single(found));
        }

        [Fact]
        public void A_program_method_another_task_calls_races_the_program_whatever_another_application_runs()
        {
            const string main = "PROGRAM PLC_PRG\n// --- implementation ---\nGVL.nCount := GVL.nCount + 1;\nEND_PROGRAM\n\nMETHOD Reset\n// --- implementation ---\nGVL.nCount := 0;\nEND_METHOD\n";
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\nEND_VAR\n",
                [App1 + "PLC_PRG.st"] = main,
                [App1 + "Aux.st"] = "PROGRAM Aux\n// --- implementation ---\nPLC_PRG.Reset();\n",
                [App2 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\n;\n",
            };
            var tasks = new[] { ("Main1", "PLC_PRG", "App1"), ("Aux1", "Aux", "App1"), ("Main2", "PLC_PRG", "App2") };
            Assert.Contains("'Main1' (PLC_PRG) and 'Aux1' (PLC_PRG.Reset)", Assert.Single(Find("CTS0102", files, tasks)));
            // One program of the POU pool both applications run.
            files.Remove(App1 + "PLC_PRG.st");
            files.Remove(App2 + "PLC_PRG.st");
            files["PLC_PRG.st"] = main;
            Assert.Contains("'Main1' (PLC_PRG) and 'Aux1' (PLC_PRG.Reset)", Assert.Single(Find("CTS0102", files, tasks)));
        }

        [Fact]
        public void A_global_instance_named_bare_is_the_one_of_its_application_when_another_application_declares_its_name()
        {
            const string gvl = "VAR_GLOBAL\n    nCount : INT;\n    fbAxis : FB_Axis;\nEND_VAR\n";
            var files = new Dictionary<string, string>
            {
                ["FB_Axis.st"] = Axis.Replace("aBuf[0] := P_Speed;\n", ""),
                [App1 + "GVL.st"] = gvl,
                [App2 + "GVL.st"] = gvl,
                [App2 + "Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nfbAxis.P_Speed := 3;\n",
                [App2 + "Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nGVL.nCount := 1;\n",
            };
            var tasks = new[] { ("TaskFast", "Fast", "App2"), ("TaskSlow", "Slow", "App2") };
            Assert.Contains("'TaskFast' (FB_Axis.P_Speed.Set)", Assert.Single(Find("CTS0102", files, tasks)));
            // Two lists of one application that give the name two types leave
            // it open, also where one lies in the folder of the code: folders
            // do not scope names.
            files[App2 + "GVL_More.st"] = "VAR_GLOBAL\n    fbAxis : FB_Other;\nEND_VAR\n";
            Assert.Empty(Find("CTS0102", files, tasks));
            files[App2 + "Lines/GVL.st"] = files[App2 + "GVL.st"];
            files[App2 + "Lines/Fast.st"] = files[App2 + "Fast.st"];
            files[App2 + "Lines/Slow.st"] = files[App2 + "Slow.st"];
            foreach (var moved in new[] { "GVL.st", "Fast.st", "Slow.st" }) files.Remove(App2 + moved);
            files[App2 + "Other/GVL_More.st"] = files[App2 + "GVL_More.st"];
            files.Remove(App2 + "GVL_More.st");
            Assert.Empty(Find("CTS0102", files, tasks));
        }

        [Fact]
        public void A_global_named_bare_is_the_one_of_its_application_when_another_application_declares_its_name()
        {
            const string gvl = "VAR_GLOBAL\n    nCount : INT;\nEND_VAR\n";
            var files = new Dictionary<string, string>
            {
                [App1 + "GVL.st"] = gvl,
                [App2 + "GVL.st"] = gvl,
                [App2 + "Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nnCount := nCount + 1;\n",
                [App2 + "Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nnCount := 0;\n",
            };
            Assert.Equal("GVL.nCount", Name(Assert.Single(Find("CTS0102", files, ("TaskFast", "Fast", "App2"), ("TaskSlow", "Slow", "App2")))));
        }

        [Fact]
        public void A_program_method_a_third_task_calls_races_the_program_two_tasks_run()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\nEND_VAR\n",
                ["Prg.st"] = "PROGRAM Prg\n// --- implementation ---\nGVL.nCount := GVL.nCount + 1;\nEND_PROGRAM\n\nMETHOD Reset\n// --- implementation ---\nGVL.nCount := 0;\nEND_METHOD\n",
                ["Caller.st"] = "PROGRAM Caller\n// --- implementation ---\nPrg.Reset();\n",
            };
            Assert.Contains("'TaskC' (Prg.Reset)", Assert.Single(Find("CTS0102", files, ("TaskA", "Prg", "Application"), ("TaskB", "Prg", "Application"), ("TaskC", "Caller", "Application"))));
            // Only the tasks that run the program write: CTS0104 reports the program.
            files["Caller.st"] = "PROGRAM Caller\n// --- implementation ---\n;\n";
            Assert.Empty(Find("CTS0102", files, ("TaskA", "Prg", "Application"), ("TaskB", "Prg", "Application"), ("TaskC", "Caller", "Application")));
        }

        [Fact]
        public void A_call_is_read_in_the_text_of_its_own_program_not_of_another_application_program_of_its_name()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n",
                ["FB_Fill.st"] = Fill,
                [App1 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\nVAR\n    nA : INT;\n    nB : INT;\n    nC : INT;\n    nD : INT;\n    nE : INT;\nEND_VAR\n// --- implementation ---\nnA := 1;\n",
                [App2 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\nVAR\n    fb : FB_Fill;\nEND_VAR\n// --- implementation ---\nfb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n",
                [App2 + "Other.st"] = "PROGRAM Other\n// --- implementation ---\nPLC_PRG.fb.Clear();\n",
            };
            var found = Find("CTS0102", files, ("Main1", "PLC_PRG", "App1"), ("Main2", "PLC_PRG", "App2"), ("Other2", "Other", "App2"));
            Assert.Contains("'Main2' (PLC_PRG) and 'Other2' (Other)", Assert.Single(found));
        }

        [Fact]
        public void A_property_set_through_an_instance_writes_no_part_of_the_instance()
        {
            var axis = ("FB_Axis.st", Axis.Replace("aBuf[0] := P_Speed;\n", ""));
            var found = Find("CTS0102", Files("    fb : FB_Axis;\n", "fb.P_Speed := 1;\n", "Fast.fb.P_Speed := 5;\n", axis));
            Assert.Equal("GVL.nCount", Name(Assert.Single(found)));
        }

        [Fact]
        public void A_property_runs_its_accessor_through_a_program_file_named_apart_and_an_inherited_instance()
        {
            var files = Files("    fb : FB_Axis;\n", "GVL.nCount := 1;\n", "Fast.fb.P_Speed := 5;\n", ("FB_Axis.st", Axis));
            files["Fast__1a2b3c4d.st"] = files["Fast.st"];
            files.Remove("Fast.st");
            Assert.Contains("'TaskSlow' (FB_Axis.P_Speed.Set)", Assert.Single(Find("CTS0102", files)));
            var family = ("FB_Base.st", "FUNCTION_BLOCK FB_Base\nVAR\n    fbAxis : FB_Axis;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n");
            var child = ("FB_Child.st", "FUNCTION_BLOCK FB_Child EXTENDS FB_Base\n// --- implementation ---\nEND_FUNCTION_BLOCK\n");
            files = Files("    fbChild : FB_Child;\n", "GVL.nCount := 1;\n", "Fast.fbChild.fbAxis.P_Speed := 5;\n", ("FB_Axis.st", Axis), family, child);
            Assert.Contains("'TaskSlow' (FB_Axis.P_Speed.Set)", Assert.Single(Find("CTS0102", files)));
        }

        const string Position = "TYPE ST_Pos :\nSTRUCT\n    x : INT;\n    y : INT;\nEND_STRUCT\nEND_TYPE\n";

        [Fact]
        public void A_part_of_what_a_property_gives_written_runs_its_get()
        {
            var block = ("FB_Track.st", "FUNCTION_BLOCK FB_Track\nVAR\n    stPos : ST_Pos;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\n"
                + "PROPERTY P_Pos : REFERENCE TO ST_Pos\nGET\n// --- implementation ---\nGVL.nCount := GVL.nCount + 1;\nP_Pos REF= stPos;\nEND_GET\nSET\n// --- implementation ---\nEND_SET\nEND_PROPERTY\n");
            var found = Find("CTS0102", Files("    fb : FB_Track;\n", "GVL.nCount := 1;\n", "Fast.fb.P_Pos.x := 5;\n", ("ST_Pos.st", Position), block));
            Assert.Contains("'TaskSlow' (FB_Track.P_Pos.Get)", Assert.Single(found));
        }

        const string Mode = "\n\nPROPERTY P_Mode : INT\nSET\n// --- implementation ---\nnMode := P_Mode;\nEND_SET\nEND_PROPERTY\n";

        [Fact]
        public void A_program_property_written_runs_its_set_in_the_task_that_writes_it()
        {
            var files = Files("    nMode : INT;\n", "nMode := nMode + 1;\n", "Fast.P_Mode := n;\n");
            files["Fast.st"] += Mode;
            var found = Assert.Single(Find("CTS0102", files));
            Assert.Equal("Fast.nMode", Name(found));
            Assert.Contains("'TaskFast' (Fast) and 'TaskSlow' (Fast.P_Mode.Set)", found);
            // Written bare in the program's own code, it runs in the program's task.
            files["Fast.st"] = files["Fast.st"].Replace("nMode := nMode + 1;", "P_Mode := nMode + 1;");
            files["Slow.st"] = files["Slow.st"].Replace("Fast.P_Mode := n;", "Fast.nMode := n;");
            Assert.Contains("'TaskFast' (Fast.P_Mode.Set) and 'TaskSlow' (Slow)", Assert.Single(Find("CTS0102", files)));
        }

        [Fact]
        public void A_base_property_set_through_super_or_bare_runs_in_the_task_of_the_instance()
        {
            var base_ = ("FB_Base.st", Axis.Replace("FB_Axis", "FB_Base").Replace("aBuf[0] := P_Speed;\n", ""));
            foreach (var use in new[] { "SUPER^.P_Speed := 1;", "P_Speed := 1;", "THIS^.P_Speed := 1;" })
            {
                var child = ("FB_Child.st", "FUNCTION_BLOCK FB_Child EXTENDS FB_Base\n// --- implementation ---\n" + use + "\nEND_FUNCTION_BLOCK\n");
                var found = Find("CTS0102", Files("    fb : FB_Child;\n", "fb(aBuf := GVL.aOther);\n", "GVL.nCount := 1;\n", base_, child));
                Assert.Contains("'TaskFast' (FB_Base.P_Speed.Set)", Assert.Single(found));
            }
        }

        [Fact]
        public void A_structure_read_by_a_property_get_is_read_in_the_task_that_reads_the_property()
        {
            var block = ("FB_Show.st", "FUNCTION_BLOCK FB_Show\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\n"
                + "PROPERTY P_Sum : INT\nGET\n// --- implementation ---\nP_Sum := GVL.stPos.x + GVL.stPos.y;\nEND_GET\nEND_PROPERTY\n");
            var files = Files("    fb : FB_Show;\n", "GVL.stPos.x := 1;\nGVL.stPos.y := 2;\n", "n := Fast.fb.P_Sum;\n", ("ST_Pos.st", Position), block);
            files["GVL.st"] = files["GVL.st"].Replace("END_VAR", "    stPos : ST_Pos;\nEND_VAR");
            Assert.Contains("read by 'TaskSlow' (FB_Show.P_Sum.Get)", Assert.Single(Find("CTS0103", files)));
        }

        [Fact]
        public void A_method_variable_of_any_kind_hides_the_program_variable_and_a_var_in_out_is_another_one()
        {
            foreach (var scope in new[] { "VAR_INPUT", "VAR_OUTPUT", "VAR_STAT" })
            {
                var files = Files("    nSpeed : INT;\n", "Count();\n", "Fast.nSpeed := 0;\n");
                files["Fast.st"] += "\n\nMETHOD Count\n" + scope + "\n    nSpeed : INT;\nEND_VAR\n// --- implementation ---\nnSpeed := nSpeed + 1;\nEND_METHOD\n";
                Assert.Empty(Find("CTS0102", files));
            }
            Assert.Empty(Find("CTS0102", Files("    n : INT;\nEND_VAR\nVAR_IN_OUT\n    nSpeed : INT;\n", "nSpeed := nSpeed + 1;\n", "Fast.nSpeed := 0;\n")));
        }

        [Fact]
        public void A_global_named_with_its_list_is_the_global_even_where_the_program_has_a_variable_of_its_name()
        {
            var found = Find("CTS0102", Files("    nCount : INT;\n", "GVL.nCount := 1;\nnCount := 2;\n", "GVL.nCount := 3;\n"));
            Assert.Equal("GVL.nCount", Name(Assert.Single(found)));
            // Named bare, it is the program's own.
            Assert.Empty(Find("CTS0102", Files("    nCount : INT;\n", "nCount := 2;\n", "GVL.nCount := 3;\n")));
        }

        [Fact]
        public void A_program_variable_is_named_in_any_case()
        {
            var found = Find("CTS0102", Files("    nSpeed : INT;\n", "NSPEED := nSpeed + 1;\n", "fast.nspeed := 0;\n"));
            Assert.Equal("Fast.nSpeed", Name(Assert.Single(found)));
        }

        [Fact]
        public void A_program_variable_named_through_this_in_a_method_or_accessor_is_the_program_variable()
        {
            var files = Files("    nSpeed : INT;\n", "Count();\n", "Fast.nSpeed := 0;\n");
            files["Fast.st"] += "\n\nMETHOD Count\n// --- implementation ---\nTHIS^.nSpeed := THIS^.nSpeed + 1;\nEND_METHOD\n";
            Assert.Contains("'TaskFast' (Fast.Count) and 'TaskSlow' (Slow)", Assert.Single(Find("CTS0102", files)));
            // A variable of the method's own does not hide it from THIS^.
            files["Fast.st"] = files["Fast.st"].Replace("METHOD Count\n", "METHOD Count\nVAR\n    nSpeed : INT;\nEND_VAR\n");
            Assert.Equal("Fast.nSpeed", Name(Assert.Single(Find("CTS0102", files))));
            // Written by the program's Set, which the program and another task call.
            files = Files("    nMode : INT;\n", "P_Mode := 1;\n", "Fast.P_Mode := 2;\n");
            files["Fast.st"] += Mode.Replace("nMode := P_Mode;", "THIS^.nMode := P_Mode;");
            Assert.Contains("'TaskFast' (Fast.P_Mode.Set) and 'TaskSlow' (Fast.P_Mode.Set)", Assert.Single(Find("CTS0102", files)));
        }

        [Fact]
        public void A_program_structure_read_through_this_by_a_method_another_task_calls_is_torn()
        {
            var files = Files("    stPos : ST_Pos;\n", "stPos.x := stPos.x + 1;\nstPos.y := stPos.y + 1;\n", "n := Fast.Sum();\n", ("ST_Pos.st", Position));
            files["Fast.st"] += "\n\nMETHOD Sum : INT\n// --- implementation ---\nSum := THIS^.stPos.x + THIS^.stPos.y;\nEND_METHOD\n";
            Assert.Contains("read by 'TaskSlow' (Fast.Sum)", Assert.Single(Find("CTS0103", files)));
        }

        [Fact]
        public void A_program_instance_named_through_this_runs_its_property_and_method_in_the_calling_task()
        {
            const string work = "\n\nMETHOD Work\n// --- implementation ---\nTHIS^.fb.P_Speed := 5;\nEND_METHOD\n";
            var files = Files("    fb : FB_Axis;\n", "fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.Work();\n", ("FB_Axis.st", Axis.Replace("GVL.nCount := P_Speed;\n", "")));
            files["Fast.st"] += work;
            var found = Assert.Single(Find("CTS0102", files));
            Assert.Equal("GVL.aBuf", Name(found));
            Assert.Contains("'TaskSlow' (Fast.Work)", found);
            // Set from two tasks it runs in both, and writes no part of the instance.
            files = Files("    fb : FB_Axis;\n", "Work();\n", "Fast.Work();\n", ("FB_Axis.st", Axis.Replace("aBuf[0] := P_Speed;\n", "")));
            files["Fast.st"] += work;
            Assert.Equal("GVL.nCount", Name(Assert.Single(Find("CTS0102", files))));
            files = Files("    fb : FB_Fill;\n", "fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.Work();\n", ("FB_Fill.st", Fill));
            files["Fast.st"] += work.Replace("THIS^.fb.P_Speed := 5;", "THIS^.fb.Clear();");
            Assert.Contains("'TaskSlow' (Fast.Work)", Assert.Single(Find("CTS0102", files)));
        }

        [Fact]
        public void A_program_variable_copied_to_another_is_no_display_read()
        {
            // The copy keeps the value for the program: a structure read so is still torn.
            var st = ("ST_Pos.st", Position);
            var found = Find("CTS0103", Files("    stPos : ST_Pos;\n    stCopy : ST_Pos;\n", "stPos.x := stPos.x + 1;\nstPos.y := stPos.y + 1;\n", "Fast.stCopy.x := Fast.stPos.x;\nFast.stCopy.y := Fast.stPos.y;\n", st));
            Assert.Equal("Fast.stPos", Name(Assert.Single(found)));
        }
    }
}
