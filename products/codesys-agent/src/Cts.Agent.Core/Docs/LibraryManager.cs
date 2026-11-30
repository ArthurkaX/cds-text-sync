using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Cts.Docs
{
    // A Library Manager.xml as cts export writes it: its library references
    // and placeholder redirections, read with their lines, and edits to it
    // line by line, so the rest stays as export wrote it.  cts lib edits it on
    // the user's word; the visualisation and trend writers add the system
    // libraries their objects need.
    internal sealed class LibraryManager
    {
        internal const string TypeGuid = "adb5cb65-8e1d-4a00-b70a-375ea27582f3";
        const string PlaceholderItem = "4723ebe7-5bfc-43c6-be6b-5097002ef6b4";
        const string ConcreteItem = "51a11660-6c0d-4598-8c08-419c5845ea1f";
        // The resolver CODESYS gives a placeholder the Library Manager adds (CAA Net Base Services' CAA NetBaseSrv).
        const string PlaceholderResolver = "b303f5ce-75ff-4668-a777-7da8debb449c";

        internal string File, Relative, App;
        internal bool Bom;
        internal List<string> Lines;
        internal List<Item> Items = new List<Item>();
        internal List<Redirect> Redirects = new List<Redirect>();
        internal int ListEnd = -1, TableStart = -1, TableEnd = -1;

        internal void Save()
        {
            System.IO.File.WriteAllText(File, string.Join("\n", Lines), new UTF8Encoding(Bom));
        }

        internal sealed class Item
        {
            internal int Start, End, QualifiedLine = -1;
            internal string Kind, Placeholder = "", Library = "", Namespace = "", Resolved;
            internal bool QualifiedOnly;

            internal string Name => Library.Split(',')[0].Trim();

            internal bool Matches(string name) => new[] { Name, Placeholder, Namespace }.Any(key => key.Length > 0 && key.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

            internal string Line() => (Namespace.Length > 0 ? Namespace : "-") + "  " + Library + (Kind == "placeholder" ? "  placeholder " + Placeholder : "")
                + (QualifiedOnly ? "  qualified-only" : "") + (Resolved != null ? "  * is " + Resolved + " here" : "");
        }

        // An entry of the PlaceholderRedirectionTable: the library a
        // placeholder resolves to in this application, whoever references it.
        internal sealed class Redirect
        {
            internal int Start, End;
            internal string Placeholder, Library;

            internal string Line() => "placeholder " + Placeholder + " -> " + Library;
        }

        // The Library Manager *file*, *relative* the path it is named by; null when it is none.
        internal static LibraryManager Read(string file, string relative)
        {
            var bytes = System.IO.File.ReadAllBytes(file);
            var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            var text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            XDocument doc;
            try { doc = XDocument.Parse(text, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace); }
            catch (XmlException) { return null; }
            var list = doc.Descendants("List").FirstOrDefault(element => (string)element.Attribute("Name") == "Items"
                && ((string)element.Parent?.Attribute("Type") ?? "").Trim('{', '}').Equals(TypeGuid, StringComparison.OrdinalIgnoreCase));
            if (list == null) return null;
            var manager = new LibraryManager
            {
                File = file, Relative = relative, Bom = bom, Lines = text.Split('\n').ToList(),
                App = Path.GetFileName(Path.GetDirectoryName(file)),
            };
            foreach (var element in list.Elements("Single"))
            {
                var kind = ((string)element.Attribute("Type") ?? "").Trim('{', '}').ToLowerInvariant();
                var item = new Item { Kind = kind == PlaceholderItem ? "placeholder" : kind == ConcreteItem ? "library" : "other" };
                item.Start = ((IXmlLineInfo)element).LineNumber - 1;
                item.End = Closing(manager.Lines, item.Start, "</Single>");
                foreach (var field in element.Elements())
                {
                    var value = field.Value.Trim();
                    switch ((string)field.Attribute("Name"))
                    {
                        case "PlaceholderName": item.Placeholder = value; break;
                        case "DefaultResolution":
                        case "Name": item.Library = value; break;
                        case "Namespace": item.Namespace = value; break;
                        case "QualifiedOnly":
                            item.QualifiedOnly = value == "True";
                            item.QualifiedLine = ((IXmlLineInfo)field).LineNumber - 1;
                            break;
                    }
                }
                if (item.End >= 0) manager.Items.Add(item);
            }
            if (!list.IsEmpty) manager.ListEnd = Closing(manager.Lines, ((IXmlLineInfo)list).LineNumber - 1, "</List>");
            var table = list.Parent.Elements("Dictionary").FirstOrDefault(element => (string)element.Attribute("Name") == "PlaceholderRedirectionTable");
            if (table == null) return manager;
            manager.TableStart = ((IXmlLineInfo)table).LineNumber - 1;
            if (!table.IsEmpty) manager.TableEnd = Closing(manager.Lines, manager.TableStart, "</Dictionary>");
            foreach (var entry in table.Elements("Entry"))
            {
                var start = ((IXmlLineInfo)entry).LineNumber - 1;
                var redirect = new Redirect
                {
                    Start = start, End = Closing(manager.Lines, start, "</Entry>"),
                    Placeholder = ((string)entry.Element("Key") ?? "").Trim(), Library = ((string)entry.Element("Value") ?? "").Trim(),
                };
                if (redirect.End >= 0) manager.Redirects.Add(redirect);
            }
            return manager;
        }

        // The line that closes the element starting on line *start*: the
        // export indents the closing tag as the opening one.
        static int Closing(List<string> lines, int start, string tag)
        {
            var indent = Indent(lines[start]);
            for (var i = start + 1; i < lines.Count; i++)
                if (lines[i].TrimEnd('\r') == indent + tag) return i;
            return -1;
        }

        internal static string Indent(string line) => line.Substring(0, line.Length - line.TrimStart(' ', '\t').Length);

        // *library* goes at the end of the references, through
        // *placeholder* when it is given, and the file is saved.
        internal void Insert(string library, string placeholder, string ns, bool qualifiedOnly, bool system)
        {
            var sample = Items.FirstOrDefault();
            var indent = sample != null ? Indent(Lines[sample.Start]) : Indent(Lines[ListEnd]) + "  ";
            var step = sample != null && sample.End > sample.Start + 1 ? Indent(Lines[sample.Start + 1]).Substring(indent.Length) : "  ";
            var cr = Lines[ListEnd].EndsWith("\r", StringComparison.Ordinal) ? "\r" : "";
            var inner = indent + step;
            var head = placeholder == null ? new[]
            {
                indent + "<Single Type=\"{" + ConcreteItem + "}\" Method=\"IArchivable\">",
                inner + "<Single Name=\"Optional\" Type=\"bool\">False</Single>",
                inner + "<Null Name=\"Params\" />",
                inner + "<Single Name=\"Name\" Type=\"string\">" + Escaped(library) + "</Single>",
            } : new[]
            {
                indent + "<Single Type=\"{" + PlaceholderItem + "}\" Method=\"IArchivable\">",
                inner + "<Single Name=\"DefaultResolution\" Type=\"string\">" + Escaped(library) + "</Single>",
                inner + "<Single Name=\"Optional\" Type=\"bool\">False</Single>",
                inner + "<Null Name=\"Params\" />",
                inner + "<Single Name=\"PlaceholderName\" Type=\"string\">" + Escaped(placeholder) + "</Single>",
                inner + "<Single Name=\"ResolverGuid\" Type=\"System.Guid\">" + PlaceholderResolver + "</Single>",
            };
            var block = head.Concat(new[]
            {
                inner + "<Single Name=\"Id\" Type=\"long\">" + NewId() + "</Single>",
                inner + "<Single Name=\"Namespace\" Type=\"string\">" + ns + "</Single>",
                inner + "<Single Name=\"SystemLibrary\" Type=\"bool\">" + (system ? "True" : "False") + "</Single>",
                inner + "<Single Name=\"HideWhenReferencedAsDependency\" Type=\"bool\">False</Single>",
                inner + "<Single Name=\"PublishSymbolsInContainer\" Type=\"bool\">False</Single>",
                inner + "<Single Name=\"QualifiedOnly\" Type=\"bool\">" + (qualifiedOnly ? "True" : "False") + "</Single>",
                inner + "<Single Name=\"LinkAllContent\" Type=\"bool\">False</Single>",
                indent + "</Single>",
            }).Select(line => line + cr);
            Lines.InsertRange(ListEnd, block);
            Save();
        }

        // An Id no reference has: CODESYS keys a reference by it.
        long NewId()
        {
            var taken = new HashSet<string>(Lines.Select(line => line.Trim()).Where(line => line.StartsWith("<Single Name=\"Id\"", StringComparison.Ordinal)));
            var random = new Random();
            while (true)
            {
                var id = (long)(uint)random.Next(1, int.MaxValue) * 2 + random.Next(0, 2);
                if (!taken.Contains("<Single Name=\"Id\" Type=\"long\">" + id + "</Single>")) return id;
            }
        }

        // The folder of a library version in the repository under *root*, the
        // newest for "*", which CODESYS loads; null when it is not installed.
        internal static string InstalledFolder(string root, string name, string version, string vendor)
        {
            var library = Path.Combine(root, "Managed Libraries", vendor, name);
            if (!Directory.Exists(library)) return null;
            if (version != "*") return Directory.Exists(Path.Combine(library, version)) ? Path.Combine(library, version) : null;
            var newest = Directory.GetDirectories(library).Select(Path.GetFileName)
                .Select(folder => Version.TryParse(folder, out var parsed) ? parsed : null).Where(parsed => parsed != null).Max();
            return newest == null ? null : Path.Combine(library, newest.ToString());
        }

        // The Library Manager *managerFile* references *placeholder*, resolved
        // by default to the newest *name* of *vendor* installed (or *), as the
        // IDE adds a system library an object of its needs; false when it
        // already did.
        internal static bool ReferenceSystem(string managerFile, string placeholder, string name, string vendor)
        {
            var target = Read(managerFile, Path.GetFileName(managerFile));
            if (target == null || target.ListEnd < 0) throw new InvalidDataException(managerFile + " has no list of references");
            if (target.Items.Any(item => item.Matches(placeholder))) return false;
            var newest = InstalledFolder(DocsBundle.DefaultLibraries, name, "*", vendor);
            target.Insert(name + ", " + (newest == null ? "*" : Path.GetFileName(newest)) + " (" + vendor + ")", placeholder, placeholder, false, true);
            return true;
        }

        // Whether the Library Manager *file* references *name* (a library's name, placeholder or
        // namespace); null when the file is no Library Manager.
        internal static bool? References(string file, string name) => Read(file, Path.GetFileName(file))?.Items.Any(item => item.Matches(name));

        // The cts lib add that references *version* of *name* of *vendor* in *app* directly; for *
        // the newest installed, when cts sees the library repository.
        internal static string AddCommand(string name, string version, string vendor, string app)
        {
            var folder = version == "*" ? InstalledFolder(DocsBundle.DefaultLibraries, name, "*", vendor) : null;
            return "cts lib add \"" + name + ", " + (folder == null ? version : Path.GetFileName(folder)) + " (" + vendor + ")\" --app " + app;
        }

        internal static string Escaped(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    }
}
