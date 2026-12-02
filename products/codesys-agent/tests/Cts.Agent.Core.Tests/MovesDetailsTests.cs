using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Cts.Docs;
using Xunit;

namespace Cts.Agent.Tests
{
    // `cts diagram tasks --moves` in detail: a less urgent task at the same
    // pace is warned of, a program code calls runs where it is called, the
    // hint draws the move with the mildest warning, and a hazard the rules do
    // not report is not counted as fixed.
    public class MovesDetailsTests
    {
        // A cyclic task every *ms* at *priority*, as the task editor writes it.
        static void Task(string root, string name, int priority, int ms, params string[] programs)
        {
            var folder = Path.Combine(root, "Device", "PLC Logic", "Application", "Task Configuration");
            Directory.CreateDirectory(folder);
            var pous = string.Concat(programs.Select(program => "<Single><Single Name=\"Name\" Type=\"string\">" + program + "</Single></Single>"));
            File.WriteAllText(Path.Combine(folder, name + ".xml"),
                "<Single><Single Name=\"MetaObject\"><Single Name=\"Name\" Type=\"string\">" + name + "</Single></Single><Single Name=\"Object\">"
                + "<Single Name=\"Kindoftask\">Cyclic</Single><Single Name=\"Priority\" Type=\"string\">" + priority + "</Single>"
                + "<Single Name=\"Interval\"><Single Name=\"Time\" Type=\"string\">" + ms + "</Single><Single Name=\"Unit\" Type=\"string\">ms</Single></Single>"
                + "<List Name=\"PouList\">" + pous + "</List></Single>"
                + "<Array Name=\"Path\"><Single>Device</Single><Single>PLC Logic</Single><Single>Application</Single><Single>Task Configuration</Single></Array></Single>");
        }

        static PlcTask Cyclic(string name, string interval, int priority) => new PlcTask { Name = name, Kind = "Cyclic", Interval = interval, Priority = priority };

        static TaskMove Move(PlcTask from, PlcTask to) => new TaskMove { From = new List<PlcTask> { from }, To = to };

        // A sync folder with *files* in its project view and *tasks* in its task configuration.
        static string Folder(Dictionary<string, string> files, Action<string> tasks)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-moves-" + Guid.NewGuid().ToString("N"));
            var view = Path.Combine(root, "project-view");
            Directory.CreateDirectory(view);
            foreach (var file in files) File.WriteAllText(Path.Combine(view, file.Key), file.Value);
            tasks(view);
            return root;
        }

        [Fact]
        public void Two_cyclic_tasks_of_the_same_interval_written_differently_are_the_same_pace()
        {
            var literal = Move(Cyclic("TaskSlow", "T#1s", 2), Cyclic("TaskFast", "T#1000MS", 2));
            var written = Move(Cyclic("TaskSlow", "1000 ms", 2), Cyclic("TaskFast", "T#1s", 2));
            Assert.Null(literal.Warning());
            Assert.Null(written.Warning());
            Assert.Equal(0, literal.Severity());
            Assert.Equal(0, written.Severity());
            // Neither a faster nor a slower pace, and the same pace shifts nothing.
            Assert.Equal(Tuple.Create(0.0, 0), literal.Shift());
            Assert.Equal(Tuple.Create(0.0, 0), written.Shift());
        }

        [Fact]
        public void Two_event_tasks_on_the_same_event_are_the_same_pace_on_different_events_a_kind_reason()
        {
            PlcTask Event(string name, string trigger) => new PlcTask { Name = name, Kind = "Event", Event = trigger, Priority = 2 };
            var same = Move(Event("TaskA", "bStart"), Event("TaskB", "bStart"));
            Assert.Null(same.Warning());
            Assert.Equal(0, same.Severity());
            Assert.Equal(Tuple.Create(0.0, 0), same.Shift());
            Assert.Equal("runs on event bStart as now, priority 2 as now", same.Rhythm());
            // Another event is another pace, and the kind says so, not faster or slower.
            var other = Move(Event("TaskA", "bStart"), Event("TaskB", "bStop"));
            Assert.Equal("runs on event bStop instead of on event bStart: how often it runs changes", other.Warning());
            Assert.Equal(100, other.Severity());
            // No factor in time to weigh, only the pace itself changing.
            Assert.Equal(Tuple.Create(double.MaxValue, 0), other.Shift());
        }

