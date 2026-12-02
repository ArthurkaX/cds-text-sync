using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Xunit;

namespace Cts.Agent.Tests
{
    // A method or action called through an instance runs in the task of
    // that call: what it does to the variable a VAR_IN_OUT of the block was
    // given is that task's access, not the task's that calls the instance.
    public class MethodTaskTests
    {
        static List<string> Find(Dictionary<string, string> files, string rule = "CTS0102")
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-method-task-" + Guid.NewGuid().ToString("N"));
            try
            {
                AnalyzeTests.WriteTask(root, "TaskFast", 1, new[] { "Fast" });
                AnalyzeTests.WriteTask(root, "TaskSlow", 2, new[] { "Slow" });
                var active = RuleCatalog.All.Single(each => each.Id == rule);
                var context = new RuleContext(Snapshot.Build(root, files).Built(), new AnalyzeConfig()) { Active = active };
                return active.Check(context).Select(finding => finding.Message).ToList();
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        const string Fill = "FUNCTION_BLOCK FB_Fill\nVAR_IN_OUT\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\n"
            + "METHOD Clear\n// --- implementation ---\naBuf[0] := 0;\nEND_METHOD\n";

        static Dictionary<string, string> Files(string fastVars, string fast, string slow, params (string, string)[] more)
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    aBuf : ARRAY[0..9] OF INT;\n    aOther : ARRAY[0..9] OF INT;\nEND_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\nVAR\n" + fastVars + "END_VAR\n// --- implementation ---\n" + fast,
                ["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\n" + slow,
                ["FB_Fill.st"] = Fill,
            };
            foreach (var (name, text) in more) files[name] = text;
            return files;
        }

        [Fact]
        public void A_method_called_through_an_instance_writes_in_the_task_that_calls_it()
        {
            const string fb = "    fb : FB_Fill;\n";
            var found = Find(Files(fb, "fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.fb.Clear();\n"));
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(found));
            // The task that calls the instance writes nothing the method does.
            Assert.Empty(Find(Files(fb, "fb(aBuf := GVL.aBuf);\n", "GVL.aBuf[0] := 1;\n")));
            Assert.Empty(Find(Files(fb, "fb(aBuf := GVL.aBuf);\n", "GVL.aBuf[0] := 1;\nFast.fb.Clear();\n")));
        }

        [Fact]
        public void An_action_called_through_an_instance_writes_in_the_task_that_calls_it()
        {
            var files = Files("    fb : FB_Fill;\n", "fb(aBuf := GVL.aBuf);\n", "GVL.aBuf[0] := 1;\nFast.fb.Clear();\n",
                ("FB_Fill.st", Fill.Replace("METHOD Clear", "ACTION Clear").Replace("END_METHOD", "END_ACTION")));
            Assert.Empty(Find(files));
            files["Fast.st"] = files["Fast.st"].Replace("fb(aBuf := GVL.aBuf);\n", "fb(aBuf := GVL.aBuf);\nfb.Clear();\n");
            Assert.Single(Find(files));
        }

        [Fact]
        public void Each_instance_reaches_what_it_was_given()
        {
            const string two = "    fbA : FB_Fill;\n    fbB : FB_Fill;\n";
            const string fast = "fbA(aBuf := GVL.aBuf);\nfbB(aBuf := GVL.aOther);\nGVL.aOther[0] := 1;\n";
            Assert.Empty(Find(Files(two, fast, "Fast.fbA.Clear();\n")));
            Assert.StartsWith("'GVL.aOther' is written by 2 tasks", Assert.Single(Find(Files(two, fast, "Fast.fbB.Clear();\n"))));
        }

        [Fact]
        public void Each_inner_instance_of_two_instances_of_a_block_reaches_what_it_was_given()
        {
            var line = ("FB_Line.st", "FUNCTION_BLOCK FB_Line\nVAR\n    fbFill : FB_Fill;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n");
            const string two = "    lineA : FB_Line;\n    lineB : FB_Line;\n";
            const string fast = "lineA.fbFill(aBuf := GVL.aBuf);\nlineB.fbFill(aBuf := GVL.aOther);\nGVL.aOther[0] := 1;\n";
            Assert.Empty(Find(Files(two, fast, "Fast.lineA.fbFill.Clear();\n", line)));
            Assert.StartsWith("'GVL.aOther' is written by 2 tasks", Assert.Single(Find(Files(two, fast, "Fast.lineB.fbFill.Clear();\n", line))));
            Assert.StartsWith("'GVL.aBuf' is written by 2 tasks", Assert.Single(Find(Files(two, fast.Replace("GVL.aOther[0] := 1;", "GVL.aBuf[0] := 1;"), "Fast.lineA.fbFill.Clear();\n", line))));
            // Given by the block's own code, every instance's inner one has it.
            var own = ("FB_Line.st", line.Item2.Replace("// --- implementation ---\n", "// --- implementation ---\nfbFill(aBuf := GVL.aBuf);\n"));
            Assert.StartsWith("'GVL.aBuf' is written by 2 tasks", Assert.Single(Find(Files(two, "lineA();\nlineB();\nGVL.aBuf[0] := 1;\n", "Fast.lineB.fbFill.Clear();\n", own))));
        }

