using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Analysis;
using Cts.Docs;
using Xunit;

namespace Cts.Agent.Tests
{
    // What `cts diagram tasks --moves` proposes: a program or block, never a
    // function, method or action, with how often and how urgently it then runs.
    public class MovesTests
    {
        // A task of *kind* ("Cyclic", "Freewheeling") every *time* (as the
        // task editor writes it: "10" or "T#200ms"), at *priority*.
        static void Task(string root, string name, string kind, int priority, string time, params string[] programs)
        {
            var folder = Path.Combine(root, "Device", "PLC Logic", "Application", "Task Configuration");
            Directory.CreateDirectory(folder);
            var pous = string.Concat(programs.Select(program => "<Single><Single Name=\"Name\" Type=\"string\">" + program + "</Single></Single>"));
            var unit = time.Contains("#") ? "" : "ms";
            File.WriteAllText(Path.Combine(folder, name + ".xml"),
                "<Single><Single Name=\"MetaObject\"><Single Name=\"Name\" Type=\"string\">" + name + "</Single></Single><Single Name=\"Object\">"
                + "<Single Name=\"Kindoftask\">" + kind + "</Single><Single Name=\"Priority\" Type=\"string\">" + priority + "</Single>"
                + "<Single Name=\"Interval\"><Single Name=\"Time\" Type=\"string\">" + time + "</Single><Single Name=\"Unit\" Type=\"string\">" + unit + "</Single></Single>"
                + "<List Name=\"PouList\">" + pous + "</List></Single>"
                + "<Array Name=\"Path\"><Single>Device</Single><Single>PLC Logic</Single><Single>Application</Single><Single>Task Configuration</Single></Array></Single>");
        }

        // The project's tasks and code, read the way `cts diagram tasks` reads them.
        static T With<T>(Action<string> tasks, Dictionary<string, string> files, Func<TaskAccess, T> ask)
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-moves-" + Guid.NewGuid().ToString("N"));
            try
            {
                tasks(root);
                return ask(TaskDiagram.Access(Snapshot.Build(root, files).Built()));
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        static PlcTask Cyclic(string name, string interval, int priority) => new PlcTask { Name = name, Kind = "Cyclic", Interval = interval, Priority = priority };

        static TaskMove Move(PlcTask from, PlcTask to) => new TaskMove { From = new List<PlcTask> { from }, To = to };

        [Fact]
        public void A_function_or_method_never_moves_the_block_that_calls_them_does()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\n    nOther : INT;\nEND_VAR\n",
                ["Fast.st"] = "PROGRAM Fast\nVAR\n    a : FB_A;\n    b : FB_B;\n    c : FB_C;\nEND_VAR\n// --- implementation ---\nGVL.nCount := 1;\nGVL.nOther := 1;\na();\nb();\nc();\n",
                ["Slow.st"] = "PROGRAM Slow\nVAR\n    fbLog : FB_Log;\nEND_VAR\n// --- implementation ---\nfbLog();\n",
                ["FB_Log.st"] = "FUNCTION_BLOCK FB_Log\n// --- implementation ---\nSave();\nF_Bump();\nEND_FUNCTION_BLOCK\n\nMETHOD Save\n// --- implementation ---\nGVL.nCount := 0;\nEND_METHOD\n",
                ["F_Bump.st"] = "FUNCTION F_Bump : BOOL\n// --- implementation ---\nGVL.nOther := 2;\n",
                ["FB_A.st"] = "FUNCTION_BLOCK FB_A\n// --- implementation ---\nEND_FUNCTION_BLOCK\n",
                ["FB_B.st"] = "FUNCTION_BLOCK FB_B\n// --- implementation ---\nEND_FUNCTION_BLOCK\n",
                ["FB_C.st"] = "FUNCTION_BLOCK FB_C\n// --- implementation ---\nEND_FUNCTION_BLOCK\n",
            };
            var (moves, refusals) = With(root =>
            {
                Task(root, "TaskFast", "Cyclic", 1, "10", "Fast");
                Task(root, "TaskSlow", "Cyclic", 2, "20", "Slow");
            }, files, access => (access.Moves().Select(move => move + " " + move.Fixed.Count + "/" + move.Added.Count).ToList(),
                new[] { "FB_Log.Save", "F_Bump" }.Select(code => Assert.Throws<InvalidOperationException>(() => access.With(new[] { TaskMove.Parse(code + "=TaskFast") })).Message).ToList()));
            // The block that calls them, not Save or F_Bump; Slow and Fast do as much with more code.
            Assert.Equal(new[] { "FB_Log=TaskFast 2/0" }, moves);
            Assert.Equal(new[]
            {
                "FB_Log.Save is a method: it runs in the task of the code that calls it; move a program or function block that calls it",
                "F_Bump is a function: it runs in the task of the code that calls it; move a program or function block that calls it",
            }, refusals);
        }

