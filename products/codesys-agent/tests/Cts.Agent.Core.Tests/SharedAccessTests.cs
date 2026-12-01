using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Xunit;

namespace Cts.Agent.Tests
{
    // What the task and structure rules count as one task's or one POU's
    // access to a global: which part of it, written or read, and by whom.
    public class SharedAccessTests
    {
        static readonly (string, string[])[] Two = { ("TaskFast", new[] { "Fast" }), ("TaskSlow", new[] { "Slow" }) };

        static List<string> Find(string rule, Dictionary<string, string> files, params (string task, string[] programs)[] tasks)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-shared-" + Guid.NewGuid().ToString("N"));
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

        const string Command = "TYPE ST_Cmd :\nSTRUCT\n    xStart : BOOL;\n    xStop : BOOL;\n    nSpeed : INT;\n    nPosition : INT;\nEND_STRUCT\nEND_TYPE\n";

        [Fact]
        public void An_element_a_field_and_an_output_written_are_writes_and_a_named_argument_is_no_global()
        {
            Assert.Single(Find("CTS0102", Programs("    aBuf : ARRAY[0..9] OF INT;\n", "GVL.aBuf[0] := 1;\n", "GVL.aBuf[x + 1] := 2;\n")));
            var block = ("FB.st", "FUNCTION_BLOCK FB\nVAR_INPUT\n    xEnable : BOOL;\nEND_VAR\nVAR_OUTPUT\n    Q : BOOL;\nEND_VAR\n// --- implementation ---\n");
            Assert.Single(Find("CTS0102", Programs("    xDone : BOOL;\n", "fb(Q => GVL.xDone);\n", "GVL.xDone := FALSE;\n", block)
                .Select(pair => pair.Key == "Fast.st" ? new KeyValuePair<string, string>(pair.Key, pair.Value.Replace("    x : INT;", "    fb : FB;")) : pair).ToDictionary(pair => pair.Key, pair => pair.Value)));
            Assert.Empty(Find("CTS0102", Programs("    xEnable : BOOL;\n", "fb(xEnable := TRUE);\n", "fb(xEnable := FALSE);\n", block)
                .ToDictionary(pair => pair.Key, pair => pair.Value.Replace("    x : INT;", "    fb : FB;"))));
        }

        [Fact]
        public void A_method_sees_its_blocks_variables_and_a_field_of_a_local_is_no_global()
        {
            var files = Programs("    nStep : INT;\n", "a.Run();\n", "a[1].nStep := 2;\np^.nStep := 3;\n",
                ("FB_A.st", "FUNCTION_BLOCK FB_A\nVAR\n    nStep : INT;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\nMETHOD Run\n// --- implementation ---\nnStep := 1;\nEND_METHOD\n"),
                ("ST.st", "TYPE ST :\nSTRUCT\n    nStep : INT;\nEND_STRUCT\nEND_TYPE\n"));
            files["Fast.st"] = files["Fast.st"].Replace("    x : INT;", "    a : FB_A;");
            files["Slow.st"] = files["Slow.st"].Replace("    x : INT;", "    a : ARRAY[0..1] OF ST;\n    p : POINTER TO ST;");
            Assert.Empty(Find("CTS0102", files));
        }

        [Fact]
        public void Tasks_that_write_different_fields_share_nothing_and_bits_of_one_word_are_one_write()
        {
            Assert.Empty(Find("CTS0102", Programs("    stCmd : ST_Cmd;\n", "GVL.stCmd.xStart := TRUE;\n", "GVL.stCmd.xStop := TRUE;\n", ("ST_Cmd.st", Command))));
            var found = Find("CTS0102", Programs("    stCmd : ST_Cmd;\n", "GVL.stCmd := x;\n", "GVL.stCmd.xStop := TRUE;\n", ("ST_Cmd.st", Command)));
            Assert.Single(found);
            Assert.Single(Find("CTS0102", Programs("    wFlags : WORD;\n", "GVL.wFlags.0 := TRUE;\n", "GVL.wFlags.1 := TRUE;\n")));
            var bits = Command.Replace("xStart : BOOL", "xStart : BIT").Replace("xStop : BOOL", "xStop : BIT");
            Assert.Single(Find("CTS0102", Programs("    stCmd : ST_Cmd;\n", "GVL.stCmd.xStart := TRUE;\n", "GVL.stCmd.xStop := TRUE;\n", ("ST_Cmd.st", bits))));
        }

