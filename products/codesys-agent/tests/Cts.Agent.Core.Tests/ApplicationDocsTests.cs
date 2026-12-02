using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Cts.Agent.Tests
{
    // Two applications of one project each have a program, a block, a GVL
    // and a task of one name: each copy has its own card, node and class,
    // named with its application's folder, and what one calls, runs in,
    // reads or writes is never put on the other's.
    public class ApplicationDocsTests : IDisposable
    {
        const string App1 = "Device/PLC Logic/App1", App2 = "Device/PLC Logic/App2";
        readonly string folder = Path.Combine(Path.GetTempPath(), "cts-application-docs-" + Path.GetRandomFileName());
        readonly string view;

        public ApplicationDocsTests()
        {
            view = Path.Combine(folder, "project-view");
            AnalyzeTests.WriteTask(view, "MainTask", 1, new[] { "PLC_PRG" }, "App1");
            AnalyzeTests.WriteTask(view, "MainTask", 2, new[] { "PLC_PRG" }, "App2");
            foreach (var (app, number, word) in new[] { (App1, "1", "One"), (App2, "2", "Two") })
            {
                Source(app + "/PLC_PRG.st", "PROGRAM PLC_PRG\nVAR\n    fbStep : FB_Step;\nEND_VAR\n// --- implementation ---\nfbStep();\nF_" + word + "();\nGVL.x" + number + " := TRUE;\nGVL.xRun := FALSE;\n");
                Source(app + "/FB_Step.st", "FUNCTION_BLOCK FB_Step EXTENDS FB_Base\nVAR\n    n" + word + " : INT;\nEND_VAR\n// --- implementation ---\nn" + word + " := n" + word + " + 1;\nEND_FUNCTION_BLOCK\n");
                Source(app + "/F_" + word + ".st", "FUNCTION F_" + word + " : BOOL\n// --- implementation ---\nF_" + word + " := TRUE;\nEND_FUNCTION\n");
                Source(app + "/GVL.st", "VAR_GLOBAL\n    x" + number + " : BOOL;\n    xRun : BOOL;\nEND_VAR\n");
            }
            // The first application has a base block of its own; the second's
            // block extends the POU pool's.
            Source(App1 + "/FB_Base.st", "FUNCTION_BLOCK FB_Base\nVAR_INPUT\n    xOne : BOOL;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n");
            Source("FB_Base.st", "FUNCTION_BLOCK FB_Base\nVAR_INPUT\n    xPool : BOOL;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n");
        }

        public void Dispose()
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        void Source(string path, string text)
        {
            var file = Path.Combine(view, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, text);
        }

        [Fact]
        public void Each_application_s_program_of_one_name_has_a_card_with_its_own_calls_tasks_and_globals()
        {
            var bundle = Path.Combine(folder, "docs");
            var libraries = Path.Combine(folder, "codesys");
            Directory.CreateDirectory(libraries);
            var (code, output, _) = CliTests.RunLocal("docs", "--workspace", folder, "--libraries", libraries, "--out", bundle);
            Assert.True(code == 0, output);
            string Card(string name) => File.ReadAllText(Path.Combine(bundle, "project", name));

            var first = Card("PLC_PRG.md");
            Assert.StartsWith("# PROGRAM PLC_PRG (" + App1 + ")\n\n`" + App1 + "/PLC_PRG.st`", first);
            Assert.Contains("- Calls: `FB_Step (" + App1 + ")`, `F_One`\n", first);
            Assert.Contains("- Tasks: `MainTask (" + App1 + ")`\n", first);
            Assert.Contains("- Writes: `GVL.x1 (" + App1 + ")`, `GVL.xRun (" + App1 + ")`\n", first);
            var second = Card("PLC_PRG-2.md");
            Assert.StartsWith("# PROGRAM PLC_PRG (" + App2 + ")\n\n`" + App2 + "/PLC_PRG.st`", second);
            Assert.Contains("- Calls: `FB_Step (" + App2 + ")`, `F_Two`\n", second);
            Assert.Contains("- Tasks: `MainTask (" + App2 + ")`\n", second);
            Assert.Contains("- Writes: `GVL.x2 (" + App2 + ")`, `GVL.xRun (" + App2 + ")`\n", second);
            Assert.Contains("- Called by: `PLC_PRG (" + App2 + ")`\n- Tasks: `MainTask (" + App2 + ")`\n", Card("F_Two.md"));
            Assert.Contains("- Written by: `PLC_PRG (" + App1 + ")`\n", Card("GVL.md"));
            Assert.Contains("- Written by: `PLC_PRG (" + App2 + ")`\n", Card("GVL-2.md"));

            // A block extends its application's base, else the POU pool's.
            var step = Card("FB_Step.md");
            Assert.Contains("- EXTENDS [FB_Base (" + App1 + ")](FB_Base.md)\n", step);
            Assert.Contains("| VAR_INPUT | xOne | BOOL | [FB_Base (" + App1 + ")](FB_Base.md) |", step);
            Assert.Contains("- Called by: `PLC_PRG (" + App1 + ")`\n", step);
            step = Card("FB_Step-2.md");
            Assert.Contains("- EXTENDS [FB_Base](FB_Base-2.md)\n", step);
            Assert.Contains("| VAR_INPUT | xPool | BOOL | [FB_Base](FB_Base-2.md) |", step);
            Assert.DoesNotContain("xOne", step);

            var index = File.ReadAllText(Path.Combine(bundle, "index.md"));
            Assert.Contains("| PROGRAM | [PLC_PRG (" + App2 + ")](project/PLC_PRG-2.md) | `" + App2 + "/PLC_PRG.st` |", index);
            Assert.Contains("| FUNCTION | [F_Two](project/F_Two.md) |", index);
            var rows = File.ReadAllLines(Path.Combine(bundle, "symbols.jsonl")).Select(line => (IDictionary<string, object>)Json.Parse(line)).ToList();
            var program = rows.Single(row => Equals(row["name"], "PLC_PRG") && Equals(row["card"], "project/PLC_PRG-2.md"));
            Assert.Equal(App2, program["application"]);
            Assert.Equal(new object[] { "FB_Step (" + App2 + ")", "F_Two" }, ((IEnumerable<object>)program["calls"]).ToArray());
            Assert.False(rows.Single(row => Equals(row["name"], "F_Two")).ContainsKey("application"));
        }

        [Fact]
        public void A_call_diagram_draws_each_application_s_task_and_program_of_one_name_apart()
        {
            var (code, output, _) = CliTests.RunLocal("diagram", "calls", "--workspace", folder);
            Assert.True(code == 0, output);
            Assert.Contains("ok diagram-calls tasks=2 objects=6 calls=6 cut=0", output);
            Assert.Contains("    n1{{\"task MainTask (" + App1 + ")\"}}", output);
            Assert.Contains("    n2{{\"task MainTask (" + App2 + ")\"}}", output);
            Assert.Contains("    n3[[\"PLC_PRG (" + App1 + ")\"]]", output);
            Assert.Contains("    n4[[\"PLC_PRG (" + App2 + ")\"]]", output);
            Assert.Contains("    n1 --> n3\n", output);
            Assert.Contains("    n2 --> n4\n", output);
            (code, output, _) = CliTests.RunLocal("diagram", "calls", "--from", "PLC_PRG (" + App2 + ")", "--workspace", folder);
            Assert.True(code == 0, output);
            Assert.Contains("ok diagram-calls tasks=0 objects=3 calls=2 cut=0", output);
            Assert.Contains("(\"F_Two\")", output);
            Assert.DoesNotContain("F_One", output);
            // A name two applications share names neither alone.
            (code, _, var error) = CliTests.RunLocal("diagram", "calls", "--from", "PLC_PRG", "--workspace", folder);
            Assert.Equal(1, code);
            Assert.Contains("PLC_PRG (" + App1 + ") or PLC_PRG (" + App2 + ")", error);
        }

        [Fact]
        public void A_class_diagram_links_each_application_s_block_to_its_own_base_and_holder()
        {
            var (code, output, _) = CliTests.RunLocal("diagram", "classes", "FB_Step (" + App2 + ")", "--workspace", folder);
            Assert.True(code == 0, output);
            Assert.Contains("    FB_Base <|-- FB_Step__Device_PLC_Logic_App2_\n", output);
            Assert.Contains("    PLC_PRG__Device_PLC_Logic_App2_ *-- FB_Step__Device_PLC_Logic_App2_ : fbStep", output);
            Assert.Contains("    class FB_Step__Device_PLC_Logic_App2_[\"FB_Step (" + App2 + ")\"]", output);
            Assert.DoesNotContain("App1", output);
        }

        [Fact]
        public void The_view_keys_each_application_s_task_and_program_drawings_apart()
        {
            var page = Path.Combine(folder, "page.html");
            var (code, output, _) = CliTests.RunLocal("diagram", "view", "--out", page, "--no-open", "--workspace", folder);
            Assert.True(code == 0, output);
            var html = File.ReadAllText(page);
            Assert.Contains("\"calls|MainTask (" + App2 + ")|3\":\"flowchart TD", html);
            Assert.Contains("{\"name\":\"PLC_PRG (" + App2 + ")\",\"kind\":\"PROGRAM\",\"calls\":2}", html);
            Assert.Contains("\"classes|FB_Step (" + App1 + ")|1\":\"classDiagram", html);
        }
    }
}
