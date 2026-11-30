using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Cts.Analysis;
using Cts.Docs;

namespace Cts.Cli
{
    // `cts lib`: the library references of the Library Managers in the sync
    // folder, and edits to them on disk; cts import then loads them in the IDE.
    // The file is edited line by line, so the rest stays as cts export wrote it.
    internal static class LibCommand
    {
        const string ImportNext = "cts import";
        static readonly Regex Resolution = new Regex(@"^\s*[^,]+?,\s*(\*|[0-9][0-9.]*)\s*\([^()]+\)\s*$");
        static readonly Regex Identifier = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$");
        static readonly Regex Newest = new Regex(@"^\s*(?<name>[^,]+?),\s*\*\s*\((?<vendor>[^()]+)\)\s*$");

        static readonly CliOption Libraries = CliOption.Text("--libraries", "libraries", "DIR", @"The CODESYS library root (default: C:\ProgramData\CODESYS)");

        static readonly CliOption[] Where =
        {
            CliOption.Text("--workspace", "workspace", "DIR", "The sync folder (default: the one around the current folder)"),
            CliOption.Text("--app", "app", "NAME", "Only the Library Manager of this application (its folder's name)"),
        };

        internal static IEnumerable<CliCommand> Commands => new[]
        {
            new CliCommand
            {
                Name = "lib", Summary = "List the libraries the project references (offline)",
                Description = "Reads each Library Manager.xml of the sync folder: one line per reference with its namespace, the library "
                    + "(name, version, vendor), the placeholder it goes through and qualified-only when its names need the namespace in "
                    + "front (Standard.TON), and for a direct reference to version * the newest version installed on this PC, which "
                    + "CODESYS takes: CODESYS versions on one PC share the library repository, so it can be one an older CODESYS cannot "
                    + "compile. cts lib set, add and remove change the files; cts import then loads them in the IDE.",
                Options = Where.Concat(new[] { Libraries }).ToArray(),
                LocalExecute = List, Build = BuildList,
            },
            new CliCommand
            {
                Name = "lib", Sub = "set", Summary = "Change a library reference's qualified-only flag on disk",
                Description = "NAME is the library's name, its placeholder or its namespace; every Library Manager that references it "
                    + "changes unless --app picks one. --qualified-only off lets the project use the library's names without the "
                    + "namespace (TON), on requires it (Standard.TON). cts import then carries the change into the IDE.",
                Arguments = "NAME", ArgumentLimit = 1, ArgumentHelp = "Library name, placeholder or namespace",
                Options = Where.Concat(new[] { CliOption.Choice("--qualified-only", "qualified_only", "Whether names need the namespace in front", "on", "off") }).ToArray(),
                LocalExecute = Set, Build = Edited,
            },
            new CliCommand
            {
                Name = "lib", Sub = "add", Summary = "Reference a library on disk",
                Description = "Adds \"Name, Version (Vendor)\" (version * for the newest installed) to the application's Library Manager "
                    + "as a direct reference, or through --placeholder, which lets the device pick the version (CAA Net Base Services "
                    + "goes through CAA NetBaseSrv); --namespace is the prefix its names take, by default the one the installed library "
                    + "names, as the Library Manager offers it. It goes to the application's Library Manager, not the project root's; with "
                    + "several applications --app picks one; a project with none (a new library) "
                    + "gets one at its root. cts import then loads the library; it names one that does not load.",
                Arguments = "LIBRARY", ArgumentLimit = 1, ArgumentHelp = "\"Name, Version (Vendor)\", e.g. \"CAA Net Base Services, * (CAA Technical Workgroup)\"",
                Options = Where.Concat(new[]
                {
                    CliOption.Text("--namespace", "namespace", "NS", "The namespace its names take, e.g. NBS (default: the library's own, else its title, as CODESYS takes it)"),
                    CliOption.Switch("--qualified-only", "qualified_only", "Its names need the namespace in front"),
                    CliOption.Text("--placeholder", "placeholder", "NAME", "Reference it through this placeholder, a name the device or the compiler's library profile knows (VisuDialogs, CAA NetBaseSrv; an unknown one does not resolve, whatever its default); the library is its default resolution"),
                    Libraries,
                }).ToArray(),
                LocalExecute = Add, Build = Edited,
            },
            new CliCommand
            {
                Name = "lib", Sub = "redirect", Summary = "Fix the library a placeholder resolves to, on disk",
                Description = "Sets the Library Manager's placeholder redirection: PLACEHOLDER resolves to LIBRARY (\"Name, Version (Vendor)\") "
                    + "in this application, wherever it is referenced, the project or a library it uses; without LIBRARY the redirection "
                    + "goes and the device's resolution applies again. It goes to the application's Library Manager; with several applications "
                    + "--app picks one. cts lib lists the "
                    + "redirections; cts import then loads the change in the IDE.",
                Arguments = "PLACEHOLDER [LIBRARY]", ArgumentLimit = 2,
                ArgumentHelp = "The placeholder, then \"Name, Version (Vendor)\", e.g. Standard \"Standard, 3.5.17.0 (System)\"",
                Options = Where, LocalExecute = Redirection, Build = Edited,
            },
            new CliCommand
            {
                Name = "lib", Sub = "remove", Summary = "Drop a library reference on disk",
                Description = "NAME is the library's name, its placeholder or its namespace; every Library Manager that references it "
                    + "drops it unless --app picks one. cts import then removes it in the IDE; cts build names what still uses it.",
                Arguments = "NAME", ArgumentLimit = 1, ArgumentHelp = "Library name, placeholder or namespace",
                Options = Where, LocalExecute = Remove, Build = Edited,
            },
        };

