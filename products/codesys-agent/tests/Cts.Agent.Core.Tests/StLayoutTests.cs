using System;
using System.Linq;
using System.IO;
using Cts.Sync;
using Xunit;

namespace Cts.Agent.Core.Tests
{
    public class StLayoutTests
    {
        [Fact]
        public void Part_lines_are_placed_inside_their_st_block()
        {
            var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "FB_Motor.st");
            try
            {
                File.WriteAllText(path, "(* cds-text-sync: LinkAlways *)\nFUNCTION_BLOCK FB_Motor\nVAR\n xRun : BOOL;\nEND_VAR\n// --- implementation ---\nxRun := FALSE;\nEND_IF\nEND_FUNCTION_BLOCK\n\nMETHOD M_Run : BOOL\nVAR\n xRun : BOOL;\nEND_VAR\n// --- implementation ---\nxRun := FALSE;\nEND_METHOD\n\nACTION Reset:\nxRun := FALSE;\nEND_ACTION\n\nPROPERTY IsReady : BOOL\nGET\n// --- implementation ---\nxRun := FALSE;\nEND_GET\nEND_PROPERTY\n\nPROPERTY IsIdle : BOOL\nGET\n// --- implementation ---\nxRun := FALSE;\nEND_GET\nEND_PROPERTY\n");
                var view = StViewReader.Read(directory);
                Assert.Empty(view.Errors);
                var owner = view.Objects.First(o => o.Kind == "FUNCTION_BLOCK");
                var method = view.Objects.First(o => o.Path.Last() == "M_Run");
                var action = view.Objects.First(o => o.Kind == "ACTION");
                var ready = view.Objects.First(o => o.Path.Last() == "Get" && o.Path[o.Path.Length - 2] == "IsReady");
                var idle = view.Objects.First(o => o.Path.Last() == "Get" && o.Path[o.Path.Length - 2] == "IsIdle");
                Assert.Equal(7, StViewReader.FindLine(owner, "implementation", "xRun := FALSE;", 1));
                Assert.Equal(16, StViewReader.FindLine(method, "implementation", "xRun := FALSE;", 1));
                Assert.Equal(0, StViewReader.FindLine(method, "implementation", "missing", 1));
                Assert.Equal(2, StViewReader.FindLine(owner, "declaration", "FUNCTION_BLOCK FB_Motor", 1));
                Assert.Equal(20, StViewReader.FindLine(action, "implementation", "xRun := FALSE;", 1));
                Assert.Equal(26, StViewReader.FindLine(ready, "implementation", "xRun := FALSE;", 1));
                Assert.Equal(33, StViewReader.FindLine(idle, "implementation", "xRun := FALSE;", 1));
                Assert.Equal("LinkAlways", owner.Settings.Keys.Single());
                File.WriteAllText(path, "extra\n" + File.ReadAllText(path));
                Assert.Empty(StViewReader.Read(directory).Errors);
            }
            finally { Directory.Delete(directory, true); }
        }

        [Fact]
        public void Reader_names_members_after_their_access_modifiers()
        {
            var text = "FUNCTION_BLOCK FB_Link\n// --- implementation ---\n;\nEND_FUNCTION_BLOCK\n\nMETHOD PRIVATE Cleanup : BOOL\n// --- implementation ---\n;\nEND_METHOD\n\nMETHOD PUBLIC FINAL Send : BOOL\n// --- implementation ---\n;\nEND_METHOD\n\nPROPERTY PROTECTED Ready : BOOL\nGET\n// --- implementation ---\n;\nEND_GET\nEND_PROPERTY\n";
            var view = StViewReader.ReadFile("FB_Link.st", System.Text.Encoding.UTF8.GetBytes(text));
            Assert.Empty(view.Errors);
            Assert.Equal(new[] { "FB_Link", "FB_Link/Cleanup", "FB_Link/Send", "FB_Link/Ready", "FB_Link/Ready/Get" }, view.Objects.Select(item => item.Key).ToArray());
        }

        static StViewResult Read(string file, string text) => StViewReader.ReadFile(file, System.Text.Encoding.UTF8.GetBytes(text));

