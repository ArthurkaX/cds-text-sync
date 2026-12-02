using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Xunit;

namespace Cts.Agent.Tests
{
    // What the task rules see of a global: through a VAR_IN_OUT, in a UNION,
    // by the constants stored, by the parts one POU takes together, and
    // through a program's own instances.
    public class ConcurrencyAccessTests
    {
        static readonly (string, string[])[] Two = { ("TaskFast", new[] { "Fast" }), ("TaskSlow", new[] { "Slow" }) };

        static List<string> Find(string rule, Dictionary<string, string> files, params (string task, string[] programs)[] tasks) =>
            Find(rule, files, (tasks.Length > 0 ? tasks : Two).Select(each => (each.Item1, each.Item2, "Application")).ToArray());

        static List<string> Find(string rule, Dictionary<string, string> files, (string task, string[] programs, string application)[] tasks)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-concurrency-" + Guid.NewGuid().ToString("N"));
            try
            {
                var priority = 1;
                foreach (var (task, programs, application) in tasks) AnalyzeTests.WriteTask(root, task, priority++, programs, application);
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

        // A function with a VAR_IN_OUT io of type ST_Cmd and the body given.
        static (string, string) InOut(string name, string body, string type = "ST_Cmd") =>
            (name + ".st", "FUNCTION " + name + " : BOOL\nVAR_IN_OUT\n    io : " + type + ";\nEND_VAR\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\n" + body);

        [Fact]
        public void A_variable_handed_to_a_var_in_out_is_what_the_callee_does_with_it()
        {
            // Untouched: the callee only queues a request.
            var queue = InOut("F_Queue", "n := n + 1;\n");
            Assert.Empty(Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "F_Queue(io := GVL.stCmd);\n", "GVL.stCmd.nSpeed := 1;\nGVL.stCmd.nPosition := 2;\n", ("ST_Cmd.st", Command), queue)));
            // Written: two tasks write it.
            var set = InOut("F_Set", "io.nSpeed := 5;\n");
            Assert.Single(Find("CTS0102", Programs("    stCmd : ST_Cmd;\n", "F_Set(io := GVL.stCmd);\n", "GVL.stCmd.nSpeed := 1;\n", ("ST_Cmd.st", Command), set)));
            Assert.Empty(Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "F_Set(io := GVL.stCmd);\n", "GVL.stCmd.nSpeed := 1;\n", ("ST_Cmd.st", Command), set)));
            // Read: the callee takes two fields the other task writes.
            var sum = InOut("F_Sum", "n := io.nSpeed + io.nPosition;\n");
            Assert.Single(Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "F_Sum(GVL.stCmd);\n", "GVL.stCmd.nSpeed := 1;\nGVL.stCmd.nPosition := 2;\n", ("ST_Cmd.st", Command), sum)));
        }

        [Fact]
        public void A_part_handed_on_keeps_its_path_through_the_callees_it_reaches()
        {
            var files = Programs("    aCmd : ARRAY[1..9] OF ST_Cmd;\n", "F_Outer(io := GVL.aCmd[2]);\n", "GVL.aCmd[3].nSpeed := 1;\n", ("ST_Cmd.st", Command),
                InOut("F_Outer", "F_Set(io := io);\n"), InOut("F_Set", "io.nSpeed := 5;\n"));
            Assert.Empty(Find("CTS0102", files));
            files["Slow.st"] = files["Slow.st"].Replace("GVL.aCmd[3].nSpeed", "GVL.aCmd[2].nPosition");
            Assert.Empty(Find("CTS0102", files));
            files["Slow.st"] = files["Slow.st"].Replace("GVL.aCmd[2].nPosition", "GVL.aCmd[2].nSpeed");
            Assert.Single(Find("CTS0102", files));
        }

        [Fact]
        public void A_block_and_the_methods_its_body_calls_write_what_a_var_in_out_of_the_block_holds()
        {
            const string block = "FUNCTION_BLOCK FB_Fill\nVAR_IN_OUT\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\nClear();\nEND_FUNCTION_BLOCK\n\nMETHOD Clear\n// --- implementation ---\naBuf[0] := 0;\nEND_METHOD\n";
            var files = Programs("    aBuf : ARRAY[0..9] OF INT;\n", "fb(aBuf := GVL.aBuf);\n", "GVL.aBuf[0] := 1;\n", ("FB_Fill.st", block));
            files["Fast.st"] = files["Fast.st"].Replace("    x : INT;", "    fb : FB_Fill;");
            Assert.Single(Find("CTS0102", files));
        }

        [Fact]
        public void A_write_through_a_var_in_out_counts_for_the_pou_that_hands_the_variable_on()
        {
            var files = new Dictionary<string, string> { ["GVL.st"] = "VAR_GLOBAL\n    stCmd : ST_Cmd;\nEND_VAR\n", ["ST_Cmd.st"] = Command };
            (string, string) set = InOut("F_Set", "io.nSpeed := 5;\n");
            files[set.Item1] = set.Item2;
            for (var i = 0; i < 4; i++) files["P_" + i + ".st"] = "FUNCTION P_" + i + " : BOOL\n// --- implementation ---\nF_Set(io := GVL.stCmd);\n";
            Assert.StartsWith("'GVL.stCmd.nSpeed' is assigned by 4 POUs: 'P_0', 'P_1', 'P_2' and 'P_3'", Assert.Single(Find("CTS0106", files)));
        }
    
        [Fact]
        public void Writes_of_numbered_elements_count_apart_and_a_write_of_any_element_counts_for_each()
        {
            var files = new Dictionary<string, string> { ["GVL.st"] = "VAR_GLOBAL\n    aSpeed : ARRAY[0..5] OF INT;\nEND_VAR\n" };
            for (var i = 1; i <= 3; i++) files["P_" + i + ".st"] = "PROGRAM P_" + i + "\n// --- implementation ---\nGVL.aSpeed[" + i + "] := " + i + ";\n";
            files["P_4.st"] = "PROGRAM P_4\nVAR\n    i : INT;\nEND_VAR\n// --- implementation ---\nGVL.aSpeed[i] := 4;\n";
            Assert.Empty(Find("CTS0106", files));
            files["P_5.st"] = "PROGRAM P_5\nVAR\n    i : INT;\nEND_VAR\n// --- implementation ---\nGVL.aSpeed[i + 1] := 5;\n";
            files["P_6.st"] = "PROGRAM P_6\nVAR\n    i : INT;\nEND_VAR\n// --- implementation ---\nGVL.aSpeed := GVL.aSpeed;\n";
            Assert.StartsWith("'GVL.aSpeed[1]' is assigned by 4 POUs: 'P_1', 'P_4', 'P_5' and 'P_6'", Assert.Single(Find("CTS0106", files)));
            // Any element of one index meets any of the other.
            var grid = Programs("    aGrid : ARRAY[0..2] OF ARRAY[0..2] OF INT;\n", "GVL.aGrid[1][x] := 1;\n", "GVL.aGrid[x][2] := 2;\n");
            Assert.Single(Find("CTS0102", grid));
        }

        [Fact]
        public void A_program_two_tasks_run_is_neither_a_double_write_nor_a_torn_read_of_its_own()
        {
            var files = Programs("    stCmd : ST_Cmd;\n", "GVL.stCmd.nSpeed := 10;\nGVL.stCmd.nPosition := 250;\nx := GVL.stCmd.nSpeed * GVL.stCmd.nPosition;\n", "", ("ST_Cmd.st", Command));
            (string, string[])[] both = { ("TaskFast", new[] { "Fast" }), ("TaskSlow", new[] { "Fast" }) };
            Assert.Empty(Find("CTS0102", files, both));
            Assert.Empty(Find("CTS0103", files, both));
            Assert.Single(Find("CTS0104", files, both));
        }

        [Fact]
        public void Bits_of_a_word_are_no_torn_read()
        {
            Assert.Empty(Find("CTS0103", Programs("    wStatus : WORD;\n", "x := BOOL_TO_INT(GVL.wStatus.0) + BOOL_TO_INT(GVL.wStatus.1);\n", "GVL.wStatus.0 := TRUE;\nGVL.wStatus.1 := TRUE;\n")));
        }

        const string Data = "TYPE U_Data :\nUNION\n    rVal : LREAL;\n    aBytes : ARRAY[0..7] OF BYTE;\nEND_UNION\nEND_TYPE\n";

        [Fact]
        public void Members_of_a_union_are_one_part()
        {
            Assert.Single(Find("CTS0102", Programs("    uData : U_Data;\n", "GVL.uData.rVal := 1.0;\n", "GVL.uData.aBytes[0] := 2;\n", ("U_Data.st", Data))));
            // Members of a union read together are one part, written in one.
            Assert.Empty(Find("CTS0103", Programs("    uData : U_Data;\n", "x := GVL.uData.aBytes[0] + GVL.uData.aBytes[1];\n", "GVL.uData.rVal := 1.0;\n", ("U_Data.st", Data))));
            // A member copied whole is a whole copy.
            Assert.Single(Find("CTS0103", Programs("    uData : U_Data;\n", "F_Bytes(GVL.uData.aBytes);\n", "GVL.uData := GVL.uData;\n", ("U_Data.st", Data),
                ("F_Bytes.st", "FUNCTION F_Bytes : BOOL\nVAR_INPUT\n    a : ARRAY[0..7] OF BYTE;\nEND_VAR\n// --- implementation ---\n"))));
            // A POU that owns one bit of a word laid over bits owns it alone.
            const string flags = "TYPE U_Flags :\nUNION\n    wAll : WORD;\n    stBits : ST_Bits;\nEND_UNION\nEND_TYPE\n";
            var files = new Dictionary<string, string> { ["GVL.st"] = "VAR_GLOBAL\n    uError : U_Flags;\nEND_VAR\n", ["U_Flags.st"] = flags,
                ["ST_Bits.st"] = "TYPE ST_Bits :\nSTRUCT\n    x0 : BIT;\n    x1 : BIT;\n    x2 : BIT;\n    x3 : BIT;\nEND_STRUCT\nEND_TYPE\n" };
            for (var i = 0; i < 4; i++) files["P_" + i + ".st"] = "PROGRAM P_" + i + "\n// --- implementation ---\nGVL.uError.stBits.x" + i + " := TRUE;\n";
            Assert.Empty(Find("CTS0106", files));
        }

        [Fact]
        public void Each_application_has_its_own_task_hazards()
        {
            var files = Programs("    stCmd : ST_Cmd;\n", "GVL.stCmd.nSpeed := 1;\n", "GVL.stCmd.nSpeed := 2;\n", ("ST_Cmd.st", Command),
                ("Write.st", "PROGRAM Write\n// --- implementation ---\nGVL.stCmd.nSpeed := 3;\nGVL.stCmd.nPosition := 4;\n"),
                ("Read.st", "PROGRAM Read\nVAR\n    x : INT;\nEND_VAR\n// --- implementation ---\nx := GVL.stCmd.nSpeed + GVL.stCmd.nPosition;\n"));
            (string, string[], string)[] tasks = { ("TaskFast", new[] { "Fast" }, "App1"), ("TaskSlow", new[] { "Slow" }, "App1"), ("TaskWrite", new[] { "Write" }, "App2"), ("TaskRead", new[] { "Read" }, "App2") };
            Assert.Single(Find("CTS0102", files, tasks));
            Assert.Single(Find("CTS0103", files, tasks));
        }

        [Fact]
        public void Numbered_elements_of_several_dimensions_or_below_zero_are_apart()
        {
            Assert.Empty(Find("CTS0102", Programs("    aGrid : ARRAY[0..2, 0..2] OF INT;\n", "GVL.aGrid[0, 1] := 1;\n", "GVL.aGrid[0,2] := 2;\n")));
            Assert.Single(Find("CTS0102", Programs("    aGrid : ARRAY[0..2, 0..2] OF INT;\n", "GVL.aGrid[0, 1] := 1;\n", "GVL.aGrid[0,1] := 2;\n")));
            Assert.Single(Find("CTS0102", Programs("    aGrid : ARRAY[0..2, 0..2] OF INT;\n", "GVL.aGrid[x, 1] := 1;\n", "GVL.aGrid[0, 2] := 2;\n")));
            Assert.Empty(Find("CTS0102", Programs("    aOffset : ARRAY[-2..2] OF INT;\n", "GVL.aOffset[-1] := 1;\n", "GVL.aOffset[1] := 2;\n")));
        }

        [Fact]
        public void A_read_tears_where_one_piece_of_code_reads_several_parts_another_writes_together()
        {
            (string, string) Function(string name, string body) => (name + ".st", "FUNCTION " + name + " : BOOL\nVAR_INPUT\n    st : ST_Cmd;\nEND_VAR\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\n" + body);
            var type = ("ST_Cmd.st", Command);
            // Written together, read together.
            Assert.Single(Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "x := GVL.stCmd.nSpeed * GVL.stCmd.nPosition;\n", "GVL.stCmd.nSpeed := 1;\nGVL.stCmd.nPosition := 2;\n", type)));
            // Flags set by different code: each is written whole.
            Assert.Empty(Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "x := GVL.stCmd.nSpeed * GVL.stCmd.nPosition;\n", "F_Speed(0);\nF_Position(0);\n", type,
                Function("F_Speed", "GVL.stCmd.nSpeed := 1;\n"), Function("F_Position", "GVL.stCmd.nPosition := 2;\n"))));
            // Written together, each read by its own code.
            Assert.Empty(Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "F_Speed(0);\nF_Position(0);\n", "GVL.stCmd.nSpeed := 1;\nGVL.stCmd.nPosition := 2;\n", type,
                Function("F_Speed", "n := GVL.stCmd.nSpeed;\n"), Function("F_Position", "n := GVL.stCmd.nPosition;\n"))));
            // Two parts in common, not just two parts each.
            Assert.Empty(Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "x := GVL.stCmd.nSpeed * GVL.stCmd.nPosition;\n", "GVL.stCmd.nSpeed := 1;\nGVL.stCmd.xStart := TRUE;\n", type)));
            // The whole structure copied takes in all fields written
            // together; one field written alone is seen whole.
            Assert.Single(Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "F_Show(GVL.stCmd);\n", "GVL.stCmd.nSpeed := 1;\nGVL.stCmd.nPosition := 2;\n", type, Function("F_Show", "n := st.nSpeed;\n"))));
            Assert.Empty(Find("CTS0103", Programs("    stCmd : ST_Cmd;\n", "F_Show(GVL.stCmd);\n", "GVL.stCmd.nSpeed := 1;\n", type, Function("F_Show", "n := st.nSpeed;\n"))));
            // A whole copy against a whole copy.
            Assert.Single(Find("CTS0103", Programs("    sName : STRING;\n", "F_Name(GVL.sName);\n", "GVL.sName := 'B';\n", ("F_Name.st", "FUNCTION F_Name : BOOL\nVAR_INPUT\n    s : STRING;\nEND_VAR\n// --- implementation ---\n"))));
        }

        [Fact]
        public void A_block_instance_of_a_program_called_from_another_task_is_shared()
        {
            const string axis = "FUNCTION_BLOCK FB_Axis\nVAR\n    nStep : INT;\nEND_VAR\n// --- implementation ---\nnStep := nStep + 1;\nEND_FUNCTION_BLOCK\n\nMETHOD Stop\n// --- implementation ---\nnStep := 0;\nEND_METHOD\n";
            var files = new Dictionary<string, string>
            {
                ["FB_Axis.st"] = axis,
                ["Fast.st"] = "PROGRAM Fast\nVAR\n    fbAxis : FB_Axis;\n    nCount : INT;\nEND_VAR\n// --- implementation ---\nfbAxis();\n",
                ["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nFast.fbAxis.Stop();\n",
            };
            Assert.Equal("instance 'Fast.fbAxis' is called by 2 tasks: 'TaskFast' (Fast) and 'TaskSlow' (Slow); its state is one set both change, and one can interrupt the other mid-call",
                Assert.Single(Find("CTS0104", files)));
            // An action of the program calls it by its bare name too.
            files["Fast.st"] = files["Fast.st"].Replace("fbAxis();\n", "Run();\nEND_PROGRAM\n\nACTION Run\n// --- implementation ---\nfbAxis(  );\nEND_ACTION\n");
            Assert.Contains("'TaskFast' (Fast.Run)", Assert.Single(Find("CTS0104", files)));
            // Called from the program's own task alone, or a variable read.
            files["Slow.st"] = "PROGRAM Slow\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\nn := Fast.nCount;\nIF Fast.fbAxis.nStep > 0 THEN n := 1; END_IF;\n";
            Assert.Empty(Find("CTS0104", files));
            // One program two tasks run is the program's finding alone.
            files["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\n";
            Assert.StartsWith("PROGRAM 'Fast' runs in 2 tasks", Assert.Single(Find("CTS0104", files, ("TaskFast", new[] { "Fast" }), ("TaskSlow", new[] { "Fast" }))));
        }

        [Fact]
        public void Tasks_that_store_one_literal_write_nothing_the_other_could_lose()
        {
            Assert.Empty(Find("CTS0102", Programs("    xCall : BOOL;\n", "GVL.xCall := FALSE;\n", "IF x > 0 THEN\n    GVL.xCall:=false ;\nEND_IF;\n")));
            Assert.Empty(Find("CTS0102", Programs("    nMode : INT;\n", "GVL.nMode := 16#0F;\n", "GVL.nMode := 16#0f;\n")));
            // TRUE against FALSE: which comes last decides.
            Assert.Single(Find("CTS0102", Programs("    xCall : BOOL;\n", "GVL.xCall := FALSE;\n", "GVL.xCall := TRUE;\n")));
            // Bits of one word: each write changes the word's value.
            Assert.Single(Find("CTS0102", Programs("    wFlags : WORD;\n", "GVL.wFlags.0 := TRUE;\n", "GVL.wFlags.1 := TRUE;\n")));
            // One task counts, the other resets: an increment is lost.
            Assert.Single(Find("CTS0102", Programs("    nCount : INT;\n", "GVL.nCount := GVL.nCount + 1;\n", "GVL.nCount := 0;\n")));
            // A constant name or an expression is no literal.
            Assert.Single(Find("CTS0102", Programs("    nCount : INT;\n", "GVL.nCount := 0 + 0;\n", "GVL.nCount := 0;\n")));
            // A literal stored through a VAR_IN_OUT counts as one.
            Assert.Empty(Find("CTS0102", Programs("    stCmd : ST_Cmd;\n", "F_Clear(io := GVL.stCmd);\n", "GVL.stCmd.xStart := FALSE;\n", ("ST_Cmd.st", Command), InOut("F_Clear", "io.xStart := FALSE;\n"))));
        }
    }
}
