using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Cts.Docs;
using Xunit;

namespace Cts.Agent.Tests
{
    // Two applications of one project each have a POU of one name (their own
    // PLC_PRG): what one calls is no call of the other's, for a recursion, a
    // task drawing or a move.
    public class ApplicationCallsTests
    {
        const string App1 = "Device/PLC Logic/App1/", App2 = "Device/PLC Logic/App2/";

        // The project's code with tasks (name, program, application), each a
        // priority and a period apart.
        static T With<T>(Dictionary<string, string> files, (string task, string program, string application)[] tasks, Func<RuleContext, T> ask)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-application-calls-" + Guid.NewGuid().ToString("N"));
            try
            {
                var priority = 1;
                foreach (var (task, program, application) in tasks) AnalyzeTests.WriteTask(root, task, priority++, program.Split('+'), application);
                return ask(new RuleContext(Snapshot.Build(root, files).Built(), new AnalyzeConfig()));
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        static List<string> Recursions(Dictionary<string, string> files) => With(files, new[] { ("Main1", "PLC_PRG", "App1"), ("Main2", "PLC_PRG", "App2") }, context =>
        {
            context.Active = RuleCatalog.All.Single(rule => rule.Id == "CTS0085");
            return context.Active.Check(context).Select(finding => finding.Message).ToList();
        });

        static List<string> Hazards(Dictionary<string, string> files, params (string task, string program, string application)[] tasks) => With(files, tasks, context =>
        {
            context.Active = RuleCatalog.All.Single(rule => rule.Id == "CTS0102");
            return context.Active.Check(context).Select(finding => finding.Message).ToList();
        });

        [Fact]
        public void An_unresolved_call_is_reported_in_the_application_that_makes_it_only()
        {
            var files = new Dictionary<string, string>
            {
                [App1 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\nMissing();\n",
                [App2 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\n;\n",
            };
            var found = With(files, new[] { ("Main1", "PLC_PRG", "App1"), ("Main2", "PLC_PRG", "App2") }, context =>
            {
                context.Active = RuleCatalog.All.Single(rule => rule.Id == "CTS0053");
                return context.Active.Check(context).Select(finding => finding.Location.Path).ToList();
            });
            Assert.Equal(App1 + "PLC_PRG.st", Assert.Single(found));
        }

        [Fact]
        public void A_recursion_runs_through_the_calls_of_one_application_not_through_a_same_named_program_of_another()
        {
            // PLC_PRG calls Step in the first application, Step calls PLC_PRG in the second.
            var files = new Dictionary<string, string>
            {
                [App1 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\nStep();\n",
                [App1 + "Step.st"] = "PROGRAM Step\n// --- implementation ---\n;\n",
                [App2 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\n;\n",
                [App2 + "Step.st"] = "PROGRAM Step\n// --- implementation ---\nPLC_PRG();\n",
            };
            Assert.Empty(Recursions(files));
            // Both calls in the second application, none in the first.
            files[App1 + "PLC_PRG.st"] = files[App2 + "PLC_PRG.st"];
            files[App1 + "Step.st"] = "PROGRAM Step\n// --- implementation ---\n;\n";
            files[App2 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\nStep();\n";
            Assert.Contains("PLC_PRG -> Step -> PLC_PRG", Assert.Single(Recursions(files)));
        }

        [Fact]
        public void A_function_that_calls_itself_in_one_application_is_a_recursion_whichever_copy_comes_first()
        {
            const string plain = "FUNCTION F_Walk : INT\nVAR_INPUT\n    n : INT;\nEND_VAR\n// --- implementation ---\nF_Walk := n;\n";
            const string walking = "FUNCTION F_Walk : INT\nVAR_INPUT\n    n : INT;\nEND_VAR\n// --- implementation ---\nIF n > 0 THEN\n    F_Walk := F_Walk(n - 1);\nEND_IF\n";
            var files = new Dictionary<string, string>
            {
                [App1 + "F_Walk.st"] = plain,
                [App2 + "F_Walk.st"] = walking,
                [App1 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\nVAR\n    x : INT;\nEND_VAR\n// --- implementation ---\nx := F_Walk(3);\n",
                [App2 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\nVAR\n    x : INT;\nEND_VAR\n// --- implementation ---\nx := F_Walk(3);\n",
            };
            Assert.Contains("F_Walk -> F_Walk", Assert.Single(Recursions(files)));
            files[App1 + "F_Walk.st"] = walking;
            files[App2 + "F_Walk.st"] = plain;
            Assert.Contains("F_Walk -> F_Walk", Assert.Single(Recursions(files)));
        }

        [Fact]
        public void A_move_of_a_program_two_applications_name_alike_is_offered_once()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\nEND_VAR\n",
                [App1 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\n;\n",
                [App2 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\nGVL.nCount := GVL.nCount + 1;\n",
                [App2 + "Other.st"] = "PROGRAM Other\n// --- implementation ---\nGVL.nCount := 0;\n",
            };
            var moves = With(files, new[] { ("Main1", "PLC_PRG", "App1"), ("Main2", "PLC_PRG", "App2"), ("Other2", "Other", "App2") },
                context => context.Tasks.Moves(hazard => false).Select(move => move.ToString()).ToList());
            Assert.Equal(new[] { "Other=Main2", "PLC_PRG=Other2" }, moves.OrderBy(move => move, StringComparer.Ordinal));
        }

        [Fact]
        public void A_block_one_program_of_a_task_calls_moves_whatever_a_same_named_program_of_another_application_calls()
        {
            const string log = "PROGRAM {0}\nVAR\n    fbLog : FB_Log;\nEND_VAR\n// --- implementation ---\nfbLog();\n";
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\nEND_VAR\n",
                ["FB_Log.st"] = "FUNCTION_BLOCK FB_Log\n// --- implementation ---\nGVL.nCount := GVL.nCount + 1;\nEND_FUNCTION_BLOCK\n",
                [App1 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\n;\n",
                [App1 + "Aux.st"] = string.Format(log, "Aux"),
                [App1 + "Other.st"] = "PROGRAM Other\n// --- implementation ---\nGVL.nCount := 0;\n",
                [App2 + "PLC_PRG.st"] = string.Format(log, "PLC_PRG"),
            };
            // Aux alone calls FB_Log in Fast1: the block moves, as it would without the second application.
            var moves = With(files, new[] { ("Fast1", "PLC_PRG+Aux", "App1"), ("Slow1", "Other", "App1"), ("Main2", "PLC_PRG", "App2") },
                context => context.Tasks.Moves(hazard => false).Select(move => move.ToString()).ToList());
            Assert.Equal(new[] { "FB_Log=Slow1", "Other=Fast1" }, moves.OrderBy(move => move, StringComparer.Ordinal));
        }

        [Fact]
        public void A_move_names_the_code_of_the_application_of_its_task_not_a_same_named_block_of_another()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\nEND_VAR\n",
                [App1 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\nStep();\n",
                [App1 + "Step.st"] = "FUNCTION Step : BOOL\n// --- implementation ---\nGVL.nCount := 1;\n",
                [App1 + "Other.st"] = "PROGRAM Other\n// --- implementation ---\nGVL.nCount := 0;\n",
                [App2 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\nVAR\n    fb : Step;\nEND_VAR\n// --- implementation ---\nfb();\n",
                [App2 + "Step.st"] = "FUNCTION_BLOCK Step\n// --- implementation ---\n;\nEND_FUNCTION_BLOCK\n",
            };
            var refusal = With(files, new[] { ("Main1", "PLC_PRG", "App1"), ("Other1", "Other", "App1"), ("Main2", "PLC_PRG", "App2") },
                context => Assert.Throws<InvalidOperationException>(() => context.Tasks.With(new[] { TaskMove.Parse("Step=Other1") })).Message);
            Assert.Equal("Step is a function: it runs in the task of the code that calls it; move a program or function block that calls it", refusal);
        }

        [Fact]
        public void A_task_diagram_draws_a_task_with_what_its_own_application_program_reaches()
        {
            // The second application's PLC_PRG writes nothing the first's does.
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\nEND_VAR\n",
                [App1 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\nGVL.nCount := GVL.nCount + 1;\n",
                [App1 + "Aux.st"] = "PROGRAM Aux\n// --- implementation ---\nGVL.nCount := 0;\n",
                [App2 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\n;\n",
                [App2 + "Other.st"] = "PROGRAM Other\n// --- implementation ---\nGVL.nCount := 2;\n",
            };
            var (entries, mermaid) = With(files, new[] { ("Main1", "PLC_PRG", "App1"), ("Aux1", "Aux", "App1"), ("Main2", "PLC_PRG", "App2"), ("Other2", "Other", "App2") },
                context => (TaskDiagram.Entries(context.Tasks, hazard => false).Cast<Dictionary<string, object>>().Select(entry => entry["name"] + " " + entry["kind"]).ToList(),
                    (string)TaskDiagram.Render(context.Tasks, null, null, hazard => false)["mermaid"]));
            Assert.Equal(new[] { "Aux1 TASK", "Main1 TASK", "GVL GVL" }, entries);
            Assert.DoesNotContain("Main2", mermaid);
            Assert.DoesNotContain("Other2", mermaid);
        }

        [Fact]
        public void A_program_of_the_pou_pool_is_the_one_code_names_over_a_program_of_its_name_in_another_application()
        {
            const string shared = "PROGRAM PRG_Shared\nVAR\n    nCount : INT;\nEND_VAR\n// --- implementation ---\nnCount := 1;\n";
            var files = new Dictionary<string, string>
            {
                ["PRG_Shared.st"] = shared,
                [App1 + "PRG_Shared.st"] = shared,
                [App2 + "Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nPRG_Shared.nCount := 2;\n",
                [App2 + "Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nPRG_Shared();\n",
            };
            var found = Hazards(files, ("Main1", "PRG_Shared", "App1"), ("Fast2", "Fast", "App2"), ("Slow2", "Slow", "App2"));
            Assert.Contains("'Fast2' (Fast) and 'Slow2' (PRG_Shared)", Assert.Single(found));
        }

        [Fact]
        public void A_variable_handed_to_a_var_in_out_is_what_the_callee_of_the_caller_application_does_with_it()
        {
            const string quiet = "FUNCTION F_Work : BOOL\nVAR_IN_OUT\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\nF_Work := TRUE;\n";
            const string writing = "FUNCTION F_Work : BOOL\nVAR_IN_OUT\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\naBuf[0] := 1;\n";
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n",
                [App1 + "F_Work.st"] = quiet,
                [App1 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\n;\n",
                [App2 + "F_Work.st"] = writing,
                [App2 + "Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nF_Work(aBuf := GVL.aBuf);\n",
                [App2 + "Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nGVL.aBuf[0] := 2;\n",
            };
            var tasks = new[] { ("Main1", "PLC_PRG", "App1"), ("Fast2", "Fast", "App2"), ("Slow2", "Slow", "App2") };
            Assert.Contains("'Fast2' (Fast) and 'Slow2' (Slow)", Assert.Single(Hazards(files, tasks)));
            files[App1 + "F_Work.st"] = writing;
            files[App2 + "F_Work.st"] = quiet;
            Assert.Empty(Hazards(files, tasks));
        }

        [Fact]
        public void A_method_called_through_an_instance_is_the_one_of_the_block_of_the_caller_application()
        {
            const string quiet = "FUNCTION_BLOCK FB_Fill\nVAR_IN_OUT\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\nMETHOD Clear\n// --- implementation ---\n;\nEND_METHOD\n";
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n",
                [App1 + "FB_Fill.st"] = quiet,
                [App1 + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\n;\n",
                [App2 + "FB_Fill.st"] = quiet.Replace("METHOD Clear\n// --- implementation ---\n;", "METHOD Clear\n// --- implementation ---\naBuf[0] := 0;"),
                [App2 + "Fast.st"] = "PROGRAM Fast\nVAR\n    fb : FB_Fill;\nEND_VAR\n// --- implementation ---\nfb(aBuf := GVL.aBuf);\nGVL.aBuf[0] := 1;\n",
                [App2 + "Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nFast.fb.Clear();\n",
            };
            Assert.Contains("'Slow2' (Slow)", Assert.Single(Hazards(files, ("Main1", "PLC_PRG", "App1"), ("Fast2", "Fast", "App2"), ("Slow2", "Slow", "App2"))));
        }

        [Fact]
        public void An_instance_of_a_program_reaches_what_the_program_of_the_caller_application_gave_it()
        {
            const string main = "PROGRAM PLC_PRG\nVAR\n    fb : FB_Fill;\nEND_VAR\n// --- implementation ---\nfb(aBuf := GVL.aBuf1);\n";
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    aBuf1 : ARRAY[0..9] OF INT;\n    aBuf2 : ARRAY[0..9] OF INT;\nEND_VAR\n",
                ["FB_Fill.st"] = "FUNCTION_BLOCK FB_Fill\nVAR_IN_OUT\n    aBuf : ARRAY[0..9] OF INT;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n\nMETHOD Clear\n// --- implementation ---\naBuf[0] := 0;\nEND_METHOD\n",
                [App1 + "PLC_PRG.st"] = main,
                [App2 + "PLC_PRG.st"] = main.Replace("GVL.aBuf1", "GVL.aBuf2"),
                [App2 + "Other.st"] = "PROGRAM Other\n// --- implementation ---\nGVL.aBuf1[0] := 1;\n",
                [App2 + "Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nPLC_PRG.fb.Clear();\n",
            };
            Assert.Empty(Hazards(files, ("Main1", "PLC_PRG", "App1"), ("Main2", "PLC_PRG", "App2"), ("Other2", "Other", "App2"), ("Slow2", "Slow", "App2")));
        }

        [Fact]
        public void A_child_application_s_tasks_write_the_globals_of_its_parent_and_are_counted_apart_from_the_parent_s()
        {
            const string parent = "Device/PLC Logic/Application/", child = parent + "Child/";
            var files = new Dictionary<string, string>
            {
                [parent + "GVL_Parent.st"] = "VAR_GLOBAL\n    nShared : INT;\nEND_VAR\n",
                [parent + "PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\nGVL_Parent.nShared := GVL_Parent.nShared + 1;\n",
                [child + "Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nGVL_Parent.nShared := GVL_Parent.nShared + 1;\n",
                [child + "Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nnShared := 0;\n",
            };
            var hazard = Assert.Single(Hazards(files, ("MainTask", "PLC_PRG", "Application"), ("ChildFast", "Fast", "Application/Child"), ("ChildSlow", "Slow", "Application/Child")));
            Assert.Contains("'ChildFast' (Fast) and 'ChildSlow' (Slow)", hazard);
            Assert.DoesNotContain("MainTask", hazard);
        }

        static List<string> Findings(string rule, Dictionary<string, string> files) => With(files, new[] { ("Main1", "P1", "App1"), ("Main2", "P2", "App2") }, context =>
        {
            context.Active = RuleCatalog.All.Single(each => each.Id == rule);
            return context.Units.SelectMany(unit => context.Active.Check(unit, context)).Select(finding => finding.Location.Path + ": " + finding.Message).ToList();
        });

        [Fact]
        public void A_local_hides_a_global_of_its_own_application_only()
        {
            var files = new Dictionary<string, string>
            {
                [App1 + "GVL.st"] = "VAR_GLOBAL\n    nSpeed : INT;\nEND_VAR\n",
                [App1 + "P1.st"] = "PROGRAM P1\nVAR\n    nSpeed : INT;\nEND_VAR\n// --- implementation ---\nnSpeed := nSpeed + 1;\n",
                [App2 + "P2.st"] = "PROGRAM P2\nVAR\n    nSpeed : INT;\nEND_VAR\n// --- implementation ---\nnSpeed := nSpeed + 1;\n",
            };
            Assert.Equal(App1 + "P1.st: local symbol 'nSpeed' hides a global variable", Assert.Single(Findings("CTS0070", files)));
        }

        [Fact]
        public void A_global_reference_of_another_application_is_no_reference_in_a_declaration()
        {
            const string use = "VAR\n    n : INT := rSpeed;\nEND_VAR\n// --- implementation ---\n;\n";
            var files = new Dictionary<string, string>
            {
                [App1 + "GVL.st"] = "VAR_GLOBAL\n    rSpeed : REFERENCE TO INT;\nEND_VAR\n",
                [App1 + "P1.st"] = "PROGRAM P1\n" + use,
                [App2 + "P2.st"] = "PROGRAM P2\n" + use,
            };
            Assert.StartsWith(App1 + "P1.st: reference 'rSpeed'", Assert.Single(Findings("CTS0093", files)));
        }

        [Fact]
        public void A_folder_calls_the_pou_of_its_own_application_not_the_one_of_its_name_in_another()
        {
            var files = new Dictionary<string, string>
            {
                [App1 + "Main/PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\nStep();\n",
                [App1 + "Sub/Step.st"] = "PROGRAM Step\n// --- implementation ---\n;\n",
                [App2 + "Main/PLC_PRG.st"] = "PROGRAM PLC_PRG\n// --- implementation ---\nStep();\n",
                [App2 + "Sub/Step.st"] = "PROGRAM Step\n// --- implementation ---\n;\n",
            };
            var calls = With(files, new[] { ("Main1", "PLC_PRG", "App1"), ("Main2", "PLC_PRG", "App2") }, context => context.Structure.References()
                .Where(reference => reference.Kind == FolderReference.Call).Select(reference => reference.From.SourcePath + " " + reference.To.SourcePath).OrderBy(each => each, StringComparer.Ordinal).ToList());
            Assert.Equal(new[] { App1 + "Main/PLC_PRG.st " + App1 + "Sub/Step.st", App2 + "Main/PLC_PRG.st " + App2 + "Sub/Step.st" }, calls);
        }
    }
}