        [Fact]
        public void Reader_takes_a_member_whose_leading_comment_holds_a_nested_comment()
        {
            var view = Read("FB.st", "FUNCTION_BLOCK FB\nVAR_INPUT\nEND_VAR\nVAR_OUTPUT\nEND_VAR\nVAR\nEND_VAR\nEND_FUNCTION_BLOCK\n\n(*\n(* This is an issue *)\n*)\nMETHOD METH : BOOL\nVAR_INPUT\nEND_VAR\nEND_METHOD\n");
            Assert.Empty(view.Errors);
            Assert.Equal(new[] { "FB", "FB/METH" }, view.Objects.Select(item => item.Key).ToArray());
            var method = view.Objects[1];
            Assert.Equal("METHOD", method.Kind);
            Assert.Equal("(*\n(* This is an issue *)\n*)\nMETHOD METH : BOOL\nVAR_INPUT\nEND_VAR", method.Declaration);
            Assert.Equal(10, method.DeclarationLine);
        }

        [Fact]
        public void Reader_leaves_a_commented_out_member_inside_the_comment()
        {
            // An old method kept in a comment above the next one, END line and
            // marker included, is part of that method's declaration.
            var text = "FUNCTION_BLOCK FB_Old\n// --- implementation ---\n;\nEND_FUNCTION_BLOCK\n\n(*\nMETHOD Gone : BOOL\n// --- implementation ---\nGone := TRUE; (* was *)\nEND_METHOD\n*)\nMETHOD Kept : BOOL\n// --- implementation ---\nKept := TRUE;\nEND_METHOD\n\nPROPERTY P : INT\nGET\n// --- implementation ---\n(*\nEND_GET\nSET\n*)\nP := 1;\nEND_GET\nEND_PROPERTY\n";
            var view = Read("FB_Old.st", text);
            Assert.Empty(view.Errors);
            Assert.Equal(new[] { "FB_Old", "FB_Old/Kept", "FB_Old/P", "FB_Old/P/Get" }, view.Objects.Select(item => item.Key).ToArray());
            var kept = view.Objects[1];
            Assert.StartsWith("(*\nMETHOD Gone : BOOL\n", kept.Declaration);
            Assert.EndsWith("*)\nMETHOD Kept : BOOL", kept.Declaration);
            Assert.Equal("Kept := TRUE;", kept.Implementation);
            Assert.Equal("(*\nEND_GET\nSET\n*)\nP := 1;", view.Objects[3].Implementation);
        }

        [Fact]
        public void Reader_finds_headers_past_comments_strings_and_pragmas()
        {
            var text = "{attribute 'qualified_only'}\n(* (* owner *) note *) FUNCTION_BLOCK FB_Mix\nVAR\n sOpen : STRING := '(* no comment';\n sClose : STRING := '*)';\nEND_VAR\n// --- implementation ---\n// (* a line comment opens nothing\nsOpen := '(*';\nEND_FUNCTION_BLOCK\n\n{warning 'check'}\n(* doc *) METHOD (* why *) Run : BOOL\n// --- implementation ---\nRun := TRUE;\nEND_METHOD\n\nACTION Tidy:\n(* (* *) *)\nEND_ACTION\n";
            var view = Read("FB_Mix.st", text);
            Assert.Empty(view.Errors);
            Assert.Equal(new[] { "FB_Mix", "FB_Mix/Run", "FB_Mix/Tidy" }, view.Objects.Select(item => item.Key).ToArray());
            Assert.Equal(new[] { "FUNCTION_BLOCK", "METHOD", "ACTION" }, view.Objects.Select(item => item.Kind).ToArray());
            Assert.Equal("// (* a line comment opens nothing\nsOpen := '(*';", view.Objects[0].Implementation);
            Assert.Equal("(* (* *) *)", view.Objects[2].Implementation);
        }

        [Fact]
        public void Reader_names_the_line_of_a_comment_nothing_closes()
        {
            var view = Read("FB_Open.st", "FUNCTION_BLOCK FB_Open\n// --- implementation ---\n(* one (* two *)\n;\nEND_FUNCTION_BLOCK\n");
            var error = Assert.Single(view.Errors);
            Assert.Contains("line 3: this (* comment is not closed", error.Reason);
            Assert.Empty(view.Objects);
        }

        [Fact]
        public void Reader_takes_a_nested_comment_in_the_old_member_file_layout()
        {
            var view = Read("FB_A.Run.st", "(*\n(* old *)\n*)\nMETHOD Run : BOOL\n// --- implementation ---\nRun := TRUE;\n");
            Assert.Empty(view.Errors);
            var method = Assert.Single(view.Objects);
            Assert.Equal("METHOD", method.Kind);
            Assert.Equal("Run := TRUE;", method.Implementation);
        }