        [Fact]
        public void A_program_called_from_several_blocks_of_a_task_moves_through_them_not_on_its_own()
        {
            var files = new Dictionary<string, string>
            {
                ["Fast.st"] = "PROGRAM Fast\n// --- implementation ---\nPRG_Status();\n",
                ["Slow.st"] = "PROGRAM Slow\nVAR\n    a : FB_A;\n    b : FB_B;\nEND_VAR\n// --- implementation ---\na();\nb();\n",
                ["PRG_Status.st"] = "PROGRAM PRG_Status\nVAR\n    n : INT;\nEND_VAR\n// --- implementation ---\nn := n + 1;\n",
                ["FB_A.st"] = "FUNCTION_BLOCK FB_A\n// --- implementation ---\nPRG_Status();\nEND_FUNCTION_BLOCK\n",
                ["FB_B.st"] = "FUNCTION_BLOCK FB_B\n// --- implementation ---\nPRG_Status();\nEND_FUNCTION_BLOCK\n",
            };
            var moves = With(root =>
            {
                Task(root, "TaskFast", "Cyclic", 1, "10", "Fast");
                Task(root, "TaskSlow", "Cyclic", 2, "10", "Slow");
            }, files, access => access.Moves().Select(move => move.ToString()).ToList());
            // Out of TaskFast it is one call; out of TaskSlow two blocks call it,
            // and moving one of them fixes nothing. Slow fixes it, but more urgent.
            Assert.Equal(new[] { "PRG_Status=TaskSlow" }, moves);
        }

        [Fact]
        public void A_move_says_how_often_and_how_urgently_the_code_runs_and_warns_of_a_change_that_may_not_suit_it()
        {
            var faster = Move(Cyclic("TaskSlow", "50 ms", 10), Cyclic("TaskFast", "2 ms", 1));
            Assert.Equal("runs every 2 ms instead of 50 ms, priority 1 instead of 10", faster.Rhythm());
            Assert.Equal("runs 25 times as often: its run time weighs on TaskFast's 2 ms cycle; more urgent: it now holds up the tasks it waited for", faster.Warning());
            var slower = Move(Cyclic("TaskFast", "2 ms", 1), Cyclic("TaskSlow", "100 ms", 31));
            Assert.Equal("runs every 100 ms instead of 2 ms, priority 31 instead of 1", slower.Rhythm());
            Assert.Equal("runs 50 times less often: it reacts that much later", slower.Warning());
            // The same interval at a lower priority, or a little faster: nothing to warn of.
            var calmer = Move(Cyclic("TaskFast", "2 ms", 1), Cyclic("TaskComm", "2 ms", 5));
            Assert.Equal("runs every 2 ms as now, priority 5 instead of 1", calmer.Rhythm());
            Assert.Null(calmer.Warning());
            Assert.Null(Move(Cyclic("TaskA", "15 ms", 2), Cyclic("TaskB", "10 ms", 2)).Warning());
            // A literal the task editor wrote as such still reads as a time.
            var literal = Move(Cyclic("TaskSlow", "t#1s500ms", 3), Cyclic("TaskFast", "500 ms", 3));
            Assert.Equal("runs every 500 ms instead of t#1s500ms, priority 3 as now", literal.Rhythm());
            Assert.Equal("runs 3 times as often: its run time weighs on TaskFast's 500 ms cycle", literal.Warning());
            var free = Move(new PlcTask { Name = "TaskFree", Kind = "Freewheeling", Priority = 4 }, Cyclic("TaskFast", "10 ms", 4));
            Assert.Equal("runs every 10 ms instead of freewheeling, priority 4 as now", free.Rhythm());
            Assert.Equal("runs in a cyclic task instead of a freewheeling one: how often it runs changes", free.Warning());
        }

        [Fact]
        public void Among_moves_that_fix_as_much_the_least_change_of_rhythm_comes_first_and_a_literal_interval_reads_in_ms()
        {
            var files = new Dictionary<string, string>
            {
                ["GVL.st"] = "VAR_GLOBAL\n    nCount : INT;\nEND_VAR\n",
                ["Comm.st"] = "PROGRAM Comm\n// --- implementation ---\nGVL.nCount := 1;\n",
                ["Motion.st"] = "PROGRAM Motion\nVAR\n    a : FB_A;\n    b : FB_B;\nEND_VAR\n// --- implementation ---\nGVL.nCount := 2;\na();\nb();\n",
                ["FB_A.st"] = "FUNCTION_BLOCK FB_A\n// --- implementation ---\nEND_FUNCTION_BLOCK\n",
                ["FB_B.st"] = "FUNCTION_BLOCK FB_B\n// --- implementation ---\nEND_FUNCTION_BLOCK\n",
            };
            var entries = With(root =>
            {
                Task(root, "TaskMotion", "Cyclic", 1, "T#200ms", "Motion");
                Task(root, "TaskComm", "Cyclic", 5, "T#200ms", "Comm");
            }, files, access => access.Moves().Select(TaskDiagram.Entry).ToList());
            // Motion takes more code along but runs no more urgently; Comm would hold Motion up.
            Assert.Equal(new object[] { "Motion=TaskComm", "Comm=TaskMotion" }, entries.Select(entry => entry["move"]));
            Assert.Equal("TaskMotion", entries[0]["from"]);
            Assert.Equal("TaskComm", entries[0]["to"]);
            Assert.Equal("runs every 200 ms as now, priority 5 instead of 1", entries[0]["rhythm"]);
            Assert.False(entries[0].ContainsKey("warning"));
            Assert.Equal(new[] { "CTS0102 'GVL.nCount' written by 'TaskMotion' and 'TaskComm'" }, (List<string>)entries[0]["fixed"]);
            Assert.Empty((List<string>)entries[0]["new"]);
            Assert.Equal("runs every 200 ms as now, priority 1 instead of 5", entries[1]["rhythm"]);
            Assert.Equal("more urgent: it now holds up the tasks it waited for", entries[1]["warning"]);
        }
    }
}
