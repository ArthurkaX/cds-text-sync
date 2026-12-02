using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Xunit;

namespace Cts.Agent.Tests
{
    // Writes of a global by two tasks that CTS0102 lets pass: a flag one
    // task sets and the other clears, and a write made once at start-up.
    public class HandshakeInitTests
    {
        static List<string> Find(string rule, Dictionary<string, string> files)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-handshake-" + Guid.NewGuid().ToString("N"));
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

        // Fast and Slow with the variables and bodies given, and more files.
        static Dictionary<string, string> Programs(string gvl, string fast, string slow, string slowVars = "", params (string, string)[] more)
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n" + gvl + "END_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\nVAR\n    x : INT;\nEND_VAR\n// --- implementation ---\n" + fast,
                ["Slow.st"] = "PROGRAM Slow\nVAR\n    x : INT;\n" + slowVars + "END_VAR\n// --- implementation ---\n" + slow,
            };
            foreach (var (name, text) in more) files[name] = text;
            return files;
        }

        const string Flag = "    xCall : BOOL;\n";
        const string Clear = "IF GVL.xCall THEN\n    x := 1;\n    GVL.xCall := FALSE;\nEND_IF\n";
        const string Set = "IF x > 0 THEN\n    GVL.xCall := TRUE;\nEND_IF\n";
        const string Command = "TYPE ST_Cmd :\nSTRUCT\n    xStart : BOOL;\n    nSpeed : INT;\nEND_STRUCT\nEND_TYPE\n";

        static (string, string) InOut(string name, string body) =>
            (name + ".st", "FUNCTION " + name + " : BOOL\nVAR_IN_OUT\n    io : ST_Cmd;\nEND_VAR\n// --- implementation ---\n" + body);

        [Fact]
        public void A_flag_one_task_sets_and_the_other_clears_under_a_condition_is_a_handshake()
        {
            Assert.Empty(Find("CTS0102", Programs(Flag, Clear, Set)));
            Assert.Empty(Find("CTS0102", Programs(Flag, Clear.Replace("FALSE", "0"), Set.Replace("TRUE", "1"))));
            // The clear stored through a VAR_IN_OUT.
            Assert.Empty(Find("CTS0102", Programs("    stCmd : ST_Cmd;\n", "F_Serve(io := GVL.stCmd);\n", "IF x > 0 THEN\n    GVL.stCmd.xStart := TRUE;\nEND_IF\n", "",
                ("ST_Cmd.st", Command), InOut("F_Serve", "IF io.xStart THEN\n    io.xStart := FALSE;\nEND_IF\n"))));
        }

        [Fact]
        public void A_number_a_computed_value_a_task_storing_both_values_or_a_clear_on_every_cycle_is_no_handshake()
        {
            // A number can carry what a flag cannot: a lost value is lost data.
            Assert.Single(Find("CTS0102", Programs("    nCall : INT;\n", "IF GVL.nCall <> 0 THEN\n    GVL.nCall := 0;\nEND_IF\n", "IF x > 0 THEN\n    GVL.nCall := 5;\nEND_IF\n")));
            Assert.Single(Find("CTS0102", Programs(Flag, Clear, "IF x > 0 THEN\n    GVL.xCall := x > 1;\nEND_IF\n")));
            // Slow owns the flag and stores both values: Fast's clear fights it.
            Assert.Single(Find("CTS0102", Programs(Flag, Clear, "IF x > 0 THEN\n    GVL.xCall := TRUE;\nELSE\n    GVL.xCall := FALSE;\nEND_IF\n")));
            // A clear on every cycle loses a set that lands after the test.
            Assert.Single(Find("CTS0102", Programs(Flag, "IF GVL.xCall THEN\n    x := 1;\nEND_IF\nGVL.xCall := FALSE;\n", Set)));
            Assert.Single(Find("CTS0102", Programs("    stCmd : ST_Cmd;\n", "F_Serve(io := GVL.stCmd);\n", "IF x > 0 THEN\n    GVL.stCmd.xStart := TRUE;\nEND_IF\n", "",
                ("ST_Cmd.st", Command), InOut("F_Serve", "io.xStart := FALSE;\n"))));
        }

        [Fact]
        public void A_counter_one_task_counts_and_the_other_resets_stays_reported()
        {
            Assert.Single(Find("CTS0102", Programs("    nCount : INT;\n", "GVL.nCount := GVL.nCount + 1;\n", "IF x > 0 THEN\n    GVL.nCount := 0;\nEND_IF\n")));
        }

        const string Mode = "    nMode : INT;\n";
        const string Run = "GVL.nMode := x;\n";

        [Fact]
        public void A_write_under_a_latch_set_once_is_no_writer()
        {
            Assert.Empty(Find("CTS0102", Programs(Mode, Run, "IF NOT xInit THEN\n    GVL.nMode := 1;\n    xInit := TRUE;\nEND_IF\n", "    xInit : BOOL;\n")));
            Assert.Empty(Find("CTS0102", Programs(Mode, Run, "IF xDone = FALSE AND x > 0 THEN\n    GVL.nMode := 1;\n    xDone := TRUE;\nEND_IF\n", "    xDone : BOOL;\n")));
            Assert.Empty(Find("CTS0102", Programs(Mode, Run, "IF xFirst THEN\n    xFirst := FALSE;\n    GVL.nMode := 1;\nEND_IF\n", "    xFirst : BOOL := TRUE;\n")));
            // Each instance of a block runs its arm once.
            var block = ("FB_Start.st", "FUNCTION_BLOCK FB_Start\nVAR\n    xInit : BOOL;\nEND_VAR\n// --- implementation ---\nIF NOT xInit THEN\n    GVL.nMode := 1;\n    xInit := TRUE;\nEND_IF\n");
            Assert.Empty(Find("CTS0102", Programs(Mode, Run, "fbStart();\n", "    fbStart : FB_Start;\n", block)));
        }

        [Fact]
        public void A_latch_that_can_run_its_arm_again_keeps_the_write()
        {
            const string Once = "IF NOT xInit THEN\n    GVL.nMode := 1;\n    xInit := TRUE;\nEND_IF\n";
            // Set back by its program, or set by another program.
            Assert.Single(Find("CTS0102", Programs(Mode, Run, Once + "IF x > 5 THEN\n    xInit := FALSE;\nEND_IF\n", "    xInit : BOOL;\n")));
            // The latch itself is then written by both tasks too.
            Assert.Equal(new[] { "GVL.nMode", "Slow.xInit" }, Find("CTS0102", Programs(Mode, Run + "Slow.xInit := FALSE;\n", Once, "    xInit : BOOL;\n")).Select(message => message.Split('\'')[1]));
            // Not set on every way through the arm, or one of an OR.
            Assert.Single(Find("CTS0102", Programs(Mode, Run, "IF NOT xInit THEN\n    GVL.nMode := 1;\n    IF x > 0 THEN\n        xInit := TRUE;\n    END_IF\nEND_IF\n", "    xInit : BOOL;\n")));
            Assert.Single(Find("CTS0102", Programs(Mode, Run, Once.Replace("NOT xInit", "NOT xInit OR x > 0"), "    xInit : BOOL;\n")));
            // A trigger set from outside the code runs the arm on each set.
            Assert.Single(Find("CTS0102", Programs(Mode, Run, "IF xStart THEN\n    xStart := FALSE;\n    GVL.nMode := 1;\nEND_IF\n", "    xStart : BOOL;\n")));
            // A function's variables start anew on each call, as does a block made in one.
            Assert.Single(Find("CTS0102", Programs(Mode, Run, "F_Start();\n", "",
                ("F_Start.st", "FUNCTION F_Start : BOOL\nVAR\n    xInit : BOOL;\nEND_VAR\n// --- implementation ---\n" + Once))));
            var block = ("FB_Start.st", "FUNCTION_BLOCK FB_Start\nVAR\n    xInit : BOOL;\nEND_VAR\n// --- implementation ---\n" + Once);
            Assert.Single(Find("CTS0102", Programs(Mode, Run, "F_Start();\n", "", block,
                ("F_Start.st", "FUNCTION F_Start : BOOL\nVAR\n    fbStart : FB_Start;\nEND_VAR\n// --- implementation ---\nfbStart();\n"))));
        }

        [Fact]
        public void A_write_made_once_still_counts_among_the_places_that_write_a_global()
        {
            // Who set the value is still a question the start-up code answers.
            var others = new[] { "A", "B", "C" }.Select(name => (name + ".st", "PROGRAM " + name + "\n// --- implementation ---\nGVL.nMode := 2;\n")).ToArray();
            Assert.Single(Find("CTS0106", Programs(Mode, "", "IF NOT xInit THEN\n    GVL.nMode := 1;\n    xInit := TRUE;\nEND_IF\n", "    xInit : BOOL;\n", others)));
        }
    }
}
