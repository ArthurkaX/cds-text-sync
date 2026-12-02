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
        static List<string> Find(Dictionary<string, string> files)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-method-task-" + Guid.NewGuid().ToString("N"));
            try
            {
                AnalyzeTests.WriteTask(root, "TaskFast", 1, new[] { "Fast" });
                AnalyzeTests.WriteTask(root, "TaskSlow", 2, new[] { "Slow" });
                var active = RuleCatalog.All.Single(each => each.Id == "CTS0102");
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
    }
}
