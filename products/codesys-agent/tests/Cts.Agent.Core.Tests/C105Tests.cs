using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Xunit;

namespace Cts.Agent.Tests
{
    // How CTS0105 scores a body: depth of each branch and loop, ELSIF and
    // ELSE once more, a CASE's labels nothing; and when it reports.
    public class C105Tests
    {
        // The file named after the POU it holds, as the sync folder names it.
        static Dictionary<string, string> Named(string text) => new Dictionary<string, string> { [text.Split('\n')[0].Split(' ')[1].TrimEnd(':') + ".st"] = text };

        static Unit UnitOf(string text, string name)
        {
            var snapshot = Snapshot.Build(".", Named(text));
            return snapshot.Units.Single(unit => unit.Display() == name);
        }

        static Complexity Of(string body) => Complexity.Of(UnitOf("PROGRAM Main\nVAR\n    a, b, c, d : BOOL;\n    n, x : INT;\nEND_VAR\n// --- implementation ---\n" + body + "END_PROGRAM\n", "Main"));

        // The rule's messages on text, with the options a project would set.
        static List<string> Find(string text, string options = null)
        {
            var folder = Path.Combine(Path.GetTempPath(), "cts-c105-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                if (options != null) File.WriteAllText(Path.Combine(folder, "cds-text-sync.json"), "{\"analyze\": {\"rules\": {\"CTS0105\": {\"options\": {" + options + "}}}}}");
                var rule = RuleCatalog.All.Single(each => each.Id == "CTS0105");
                var context = new RuleContext(Snapshot.Build(folder, Named(text)).Built(), AnalyzeConfig.Load(folder, RuleCatalog.Ids)) { Active = rule };
                return context.Units.SelectMany(unit => rule.Check(unit, context)).Select(finding => finding.Message).ToList();
            }
            finally { Directory.Delete(folder, true); }
        }

        static string Repeat(int count, Func<int, string> line) => string.Concat(Enumerable.Range(1, count).Select(line));

        [Fact]
        public void Nested_IFs_count_their_depth_and_each_ELSIF_and_ELSE_one_more()
        {
            var complexity = Of("IF a THEN\n    IF b THEN\n        x := 1;\n    ELSIF c THEN\n        IF d THEN\n            x := 2;\n        ELSE\n            x := 3;\n        END_IF;\n    END_IF;\nELSIF b THEN\n    x := 4;\nELSE\n    x := 5;\nEND_IF;\n");
            // 1 + ELSIF + ELSE, 2 + ELSIF, 3 + ELSE.
            Assert.Equal(3 + 3 + 4, complexity.Score);
            Assert.Equal(3, complexity.Depth);
            // Every line holds code, END_IF lines too; END_PROGRAM does not count.
            Assert.Equal(15, complexity.Lines);
        }

        [Fact]
        public void A_CASE_counts_once_however_many_labels_its_ELSE_once_more_and_its_arms_hold_code_one_level_deeper()
        {
            var flat = Of("CASE n OF\n" + Repeat(50, i => i + ": x := " + i + ";\n") + "ELSE\n    x := 0;\nEND_CASE;\n");
            Assert.Equal(1 + 1, flat.Score);
            Assert.Equal(1, flat.Depth);
            var tested = Of("CASE n OF\n" + Repeat(10, i => i + ":\n    IF a THEN x := " + i + "; ELSE x := 0; END_IF;\n") + "END_CASE;\n");
            // Each arm's IF is at depth 2, the tenth as the first: 1 + 10 * (2 + ELSE).
            Assert.Equal(1 + 10 * 3, tested.Score);
            Assert.Equal(2, tested.Depth);
            var labels = Of("CASE n OF\n1, 2, 3:\n    x := 1;\n4..9:\n    x := 2;\nEND_CASE;\n");
            Assert.Equal(1, labels.Score);
        }

        [Fact]
        public void Loops_count_their_depth_and_an_EXIT_nothing()
        {
            var complexity = Of("FOR n := 1 TO 10 DO\n    WHILE a DO\n        REPEAT\n            x := x + 1;\n            EXIT;\n        UNTIL b\n        END_REPEAT;\n    END_WHILE;\nEND_FOR;\n");
            Assert.Equal(1 + 2 + 3, complexity.Score);
            Assert.Equal(3, complexity.Depth);
        }