        // With *create*, a project with no Library Manager gets one at its
        // root (POUs/, where export writes it), with no references yet.
        static List<LibraryManager> Managers(CliOptions options, string work, string verb, bool create = false)
        {
            AnalyzeWorkspace workspace;
            try { workspace = AnalyzeWorkspace.Resolve(options.Text("workspace"), null, work); }
            catch (AnalyzeException error) { throw new CliFailure(verb, "no sync folder", error.Message, "cts status", 2); }
            var managers = Directory.GetFiles(workspace.View, "Library Manager.xml", SearchOption.AllDirectories)
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase).Select(file => LibraryManager.Read(file, ExportCommand.Relative(workspace.View, file))).Where(manager => manager != null).ToList();
            var app = options.Text("app");
            if (app != null)
            {
                var picked = managers.Where(manager => manager.App.Equals(app, StringComparison.OrdinalIgnoreCase)).ToList();
                if (picked.Count == 0)
                    throw new CliFailure(verb, "no such application", "no Library Manager belongs to " + app + "; the managers are in: " + string.Join(", ", managers.Select(manager => manager.App)), "cts lib", 1);
                return picked;
            }
            if (managers.Count == 0 && create)
            {
                var file = Path.Combine(workspace.View, "POUs", "Library Manager.xml");
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, EmptyManager.Replace("{guid}", Guid.NewGuid().ToString("D")).Replace("\r\n", "\n"), new UTF8Encoding(false));
                managers.Add(LibraryManager.Read(file, ExportCommand.Relative(workspace.View, file)));
            }
            if (managers.Count == 0)
                throw new CliFailure(verb, "no Library Manager", "the project has no Library Manager: cts lib add creates one with its first reference", "cts lib add --help", 1);
            return managers;
        }

        // The one manager an edit goes to: the only one, else the only
        // application's (the project root's serves the POUs pool, and cts
        // test's application its tests). *argument* rebuilds the command
        // with --app for the refusal.
        static LibraryManager Target(List<LibraryManager> managers, string verb, string argument)
        {
            if (managers.Count == 1) return managers[0];
            var applications = managers.Where(manager => !manager.Relative.Equals("POUs/Library Manager.xml", StringComparison.OrdinalIgnoreCase)
                && manager.App != Agent.AppTests.DefaultApplication).ToList();
            if (applications.Count == 1) return applications[0];
            var names = string.Join(", ", managers.Select(manager => manager.App));
            var example = "cts " + verb.Replace('-', ' ') + " " + argument + " --app " + (applications.Count > 0 ? applications[0] : managers[0]).App;
            throw new CliFailure(verb, "several applications", "several applications have a Library Manager (" + names
                + "): pick one with --app, e.g. " + example, example, 1);
        }

        static IDictionary<string, object> List(CliOptions options, IAgentHost host, string work)
        {
            var managers = Managers(options, work, "lib");
            var root = options.Text("libraries") ?? DocsBundle.DefaultLibraries;
            foreach (var item in managers.SelectMany(manager => manager.Items).Where(item => item.Kind == "library")) item.Resolved = NewestInstalled(root, item.Library);
            return new Dictionary<string, object>
            {
                ["managers"] = managers.Select(manager => (object)new Dictionary<string, object>
                {
                    ["file"] = manager.Relative,
                    ["libraries"] = manager.Items.Select(item => (object)new Dictionary<string, object>
                    {
                        ["kind"] = item.Kind, ["library"] = item.Library, ["placeholder"] = item.Placeholder, ["namespace"] = item.Namespace,
                        ["qualified_only"] = item.QualifiedOnly, ["resolved"] = item.Resolved, ["line"] = item.Line(),
                    }).ToList(),
                    ["redirects"] = manager.Redirects.Select(redirect => (object)new Dictionary<string, object>
                    {
                        ["placeholder"] = redirect.Placeholder, ["library"] = redirect.Library, ["line"] = redirect.Line(),
                    }).ToList(),
                }).ToList(),
            };
        }

        static Answer BuildList(IDictionary<string, object> data)
        {
            var managers = ((IList<object>)data["managers"]).Cast<IDictionary<string, object>>().ToList();
            var answer = new Answer().Add("managers", managers.Count)
                .Add("libraries", managers.Sum(manager => ((IList<object>)manager["libraries"]).Count)).Whole();
            foreach (var manager in managers)
            {
                answer.Detail(manager["file"] + ":");
                foreach (IDictionary<string, object> item in (IList<object>)manager["libraries"]) answer.Detail("  " + item["line"]);
                foreach (IDictionary<string, object> redirect in (IList<object>)manager["redirects"]) answer.Detail("  " + redirect["line"]);
            }
            return answer;
        }

        // The newest version of *library* ("Name, * (Vendor)") in the library
        // repository under *root*; null for an exact version or none installed.
        static string NewestInstalled(string root, string library)
        {
            var match = Newest.Match(library);
            return match.Success ? Path.GetFileName(LibraryManager.InstalledFolder(root, match.Groups["name"].Value.Trim(), "*", match.Groups["vendor"].Value.Trim())) : null;
        }

        static IDictionary<string, object> Set(CliOptions options, IAgentHost host, string work)
        {
            var name = Argument(options, "lib-set", "NAME");
            if (options.Text("qualified_only") == null) throw new CliFailure("lib-set", "usage", "nothing to set: pass --qualified-only on|off", "cts lib set --help", 2);
            var on = options.Text("qualified_only") == "on";
            var changed = new List<object>();
            var found = false;
            foreach (var manager in Managers(options, work, "lib-set"))
            {
                var edited = false;
                foreach (var item in manager.Items.Where(item => item.Matches(name)))
                {
                    found = true;
                    if (item.QualifiedOnly == on || item.QualifiedLine < 0) continue;
                    var line = manager.Lines[item.QualifiedLine];
                    manager.Lines[item.QualifiedLine] = line.Replace(on ? ">False<" : ">True<", on ? ">True<" : ">False<");
                    changed.Add(manager.Relative + ": " + item.Library);
                    edited = true;
                }
                if (edited) manager.Save();
            }
            if (!found) throw NotReferenced("lib-set", name);
            return new Dictionary<string, object> { ["changed"] = changed };
        }

        static IDictionary<string, object> Add(CliOptions options, IAgentHost host, string work)
        {
            var library = Argument(options, "lib-add", "LIBRARY").Trim();
            if (!Resolution.IsMatch(library))
                throw new CliFailure("lib-add", "usage", "LIBRARY is \"Name, Version (Vendor)\", e.g. \"CAA Net Base Services, * (CAA Technical Workgroup)\"", "cts lib add --help", 2);
            var parts = LibraryReferences.Parse(library);
            var root = options.Text("libraries") ?? DocsBundle.DefaultLibraries;
            var folder = LibraryManager.InstalledFolder(root, parts[0], parts[1], parts[2]);
            var own = folder == null ? null : LibraryRepository.DefaultNamespace(folder);
            var ns = options.Text("namespace")?.Trim() ?? own;
            if (ns == null)
                throw new CliFailure("lib-add", "usage", folder == null
                    ? library + " is not installed under " + root + ", so its namespace is unknown: give --namespace"
                    : library + " names no default namespace, and its title is not an identifier: give --namespace (its documentation names the prefix, cts docs --show)", "cts lib add --help", 2);
            if (!Identifier.IsMatch(ns)) throw new CliFailure("lib-add", "usage", "--namespace is an identifier, e.g. NBS", "cts lib add --help", 2);
            var target = Target(Managers(options, work, "lib-add", true), "lib-add", "\"" + library + "\"");
            var name = library.Split(',')[0].Trim();
            var placeholder = options.Text("placeholder")?.Trim();
            if (placeholder?.Length == 0) throw new CliFailure("lib-add", "usage", "--placeholder names the placeholder, e.g. \"CAA NetBaseSrv\"", "cts lib add --help", 2);
            var already = target.Items.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || item.Namespace.Equals(ns, StringComparison.OrdinalIgnoreCase)
                || placeholder != null && item.Matches(placeholder));
            if (already != null)
                throw new CliFailure("lib-add", "already referenced", target.Relative + " already references " + already.Line() + ": cts lib set changes it, cts lib remove drops it", "cts lib", 1);
            if (target.ListEnd < 0) throw new CliFailure("lib-add", "no list of references", target.Relative + " has no list of references to add to", "cts lib", 1);
            target.Insert(library, placeholder, ns, options.Params.ContainsKey("qualified_only"), false);
            var named = ns == own ? " (the library's own)" : own != null ? " (the library's own is " + own + ")" : "";
            return new Dictionary<string, object> { ["changed"] = new List<object> { target.Relative + ": " + library + (placeholder == null ? "" : " through placeholder " + placeholder) + ", namespace " + ns + named } };
        }

        // Why the library *name* of the Library Manager *file* may not have loaded. A placeholder
        // resolves by its name, through the device and the compiler's library profile; the library
        // it names by default does not help one they do not know.
        internal static string NotLoadedHint(string file, string name)
        {
            var manager = LibraryManager.Read(file, Path.GetFileName(file));
            var item = manager?.Items.FirstOrDefault(each => each.Matches(name) || each.Library.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (item == null || item.Kind != "placeholder") return "Library Repository: is it installed?";
            var parts = LibraryReferences.Parse(item.Library);
            return "the device and the library profile know no placeholder " + item.Placeholder + ": cts lib remove \"" + item.Placeholder + "\" --app " + manager.App
                + ", then " + LibraryManager.AddCommand(parts[0], parts[1], parts[2], manager.App) + " references the library itself";
        }

        static IDictionary<string, object> Redirection(CliOptions options, IAgentHost host, string work)
        {
            var placeholder = Argument(options, "lib-redirect", "PLACEHOLDER").Trim();
            var library = options.Arguments.Count > 1 ? options.Arguments[1].Trim() : null;
            if (placeholder.Length == 0) throw new CliFailure("lib-redirect", "usage", "PLACEHOLDER names the placeholder, e.g. Standard", "cts lib redirect --help", 2);
            if (library != null && !Resolution.IsMatch(library))
                throw new CliFailure("lib-redirect", "usage", "LIBRARY is \"Name, Version (Vendor)\", e.g. \"Standard, 3.5.17.0 (System)\"", "cts lib redirect --help", 2);
            var target = Target(Managers(options, work, "lib-redirect"), "lib-redirect", placeholder);
            if (target.TableStart < 0) throw new CliFailure("lib-redirect", "no redirection table", target.Relative + " has no placeholder redirection table", "cts lib", 1);
            var old = target.Redirects.FirstOrDefault(redirect => redirect.Placeholder.Equals(placeholder, StringComparison.OrdinalIgnoreCase));
            if (old != null && library != null && old.Library == library || old == null && library == null)
                return new Dictionary<string, object> { ["changed"] = new List<object>() };
            var at = old?.Start ?? target.TableEnd;
            if (old != null) target.Lines.RemoveRange(old.Start, old.End - old.Start + 1);
            if (library != null)
            {
                var table = target.Lines[target.TableStart];
                var cr = table.EndsWith("\r", StringComparison.Ordinal) ? "\r" : "";
                var indent = LibraryManager.Indent(table) + "  ";
                if (at < 0)
                {
                    // <Dictionary ... /> opens to take its first entry.
                    var open = table.TrimEnd('\r').TrimEnd();
                    target.Lines[target.TableStart] = open.Substring(0, open.Length - 2).TrimEnd() + ">" + cr;
                    at = target.TableStart + 1;
                    target.Lines.Insert(at, LibraryManager.Indent(table) + "</Dictionary>" + cr);
                }
                target.Lines.InsertRange(at, new[]
                {
                    indent + "<Entry>",
                    indent + "  <Key>",
                    indent + "    <Single Type=\"string\">" + LibraryManager.Escaped(placeholder) + "</Single>",
                    indent + "  </Key>",
                    indent + "  <Value>",
                    indent + "    <Single Type=\"string\">" + LibraryManager.Escaped(library) + "</Single>",
                    indent + "  </Value>",
                    indent + "</Entry>",
                }.Select(line => line + cr));
            }
            target.Save();
            var line = target.Relative + ": placeholder " + placeholder + (library != null ? " -> " + library : " no longer redirected (was " + old.Library + ")");
            return new Dictionary<string, object> { ["changed"] = new List<object> { line } };
        }

        static IDictionary<string, object> Remove(CliOptions options, IAgentHost host, string work)
        {
            var name = Argument(options, "lib-remove", "NAME");
            var changed = new List<object>();
            foreach (var manager in Managers(options, work, "lib-remove"))
            {
                var drop = manager.Items.Where(item => item.Matches(name)).OrderByDescending(item => item.Start).ToList();
                foreach (var item in drop)
                {
                    manager.Lines.RemoveRange(item.Start, item.End - item.Start + 1);
                    changed.Add(manager.Relative + ": " + item.Library);
                }
                if (drop.Count > 0) manager.Save();
            }
            if (changed.Count == 0) throw NotReferenced("lib-remove", name);
            return new Dictionary<string, object> { ["changed"] = changed };
        }

        static Answer Edited(IDictionary<string, object> data)
        {
            var changed = (IList<object>)data["changed"];
            var answer = new Answer().Add("changed", changed.Count);
            foreach (var line in changed) answer.Detail(line);
            answer.Detail(changed.Count == 0 ? "the files already say so; nothing changed" : "Next: " + ImportNext + " loads the change in the IDE");
            return answer;
        }

        static string Argument(CliOptions options, string verb, string metavar)
        {
            if (options.Arguments.Count == 0) throw new CliFailure(verb, "usage", metavar + " is required", "cts " + verb.Replace('-', ' ') + " --help", 2);
            return options.Arguments[0];
        }

        static CliFailure NotReferenced(string verb, string name) =>
            new CliFailure(verb, "not referenced", "no Library Manager references " + name + " by its name, placeholder or namespace", "cts lib", 1);

        // A root Library Manager as export writes it, with no references.
        const string EmptyManager = @"<?xml version='1.0' encoding='utf-8'?>
<Single Type=""{6198ad31-4b98-445c-927f-3258a0e82fe3}"" Method=""IArchivable"">
      <Single Name=""IsRoot"" Type=""bool"">True</Single>
      <Single Name=""MetaObject"" Type=""{81297157-7ec9-45ce-845e-84cab2b88ade}"" Method=""IArchivable"">
        <Single Name=""Guid"" Type=""System.Guid"">{guid}</Single>
        <Single Name=""ParentGuid"" Type=""System.Guid"">00000000-0000-0000-0000-000000000000</Single>
        <Single Name=""Name"" Type=""string"">Library Manager</Single>
        <Dictionary Type=""{2c41fa04-1834-41c1-816e-303c7aa2c05b}"" Name=""Properties"">
        </Dictionary>
        <Single Name=""TypeGuid"" Type=""System.Guid"">" + LibraryManager.TypeGuid + @"</Single>
        <Null Name=""EmbeddedTypeGuids"" />
      </Single>
      <Single Name=""Object"" Type=""{" + LibraryManager.TypeGuid + @"}"" Method=""IArchivable"">
        <List2 Name=""ParameterTable"" />
        <List Name=""Items"" Type=""System.Collections.ArrayList"">
        </List>
        <Dictionary Type=""System.Collections.Hashtable"" Name=""PlaceholderRedirectionTable"">
        </Dictionary>
      </Single>
      <Single Name=""ParentSVNodeGuid"" Type=""System.Guid"">00000000-0000-0000-0000-000000000000</Single>
      <Array Name=""Path"" Type=""string"" />
      <Single Name=""Index"" Type=""int"">-1</Single>
    </Single>
";
    }
}
