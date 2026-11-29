using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Cts.Agent;
using Cts.Sync;
using static Cts.Agent.JsonMap;

namespace Cts.Cli
{
    internal static class NewObjectCommand
    {
        internal static readonly IList<CliOption> Options = new[] {
            CliOption.Text("--sync-folder", "sync_folder", "PATH", "Sync folder (default: search upward)"),
            CliOption.Text("--parent", "parent", "PATH", "Folder in the view; . is the project root (the POUs view, shared by every application); default: the Application folder; for a member, the folder of its POU's file when several folders hold one"),
            CliOption.Text("--text", "text", "TEXT", "The body; for a POU or method, VAR...END_VAR blocks at its start go into the declaration"),
            CliOption.Text("--text-file", "text_file", "PATH", "Read declaration or implementation from a file"),
            CliOption.Text("--kind", "kind", "KIND", "POU kind or DUT kind"),
            CliOption.Text("--return-type", "return_type", "TYPE", "Function or method return type"),
            CliOption.Text("--base-type", "base_type", "TYPE", "Target type for an alias"),
            CliOption.Text("--type", "return_type", "TYPE", "Property type"),
            CliOption.Text("--language", "language", "LANGUAGE", "Text language (st)"),
            CliOption.Text("--get-text", "get_text", "TEXT", "Property GET body"),
            CliOption.Text("--set-text", "set_text", "TEXT", "Property SET body"),
            CliOption.Text("--extends", "extends", "NAME[,NAME]", "The function block a function block extends, or the interfaces an interface extends"),
            CliOption.Text("--implements", "implements", "NAME[,NAME]", "The interfaces a function block implements"),
        };
        static readonly string[] Kinds = { "gvl", "pou", "dut", "interface", "method", "action", "property" };