        [Fact]
        public void Keywords_in_comments_and_strings_and_comment_lines_count_nothing()
        {
            var complexity = Of("(* IF a THEN\n   CASE n OF *)\n// WHILE b DO\nx := 1; // FOR n := 1 TO 2 DO\n" + "\n");
            Assert.Equal(0, complexity.Score);
            Assert.Equal(0, complexity.Depth);
            Assert.Equal(1, complexity.Lines);
            var text = "PROGRAM Main\nVAR\n    s : STRING;\nEND_VAR\n// --- implementation ---\ns := 'IF CASE WHILE';\ns := \"FOR REPEAT\";\nEND_PROGRAM\n";
            Assert.Equal(0, Complexity.Of(UnitOf(text, "Main")).Score);
        }

        [Fact]
        public void An_empty_body_scores_nothing_and_is_not_reported()
        {
            Assert.Equal(0, Of("").Score);
            Assert.Equal(0, Of("").Lines);
            Assert.Empty(Find("PROGRAM Main\nVAR\n    x : INT;\nEND_VAR\n// --- implementation ---\nEND_PROGRAM\n", "\"limit\": 0, \"depth\": 0"));
        }

        [Fact]
        public void Methods_and_actions_are_scored_apart_from_their_block_and_without_their_closing_line()
        {
            const string nested = "IF a THEN\n    IF b THEN\n        IF c THEN\n            IF d THEN\n                x := 1;\n            END_IF;\n        END_IF;\n    END_IF;\nEND_IF;\n";
            var text = "FUNCTION_BLOCK FB_Station\nVAR\n    a, b, c, d : BOOL;\n    x : INT;\nEND_VAR\n// --- implementation ---\nx := 0;\nEND_FUNCTION_BLOCK\n\n"
                + "METHOD M_Step\n// --- implementation ---\n" + nested + "END_METHOD\n\n"
                + "ACTION A_Reset:\n" + nested + "END_ACTION\n";
            Assert.Equal(0, Complexity.Of(UnitOf(text, "FB_Station")).Score);
            Assert.Equal(1, Complexity.Of(UnitOf(text, "FB_Station")).Lines);
            foreach (var member in new[] { "FB_Station.M_Step", "FB_Station.A_Reset" })
            {
                var complexity = Complexity.Of(UnitOf(text, member));
                Assert.Equal(1 + 2 + 3 + 4, complexity.Score);
                Assert.Equal(4, complexity.Depth);
                Assert.Equal(9, complexity.Lines);
            }
            var found = Find(text, "\"limit\": 9");
            Assert.Equal(2, found.Count);
            Assert.Contains(found, message => message.StartsWith("'FB_Station.M_Step' scores 10 (limit 9) for its branches and loops weighted by nesting: 9 lines of code, nested 4 deep", StringComparison.Ordinal));
            Assert.Contains(found, message => message.StartsWith("'FB_Station.A_Reset' scores 10 (limit 9)", StringComparison.Ordinal));
        }

        [Fact]
        public void Code_that_never_nests_four_deep_is_not_reported_however_high_it_scores()
        {
            // A state machine of sixty steps, each a test of what moves it on: 1 + 60 * 3.
            var machine = "PROGRAM Main\nVAR\n    a : BOOL;\n    n : INT;\nEND_VAR\n// --- implementation ---\nCASE n OF\n"
                + Repeat(60, i => i + ":\n    IF a THEN n := " + (i + 1) + "; ELSE n := 0; END_IF;\n") + "END_CASE;\nEND_PROGRAM\n";
            Assert.Equal(181, Complexity.Of(UnitOf(machine, "Main")).Score);
            Assert.Empty(Find(machine));
            Assert.Single(Find(machine, "\"depth\": 2"));
            // The same steps four deep are reported.
            var deep = machine.Replace("CASE n OF\n", "IF a THEN\nIF a THEN\nCASE n OF\n").Replace("END_CASE;\n", "END_CASE;\nEND_IF;\nEND_IF;\n");
            Assert.Single(Find(deep));
        }
    }
}