        [Fact]
        public void A_read_tears_only_when_it_takes_several_parts_the_writer_changes_one_by_one()
        {
            // One INT, an element or a field, is read whole.
            Assert.Empty(Find("CTS0103", Programs("    aBuf : ARRAY[0..9] OF INT;\n", "x := GVL.aBuf[0];\n", "GVL.aBuf[0] := 1;\n")));
            Assert.Empty(Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "x := GVL.stCmd.nSpeed;\n", "GVL.stCmd := GVL.stCmd;\n", ("ST_Cmd.st", Command))));
            Assert.Empty(Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "x := GVL.stCmd.nSpeed + GVL.stCmd.nPosition;\n", "GVL.stCmd.nSpeed := 1;\n", ("ST_Cmd.st", Command))));
            var found = Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "x := GVL.stCmd.nSpeed + GVL.stCmd.nPosition;\n", "GVL.stCmd.nSpeed := 1;\nGVL.stCmd.nPosition := 2;\n", ("ST_Cmd.st", Command)));
            Assert.Equal("'GVL.stCmd' is a structure written by task 'TaskSlow' (Slow) and read by 'TaskFast' (Fast); a read that overlaps the write sees part old and part new values", Assert.Single(found));
        }

        [Fact]
        public void An_instance_counts_its_calls_not_a_comment_and_not_a_block_without_variables()
        {
            const string axis = "FUNCTION_BLOCK FB_Axis\nVAR_OUTPUT\n    xDone : BOOL;\nEND_VAR\n// --- implementation ---\n";
            Assert.Empty(Find("CTS0104", Programs("    fbAxis : FB_Axis;\n", "GVL.fbAxis();\n", "IF GVL.fbAxis.xDone (* ready *) THEN x := 1; END_IF\n", ("FB_Axis.st", axis))));
            Assert.Single(Find("CTS0104", Programs("    fbAxis : FB_Axis;\n", "GVL.fbAxis();\n", "GVL.fbAxis ();\n", ("FB_Axis.st", axis))));
            const string log = "FUNCTION_BLOCK FB_Log\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\nMETHOD Write\nVAR_INPUT\n    s : STRING;\nEND_VAR\n// --- implementation ---\nEND_METHOD\n";
            Assert.Empty(Find("CTS0104", Programs("    fbLog : FB_Log;\n", "GVL.fbLog.Write('a');\n", "GVL.fbLog.Write('b');\n", ("FB_Log.st", log))));
            // A library's block the project does not declare, and a long timer.
            Assert.Single(Find("CTS0104", Programs("    client : NBS.TCP_Client;\n", "GVL.client();\n", "GVL.client();\n")));
            Assert.Single(Find("CTS0104", Programs("    tWait : LTON;\n", "GVL.tWait(IN := TRUE);\n", "GVL.tWait(IN := FALSE);\n")));
        }

        [Fact]
        public void A_program_two_tasks_run_is_its_own_hazard_not_each_instance_it_calls()
        {
            var files = Programs("    fbAxis : FB_Axis;\n", "", "", ("FB_Axis.st", "FUNCTION_BLOCK FB_Axis\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\n"),
                ("Shared.st", "PROGRAM Shared\n// --- implementation ---\nGVL.fbAxis();\n"));
            var found = Find("CTS0104", files, ("TaskFast", new[] { "Shared" }), ("TaskSlow", new[] { "Shared" }));
            Assert.StartsWith("PROGRAM 'Shared' runs in 2 tasks", Assert.Single(found));
        }

        [Fact]
        public void Writers_of_different_fields_count_apart_and_the_finding_names_the_part()
        {
            var files = new Dictionary<string, string> { ["GVL.st"] = "VAR_GLOBAL\n    stCmd : ST_Cmd;\nEND_VAR\n", ["ST_Cmd.st"] = Command };
            var fields = new[] { "xStart", "xStop", "nSpeed", "nPosition" };
            for (var i = 0; i < 4; i++) files["F_" + i + ".st"] = "FUNCTION F_" + i + " : BOOL\n// --- implementation ---\nGVL.stCmd." + fields[i] + " := 0;\n";
            Assert.Empty(Find("CTS0106", files));
            // F_0 assigns all of it, the others one field.
            files["F_0.st"] = "FUNCTION F_0 : BOOL\n// --- implementation ---\nGVL.stCmd := GVL.stCmd;\n";
            for (var i = 1; i < 4; i++) files["F_" + i + ".st"] = "FUNCTION F_" + i + " : BOOL\n// --- implementation ---\nGVL.stCmd.nSpeed := " + i + ";\n";
            Assert.StartsWith("'GVL.stCmd.nSpeed' is assigned by 4 POUs: 'F_0', 'F_1', 'F_2' and 'F_3'", Assert.Single(Find("CTS0106", files)));
        }

        [Fact]
        public void Two_numbered_elements_are_apart_and_an_address_handed_on_is_no_write()
        {
            // ADR is a copy's source as often as its target.
            Assert.Empty(Find("CTS0102", Programs("    aBuf : ARRAY[0..9] OF INT;\n", "MEMCPY(ADR(x), ADR(GVL.aBuf), SIZEOF(x));\n", "GVL.aBuf[1] := 1;\n")));
            Assert.Single(Find("CTS0102", Programs("    aBuf : ARRAY[0..9] OF INT;\n", "GVL.aBuf[f(a[1])] := 1;\n", "GVL.aBuf[1] := 2;\n")));
            Assert.Empty(Find("CTS0102", Programs("    aBuf : ARRAY[0..9] OF INT;\n", "GVL.aBuf[1] := 1;\n", "GVL.aBuf[ 2 ] := 2;\n")));
            Assert.Single(Find("CTS0102", Programs("    aBuf : ARRAY[0..9] OF INT;\n", "GVL.aBuf[1] := 1;\n", "GVL.aBuf[x] := 2;\n")));
        }

        [Fact]
        public void A_function_both_tasks_run_makes_only_the_other_task_a_reader()
        {
            var files = Programs("    stCmd : ST_Cmd;\n", "GVL.stCmd.nSpeed := 1;\nGVL.stCmd.nPosition := 2;\nx := F();\n", "x := F();\n", ("ST_Cmd.st", Command),
                ("F.st", "FUNCTION F : INT\n// --- implementation ---\nF := GVL.stCmd.nSpeed + GVL.stCmd.nPosition;\n"));
            Assert.StartsWith("'GVL.stCmd' is a structure written by task 'TaskFast' (Fast) and read by 'TaskSlow' (F)", Assert.Single(Find("CTS0103", files)));
        }

        [Fact]
        public void Each_bit_element_and_field_has_its_own_writers_and_a_part_counts_only_what_holds_it()
        {
            var bits = Command.Replace(": BOOL", ": BIT").Replace(": INT", ": BIT");
            var files = new Dictionary<string, string> { ["GVL.st"] = "VAR_GLOBAL\n    stCmd : ST_Cmd;\n    aCmd : ARRAY[1..9] OF ST_Cmd;\nEND_VAR\n", ["ST_Cmd.st"] = bits };
            var fields = new[] { "xStart", "xStop", "nSpeed", "nPosition" };
            for (var i = 0; i < 4; i++) files["F_" + i + ".st"] = "FUNCTION F_" + i + " : BOOL\n// --- implementation ---\nGVL.stCmd." + fields[i] + " := TRUE;\nGVL.aCmd[" + (i + 1) + "].xStart := TRUE;\n";
            Assert.Empty(Find("CTS0106", files));
            // One writes an element whole, three a field each: at most two on any part.
            files["ST_Cmd.st"] = Command;
            files["F_0.st"] = "FUNCTION F_0 : BOOL\n// --- implementation ---\nGVL.aCmd[x] := GVL.stCmd;\n";
            for (var i = 1; i < 4; i++) files["F_" + i + ".st"] = "FUNCTION F_" + i + " : BOOL\n// --- implementation ---\nGVL.aCmd[x]." + fields[i] + " := 0;\n";
            Assert.Empty(Find("CTS0106", files));
        }

        [Fact]
        public void An_accessor_is_named_with_its_block_and_property()
        {
            var snapshot = Snapshot.Build(".", new Dictionary<string, string>
            {
                ["FB_Log.st"] = "FUNCTION_BLOCK FB_Log\nVAR\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\nPROPERTY P_Count : INT\nGET\n// --- implementation ---\nP_Count := 1;\nEND_GET\nEND_PROPERTY\n",
            });
            Assert.Contains(snapshot.Units, unit => unit.Display() == "FB_Log.P_Count.Get");
        }

        [Fact]
        public void A_folder_uses_what_its_types_extend_implement_hold_and_return()
        {
            var files = new Dictionary<string, string>
            {
                ["Base/FB_Base.st"] = "FUNCTION_BLOCK FB_Base\n// --- implementation ---\n",
                ["Base/I_Run.st"] = "INTERFACE I_Run\n",
                ["Base/ST_Point.st"] = "TYPE ST_Point :\nSTRUCT\n    x : INT;\nEND_STRUCT\nEND_TYPE\n",
                ["Use/FB_Use.st"] = "FUNCTION_BLOCK FB_Use EXTENDS FB_Base IMPLEMENTS I_Run\n// --- implementation ---\n",
                ["Use/ST_Path.st"] = "TYPE ST_Path :\nSTRUCT\n    aPoints : ARRAY[0..9] OF ST_Point;\nEND_STRUCT\nEND_TYPE\n",
                ["Use/F_Origin.st"] = "FUNCTION F_Origin : ST_Point\n// --- implementation ---\n",
            };
            var snapshot = Snapshot.Build(".", files).Built();
            var graph = new ExecutionGraph(snapshot);
            var structure = new ProjectStructure(snapshot, graph, new GlobalAccessIndex(snapshot, graph), new List<PlcTask>());
            var used = structure.References().Select(reference => reference.From.QualifiedName + " " + reference.Name).OrderBy(each => each, StringComparer.Ordinal).ToList();
            Assert.Equal(new[] { "FB_Use FB_Base", "FB_Use I_Run", "F_Origin ST_Point", "ST_Path ST_Point" }, used);
        }
    }
}
