using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Cts.Agent;
using Cts.Sync;

namespace Cts.Cli
{
    // The text half of an import: merging the disk's, the base's and the IDE's text
    // of one object part by part, and writing the merged parts back into a .st.
    internal static partial class ImportCommand
    {
        static string StripPragma(string declaration)
        {
            var lines = StText.Lf(declaration).Split('\n').ToList();
            if (StPragma.Is(lines[0])) lines.RemoveAt(0);
            return string.Join("\n", lines).Trim('\n');
        }

        // The disk's, the base's and the IDE's text of one object merged part by
        // part; null when the two sides overlap.  The disk's cts pragma rides on
        // the merged declaration (the base and the IDE carry the export's); the
        // folder is the side's that moved it.
        static StViewObject MergeObject(StViewObject disk, StViewObject baseline, StViewObject ide)
        {
            var declaration = MergePart(StripPragma(disk.Declaration), StripPragma(baseline.Declaration), StripPragma(ide.Declaration));
            var implementation = MergePart(disk.Implementation, baseline.Implementation, ide.Implementation);
            if (!declaration.Resolved || !implementation.Resolved) return null;
            var pragma = PragmaLine(disk.Declaration);
            return new StViewObject
            {
                File = disk.File, Path = disk.Path, Kind = disk.Kind,
                Declaration = pragma == null ? declaration.Text : pragma + "\n" + declaration.Text,
                Implementation = disk.Implementation == null && ide.Implementation == null ? null : implementation.Text,
                TypeGuid = disk.TypeGuid, Settings = disk.Settings, Folder = disk.Folder != baseline.Folder ? disk.Folder : ide.Folder,
            };
        }

        static string PragmaLine(string declaration)
        {
            var first = StText.Lf(declaration).Split('\n')[0];
            return StPragma.Is(first) ? first : null;
        }

        sealed class MergedPart
        {
            internal bool Resolved;
            internal string Text;
        }