        [Fact]
        public void Reader_normalizes_bom_and_crlf_and_reports_malformed_files_atomically()
        {
            var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var valid = "PROGRAM P\r\n// --- implementation ---\r\nx := TRUE;\r\nEND_PROGRAM\r\n";
                File.WriteAllText(Path.Combine(directory, "P.st"), valid, new System.Text.UTF8Encoding(true));
                Directory.CreateDirectory(Path.Combine(directory, ".hidden"));
                File.WriteAllText(Path.Combine(directory, ".hidden", "Ignored.st"), "not ST");
                File.WriteAllText(Path.Combine(directory, "Broken.st"), "FUNCTION_BLOCK Broken\nEND_FUNCTION_BLOCK\n\nMETHOD M\nx := 1;\n");
                File.WriteAllText(Path.Combine(directory, "Missing.st"), "PROGRAM Missing\n");
                var result = StViewReader.Read(directory);
                Assert.Equal(2, result.Errors.Count);
                Assert.Contains(result.Errors, error => error.File == "Broken.st");
                Assert.Contains(result.Errors, error => error.File == "Missing.st"
                    && error.Reason.Contains("cts guide commands --section \"Files on disk\""));
                Assert.DoesNotContain(result.Objects, item => item.Path.Last() == "Broken");
                var program = Assert.Single(result.Objects);
                Assert.Equal("PROGRAM", program.Kind);
                Assert.Equal("x := TRUE;", program.Implementation);
                Assert.Equal(3, program.ImplementationLine);
                Assert.Equal("P.st", program.File);
            }
            finally { Directory.Delete(directory, true); }
        }

        // A file without the implementation marker has an empty body, so code
        // after a declaration with no marker before it, or a line that reads
        // like the marker and is not it (other case, other dashes, more text,
        // inside a comment), is a body whose marker is missing or misspelled:
        // the file is not read, its line named, rather than the body read as
        // declaration and the IDE's body emptied.
        [Theory]
        [InlineData("FB_Valve.st", "FUNCTION_BLOCK FB_Valve\nVAR\n xOpen : BOOL;\nEND_VAR\n// --- Implementation ---\nxOpen := xOpen;\nEND_FUNCTION_BLOCK\n", 5)]
        [InlineData("FB_Valve.st", "FUNCTION_BLOCK FB_Valve\nVAR\n xOpen : BOOL;\nEND_VAR\n// --- implementation --\nxOpen := xOpen;\nEND_FUNCTION_BLOCK\n", 5)]
        [InlineData("FB_Valve.st", "FUNCTION_BLOCK FB_Valve\nVAR\n xOpen : BOOL;\nEND_VAR\n// --- implementation --- body\nxOpen := xOpen;\nEND_FUNCTION_BLOCK\n", 5)]
        [InlineData("FB_Valve.st", "FUNCTION_BLOCK FB_Valve\nVAR\n xOpen : BOOL;\nEND_VAR\n(* // --- implementation --- *)\nxOpen := xOpen;\nEND_FUNCTION_BLOCK\n", 5)]
        [InlineData("FB_Valve.st", "FUNCTION_BLOCK FB_Valve\nVAR\n xOpen : BOOL;\nEND_VAR\nxOpen := xOpen;\nEND_FUNCTION_BLOCK\n", 5)]
        [InlineData("FB_Valve.st", "FUNCTION_BLOCK FB_Valve\nVAR\n xOpen : BOOL;\nEND_VAR\n// --- Implementation ---\nEND_FUNCTION_BLOCK\n", 5)]
        [InlineData("F_Scale.st", "FUNCTION F_Scale : INT\nF_Scale := 1;\nEND_FUNCTION\n", 2)]
        [InlineData("FB_Valve.st", "FUNCTION_BLOCK FB_Valve\nEND_FUNCTION_BLOCK\n\nMETHOD M_Run : BOOL\nVAR_INPUT\nEND_VAR\nM_Run := TRUE;\nEND_METHOD\n", 7)]
        [InlineData("FB_Valve.st", "FUNCTION_BLOCK FB_Valve\nEND_FUNCTION_BLOCK\n\nPROPERTY P_Open : BOOL\nGET\nP_Open := TRUE;\nEND_GET\nEND_PROPERTY\n", 6)]
        [InlineData("FB_Valve.M_Run.st", "METHOD M_Run : BOOL\nM_Run := TRUE;\n", 2)]
        public void Reader_refuses_a_body_whose_implementation_marker_is_missing_or_misspelled(string file, string text, int line)
        {
            var view = Read(file, text);
            var error = Assert.Single(view.Errors);
            Assert.Equal(file, error.File);
            Assert.Contains("line " + line + ": ", error.Reason);
            Assert.Contains(StPragma.ImplementationMarker, error.Reason);
            Assert.Empty(view.Objects);
        }

        // What export writes is what the reader takes: an empty body has no
        // marker, of a function block, a method, an accessor and an action,
        // and comments, pragmas and a header over several lines are no body;
        // a body has the marker.
        [Fact]
        public void Reader_takes_what_export_writes_for_empty_and_written_bodies()
        {
            foreach (var body in new[] { null, "x := TRUE;" })
            {
                var accessors = new[] { "GET", "SET" }.Select(kind => new ViewExport.TextPart { Kind = kind, Declaration = "VAR\nEND_VAR", Implementation = body }).ToList();
                var text = ViewExport.Join(new ViewExport.TextPart { Kind = "FUNCTION_BLOCK", Declaration = "FUNCTION_BLOCK FB_Valve\nVAR\n x : BOOL;\nEND_VAR\n// a note\n(* and one more *)", Implementation = body }, new[]
                {
                    new ViewExport.TextPart { Kind = "METHOD", Declaration = "METHOD M_Run : BOOL\nVAR_INPUT\nEND_VAR", Implementation = body },
                    new ViewExport.TextPart { Kind = "METHOD", Declaration = "METHOD M_Bare : BOOL", Implementation = body },
                    new ViewExport.TextPart { Kind = "PROPERTY", Declaration = "PROPERTY P_Open : BOOL", Accessors = accessors },
                    new ViewExport.TextPart { Kind = "ACTION", Node = new Cts.Sync.ProjectNode { Name = "A_Reset" }, Implementation = body },
                });
                var view = Read("FB_Valve.st", text);
                Assert.Empty(view.Errors);
                Assert.Equal(new[] { "FB_Valve", "FB_Valve/M_Run", "FB_Valve/M_Bare", "FB_Valve/P_Open", "FB_Valve/P_Open/Get", "FB_Valve/P_Open/Set", "FB_Valve/A_Reset" },
                    view.Objects.Select(item => item.Key).ToArray());
                foreach (var item in view.Objects.Where(item => item.Kind != "PROPERTY" && item.Kind != "ACTION")) Assert.Equal(body, item.Implementation);
                Assert.Equal(body ?? "", view.Objects.Last().Implementation);
                Assert.EndsWith("(* and one more *)", view.Objects[0].Declaration);
            }
            foreach (var header in new[] { "FUNCTION_BLOCK FB_Valve\nEXTENDS FB_Base\nIMPLEMENTS I_A,\n I_B\nEND_FUNCTION_BLOCK\n", "FUNCTION F_Scale\n: INT\nEND_FUNCTION\n", "FUNCTION_BLOCK FB_Valve\n{warning 'check'}\nEND_FUNCTION_BLOCK\n" })
            {
                var view = Read("FB_Valve.st", header);
                Assert.Empty(view.Errors);
                Assert.Null(Assert.Single(view.Objects).Implementation);
            }
            var itf = Read("I_Valve.st", "INTERFACE I_Valve\nEND_INTERFACE\n\nMETHOD M_Run : BOOL\nVAR_INPUT\nEND_VAR\nEND_METHOD\n\nPROPERTY P_Open : BOOL\nGET\nEND_GET\nEND_PROPERTY\n");
            Assert.Empty(itf.Errors);
            Assert.All(itf.Objects, item => Assert.Null(item.Implementation));
        }

        [Fact]
        public void Reader_takes_the_old_member_file_layout()
        {
            var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                File.WriteAllText(Path.Combine(directory, "FB_Valve.P_Open.Get.st"), "GET\n// --- implementation ---\nP_Open := TRUE;\n");
                var result = StViewReader.Read(directory);
                Assert.Empty(result.Errors);
                var item = Assert.Single(result.Objects);
                Assert.Equal(new[] { "FB_Valve", "P_Open", "Get" }, item.Path);
                Assert.Equal("GET", item.Kind);
                Assert.Equal("P_Open := TRUE;", item.Implementation);
            }
            finally { Directory.Delete(directory, true); }
        }
    }
}
