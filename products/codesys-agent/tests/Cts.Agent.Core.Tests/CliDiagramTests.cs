using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Cts.Agent.Tests
{
    public class CliDiagramTests : IDisposable
    {
        readonly string folder = Path.Combine(Path.GetTempPath(), "cts-diagram-" + Path.GetRandomFileName());
        readonly string view;

        public CliDiagramTests()
        {
            view = Path.Combine(folder, "project-view");
            Directory.CreateDirectory(Path.Combine(view, "App", "Task Configuration"));
            File.WriteAllText(Path.Combine(view, "App", "Task Configuration", "MainTask.xml"),
                "<Single><List Name=\"PouList\"><Single><Single Name=\"Name\" Type=\"string\">MAIN</Single></Single><Single><Single Name=\"Name\" Type=\"string\">CFC_Main</Single></Single></List></Single>");
            Source("App/MAIN.st", "PROGRAM MAIN\nVAR\n    fbLine : FB_Line;\nEND_VAR\n// --- implementation ---\nfbLine(xStart := TRUE);\nF_Scale(1.0);\n");
            Source("App/FB_Base.st", "FUNCTION_BLOCK FB_Base\nVAR_INPUT\n    xStart : BOOL;\nEND_VAR\nVAR_OUTPUT\n    sError : STRING(80);\nEND_VAR\n// --- implementation ---\nM_Clear();\nEND_FUNCTION_BLOCK\n\n"
                + "METHOD M_Clear : BOOL\n// --- implementation ---\nM_Clear := TRUE;\nEND_METHOD\n");
            Source("App/FB_Motor.st", "FUNCTION_BLOCK FB_Motor EXTENDS FB_Base IMPLEMENTS I_Drive\nVAR_IN_OUT\n    stCell : ST_Cell;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n");
            Source("App/I_Drive.st", "INTERFACE I_Drive\nEND_INTERFACE\n");
            Source("App/ST_Cell.st", "TYPE ST_Cell :\nSTRUCT\n    rLevel : REAL;\nEND_STRUCT\nEND_TYPE\n");
            Source("App/FB_Line.st", "FUNCTION_BLOCK FB_Line\nVAR_INPUT\n    xStart : BOOL;\nEND_VAR\nVAR\n    aMotors : ARRAY[1..2] OF FB_Motor;\n    fbFirst : FB_Base;\n    fbSecond : FB_Base;\n    fbThird : FB_Base;\n    fbFourth : FB_Base;\n    pDrive : POINTER TO FB_Base;\n    itfDrive : I_Drive;\n    tonWait : TON;\nEND_VAR\n"
                + "// --- implementation ---\nfbFirst(xStart := xStart);\nEND_FUNCTION_BLOCK\n");
            // Nine valves a program runs and that each hold a cell.
            for (var valve = 1; valve <= 9; valve++)
                Source("App/FB_Valve" + valve + ".st", "FUNCTION_BLOCK FB_Valve" + valve + "\nVAR\n    stCell : ST_Cell;\nEND_VAR\n// --- implementation ---\nEND_FUNCTION_BLOCK\n");
            Source("App/PRG_Valves.st", "PROGRAM PRG_Valves\nVAR\n" + string.Concat(Enumerable.Range(1, 9).Select(valve => "    fbValve" + valve + " : FB_Valve" + valve + ";\n"))
                + "END_VAR\n// --- implementation ---\n" + string.Concat(Enumerable.Range(1, 9).Select(valve => "fbValve" + valve + "();\n")));
            Source("App/F_Scale.st", "FUNCTION F_Scale : REAL\nVAR_INPUT\n    rIn : REAL;\nEND_VAR\n// --- implementation ---\nF_Scale := rIn;\nEND_FUNCTION\n");
        }

        public void Dispose()
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        void Source(string path, string text) => File.WriteAllText(Path.Combine(view, path), text);

        [Fact]
        public void A_class_diagram_shows_what_a_block_extends_implements_holds_and_refers_to()
        {
            var (code, output, _) = CliTests.RunLocal("diagram", "classes", "FB_Line", "--workspace", folder);
            Assert.True(code == 0, output);
            Assert.Contains("classDiagram", output);
            Assert.Contains("    FB_Line *-- FB_Motor : aMotors[1..2]", output);
            Assert.Contains("    FB_Line --> FB_Base : pDrive", output);
            Assert.Contains("    FB_Line --> I_Drive : itfDrive", output);
            Assert.Contains("    MAIN *-- FB_Line : fbLine", output);
            // Four blocks of one type: one line, three names and the count of the rest.
            Assert.Contains("    FB_Line *-- FB_Base : fbFirst, fbSecond, fbThird +1", output);
            // Two relations away: not drawn at depth 1.
            Assert.DoesNotContain("class ST_Cell", output);
            // Two of its neighbours: no line between them.
            Assert.DoesNotContain("FB_Base <|-- FB_Motor", output);
            (_, output, _) = CliTests.RunLocal("diagram", "classes", "FB_Motor", "--workspace", folder);
            Assert.Contains("    FB_Base <|-- FB_Motor", output);
            Assert.Contains("    I_Drive <|.. FB_Motor", output);
            Assert.Contains("    FB_Motor --> ST_Cell : stCell", output);
            // A type with parentheses would read as a method.
            Assert.Contains("        +out sError : STRING[80]", output);
            Assert.Contains("        +M_Clear() BOOL", output);
            Assert.Contains("        <<interface>>", output);
            // Nine blocks that hold a cell and nothing else drawn: one list.
            (_, output, _) = CliTests.RunLocal("diagram", "classes", "ST_Cell", "--workspace", folder);
            Assert.Contains("classes=11 relations=10", output);
            Assert.Contains("    class list__1[\"9 function blocks\"] {\n        FB_Valve1 : stCell\n", output);
            Assert.Contains("    list__1 *-- ST_Cell", output);
            Assert.Contains("    FB_Motor --> ST_Cell : stCell", output);
            Assert.DoesNotContain("class FB_Valve1", output);
            // The whole project: inheritance only, no members.
            (_, output, _) = CliTests.RunLocal("diagram", "classes", "--workspace", folder);
            Assert.Contains("classes=3 relations=2", output);
            Assert.DoesNotContain("aMotors", output);
            (code, _, var error) = CliTests.RunLocal("diagram", "classes", "F_Scale", "--workspace", folder);
            Assert.Equal(1, code);
            Assert.Contains("no function block, interface, structure or program is named F_Scale", error);
        }

        [Fact]
        public void A_call_diagram_runs_from_the_tasks_down_and_says_what_it_leaves_out()
        {
            var (code, output, _) = CliTests.RunLocal("diagram", "calls", "--workspace", folder);
            Assert.True(code == 0, output);
            Assert.Contains("ok diagram-calls tasks=1 objects=5 calls=5 cut=1", output);
            Assert.Contains("    n1{{\"task MainTask\"}}", output);
            Assert.Contains("    n2[[\"MAIN\"]]", output);
            // A program the task calls that has no text in the folder.
            Assert.Contains("    n3[\"CFC_Main (no text)\"]", output);
            Assert.Contains("    n5(\"F_Scale\")", output);
            // Three calls down from the task: the method FB_Base calls is left out.
            Assert.Contains("    n6[\"FB_Base +1\"]", output);
            (_, output, _) = CliTests.RunLocal("diagram", "calls", "--depth", "4", "--workspace", folder);
            Assert.Contains("([\"FB_Base.M_Clear\"])", output);
            (_, output, _) = CliTests.RunLocal("diagram", "calls", "--from", "MAIN", "--depth", "1", "--workspace", folder);
            Assert.Contains("ok diagram-calls tasks=0 objects=3 calls=2 cut=1", output);
            Assert.Contains("    n2[\"FB_Line +1\"]", output);
            // Nine blocks the program runs that call nothing: one list.
            (_, output, _) = CliTests.RunLocal("diagram", "calls", "--from", "PRG_Valves", "--workspace", folder);
            Assert.Contains("ok diagram-calls tasks=0 objects=10 calls=9 cut=0", output);
            Assert.Contains("    n2[\"9 function blocks<br>FB_Valve1<br>FB_Valve2", output);
            Assert.Contains("    n1 --> n2\n", output + "\n");
            Assert.DoesNotContain("n3", output);
            (code, _, var error) = CliTests.RunLocal("diagram", "calls", "--from", "Nothing", "--workspace", folder);
            Assert.Equal(1, code);
            Assert.Contains("no task or object is named Nothing", error);
        }

        [Fact]
        public void A_task_diagram_draws_what_tasks_share_and_since_a_commit_what_a_fix_took_away()
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-tasks-" + Path.GetRandomFileName());
            try
            {
                var tasks = Path.Combine(root, "project-view");
                AnalyzeTests.WriteTask(tasks, "TaskFast", 1, new[] { "Fast" });
                AnalyzeTests.WriteTask(tasks, "TaskSlow", 2, new[] { "Slow" });
                void Write(string name, string text) => File.WriteAllText(Path.Combine(tasks, name), text);
                Write("GVL.st", "VAR_GLOBAL\n    nCount : INT;\n    xReady : BOOL;\n    nLimit : INT;\nEND_VAR\n");
                Write("Fast.st", "PROGRAM Fast\n// --- implementation ---\nGVL.nCount := GVL.nCount + 1;\nGVL.xReady := TRUE;\nIF GVL.nCount > GVL.nLimit THEN GVL.nCount := 0; END_IF\n");
                Write("Slow.st", "PROGRAM Slow\n// --- implementation ---\nGVL.nCount := 0;\nIF GVL.xReady THEN GVL.xReady := FALSE; END_IF\nIF GVL.nLimit > 0 THEN ; END_IF\n");
                var (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--workspace", root);
                Assert.True(code == 0, output);
                // nLimit both only read: it passes nothing between them.
                Assert.Contains("ok diagram-tasks tasks=2 shared=1 hazards=2", output);
                Assert.Contains("    n1{{\"TaskFast<br>cyclic 10 ms, priority 1\"}}", output);
                Assert.Contains("    n3[(\"GVL<br>2 hazards\")]", output);
                Assert.Contains("    n1 -->|\"writes 2, reads 1\"| n3", output);
                Assert.Contains("    linkStyle 0,1 stroke:#c62828", output);
                (_, output, _) = CliTests.RunLocal("diagram", "tasks", "GVL", "--workspace", root);
                Assert.Contains("    n4[\"xReady<br>1 hazard\"]", output);
                Assert.Contains("    n2 -->|\"writes, reads\"| n4", output);
                Assert.DoesNotContain("nLimit", output);

                Git(root, "init -q");
                Git(root, "add -A");
                Git(root, "-c user.name=Fixture -c user.email=fixture@localhost commit -qm first");
                // The fix: Slow only asks for the reset, Fast does it.
                Write("Slow.st", "PROGRAM Slow\n// --- implementation ---\nIF GVL.xReady THEN ; END_IF\n");
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--since", "HEAD", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains("ok diagram-tasks tasks=2 shared=1 hazards=0 since=HEAD hazards_before=2", output);
                Assert.Contains("fixed: CTS0102 'GVL.nCount' written by 'TaskFast' and 'TaskSlow'", output);
                Assert.Contains("fixed: CTS0102 'GVL.xReady' written by 'TaskFast' and 'TaskSlow'", output);
                Assert.Contains("    n3[(\"GVL<br>2 hazards → 0\")]", output);
                Assert.Contains("    n2 -->|\"reads 1 (was writes 2, reads 1)\"| n3", output);
                // git's own index is as it was: nothing staged.
                Assert.Equal("", GitRepository.Run(root, "status --porcelain -- project-view/GVL.st").Trim());
                // The index the older version was read through is gone.
                Assert.Empty(Directory.GetFiles(Path.Combine(root, ".git", "cts")));
                (code, _, var error) = CliTests.RunLocal("diagram", "tasks", "--since", "nowhere", "--workspace", root);
                Assert.Equal(1, code);
                Assert.Contains("nowhere names no commit, branch or tag here", error);
                (code, _, error) = CliTests.RunLocal("diagram", "tasks", "Nothing", "--workspace", root);
                Assert.Equal(1, code);
                Assert.Contains("no task and no GVL two tasks share is named Nothing", error);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void Moves_name_a_program_or_block_with_its_rhythm_and_a_move_is_drawn_before_and_after()
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-moves-" + Path.GetRandomFileName());
            try
            {
                var tasks = Path.Combine(root, "project-view");
                AnalyzeTests.WriteTask(tasks, "TaskFast", 1, new[] { "Fast" });
                AnalyzeTests.WriteTask(tasks, "TaskSlow", 2, new[] { "Slow" });
                void Write(string name, string text) => File.WriteAllText(Path.Combine(tasks, name), text);
                Write("GVL.st", "VAR_GLOBAL\n    nCount : INT;\n    nShown : INT;\nEND_VAR\n");
                Write("Fast.st", "PROGRAM Fast\n// --- implementation ---\nGVL.nCount := GVL.nCount + 1;\n");
                Write("Slow.st", "PROGRAM Slow\nVAR\n    fbReset : FB_Reset;\nEND_VAR\n// --- implementation ---\nGVL.nShown := 1;\nfbReset();\nF_Show();\n");
                Write("FB_Reset.st", "FUNCTION_BLOCK FB_Reset\n// --- implementation ---\nGVL.nCount := 0;\nEND_FUNCTION_BLOCK\n");
                Write("F_Show.st", "FUNCTION F_Show : BOOL\n// --- implementation ---\nGVL.nShown := 2;\n");
                var (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--moves", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.StartsWith("ok diagram-tasks hazards=1 moves=2", output);
                Assert.Contains("move FB_Reset=TaskFast: fixes 1, adds 0; from TaskSlow to TaskFast: runs every 10 ms instead of 20 ms, priority 1 instead of 2\n"
                    + "  [WARN] runs 2 times as often: its run time weighs on TaskFast's 10 ms cycle; more urgent: it now holds up the tasks it waited for\n"
                    + "  fixed: CTS0102 'GVL.nCount' written by 'TaskFast' and 'TaskSlow'", output.Replace("\r\n", "\n"));
                Assert.Contains("move Fast=TaskSlow: fixes 1, adds 0; from TaskFast to TaskSlow: runs every 20 ms instead of 10 ms, priority 2 instead of 1\n  [WARN] runs 2 times less often: it reacts that much later", output.Replace("\r\n", "\n"));
                // Slow with FB_Reset fixes as much with more code moved.
                Assert.DoesNotContain("move Slow=", output);
                Assert.Contains("draw one before and after: cts diagram tasks --move Fast=TaskSlow", output);

                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--move", "FB_Reset=TaskFast", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains("ok diagram-tasks tasks=2 shared=0 hazards=0 move=\"FB_Reset=TaskFast\" hazards_before=1", output);
                Assert.Contains("moved FB_Reset=TaskFast: from TaskSlow to TaskFast: runs every 10 ms instead of 20 ms, priority 1 instead of 2", output);
                Assert.Contains("fixed: CTS0102 'GVL.nCount' written by 'TaskFast' and 'TaskSlow'", output);
                // Nothing is shared any more: GVL and both lines drawn as they were.
                Assert.Contains("    n3[(\"GVL<br>1 hazard → 0\")]", output);
                Assert.Contains("    n2 -.->|\"was writes 1\"| n3", output);

                foreach (var (move, said) in new[]
                {
                    ("FB_Reset", "--move takes CODE=TASK, not FB_Reset"),
                    ("FB_Reset=Nowhere", "no task is named Nowhere"),
                    ("F_Nothing=TaskFast", "no task of TaskFast's application runs F_Nothing"),
                    ("F_Show=TaskFast", "F_Show is a function: it runs in the task of the code that calls it; move a program or function block that calls it"),
                })
                {
                    (code, _, var error) = CliTests.RunLocal("diagram", "tasks", "--move", move, "--workspace", root);
                    Assert.Equal(1, code);
                    Assert.Contains(said, error);
                }
                (code, _, var refused) = CliTests.RunLocal("diagram", "tasks", "GVL", "--moves", "--workspace", root);
                Assert.Equal(1, code);
                Assert.Contains("--moves takes no NAME and no --since", refused);

                // The view lists the same moves, each drawn before and after, with its rhythm and warning.
                var page = Path.Combine(root, "page.html");
                (code, output, _) = CliTests.RunLocal("diagram", "view", "--out", page, "--no-open", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" shared=3 moves=2 ", output);
                var html = File.ReadAllText(page);
                Assert.Contains("{\"move\":\"FB_Reset=TaskFast\",\"from\":\"TaskSlow\",\"to\":\"TaskFast\",\"rhythm\":\"runs every 10 ms instead of 20 ms, priority 1 instead of 2\",\"warning\":\"runs 2 times as often", html);
                Assert.Contains("\"tasks|FB_Reset=TaskFast|0\":\"flowchart LR", html);
                Assert.Contains("was writes 1", html);

                // The change made: nothing is drawn, and the project still has its two tasks.
                Write("FB_Reset.st", "FUNCTION_BLOCK FB_Reset\n// --- implementation ---\nEND_FUNCTION_BLOCK\n");
                (code, output, _) = CliTests.RunLocal("diagram", "tasks", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.StartsWith("ok diagram-tasks tasks=2 shared=0 hazards=0", output);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void A_module_diagram_draws_which_folders_use_which_and_since_a_commit_what_a_fix_untied()
        {
            var root = Path.Combine(Path.GetTempPath(), "cts-modules-" + Path.GetRandomFileName());
            try
            {
                var project = Path.Combine(root, "project-view");
                AnalyzeTests.WriteTask(project, "MainTask", 1, new[] { "MAIN" });
                void Write(string name, string text)
                {
                    var path = Path.Combine(project, "Device", "PLC Logic", "Application", name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, text);
                }
                Write("MAIN.st", "PROGRAM MAIN\nVAR\n    fbConveyor : FB_Conveyor;\nEND_VAR\n// --- implementation ---\nfbConveyor();\n");
                Write("Conveyor/FB_Conveyor.st", "FUNCTION_BLOCK FB_Conveyor\nVAR\n    rSpeed, rLoad : REAL;\nEND_VAR\n// --- implementation ---\nrSpeed := F_Scale(1);\nrLoad := F_Limit(rSpeed);\n");
                Write("Conveyor/GVL_Conveyor.st", "VAR_GLOBAL\n    rGain : REAL;\nEND_VAR\n");
                Write("Common/F_Scale.st", "FUNCTION F_Scale : REAL\nVAR_INPUT\n    nRaw : INT;\nEND_VAR\n// --- implementation ---\nF_Scale := INT_TO_REAL(nRaw) * GVL_Conveyor.rGain;\n");
                Write("Common/F_Limit.st", "FUNCTION F_Limit : REAL\nVAR_INPUT\n    rIn : REAL;\nEND_VAR\n// --- implementation ---\nF_Limit := rIn;\n");
                var (code, output, _) = CliTests.RunLocal("diagram", "modules", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains("ok diagram-modules folders=2 links=3 loops=1", output);
                Assert.Contains("loop: 'Common' and 'Conveyor' use each other (1 and 2 references)", output);
                Assert.Contains("    n1[[\"Application<br>1 object\"]]", output);
                Assert.Contains("    n2[/\"Common<br>2 objects\"/]", output);
                // MAIN holds and calls the conveyor: the application ties no loop.
                Assert.Contains("    n1 -->|\"calls 1, types 1\"| n3", output);
                Assert.Contains("    n2 -->|\"globals 1\"| n3", output);
                Assert.Contains("    n3 -->|\"calls 2\"| n2", output);
                Assert.Contains("    linkStyle 1,2 stroke:#c62828", output);
                (_, output, _) = CliTests.RunLocal("diagram", "modules", "common", "--workspace", root);
                Assert.Contains("ok diagram-modules folders=1 objects=2 links=3 loops=1", output);
                // Conveyor uses Common's objects from the left and is used by them on the right.
                Assert.Contains("    n1[/\"Conveyor<br>2 objects\"/]\n    subgraph n2[\"Common\"]", output);
                Assert.Contains("        n4[\"F_Scale\"]\n    end\n    n5[/\"Conveyor<br>2 objects\"/]", output);
                // Only the one reference that closes the loop is red.
                Assert.Contains("    n4 -->|\"globals 1\"| n5", output);
                Assert.Contains("    n1 -->|\"calls 1\"| n4", output);
                Assert.Contains("    linkStyle 0 stroke:#c62828", output);

                Git(root, "init -q");
                Git(root, "add -A");
                Git(root, "-c user.name=Fixture -c user.email=fixture@localhost commit -qm first");
                // The fix: the gain is handed in.
                Write("Common/F_Scale.st", "FUNCTION F_Scale : REAL\nVAR_INPUT\n    nRaw : INT;\n    rGain : REAL;\nEND_VAR\n// --- implementation ---\nF_Scale := INT_TO_REAL(nRaw) * rGain;\n");
                (code, output, _) = CliTests.RunLocal("diagram", "modules", "--since", "HEAD", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains("ok diagram-modules folders=2 links=2 loops=0 since=HEAD loops_before=1", output);
                Assert.Contains("fixed: 'Common' and 'Conveyor' use each other (1 and 2 references)", output);
                Assert.Contains("    n2 -.->|\"was globals 1\"| n3", output);
                Assert.Contains("    linkStyle 1 stroke:#9e9e9e", output);
                Assert.DoesNotContain("loop:", output);
                // git's own index is as it was: nothing staged.
                Assert.Equal("", GitRepository.Run(root, "diff --cached --name-only").Trim());
                (code, _, var error) = CliTests.RunLocal("diagram", "modules", "Nothing", "--workspace", root);
                Assert.Equal(1, code);
                Assert.Contains("no folder of the project is named Nothing", error);
                var page = Path.Combine(root, "page.html");
                (code, output, _) = CliTests.RunLocal("diagram", "view", "--out", page, "--no-open", "--workspace", root);
                Assert.True(code == 0, output);
                Assert.Contains(" folders=2 ", output);
                var html = File.ReadAllText(page);
                Assert.Contains("{\"name\":\"Common\",\"objects\":2,\"loops\":0}", html);
                Assert.Contains("\"folders|Conveyor|0\":\"flowchart LR", html);
            }
            finally { Directory.Delete(root, true); }
        }

        static void Git(string folder, string args) => GitRepository.Run(folder, args);

        [Fact]
        public void The_view_is_one_page_with_mermaid_and_every_drawing_in_it()
        {
            var page = Path.Combine(folder, "page.html");
            var (code, output, _) = CliTests.RunLocal("diagram", "view", "--out", page, "--no-open", "--workspace", folder);
            Assert.True(code == 0, output);
            Assert.Contains("ok diagram-view classes=", output);
            Assert.Contains("open " + page + " in a browser", output);
            var html = File.ReadAllText(page);
            Assert.Contains("mermaid", html);
            Assert.DoesNotContain("/*cts:", html);
            Assert.Contains("\"calls|MainTask|3\":\"flowchart TD", html);
            Assert.Contains("\"classes|FB_Line|1\":\"classDiagram", html);
            Assert.Contains("\"tasks||0\":", html);
            // Everything lies in the application: no folder to draw.
            Assert.Contains("\"folders\":[]", html);
            // A caller counts the project's objects it calls.
            Assert.Contains("{\"name\":\"MAIN\",\"kind\":\"PROGRAM\",\"calls\":2}", html);
            // Every "<" escaped: no text in the data can close the script it sits in.
            Assert.Contains("9 function blocks\\u003cbr>FB_Valve1", html);
        }
    }
}