        [Fact]
        public void A_less_urgent_task_at_the_same_pace_is_warned_of()
        {
            var later = Move(Cyclic("TaskFast", "2 ms", 1), Cyclic("TaskComm", "2 ms", 5));
            Assert.Equal("runs every 2 ms as now, priority 5 instead of 1", later.Rhythm());
            Assert.Equal("less urgent at the same pace: it now waits for the tasks it held up", later.Warning());
            Assert.Equal("less urgent at the same pace: it now waits for the tasks it held up",
                Move(new PlcTask { Name = "TaskFree", Kind = "Freewheeling", Priority = 2 }, new PlcTask { Name = "TaskIdle", Kind = "Freewheeling", Priority = 9 }).Warning());
            // At another pace less urgency is what a slower task brings: the interval says it.
            Assert.Null(Move(Cyclic("TaskA", "10 ms", 2), Cyclic("TaskB", "15 ms", 4)).Warning());
            Assert.Equal("runs 5 times less often: it reacts that much later", Move(Cyclic("TaskA", "10 ms", 2), Cyclic("TaskB", "50 ms", 4)).Warning());
            Assert.Null(Move(Cyclic("TaskA", "2 ms", 3), Cyclic("TaskB", "2 ms", 3)).Warning());
            // Without an interval nothing says the pace is the same.
            Assert.Null(Move(new PlcTask { Name = "TaskA", Kind = "Cyclic", Priority = 1 }, new PlcTask { Name = "TaskB", Kind = "Cyclic", Priority = 5 }).Warning());
        }