        internal static IDictionary<string, object> Execute(CliOptions o, string work)
        {
            var kind = o.Arguments.ElementAtOrDefault(0) ?? "";
            var name = o.Arguments.ElementAtOrDefault(1) ?? "";
            var folder = o.Text("sync_folder", "");
            if (string.IsNullOrWhiteSpace(folder)) folder = ViewFolder.Around(work) ?? throw Refuse("no sync folder; pass --sync-folder or run cts set-sync-folder");
            if (!Directory.Exists(folder)) throw Refuse("no such folder: " + Path.GetFullPath(folder));
            folder = ViewFolder.Named(folder);
            var view = ViewFolder.Of(folder);
            var body = o.Text("text", "");
            var textFile = o.Text("text_file", "");
            if (!string.IsNullOrEmpty(textFile)) body = File.ReadAllText(textFile, Encoding.UTF8);
            var member = kind == "method" || kind == "action" || kind == "property";
            var parent = o.Text("parent", "");
            if (string.IsNullOrEmpty(parent) && !member)
            {
                if (!Directory.Exists(view)) throw Refuse("no view root at " + view + "; export the project once first");
                var application = Directory.GetDirectories(view, "Application", SearchOption.AllDirectories)
                    .OrderBy(p => p.Substring(view.Length).Count(c => c == Path.DirectorySeparatorChar)).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (application == null) throw Refuse("the view has no Application folder; pass --parent <path>");
                parent = application.Substring(view.TrimEnd(Path.DirectorySeparatorChar).Length + 1).Replace(Path.DirectorySeparatorChar, '/');
            }
            parent = parent == "." || parent == "/" ? "" : parent.Replace('\\', '/').Trim('/');
            if (parent.Split('/').Any(p => p == "..")) throw Refuse("parent path may not leave the view");
            string owner = null, objectName = name;
            if (member) { var parts = name.Split('.'); if (parts.Length != 2) throw Refuse("a member name must be <POU>.<Member>"); owner = parts[0]; objectName = parts[1]; }
            if (!Regex.IsMatch(objectName, "^[A-Za-z_][A-Za-z0-9_]*$") || Regex.IsMatch(objectName, "^(PROGRAM|FUNCTION|FUNCTION_BLOCK|TYPE|VAR|VAR_GLOBAL|END_VAR)$", RegexOptions.IgnoreCase))
                throw Refuse("invalid or reserved IEC identifier: " + objectName);
            if (!Kinds.Contains(kind)) throw Refuse("kind must be gvl, pou, dut, interface, method, action or property");
            if (kind == "pou" && !new[] { "program", "function", "function-block" }.Contains(o.Text("kind", ""))) throw Refuse("a POU needs --kind program, function or function-block");
            if (kind == "dut" && !new[] { "struct", "union", "enum", "alias" }.Contains(o.Text("kind", ""))) throw Refuse("a DUT needs --kind struct, union, enum or alias");
            var extends = Names(o, "extends");
            var implements = Names(o, "implements");
            var functionBlock = kind == "pou" && o.Text("kind", "") == "function-block";
            if (implements.Length > 0 && !functionBlock) throw Refuse("--implements is for a function block (cts new pou NAME --kind function-block)");
            if (extends.Length > 0 && !functionBlock && kind != "interface") throw Refuse("--extends is for a function block or an interface");
            if (functionBlock && extends.Contains(",")) throw Refuse("a function block extends one function block");
            if (kind == "interface" && body.Length > 0) throw Refuse("an interface has no body; add its members with cts new method|property " + objectName + ".<Member>");
            // The header's inheritance as CODESYS writes it: EXTENDS before IMPLEMENTS.
            var heritage = (extends.Length == 0 ? "" : " EXTENDS " + extends) + (implements.Length == 0 ? "" : " IMPLEMENTS " + implements);
            if (o.Text("language", "").Length > 0 && o.Text("language", "") != "st") throw Refuse("only Structured Text is supported (--language st)");
            var relative = member ? owner + ".st" : (parent.Length == 0 ? "" : parent + "/") + objectName + ".st";
            var path = member ? OwnerFile(view, owner, parent) : PathSafety.SafePath(view, relative);
            if (path == null) throw Refuse(member ? "no POU file found for " + owner : "object path leaves the view");
            relative = path.Substring(Path.GetFullPath(view).TrimEnd(Path.DirectorySeparatorChar).Length + 1).Replace(Path.DirectorySeparatorChar, '/');
            if (member) parent = Path.GetDirectoryName(relative) ?? "";
            var destinationDir = Path.GetDirectoryName(path);
            if (!Directory.Exists(destinationDir)) throw Refuse("parent folder does not exist in the view: " + parent);
            if (!member && Directory.GetFileSystemEntries(destinationDir).Any(entry => string.Equals(Path.GetFileNameWithoutExtension(entry), objectName, StringComparison.OrdinalIgnoreCase)))
                throw Refuse("object already exists in " + parent + ": " + objectName);
            string content;
            string reportedBody;
            var isInterface = false;
            if (member)
            {
                if (!File.Exists(path)) throw Refuse("owner POU file not found: " + path);
                var old = File.ReadAllText(path, Encoding.UTF8);
                if (Taken(old, objectName)) throw Refuse("object already exists: " + name);
                var ret = o.Text("return_type", "");
                isInterface = Regex.IsMatch(old, @"^\s*INTERFACE\b", RegexOptions.IgnoreCase);
                if (isInterface && kind == "action") throw Refuse("an interface has no actions; a function block that implements " + owner + " can have them");
                if (isInterface && kind == "property" && o.Text("get_text", "") + o.Text("set_text", "") != "") throw Refuse("an interface property has no GET or SET body; the function blocks that implement " + owner + " hold them");
                var methodParts = Split(body);
                content = kind == "method" ? "METHOD " + objectName + " : " + (ret.Length == 0 ? "BOOL" : ret) + (methodParts.Key.Length == 0 ? "" : "\n" + methodParts.Key) + (isInterface ? "\nEND_METHOD" : "\n" + StPragma.ImplementationMarker + (methodParts.Value.Length == 0 ? "" : "\n" + methodParts.Value) + "\nEND_METHOD")
                    : kind == "action" ? "ACTION " + objectName + ":" + (body.Length == 0 ? "" : "\n" + body.Trim('\n')) + "\nEND_ACTION"
                    // An interface property's accessors have no body: the export writes them as GET / END_GET.
                    : isInterface ? "PROPERTY " + objectName + " : " + (ret.Length == 0 ? "BOOL" : ret) + "\nGET\nEND_GET\nSET\nEND_SET\nEND_PROPERTY"
                    : "PROPERTY " + objectName + " : " + (ret.Length == 0 ? "BOOL" : ret) + "\nGET\n" + StPragma.ImplementationMarker + (o.Text("get_text", "").Length == 0 ? "" : "\n" + o.Text("get_text", "").Trim('\n')) + "\nEND_GET\nSET\n" + StPragma.ImplementationMarker + (o.Text("set_text", "").Length == 0 ? "" : "\n" + o.Text("set_text", "").Trim('\n')) + "\nEND_SET\nEND_PROPERTY";
                content = Aligned(content);
                reportedBody = content;
                content = old.TrimEnd('\r', '\n') + "\n\n" + content + "\n";
                File.WriteAllText(path, content, new UTF8Encoding(false));
            }
            else
            {
                if (File.Exists(path)) throw Refuse("object already exists: " + path);
                if (kind == "gvl") content = Regex.IsMatch(body, @"^\s*VAR_GLOBAL\b", RegexOptions.IgnoreCase) ? body.TrimEnd('\n') + "\n" : "VAR_GLOBAL\n" + string.Join("\n", body.Split('\n').Where(s => s.Trim().Length > 0).Select(s => "    " + s.Trim())) + "\nEND_VAR\n";
                else if (kind == "pou") { var pk = o.Text("kind", ""); var head = pk == "function" ? "FUNCTION " + objectName + " : " + (o.Text("return_type", "").Length == 0 ? "BOOL" : o.Text("return_type", "")) : pk == "function-block" ? "FUNCTION_BLOCK " + objectName + heritage : "PROGRAM " + objectName; var end = pk == "function" ? "END_FUNCTION" : pk == "function-block" ? "END_FUNCTION_BLOCK" : "END_PROGRAM"; var parts = Split(body); content = head + "\n" + (parts.Key.Length == 0 ? "VAR\nEND_VAR" : parts.Key) + "\n" + StPragma.ImplementationMarker + (parts.Value.Length == 0 ? "" : "\n" + parts.Value) + "\n" + end + "\n"; }
                else if (kind == "interface") content = "INTERFACE " + objectName + heritage + "\nEND_INTERFACE\n";
                else { var dk = o.Text("kind", ""); if (dk == "alias" && string.IsNullOrWhiteSpace(o.Text("base_type", ""))) throw Refuse("an ALIAS needs --base-type"); content = dk == "alias" ? "TYPE " + objectName + " : " + o.Text("base_type", "") + ";\nEND_TYPE\n" : dk == "enum" && body.Trim().Length == 0 ? "TYPE " + objectName + " :\n(\n    Member1 := 0\n);\nEND_TYPE\n" : "TYPE " + objectName + " :\n" + (dk == "enum" ? "(\n" + body + "\n);" : dk == "union" ? "UNION\n" + body + "\nEND_UNION" : "STRUCT\n" + body + "\nEND_STRUCT") + "\nEND_TYPE\n"; }
                content = Aligned(content);
                reportedBody = content;
                File.WriteAllText(path, content, new UTF8Encoding(false));
            }
            var hint = member
                ? isInterface ? "Each function block that implements " + owner + " needs its own " + objectName + " (cts new " + kind + " FB." + objectName + "), or the build fails (C0087)."
                : (kind == "property" ? "Read or write " + owner + "." + objectName + " from code the task reaches, or the PLC never runs its accessors." : "Call " + owner + "." + objectName + "() from code the task reaches, or the PLC never runs it.")
                : kind == "interface" ? "Add its members with cts new method|property " + objectName + ".<Member>; a function block takes it with cts new pou FB --kind function-block --implements " + objectName + "."
                : (implements.Length == 0 ? "" : "Each method and property of " + implements + " needs an implementation in " + objectName + " (cts new method " + objectName + ".<Method>, cts new property " + objectName + ".<Property>), or the build fails (C0087). ")
                + (parent.Length == 0 ? "At the project root it is shared by every application: an application gets it once code its task calls uses it; to test it, call it from the test program and run cts test (cts guide tests)."
                : kind == "dut" ? "Reference it from a variable in code the task calls, or the PLC never gets it."
                : "Reference it from a POU the task calls, or the PLC never gets it (for a GVL, add e.g. " + objectName + ".x; to MAIN).");
            var result = new Dictionary<string, object> {
                { "kind", kind }, { "name", objectName }, { "parent", parent }, { "view_root", Path.GetFullPath(view) },
                { "path", relative }, { "files", new List<string> { path } }, { "type_guid", TypeKinds.All.TypeGuid(kind == "interface" ? "itf" : isInterface && kind == "method" ? "itf_method" : kind) },
                { "bytes", Encoding.UTF8.GetByteCount(reportedBody) }, { "next", new List<string> { "cts compare", "cts import", "cts build --all-objects  # checks it while nothing calls it yet; a plain build leaves it out" } }, { "hint", hint },
            };
            if (member) result["owner"] = owner;
            if (!member && kind == "pou" && Split(body).Value.Length == 0) result["note"] = "The POU was created with an empty body; add statements between the implementation marker and its END line before importing.";
            if (!member && kind == "dut" && o.Text("kind", "") == "enum" && body.Trim().Length == 0) result["note"] = "The empty enum was seeded with one member (Member1 := 0) because an enum with no members is not valid IEC; rename or replace it.";
            return result;
        }