        static MergedPart MergePart(string disk, string baseline, string ide)
        {
            disk = NormalizePart(disk);
            baseline = NormalizePart(baseline);
            ide = NormalizePart(ide);
            if (disk == baseline || disk == ide) return new MergedPart { Resolved = true, Text = ide };
            if (ide == baseline) return new MergedPart { Resolved = true, Text = disk };
            var directory = Path.Combine(Path.GetTempPath(), "cts-merge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var diskPath = Path.Combine(directory, "disk");
                var basePath = Path.Combine(directory, "base");
                var idePath = Path.Combine(directory, "ide");
                File.WriteAllText(diskPath, disk + "\n", new UTF8Encoding(false));
                File.WriteAllText(basePath, baseline + "\n", new UTF8Encoding(false));
                File.WriteAllText(idePath, ide + "\n", new UTF8Encoding(false));
                var run = GitRun.In(directory, "merge-file -p -q -L Disk -L Base -L IDE disk base ide");
                if (run.ExitCode < 0 || run.ExitCode > 127) throw new InvalidOperationException("git merge-file failed: " + run.Message);
                return new MergedPart { Resolved = run.ExitCode == 0, Text = run.Output.TrimEnd('\n', '\r') };
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        static string NormalizePart(string value) => StText.Lf(value).Trim('\n');

        static bool IsStMember(string kind) => new[] { "METHOD", "ACTION", "PROPERTY", "GET", "SET" }.Contains(kind, StringComparer.OrdinalIgnoreCase);

        // A member the IDE added, as its export writes it, into its POU's file: a
        // method, an action or a property at the end, an accessor into the
        // property the file holds, before its END_PROPERTY (a GET before a SET).
        static void AppendNewMember(ViewStamps stamps, string file, byte[] exported, StViewObject item)
        {
            var source = StText.Lf(new UTF8Encoding(false, true).GetString(exported).TrimStart('\uFEFF'));
            var lines = source.Split('\n');
            var code = StText.Blank(source).Split('\n');
            var accessor = item.Kind == "GET" || item.Kind == "SET";
            int start, end;
            if (accessor)
            {
                // Each property has its GET: the one looked for is in its own property's block.
                var property = MemberBlock(code, "PROPERTY", item.Path[item.Path.Length - 2], item.Key);
                start = Array.FindIndex(code, property.Key, property.Value - property.Key, line => line.Trim().Equals(item.Kind, StringComparison.OrdinalIgnoreCase));
                if (start < 0) throw new InvalidOperationException("cannot find exported " + item.Kind + " block for " + item.Key);
                end = Array.FindIndex(code, start, property.Value - start, line => line.Trim().Equals(StPragma.EndForKind(item.Kind), StringComparison.OrdinalIgnoreCase));
                if (end < 0) throw new InvalidOperationException("cannot find " + StPragma.EndForKind(item.Kind) + " for " + item.Key);
            }
            else
            {
                var member = MemberBlock(code, item.Kind, item.Path.Last(), item.Key);
                start = member.Key; end = member.Value;
            }
            // The cts pragma line above a member's header is its own.
            if (!accessor && start > 0 && StPragma.Is(lines[start - 1])) start--;
            var block = string.Join("\n", lines.Skip(start).Take(end - start + 1));
            var original = File.ReadAllBytes(file);
            var text = new UTF8Encoding(false, true).GetString(original);
            var bom = text.StartsWith("\uFEFF", StringComparison.Ordinal);
            if (bom) text = text.Substring(1);
            var newline = text.Contains("\r\n") ? "\r\n" : text.Contains("\r") ? "\r" : "\n";
            if (accessor)
            {
                var disk = StText.Lf(text).Split('\n').ToList();
                var diskCode = StText.Blank(StText.Lf(text)).Split('\n');
                var into = MemberBlock(diskCode, "PROPERTY", item.Path[item.Path.Length - 2], item.Key);
                // GET before SET, as the export writes them.
                var set = item.Kind == "GET" ? Array.FindIndex(diskCode, into.Key, into.Value - into.Key, line => line.Trim().Equals("SET", StringComparison.OrdinalIgnoreCase)) : -1;
                disk.InsertRange(set >= 0 ? set : into.Value, block.Split('\n'));
                stamps.Write(file, new UTF8Encoding(bom).GetBytes(string.Join(newline, disk)));
                return;
            }
            // As the export joins a file's blocks: one blank line between them, a newline at the end.
            var separator = text.EndsWith("\n", StringComparison.Ordinal) || text.EndsWith("\r", StringComparison.Ordinal) ? newline : newline + newline;
            var suffix = separator + block.Replace("\n", newline) + newline;
            stamps.Write(file, original.Concat(new UTF8Encoding(false).GetBytes(suffix)).ToArray());
        }

        // The first and the END line of the member block of *kind* named *name*
        // in a file's lines with comments blanked.
        static KeyValuePair<int, int> MemberBlock(string[] code, string kind, string name, string key)
        {
            var header = new Regex(@"^\s*" + kind + StViewReader.Modifiers + @"\s+" + Regex.Escape(name) + @"\b", RegexOptions.IgnoreCase);
            var start = Array.FindIndex(code, line => header.IsMatch(line));
            if (start < 0) throw new InvalidOperationException("cannot find the " + kind + " block for " + key);
            var endKeyword = StPragma.EndForKind(kind);
            var end = Array.FindIndex(code, start, code.Length - start, line => line.Trim().Equals(endKeyword, StringComparison.OrdinalIgnoreCase));
            if (end < 0) throw new InvalidOperationException("cannot find " + endKeyword + " for " + key);
            return new KeyValuePair<int, int>(start, end);
        }

        static void ReplaceObjectParts(string view, ViewStamps stamps, StViewObject oldItem, StViewObject newItem)
        {
            var full = Path.Combine(view, oldItem.File.Replace('/', Path.DirectorySeparatorChar));
            var bytes = File.ReadAllBytes(full);
            var text = new UTF8Encoding(false, true).GetString(bytes);
            var bom = text.StartsWith("\uFEFF", StringComparison.Ordinal);
            if (bom) text = text.Substring(1);
            var newline = text.Contains("\r\n") ? "\r\n" : text.Contains("\r") ? "\r" : "\n";
            // A file written while the body was empty has no implementation
            // part: the IDE's body goes in after the declaration, below the marker.
            var declaration = oldItem.Implementation == null && NormalizePart(newItem.Implementation ?? "").Length > 0
                ? NormalizePart(newItem.Declaration) + "\n" + StPragma.ImplementationMarker + "\n" + NormalizePart(newItem.Implementation)
                : newItem.Declaration;
            text = ReplacePart(text, oldItem.Declaration, declaration, oldItem.DeclarationLine, newline);
            text = ReplacePart(text, oldItem.Implementation, newItem.Implementation, oldItem.ImplementationLine, newline);
            text = ReplacePragma(text, oldItem, newItem, newline);
            stamps.Write(full, new UTF8Encoding(bom).GetBytes(text));
        }

        // The cts pragma line above an object's header as *newItem* has it: its
        // settings, type and folder; an action's rides on its declaration.
        static string ReplacePragma(string file, StViewObject oldItem, StViewObject newItem, string newline)
        {
            var pragma = StPragma.Format(newItem.TypeGuid, newItem.Settings, newItem.Folder);
            if (pragma == StPragma.Format(oldItem.TypeGuid, oldItem.Settings, oldItem.Folder)) return file;
            var lines = StText.Lf(file).Split('\n').ToList();
            var name = oldItem.Path.Last();
            var header = oldItem.Kind == "ACTION"
                ? lines.FindIndex(line => Regex.IsMatch(line, @"^\s*ACTION\s+" + Regex.Escape(name) + @"\s*:", RegexOptions.IgnoreCase))
                : (oldItem.DeclarationLine ?? 0) - 1;
            if (header < 0 || header >= lines.Count) return file;
            var above = header - 1;
            while (above >= 0 && lines[above].Trim().Length == 0) above--;
            if (above >= 0 && StPragma.Is(lines[above]))
            {
                if (pragma == null) lines.RemoveAt(above);
                else lines[above] = pragma;
            }
            else if (pragma != null) lines.Insert(header, pragma);
            var replaced = string.Join("\n", lines);
            return newline == "\n" ? replaced : replaced.Replace("\n", newline);
        }

        static string ReplacePart(string file, string oldPart, string newPart, int? firstLine, string newline)
        {
            if (string.IsNullOrEmpty(oldPart) || !firstLine.HasValue || string.Equals(oldPart, newPart, StringComparison.Ordinal)) return file;
            var normalized = StText.Lf(file);
            var lineStart = 0;
            for (var line = 1; line < firstLine.Value; line++)
            {
                lineStart = normalized.IndexOf('\n', lineStart);
                if (lineStart < 0) return file;
                lineStart++;
            }
            var oldText = NormalizePart(oldPart);
            var start = normalized.IndexOf(oldText, lineStart, StringComparison.Ordinal);
            if (start < 0) start = normalized.IndexOf(oldText, StringComparison.Ordinal);
            if (start < 0) return file;
            var replaced = normalized.Substring(0, start) + NormalizePart(newPart) + normalized.Substring(start + oldText.Length);
            return newline == "\n" ? replaced : replaced.Replace("\n", newline);
        }

        // How alike two objects' texts are, 0 to 1: 1 when they match but
        // for the names in *names*, else the share of their lines with
        // something besides keywords that both have, those names masked.
        static double RenameScore(StViewObject oldObject, StViewObject newObject, ISet<string> names)
        {
            List<string> Lines(StViewObject item) => StText.Lf(StripPragma(item.Declaration) + "\n" + (item.Implementation ?? "")).Split('\n')
                .Select(line => Regex.Replace(line.Trim(), @"[A-Za-z_]\w*", word => names.Contains(word.Value) ? "\u0001" : word.Value.ToUpperInvariant()))
                .Where(line => line.Length > 0).ToList();
            var oldLines = Lines(oldObject);
            var newLines = Lines(newObject);
            if (oldLines.SequenceEqual(newLines)) return 1;
            var oldContent = oldLines.Where(Content).ToList();
            var newContent = newLines.Where(Content).ToList();
            if (oldContent.Count == 0 || newContent.Count == 0) return 0;
            var left = oldContent.GroupBy(line => line).ToDictionary(group => group.Key, group => group.Count());
            var shared = newContent.Count(line => left.TryGetValue(line, out var count) && count > 0 && (left[line] = count - 1) >= 0);
            return 2.0 * shared / (oldContent.Count + newContent.Count);
        }

        // A line that holds more than keywords and masked names.
        static bool Content(string line) => Regex.IsMatch(line, @"[^A-Z0-9_\s;:()\u0001]")
            || Regex.Matches(line, @"[A-Z_][A-Z0-9_]*|[0-9]+").Cast<Match>().Any(word => !StHighlight.IsKeyword(word.Value));

        // How alike two names are: their shared letter pairs, 0 to 1.
        static double RenameScore(string oldName, string newName)
        {
            List<string> Pairs(string name) => Enumerable.Range(0, Math.Max(0, name.Length - 1)).Select(at => name.Substring(at, 2).ToUpperInvariant()).ToList();
            var oldPairs = Pairs(oldName);
            var newPairs = Pairs(newName);
            if (oldPairs.Count + newPairs.Count == 0) return 0;
            return 2.0 * oldPairs.Intersect(newPairs).Count() / (oldPairs.Count + newPairs.Count);
        }
    }
}