        [Fact]
        public void A_program_code_calls_never_moves_on_its_own_the_programs_that_call_it_do()
        {
            var files = new Dictionary<string, string>
            {
                ["Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nPRG_Status();\n",
                ["Slow.st"] = "PROGRAM Slow\nVAR\n    a : FB_A;\n    b : FB_B;\nEND_VAR\n// --- implementation ---\na();\nb();\n",
                ["PRG_Status.st"] = "PROGRAM PRG_Status\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\nn := n + 1;\n",
                ["FB_A.st"] = "FUNCTION_BLOCK FB_A\n// --- implementation ---\nPRG_Status();\nEND_FUNCTION_BLOCK\n",
                ["FB_B.st"] = "FUNCTION_BLOCK FB_B\n// --- implementation ---\nPRG_Status();\nEND_FUNCTION_BLOCK\n",
            };
            var root = Folder(files, view =>
            {
                Task(view, "TaskFast", 1, 10, "Fast");
                Task(view, "TaskSlow", 2, 10, "Slow");
            });
            try
            {
                var access = TaskDiagram.Access(Snapshot.Read(Path.Combine(root, "project-view")));
                // Out of TaskFast the program that calls it; out of TaskSlow neither block alone fixes anything, the program does.
                Assert.Equal(new[] { "Fast=TaskSlow", "Slow=TaskFast" }, access.Moves(hazard => false).Select(move => move.ToString()));
                Assert.Equal("PRG_Status is a program no task lists: it runs in the task of the code that calls it; move a program or function block that calls it",
                    Assert.Throws<InvalidOperationException>(() => access.With(new[] { TaskMove.Parse("PRG_Status=TaskFast") })).Message);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void A_program_one_block_calls_moves_with_that_block()
        {
            var files = new Dictionary<string, string>
            {
                ["Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nPRG_Status();\n",
                ["Slow.st"] = "PROGRAM Slow\nVAR\n    a : FB_A;\nEND_VAR\n// --- implementation ---\na();\n",
                ["PRG_Status.st"] = "PROGRAM PRG_Status\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\nn := n + 1;\n",
                ["FB_A.st"] = "FUNCTION_BLOCK FB_A\n// --- implementation ---\nPRG_Status();\nEND_FUNCTION_BLOCK\n",
            };
            var root = Folder(files, view =>
            {
                Task(view, "TaskFast", 1, 10, "Fast");
                Task(view, "TaskSlow", 2, 10, "Slow");
            });
            try
            {
                var access = TaskDiagram.Access(Snapshot.Read(Path.Combine(root, "project-view")));
                // Out of TaskSlow the block that calls it, not Slow: the same with less code.
                Assert.Equal(new[] { "Fast=TaskSlow", "FB_A=TaskFast" }, access.Moves(hazard => false).Select(move => move.ToString()));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void The_hint_draws_the_first_move_with_nothing_to_warn_of()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    a : INT;\n    b : INT;\n    c : INT;\nEND_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nGVL.a := 1;\nGVL.b := 1;\n",
                ["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nGVL.a := 2;\nGVL.b := 2;\nGVL.c := 2;\n",
                ["Peer.st"] = "PROGRAM Peer\n// --- implementation ---\nGVL.c := 3;\n",
            };
            var root = Folder(files, view =>
            {
                Task(view, "TaskFast", 1, 10, "Fast");
                Task(view, "TaskSlow", 2, 20, "Slow");
                Task(view, "TaskPeer", 2, 20, "Peer");
            });
            try
            {
                var (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                var lines = output.Replace("\r\n", "\n").Split('\n');
                // The two that fix most are warned of; the first of those that fix one is not.
                Assert.StartsWith("move Fast=TaskSlow: fixes 2, adds 0", lines.First(line => line.StartsWith("move ", StringComparison.Ordinal)));
                Assert.Contains("move Peer=TaskSlow: fixes 1, adds 0; from TaskPeer to TaskSlow: runs every 20 ms as now, priority 2 as now", lines);
                Assert.Equal("draw one before and after: cts diagram tasks --move Peer=TaskSlow", lines.Last(line => line.Length > 0));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void The_hint_draws_the_first_move_when_it_is_the_mildest()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    a : INT;\nEND_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nGVL.a := 1;\n",
                ["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nGVL.a := 2;\n",
            };
            var root = Folder(files, view =>
            {
                Task(view, "TaskFast", 1, 10, "Fast");
                Task(view, "TaskSlow", 2, 20, "Slow");
            });
            try
            {
                var (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                var lines = output.Replace("\r\n", "\n").Split('\n');
                Assert.Equal(2, lines.Count(line => line.StartsWith("move ", StringComparison.Ordinal)));
                Assert.Equal(2, lines.Count(line => line.Contains("[WARN]")));
                Assert.StartsWith("move Fast=TaskSlow: ", lines.First(line => line.StartsWith("move ", StringComparison.Ordinal)));
                Assert.Equal("draw one before and after: cts diagram tasks --move Fast=TaskSlow", lines.Last(line => line.Length > 0));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void A_warning_weighs_by_what_it_is_about_and_two_add_up()
        {
            double Of(PlcTask from, PlcTask to) => Move(from, to).Severity();
            var none = Of(Cyclic("TaskA", "2 ms", 3), Cyclic("TaskB", "2 ms", 3));
            var later = Of(Cyclic("TaskA", "2 ms", 1), Cyclic("TaskB", "2 ms", 5));
            var urgent = Of(Cyclic("TaskA", "2 ms", 5), Cyclic("TaskB", "2 ms", 1));
            var twice = Of(Cyclic("TaskA", "10 ms", 2), Cyclic("TaskB", "20 ms", 2));
            var half = Of(Cyclic("TaskA", "20 ms", 2), Cyclic("TaskB", "10 ms", 2));
            var many = Of(Cyclic("TaskA", "50 ms", 2), Cyclic("TaskB", "2 ms", 2));
            var hundred = Of(Cyclic("TaskA", "2 ms", 2), Cyclic("TaskB", "200 ms", 2));
            var kind = Of(Cyclic("TaskA", "2 ms", 2), new PlcTask { Name = "TaskB", Kind = "Freewheeling", Priority = 2 });
            Assert.Equal(0, none);
            Assert.True(none < later && later < urgent && urgent < twice && twice < many && many < hundred && hundred < kind);
            Assert.Equal(twice, half);
            // Twice as often and more urgent: both weigh.
            Assert.Equal(twice + urgent, Of(Cyclic("TaskA", "20 ms", 5), Cyclic("TaskB", "10 ms", 1)));
        }

        [Fact]
        public void A_pace_that_is_not_an_interval_weighs_more_than_any_change_of_interval()
        {
            double Of(PlcTask from, PlcTask to) => Move(from, to).Severity();
            var free = new PlcTask { Name = "TaskFree", Kind = "Freewheeling", Priority = 2 };
            Assert.True(Of(Cyclic("TaskA", "1 ms", 2), Cyclic("TaskB", "10 s", 2)) < Of(Cyclic("TaskA", "1 ms", 2), free));
        }

        [Fact]
        public void A_change_of_interval_shifts_as_far_either_way()
        {
            foreach (var (a, b) in new[] { ("10 ms", "100 ms"), ("10 ms", "15 ms"), ("2 ms", "5 ms"), ("20 ms", "50 ms") })
                Assert.Equal(Move(Cyclic("TaskA", a, 2), Cyclic("TaskB", b, 2)).Shift().Item1, Move(Cyclic("TaskA", b, 2), Cyclic("TaskB", a, 2)).Shift().Item1);
        }

        [Fact]
        public void Another_pace_of_the_same_kind_says_both_paces()
        {
            Assert.Equal("runs on event bStop instead of on event bStart: how often it runs changes",
                Move(new PlcTask { Name = "TaskA", Kind = "Event", Event = "bStart", Priority = 2 }, new PlcTask { Name = "TaskB", Kind = "Event", Event = "bStop", Priority = 2 }).Warning());
            Assert.Equal("runs every 10 ms instead of at a pace not known: how often it runs changes",
                Move(new PlcTask { Name = "TaskA", Kind = "Cyclic", Priority = 2 }, Cyclic("TaskB", "10 ms", 2)).Warning());
        }

        [Fact]
        public void A_priority_not_known_shifts_no_steps()
        {
            Assert.Equal(0, Move(new PlcTask { Name = "TaskA", Kind = "Cyclic", Interval = "10 ms" }, Cyclic("TaskB", "10 ms", 10)).Shift().Item2);
        }

        [Fact]
        public void The_hint_draws_a_move_that_adds_nothing_before_a_milder_one_that_adds()
        {
            var hazard = new TaskHazard { Kind = TaskHazard.Written };
            var clean = Move(Cyclic("TaskA", "10 ms", 2), Cyclic("TaskB", "20 ms", 2));
            clean.Fixed = new List<TaskHazard> { hazard };
            clean.Added = new List<TaskHazard>();
            var adding = Move(Cyclic("TaskA", "10 ms", 2), Cyclic("TaskC", "10 ms", 2));
            adding.Fixed = new List<TaskHazard> { hazard, hazard, hazard };
            adding.Added = new List<TaskHazard> { hazard };
            Assert.Same(clean, Cts.Cli.DiagramCommand.Drawn(new List<TaskMove> { adding, clean }));
        }

        [Fact]
        public void When_every_move_is_warned_of_the_hint_draws_the_mildest_of_those_shown()
        {
            // Fast=TaskSlow fixes most but halves the pace; Peer=TaskSlow fixes one, only less
            // urgent at the same pace, milder than Slow=TaskPeer, more urgent.
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    a : INT;\n    b : INT;\n    c : INT;\nEND_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nGVL.a := 1;\nGVL.b := 1;\n",
                ["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nGVL.a := 2;\nGVL.b := 2;\nGVL.c := 2;\n",
                ["Peer.st"] = "PROGRAM Peer\n// --- implementation ---\nGVL.c := 3;\n",
            };
            var root = Folder(files, view =>
            {
                Task(view, "TaskFast", 1, 10, "Fast");
                Task(view, "TaskSlow", 2, 20, "Slow");
                Task(view, "TaskPeer", 1, 20, "Peer");
            });
            try
            {
                var (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                var lines = output.Replace("\r\n", "\n").Split('\n');
                var moves = lines.Where(line => line.StartsWith("move ", StringComparison.Ordinal)).ToList();
                Assert.Equal(moves.Count, lines.Count(line => line.Contains("[WARN]")));
                Assert.StartsWith("move Fast=TaskSlow: fixes 2, adds 0", moves[0]);
                Assert.Contains(moves, line => line.StartsWith("move Peer=TaskSlow: fixes 1, adds 0", StringComparison.Ordinal));
                Assert.Equal("draw one before and after: cts diagram tasks --move Peer=TaskSlow", lines.Last(line => line.Length > 0));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void A_hazard_the_rules_would_not_report_is_not_counted_as_added()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL_Shown.st"] = "VAR_GLOBAL\n    a : INT;\nEND_VAR\n",
                ["GVL_Known.st"] = "// cts:ignore-file CTS0102 -- written by both on purpose\nVAR_GLOBAL\n    b : INT;\nEND_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nGVL_Shown.a := 1;\nGVL_Known.b := 1;\n",
                ["Fast2.st"] = "PROGRAM Fast2\n// --- implementation ---\nGVL_Known.b := 2;\n",
                ["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nGVL_Shown.a := 2;\n",
            };
            var root = Folder(files, view =>
            {
                Task(view, "TaskFast", 1, 10, "Fast", "Fast2");
                Task(view, "TaskSlow", 1, 10, "Slow");
            });
            try
            {
                // Out of TaskFast, Fast leaves Fast2 the only other writer of a variable the directive hides.
                var (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains("move Fast=TaskSlow: fixes 1, adds 0", output);
                Assert.DoesNotContain("new: CTS0102 'GVL_Known.b'", output);
                // Drawn moved, the hazard it makes is not one to move for.
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--move", "Fast=TaskSlow", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" moves=0", output);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void A_hazard_the_rules_do_not_report_is_not_counted_as_fixed()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL_Shown.st"] = "VAR_GLOBAL\n    a : INT;\nEND_VAR\n",
                ["GVL_Known.st"] = "// cts:ignore-file CTS0102 -- written by both on purpose\nVAR_GLOBAL\n    b : INT;\nEND_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nGVL_Shown.a := 1;\nGVL_Known.b := 1;\n",
                ["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nGVL_Shown.a := 2;\nGVL_Known.b := 2;\n",
            };
            var root = Folder(files, view =>
            {
                Task(view, "TaskFast", 1, 10, "Fast");
                Task(view, "TaskSlow", 1, 10, "Slow");
            });
            try
            {
                var (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains("move Fast=TaskSlow: fixes 1, adds 0", output);
                Assert.Contains("fixed: CTS0102 'GVL_Shown.a'", output);
                Assert.DoesNotContain("fixed: CTS0102 'GVL_Known.b'", output);

                // Once the baseline holds the other one too, there is nothing left to fix.
                Assert.Equal(0, CliTests.RunLocal("analyze", "baseline", "create", "--workspace", root).code);
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" moves=0", output);
                var page = Path.Combine(root, "page.html");
                (code, output, _) = CliTests.RunLocal("diagram", "view", "--out", page, "--no-open", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" moves=0 ", output);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void A_hazard_the_rules_do_not_report_is_neither_counted_nor_red_in_the_drawing()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL_Shown.st"] = "VAR_GLOBAL\n    a : INT;\nEND_VAR\n",
                ["GVL_Known.st"] = "// cts:ignore-file CTS0102 -- written by both on purpose\nVAR_GLOBAL\n    b : INT;\nEND_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nGVL_Shown.a := 1;\nGVL_Known.b := 1;\n",
                ["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nGVL_Shown.a := 2;\nGVL_Known.b := 2;\n",
            };
            var root = Folder(files, view =>
            {
                Task(view, "TaskFast", 1, 10, "Fast");
                Task(view, "TaskSlow", 1, 10, "Slow");
            });
            try
            {
                var (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" hazards=1", output);
                Assert.Contains("[(\"GVL_Shown<br>1 hazard\")]", output);
                Assert.Contains("[(\"GVL_Known\")]", output);
                // Only the two lines to GVL_Shown are red.
                Assert.Contains("linkStyle 2,3 stroke:#c62828", output);
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" hazards=1 moves=2", output);
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--move", "Fast=TaskSlow", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" hazards=0 ", output);
                Assert.Contains(" hazards_before=1", output);
                Assert.DoesNotContain("GVL_Known<br>1 hazard", output);
                var page = Path.Combine(root, "page.html");
                (code, output, _) = CliTests.RunLocal("diagram", "view", "--out", page, "--no-open", "--workspace", root);
                Assert.True(code == 0, output);
                var html = File.ReadAllText(page);
                Assert.Contains("GVL_Shown\\u003cbr>1 hazard → 0", html);
                Assert.DoesNotContain("GVL_Known\\u003cbr>1 hazard", html);

                // A rule turned off, and the baseline, hide it the same way.
                File.WriteAllText(Path.Combine(root, "cds-text-sync.json"), "{\"analyze\": {\"rules\": {\"CTS0102\": {\"enabled\": false}}}}");
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" hazards=0", output);
                File.Delete(Path.Combine(root, "cds-text-sync.json"));
                Assert.Equal(0, CliTests.RunLocal("analyze", "baseline", "create", "--workspace", root).code);
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" hazards=0 moves=0", output);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void A_hazard_analyze_suppresses_is_neither_counted_nor_fixed_by_a_move()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL_Shown.st"] = "VAR_GLOBAL\n    a : INT;\nEND_VAR\n",
                ["GVL_Known.st"] = "VAR_GLOBAL\n    b : INT;\nEND_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nGVL_Shown.a := 1;\nGVL_Known.b := 1;\n",
                ["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nGVL_Shown.a := 2;\nGVL_Known.b := 2;\n",
            };
            var root = Folder(files, view =>
            {
                Task(view, "TaskFast", 1, 10, "Fast");
                Task(view, "TaskSlow", 1, 10, "Slow");
            });
            try
            {
                // cts analyze reports both hazards, and a suppression decides one of them.
                var (code, output, _) = CliTests.RunLocal("analyze", "--workspace", root, "--json", "--fail-on", "never");
                Assert.Equal(0, code);
                var reported = AnalysisReport.Parse(output).Findings.Where(finding => finding.RuleId == "CTS0102").ToList();
                Assert.Equal(2, reported.Count);
                var known = reported.Single(finding => finding.Message.Contains("GVL_Known.b"));
                var decisions = Path.Combine(root, "decisions.json");
                File.WriteAllText(decisions, AnalysisReport.Decisions(new[] { known }, "suppress", " written by both on purpose "));
                Assert.Equal(0, CliTests.RunLocal("analyze", "triage", "--workspace", root, "--apply", decisions).code);
                (code, output, _) = CliTests.RunLocal("analyze", "--workspace", root, "--json", "--fail-on", "never");
                Assert.Equal(0, code);
                var after = AnalysisReport.Parse(output);
                var left = Assert.Single(after.Findings, finding => finding.RuleId == "CTS0102");
                Assert.Contains("GVL_Shown.a", left.Message);
                Assert.Equal(1, after.Suppressed);

                // The task diagram counts the hazard cts analyze reports, not the suppressed one.
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" hazards=1", output);

                // And the move fixes the one it reports, nothing the suppression holds.
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" hazards=1 ", output);
                Assert.Contains("move Fast=TaskSlow: fixes 1, adds 0", output);
                Assert.Contains("fixed: CTS0102 'GVL_Shown.a'", output);
                Assert.DoesNotContain("GVL_Known.b", output);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void Of_two_hazards_the_baseline_cannot_tell_apart_only_those_it_holds_are_hidden()
        {
            // Two applications run the same programs from the POU pool: each
            // has the hazard, and both findings have one fingerprint but for
            // their number.
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    a : INT;\nEND_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nGVL.a := 1;\n",
                ["Slow.st"] = "PROGRAM Slow\n// --- implementation ---\nGVL.a := 2;\n",
            };
            var root = Folder(files, view =>
            {
                AnalyzeTests.WriteTask(view, "TaskFast", 1, new[] { "Fast" }, "App1");
                AnalyzeTests.WriteTask(view, "TaskSlow", 2, new[] { "Slow" }, "App1");
            });
            try
            {
                Assert.Equal(0, CliTests.RunLocal("analyze", "baseline", "create", "--workspace", root).code);
                var view = Path.Combine(root, "project-view");
                AnalyzeTests.WriteTask(view, "TaskA", 1, new[] { "Fast" }, "App2");
                AnalyzeTests.WriteTask(view, "TaskB", 2, new[] { "Slow" }, "App2");
                // cts analyze hides the first, as the baseline numbered it, and reports the other.
                var (code, output, _) = CliTests.RunLocal("analyze", "--workspace", root);
                Assert.Contains("findings=1 ", output);
                var reported = Assert.Single(output.Split('\n').Where(line => line.StartsWith("[CTS0102]", StringComparison.Ordinal)));
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" hazards=1", output);
                // The moves fix the one it reports.
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" hazards=1 ", output);
                Assert.Contains("  fixed: CTS0102 'GVL.a'", output);
                var task = reported.Contains("'TaskA'") ? "'TaskA'" : "'TaskFast'";
                Assert.All(output.Split('\n').Where(line => line.StartsWith("  fixed: ", StringComparison.Ordinal)), line => Assert.Contains(task, line));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