        [Fact]
        public void A_block_that_hands_its_var_in_out_to_an_inner_instance_reaches_it_through_the_inner_method()
        {
            const string line = "FUNCTION_BLOCK FB_Line\nVAR_IN_OUT\n    ioBuf : ARRAY[0..9] OF INT;\nEND_VAR\nVAR\n    fbFill : FB_Fill;\nEND_VAR\n// --- implementation ---\nfbFill(aBuf := ioBuf);\nEND_FUNCTION_BLOCK\n\n"
                + "METHOD Reset\n// --- implementation ---\nfbFill.Clear();\nEND_METHOD\n";
            var files = Files("    line : FB_Line;\n", "line(ioBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.line.Reset();\n", ("FB_Line.st", line));
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(Find(files)));
            files["Slow.st"] = files["Slow.st"].Replace("Fast.line.Reset();", "");
            Assert.Empty(Find(files));
        }

        const string Show = "FUNCTION_BLOCK FB_Show\nVAR_IN_OUT\n    st : ST_Pos;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\n"
            + "METHOD Sum : INT\n// --- implementation ---\nSum := st.x + st.y;\nEND_METHOD\n";

        static readonly (string, string) Position = ("ST_Pos.st", "TYPE ST_Pos :\nSTRUCT\n    x : INT;\n    y : INT;\nEND_STRUCT\nEND_TYPE\n");

        static readonly (string, string) Sums = ("GVL.st", "VAR_GLOBAL\n    stPos : ST_Pos;\n    nSum : INT;\nEND_VAR\n");

        [Fact]
        public void A_variable_handed_through_this_to_a_var_in_out_is_reached_through_it()
        {
            // A program's method binds the instance; another task calls its method.
            const string vars = "    aLocal : ARRAY[0..9] OF INT;\n    fb : FB_Fill;\n";
            const string load = "aLocal[0] := 1;\nLoad();\nEND_PROGRAM\n\nMETHOD Load\n// --- implementation ---\nfb(aBuf := THIS^.aLocal);\nEND_METHOD\n";
            Assert.Contains("'Fast.aLocal' is written by 2 tasks", Assert.Single(Find(Files(vars, load, "Fast.fb.Clear();\n"))));
            Assert.Empty(Find(Files(vars, load, "")));
            // Handed to a method's own VAR_IN_OUT, in the task that calls the method.
            var put = ("FB_Fill.st", Fill + "\n\nMETHOD Put\nVAR_IN_OUT\n    aDst : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\naDst[0] := 0;\nEND_METHOD\n");
            var files = Files(vars, load.Replace("fb(aBuf := THIS^.aLocal);", "fb.Put(aDst := THIS^.aLocal);"), "Fast.Load();\n", put);
            Assert.Contains("'Fast.aLocal' is written by 2 tasks", Assert.Single(Find(files)));
            files["Slow.st"] = files["Slow.st"].Replace("Fast.Load();", "");
            Assert.Empty(Find(files));
            // Read so by another task, a structure the program writes is torn.
            var show = Files("    stPos : ST_Pos;\n    fb : FB_Show;\n", "stPos.x := stPos.x + 1;\nstPos.y := stPos.y + 1;\nBind();\nEND_PROGRAM\n\nMETHOD Bind\n// --- implementation ---\nfb(st := THIS^.stPos);\nEND_METHOD\n",
                "GVL.nSum := Fast.fb.Sum();\n", ("FB_Show.st", Show), Position, Sums);
            Assert.Contains("read by 'TaskSlow'", Assert.Single(Find(show, "CTS0103")));
            show["Slow.st"] = show["Slow.st"].Replace("GVL.nSum := Fast.fb.Sum();", "");
            Assert.Empty(Find(show, "CTS0103"));
        }

        [Fact]
        public void A_block_that_hands_its_var_in_out_on_through_this_reaches_it_through_the_inner_method()
        {
            const string line = "FUNCTION_BLOCK FB_Line\nVAR_IN_OUT\n    ioBuf : ARRAY[0..9] OF INT;\nEND_VAR\nVAR\n    fbFill : FB_Fill;\nEND_VAR\n// --- implementation ---\nfbFill(aBuf := THIS^.ioBuf);\nEND_FUNCTION_BLOCK\n\n"
                + "METHOD Reset\n// --- implementation ---\nfbFill.Clear();\nEND_METHOD\n";
            var files = Files("    line : FB_Line;\n", "line(ioBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.line.Reset();\n", ("FB_Line.st", line));
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(Find(files)));
            files["Slow.st"] = files["Slow.st"].Replace("Fast.line.Reset();", "");
            Assert.Empty(Find(files));
            // Handed to a function, which writes it in the task that runs the block.
            var clear = ("F_Clear.st", "FUNCTION F_Clear : BOOL\nVAR_IN_OUT\n    a : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\na[0] := 0;\nEND_FUNCTION\n");
            files = Files("    line : FB_Line;\n", "line(ioBuf := GVL.aBuf);\n", "GVL.aBuf[0] := 1;\n", ("FB_Line.st", line.Replace("fbFill(aBuf := THIS^.ioBuf);", "F_Clear(a := THIS^.ioBuf);")), clear);
            Assert.Contains("'TaskFast' (Fast) and 'TaskSlow' (Slow)", Assert.Single(Find(files)));
            files["Slow.st"] = files["Slow.st"].Replace("GVL.aBuf[0] := 1;", "");
            Assert.Empty(Find(files));
        }

        [Fact]
        public void A_var_in_out_named_through_this_in_a_method_is_what_the_caller_bound()
        {
            var files = Files("    fb : FB_Fill;\n", "fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.fb.Clear();\n", ("FB_Fill.st", Fill.Replace("aBuf[0] := 0;", "THIS^.aBuf[0] := 0;")));
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(Find(files)));
            files["Slow.st"] = files["Slow.st"].Replace("Fast.fb.Clear();", "");
            Assert.Empty(Find(files));
            // Read so by another task, a structure the caller writes is torn.
            var show = Files("    fb : FB_Show;\n", "fb(st := GVL.stPos);\nGVL.stPos.x := GVL.stPos.x + 1;\nGVL.stPos.y := GVL.stPos.y + 1;\n", "GVL.nSum := Fast.fb.Sum();\n",
                ("FB_Show.st", Show.Replace("Sum := st.x + st.y;", "Sum := THIS^.st.x + THIS^.st.y;")), Position, Sums);
            Assert.Contains("read by 'TaskSlow'", Assert.Single(Find(show, "CTS0103")));
            show["Slow.st"] = show["Slow.st"].Replace("GVL.nSum := Fast.fb.Sum();", "");
            Assert.Empty(Find(show, "CTS0103"));
        }

        [Fact]
        public void A_method_that_declares_its_own_variable_of_the_var_in_outs_name_reaches_the_blocks_through_this()
        {
            // Called through an instance, THIS^.aBuf is the block's; aBuf the method's own.
            var own = Fill.Replace("METHOD Clear\n", "METHOD Clear\nVAR\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n").Replace("aBuf[0] := 0;", "aBuf[0] := 2;\nTHIS^.aBuf[0] := 0;");
            var files = Files("    fb : FB_Fill;\n", "fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.fb.Clear();\n", ("FB_Fill.st", own));
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(Find(files)));
            files["FB_Fill.st"] = own.Replace("THIS^.aBuf[0] := 0;\n", "");
            Assert.Empty(Find(files));
            // Called by the block's own code, in the task that runs the block.
            files = Files("    fb : FB_Fill;\n", "fb(aBuf := GVL.aBuf);\n", "GVL.aBuf[0] := 1;\n", ("FB_Fill.st", own.Replace("// --- implementation ---\nEND_FUNCTION_BLOCK", "// --- implementation ---\nClear();\nEND_FUNCTION_BLOCK")));
            Assert.Contains("'TaskFast' (Fast) and 'TaskSlow' (Slow)", Assert.Single(Find(files)));
            files["FB_Fill.st"] = files["FB_Fill.st"].Replace("THIS^.aBuf[0] := 0;\n", "");
            Assert.Empty(Find(files));
            // Read so by another task, a structure the caller writes is torn.
            var sum = Show.Replace("METHOD Sum : INT\n", "METHOD Sum : INT\nVAR\n    st : ST_Pos;\nEND_VAR\n").Replace("Sum := st.x + st.y;", "Sum := THIS^.st.x + THIS^.st.y;");
            var show = Files("    fb : FB_Show;\n", "fb(st := GVL.stPos);\nGVL.stPos.x := GVL.stPos.x + 1;\nGVL.stPos.y := GVL.stPos.y + 1;\n", "GVL.nSum := Fast.fb.Sum();\n", ("FB_Show.st", sum), Position, Sums);
            Assert.Contains("read by 'TaskSlow'", Assert.Single(Find(show, "CTS0103")));
            show["FB_Show.st"] = sum.Replace("THIS^.st", "st");
            Assert.Empty(Find(show, "CTS0103"));
        }

        [Fact]
        public void A_method_whose_own_var_in_out_has_the_blocks_name_hands_this_on_to_the_block()
        {
            // THIS^.aBuf is what the instance was given, aBuf what the method call hands.
            var put = ("FB_Fill.st", Fill + "\n\nMETHOD Put\nVAR_IN_OUT\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\nTHIS^.aBuf[0] := 0;\nEND_METHOD\n");
            const string fast = "fb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\nGVL.aOther[0] := 1;\n";
            var files = Files("    fb : FB_Fill;\n", fast, "Fast.fb.Put(aBuf := GVL.aOther);\n", put);
            Assert.StartsWith("'GVL.aBuf' is written by 2 tasks", Assert.Single(Find(files)));
            files["FB_Fill.st"] = put.Item2.Replace("THIS^.aBuf[0] := 0;", "aBuf[0] := 0;");
            Assert.StartsWith("'GVL.aOther' is written by 2 tasks", Assert.Single(Find(files)));
            // Read so by another task, a structure the caller writes is torn.
            var sum = Show + "\n\nMETHOD Peek : INT\nVAR_IN_OUT\n    st : ST_Pos;\nEND_VAR\n// --- implementation ---\nPeek := THIS^.st.x + THIS^.st.y;\nEND_METHOD\n";
            var sums = ("GVL.st", "VAR_GLOBAL\n    stPos : ST_Pos;\n    stOther : ST_Pos;\n    nSum : INT;\nEND_VAR\n");
            const string writes = "fb(st := GVL.stPos);\nGVL.stPos.x := GVL.stPos.x + 1;\nGVL.stPos.y := GVL.stPos.y + 1;\nGVL.stOther.x := 1;\nGVL.stOther.y := 1;\n";
            var show = Files("    fb : FB_Show;\n", writes, "GVL.nSum := Fast.fb.Peek(st := GVL.stOther);\n", ("FB_Show.st", sum), Position, sums);
            Assert.Contains("'GVL.stPos'", Assert.Single(Find(show, "CTS0103")));
            show["FB_Show.st"] = sum.Replace("Peek := THIS^.st.x + THIS^.st.y;", "Peek := st.x + st.y;");
            Assert.Contains("'GVL.stOther'", Assert.Single(Find(show, "CTS0103")));
        }

        [Fact]
        public void A_method_that_maps_an_output_to_the_block_var_in_out_through_this_writes_what_the_instance_was_given()
        {
            var flag = ("FB_Out.st", "FUNCTION_BLOCK FB_Out\nVAR_IN_OUT\n    xOut : BOOL;\nEND_VAR\nVAR\n    fbTimer : TON;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\n"
                + "METHOD Update\n// --- implementation ---\nfbTimer(IN := TRUE, PT := T#1S, Q => THIS^.xOut);\nEND_METHOD\n");
            var files = Files("    fb : FB_Out;\n", "fb(xOut := GVL.xFlag);\nGVL.xFlag := NOT GVL.xFlag;\n", "Fast.fb.Update();\n", flag);
            files["GVL.st"] = files["GVL.st"].Replace("END_VAR", "    xFlag : BOOL;\nEND_VAR");
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(Find(files)));
        }

        [Fact]
        public void A_method_of_a_derived_block_writes_what_the_instance_gave_the_var_in_out_it_inherits()
        {
            var child = ("FB_Child.st", "FUNCTION_BLOCK FB_Child EXTENDS FB_Fill\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\nMETHOD Reset\n// --- implementation ---\nTHIS^.aBuf[0] := 0;\nEND_METHOD\n");
            var files = Files("    fbChild : FB_Child;\n", "fbChild(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n", "Fast.fbChild.Reset();\n", child);
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(Find(files)));
            files["FB_Child.st"] = files["FB_Child.st"].Replace("THIS^.aBuf[0] := 0;", "aBuf[0] := 0;");
            Assert.Contains("'TaskSlow' (Slow)", Assert.Single(Find(files)));
        }
    }
}
