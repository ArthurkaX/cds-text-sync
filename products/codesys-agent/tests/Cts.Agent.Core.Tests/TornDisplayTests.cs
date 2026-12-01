using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Xunit;

namespace Cts.Agent.Tests
{
    // What CTS0103 takes as a torn read: a value a union holds built from
    // several pieces, no read whose value only reaches a display, and no
    // flags set or cleared each on its own.
    public class TornDisplayTests
    {
        static readonly (string, string[])[] Two = { ("TaskFast", new[] { "Fast" }), ("TaskSlow", new[] { "Slow" }) };

        static List<string> Find(string rule, Dictionary<string, string> files, params (string task, string[] programs)[] tasks)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-torn-" + Guid.NewGuid().ToString("N"));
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
                ["Fast.st"] = "PROGRAM Fast\nVAR\n    x : REAL;\n    i : INT;\nEND_VAR\n// --- implementation ---\n" + fast,
                ["Slow.st"] = "PROGRAM Slow\nVAR\n    x : REAL;\n    i : INT;\nEND_VAR\n// --- implementation ---\n" + slow,
            };
            foreach (var (name, text) in more) files[name] = text;
            return files;
        }

        const string Data = "TYPE U_Data :\nUNION\n    rValue : REAL;\n    aBytes : ARRAY[0..3] OF BYTE;\nEND_UNION\nEND_TYPE\n";

        [Fact]
        public void A_union_member_read_over_pieces_written_one_by_one_is_torn()
        {
            var data = ("U_Data.st", Data);
            // Two bytes of the REAL written apart, or the bytes copied whole.
            Assert.Single(Find("CTS0103", Programs("    uData : U_Data;\n", "x := GVL.uData.rValue;\n", "GVL.uData.aBytes[0] := 1;\nGVL.uData.aBytes[1] := 2;\n", data)));
            Assert.Single(Find("CTS0103", Programs("    uData : U_Data;\n    aSrc : ARRAY[0..3] OF BYTE;\n", "x := GVL.uData.rValue;\n", "GVL.uData.aBytes := GVL.aSrc;\n", data)));
            // A byte read inside the copy, or one byte written, is seen whole.
            Assert.Empty(Find("CTS0103", Programs("    uData : U_Data;\n    aSrc : ARRAY[0..3] OF BYTE;\n", "i := GVL.uData.aBytes[2];\n", "GVL.uData.aBytes := GVL.aSrc;\n", data)));
            Assert.Empty(Find("CTS0103", Programs("    uData : U_Data;\n", "x := GVL.uData.rValue;\n", "GVL.uData.aBytes[0] := 1;\n", data)));
            Assert.Empty(Find("CTS0103", Programs("    uData : U_Data;\n", "i := GVL.uData.aBytes[0];\n", "GVL.uData.aBytes[0] := 1;\nGVL.uData.aBytes[1] := 2;\n", data)));
            // Bits laid over a word stay flags: the word is written whole each time.
            const string flags = "TYPE U_Flags :\nUNION\n    wAll : WORD;\n    stBits : ST_Bits;\nEND_UNION\nEND_TYPE\n";
            var bits = ("ST_Bits.st", "TYPE ST_Bits :\nSTRUCT\n    x0 : BIT;\n    x1 : BIT;\nEND_STRUCT\nEND_TYPE\n");
            Assert.Empty(Find("CTS0103", Programs("    uError : U_Flags;\n", "i := WORD_TO_INT(GVL.uError.wAll);\n", "GVL.uError.stBits.x0 := TRUE;\nGVL.uError.stBits.x1 := TRUE;\n", ("U_Flags.st", flags), bits)));
            Assert.Empty(Find("CTS0103", Programs("    uError : U_Flags;\n", "i := WORD_TO_INT(GVL.uError.wAll);\n", "GVL.uError.wAll := 0;\nGVL.uError.stBits.x1 := TRUE;\n", ("U_Flags.st", flags), bits)));
        }

        const string Stats = "TYPE ST_Stats :\nSTRUCT\n    nGood : INT;\n    nBad : INT;\nEND_STRUCT\nEND_TYPE\n";
        const string Count = "GVL.stStats.nGood := GVL.stStats.nGood + 1;\nGVL.stStats.nBad := GVL.stStats.nBad + 1;\n";

        [Fact]
        public void A_copy_into_a_global_no_code_reads_is_shown_not_torn()
        {
            var stats = ("ST_Stats.st", Stats);
            const string gvl = "    stStats : ST_Stats;\n    stShown : ST_Stats;\n";
            Assert.Empty(Find("CTS0103", Programs(gvl, Count, "IF i > 0 THEN\n    GVL.stShown := GVL.stStats;\nEND_IF\n", stats)));
            // Read by code, the copy decides: a torn count goes on.
            Assert.Single(Find("CTS0103", Programs(gvl, Count, "GVL.stShown := GVL.stStats;\nIF GVL.stShown.nGood > 5 THEN\n    i := 1;\nEND_IF\n", stats)));
            Assert.Single(Find("CTS0103", Programs(gvl, Count + "IF GVL.stShown.nBad > 5 THEN\n    i := 1;\nEND_IF\n", "GVL.stShown := GVL.stStats;\n", stats)));
            // A variable of the program is no display.
            Assert.Single(Find("CTS0103", Programs("    stStats : ST_Stats;\n", Count, "x := INT_TO_REAL(GVL.stStats.nGood + GVL.stStats.nBad);\n", stats)));
            // A copy placed at an output address goes out.
            Assert.Single(Find("CTS0103", Programs("    stStats : ST_Stats;\n    stShown AT %QB0 : ST_Stats;\n", Count, "GVL.stShown := GVL.stStats;\n", stats)));
        }

        [Fact]
        public void Elements_copied_one_by_one_in_a_loop_are_shown_unless_an_address_takes_them()
        {
            var stats = ("ST_Stats.st", Stats);
            const string gvl = "    aStats : ARRAY[1..2] OF ST_Stats;\n    aShown : ARRAY[1..4] OF ST_Stats;\n";
            const string count = "GVL.aStats[i].nGood := GVL.aStats[i].nGood + 1;\nGVL.aStats[i].nBad := GVL.aStats[i].nBad + 1;\n";
            Assert.Empty(Find("CTS0103", Programs(gvl, count, "FOR i := 1 TO 2 DO\n    GVL.aShown[i] := GVL.aStats[i];\n    GVL.aShown[i + 2] := GVL.aStats[i];\nEND_FOR\n", stats)));
            // Written to a file through its address, the copy leaves the PLC.
            Assert.Single(Find("CTS0103", Programs(gvl, count, "FOR i := 1 TO 2 DO\n    GVL.aShown[i] := GVL.aStats[i];\nEND_FOR\nF_Save(ADR(GVL.aShown));\n", stats,
                ("F_Save.st", "FUNCTION F_Save : BOOL\nVAR_INPUT\n    p : POINTER TO BYTE;\nEND_VAR\n// --- implementation ---\n"))));
            Assert.Single(Find("CTS0103", Programs(gvl, count, "MEMCPY(ADR(GVL.aShown), ADR(GVL.aStats), SIZEOF(GVL.aStats));\n", stats)));
        }

        const string Requests = "TYPE ST_Req :\nSTRUCT\n    xStart : BOOL;\n    xStop : BOOL;\n    nSpeed : INT;\nEND_STRUCT\nEND_TYPE\n";

        [Fact]
        public void Flags_each_set_or_cleared_under_their_own_condition_are_events_not_one_update()
        {
            var req = ("ST_Req.st", Requests);
            const string gvl = "    aReq : ARRAY[1..2] OF ST_Req;\n";
            const string uses = "i := BOOL_TO_INT(GVL.aReq[1].xStart OR GVL.aReq[2].xStart OR GVL.aReq[1].xStop);\n";
            Assert.Empty(Find("CTS0103", Programs(gvl, "IF x > 1 THEN\n    GVL.aReq[1].xStart := TRUE;\nEND_IF\nIF x > 2 THEN\n    GVL.aReq[2].xStart := TRUE;\nEND_IF\n"
                + "IF x > 3 THEN\n    GVL.aReq[1].xStop := TRUE;\nEND_IF\n", uses, req)));
            // Requests cleared together once served are still events.
            Assert.Empty(Find("CTS0103", Programs(gvl, "GVL.aReq[1].xStart := FALSE;\nGVL.aReq[2].xStart := FALSE;\nGVL.aReq[1].xStop := FALSE;\n", uses, req)));
            // So are flags next to a number the reader does not take.
            Assert.Empty(Find("CTS0103", Programs(gvl, "GVL.aReq[1].nSpeed := i;\nGVL.aReq[1].xStart := FALSE;\nGVL.aReq[2].xStart := FALSE;\n", uses, req)));
            // A mode switched in one arm, a number with its flag, or a flag
            // that copies a value is one update.
            Assert.Single(Find("CTS0103", Programs(gvl, "IF x > 1 THEN\n    GVL.aReq[1].xStart := TRUE;\n    GVL.aReq[1].xStop := FALSE;\nEND_IF\n", uses, req)));
            Assert.Single(Find("CTS0103", Programs(gvl, "IF x > 1 THEN\n    GVL.aReq[1].nSpeed := 5;\n    GVL.aReq[1].xStart := TRUE;\nEND_IF\n",
                "IF GVL.aReq[1].xStart THEN\n    i := GVL.aReq[1].nSpeed;\nEND_IF\n", req)));
            Assert.Single(Find("CTS0103", Programs(gvl, "GVL.aReq[1].xStart := x > 1;\nGVL.aReq[1].xStop := x > 2;\n", uses, req)));
        }

        const string Row = "TYPE ST_Row :\nSTRUCT\n    stStats : ST_Stats;\n    sText : STRING;\n    nAt : INT;\nEND_STRUCT\nEND_TYPE\n";

        // A function that fills the rows a display shows, text the value of a
        // row's text and after a line that follows the loop.
        static (string, string) Show(string text, string after = "") => ("F_Show.st", "FUNCTION F_Show : BOOL\nVAR_IN_OUT\n    aRows : ARRAY[*] OF ST_Row;\nEND_VAR\nVAR\n    i : INT;\n    n : INT;\nEND_VAR\n// --- implementation ---\n"
            + "FOR i := LOWER_BOUND(aRows, 1) TO UPPER_BOUND(aRows, 1) DO\n    n := aRows[i].nAt;\n    aRows[i].stStats := GVL.aStats[n];\n    aRows[i].sText := " + text + ";\nEND_FOR\n" + after);

        [Fact]
        public void A_function_filling_rows_of_a_display_through_a_var_in_out_shows_them()
        {
            var files = new[] { ("ST_Stats.st", Stats), ("ST_Row.st", Row),
                ("F_Text.st", "FUNCTION F_Text : STRING\nVAR_INPUT\n    st : ST_Stats;\nEND_VAR\n// --- implementation ---\nF_Text := CONCAT(INT_TO_STRING(st.nGood), INT_TO_STRING(st.nBad));\n"),
                ("F_Log.st", "FUNCTION F_Log : STRING\nVAR_INPUT\n    st : ST_Stats;\nEND_VAR\n// --- implementation ---\nGVL.stLast := st;\n") };
            const string gvl = "    aStats : ARRAY[1..2] OF ST_Stats;\n    aRows : ARRAY[1..2] OF ST_Row;\n    stLast : ST_Stats;\n";
            const string count = "GVL.aStats[i].nGood := GVL.aStats[i].nGood + 1;\nGVL.aStats[i].nBad := GVL.aStats[i].nBad + 1;\n";
            Dictionary<string, string> With(string slow, params (string, string)[] more) => Programs(gvl, count, slow, files.Concat(more).ToArray());
            Assert.Empty(Find("CTS0103", With("F_Show(aRows := GVL.aRows);\n", Show("F_Text(GVL.aStats[n])"))));
            // A function that writes a global is no computation.
            Assert.Single(Find("CTS0103", With("F_Show(aRows := GVL.aRows);\n", Show("F_Log(GVL.aStats[n])"))));
            // The rows decide in the function or in other code.
            Assert.Single(Find("CTS0103", With("F_Show(aRows := GVL.aRows);\n", Show("''", "IF aRows[1].stStats.nGood > 5 THEN\n    F_Show := TRUE;\nEND_IF\n"))));
            Assert.Single(Find("CTS0103", With("F_Show(aRows := GVL.aRows);\nIF GVL.aRows[1].stStats.nBad > 5 THEN\n    i := 1;\nEND_IF\n", Show("''"))));
            // Rows of the program are no display.
            Assert.Single(Find("CTS0103", Programs(gvl, count, "F_Show(aRows := aRows);\n", files.Concat(new[] { Show("''") }).ToArray())
                .ToDictionary(pair => pair.Key, pair => pair.Key == "Slow.st" ? pair.Value.Replace("    i : INT;\n", "    i : INT;\n    aRows : ARRAY[1..2] OF ST_Row;\n") : pair.Value)));
        }
    }
}