        //: A member header in a .st file: "METHOD PRIVATE Name".
        static readonly Regex MemberHeader = new Regex(@"^[ \t]*(?:METHOD|ACTION|PROPERTY|TRANSITION)\b(?:[ \t]+(?:PUBLIC|PRIVATE|PROTECTED|INTERNAL|FINAL|ABSTRACT)\b)*[ \t]+(?<name>[A-Za-z_]\w*)",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);

        // Whether the owner's .st *text* has a member *name* already, or
        // declares a variable of that name; a mention in a comment, a string, a
        // call or another object's member is no clash.
        internal static bool Taken(string text, string name)
        {
            var blanked = StText.Blanked(text);
            var members = MemberHeader.Matches(blanked).Cast<Match>().ToList();
            if (members.Any(match => string.Equals(match.Groups["name"].Value, name, StringComparison.OrdinalIgnoreCase))) return true;
            var marker = text.IndexOf(StPragma.ImplementationMarker, StringComparison.Ordinal);
            var end = Math.Min(marker < 0 ? blanked.Length : marker, members.Count == 0 ? blanked.Length : members[0].Index);
            return Regex.IsMatch(blanked.Substring(0, end), @"(?:^|[;,])[ \t]*" + Regex.Escape(name) + @"[ \t]*(?:,|:(?!=))", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        }

        // The .st file of a member's owner: the one of its name in the view, or
        // in *parent* when several folders hold one.
        static string OwnerFile(string view, string owner, string parent)
        {
            if (!Directory.Exists(view)) throw Refuse("no view root at " + view + "; export the project once first");
            var root = Path.GetFullPath(view).TrimEnd(Path.DirectorySeparatorChar);
            var files = Directory.GetFiles(root, "*.st", SearchOption.AllDirectories)
                .Where(p => string.Equals(Path.GetFileName(p), owner + ".st", StringComparison.OrdinalIgnoreCase))
                .Select(p => new { Path = p, Folder = (Path.GetDirectoryName(p).Length > root.Length ? Path.GetDirectoryName(p).Substring(root.Length + 1) : "").Replace(Path.DirectorySeparatorChar, '/') })
                .Where(f => parent.Length == 0 || string.Equals(f.Folder, parent, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Count == 0) throw Refuse("no POU file found for " + owner + (parent.Length == 0 ? "" : " in " + parent));
            if (files.Count > 1) throw Refuse(owner + ".st is in several folders: " + string.Join(", ", files.Select(f => f.Folder.Length == 0 ? "." : f.Folder)) + "; pass --parent <folder>");
            return files[0].Path;
        }

        // The declaration's tables aligned as cts fmt aligns them, so a new
        // object starts clean of CTS0008.
        static string Aligned(string content)
        {
            var marker = content.IndexOf(StPragma.ImplementationMarker, StringComparison.Ordinal);
            return marker < 0 ? StFormatter.Format(content, true) : StFormatter.Format(content.Substring(0, marker), true) + content.Substring(marker);
        }

        // A comma list of names, as a header writes it: "I_A, I_B".
        static string Names(CliOptions o, string option)
        {
            var names = o.Text(option, "").Split(',').Select(n => n.Trim()).Where(n => n.Length > 0).ToList();
            var invalid = names.FirstOrDefault(n => !Regex.IsMatch(n, @"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$"));
            if (invalid != null) throw Refuse("invalid name in --" + option + ": " + invalid);
            return string.Join(", ", names);
        }

        internal static Answer Build(IDictionary<string, object> data)
        {
            var answer = new Answer();
            if (data.ContainsKey("path")) answer.Detail("Created " + data["path"]);
            if (data.TryGetValue("next", out var next) && next is IList<string> steps)
                foreach (var step in steps) answer.Detail("Next: " + step);
            return answer.Detail(Value(data, "hint")).Detail(Value(data, "note"));
        }
        // A POU's or method's --text as {declaration, implementation}: the
        // VAR...END_VAR blocks it starts with are declaration, the rest is code.
        internal static KeyValuePair<string, string> Split(string body)
        {
            var blocks = Regex.Match(body, @"^\s*(?:VAR(?:_INPUT|_OUTPUT|_IN_OUT|_TEMP|_STAT|_INST)?\b.*?\bEND_VAR\b[ \t]*\r?\n?\s*)+",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            var declaration = blocks.Success ? Layout(blocks.Value.Trim()) : "";
            return new KeyValuePair<string, string>(declaration, body.Substring(blocks.Success ? blocks.Length : 0).Trim('\r', '\n'));
        }

        // VAR blocks typed on one line, one declaration per line as the export
        // writes them; a text with a line break, a comment, a string or a
        // pragma is the caller's layout and stays as it is.
        static string Layout(string declaration)
        {
            if (Regex.IsMatch(declaration, @"[\r\n'""{]|\(\*|//")) return declaration;
            return Regex.Replace(declaration, @"\b(VAR\w*(?:\s+(?:CONSTANT|RETAIN|PERSISTENT))*)\s+(.*?)\s*\bEND_VAR\b\s*", block =>
                block.Groups[1].Value + "\n" + string.Concat(block.Groups[2].Value.Split(';').Select(item => item.Trim()).Where(item => item.Length > 0)
                    .Select(item => "\t" + item + ";\n")) + "END_VAR\n", RegexOptions.IgnoreCase).TrimEnd('\n');
        }

        static CliFailure Refuse(string message) => new CliFailure("new", "refused", message, "cts new --help", 1);
    }
}
