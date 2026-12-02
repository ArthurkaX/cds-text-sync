using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Cts.Sync;

namespace Cts.Cli
{
    internal static partial class ImportCommand
    {
        // The planner's settings of text objects: the .xml beside a .st (or a
        // member's Owner.Member.xml), which holds what the text cannot.
        sealed partial class ImportPlanner
        {
            // The key of the text object whose settings the .xml at *path*
            // holds, on disk, in the IDE or in the last sync; null for an
            // object of its own.
            string SettingsKey(string path)
            {
                if (path.EndsWith(".cds-object.xml", StringComparison.OrdinalIgnoreCase)) return null;
                var key = Path.ChangeExtension(path, null).Replace('\\', '/');
                var directory = ParentKey(key);
                var parts = Path.GetFileName(key).Split('.');
                // A member's is Owner.Member.xml (an accessor's Owner.Property.Get.xml), and
                // one in a folder below its POU has the folder in the name too
                // (Owner.Folder.Member.xml), which its key leaves out: the owner, then
                // the dot-parts after the folder's, the longest first, as a folder's
                // name may hold a dot.
                var members = Enumerable.Range(1, parts.Length - 1).Select(skip =>
                    (directory.Length == 0 ? "" : directory + "/") + parts[0] + "/" + string.Join("/", parts.Skip(skip)));
                return new[] { key }.Concat(members).FirstOrDefault(candidate =>
                    new[] { _work.Parsed.Objects, _work.IdeObjects, _baseObjects }.Any(objects => At(objects, candidate) != null));
            }

            // A text object's settings file: its properties go to the object
            // after its text (made again first when the IDE lacks it), and a
            // removed file's leave it.  A field of the object outside its text
            // cannot go that way, refused before anything is written.  Both
            // sides changed: merged, or a conflict --take settles.
            IDictionary<string, object> PlanSettings(CompareRecord record, string owner)
            {
                var path = record.Path;
                var onDisk = File.Exists(ViewFile(path));
                var item = At(_work.Parsed.Objects, owner);
                var force = _work.HasBase && _call.Options.Params.ContainsKey("force");
                // The file of an object that leaves the folder goes with it, out of the
                // base too, or a later sync would write it back.  The object goes with
                // its text: an edit the IDE made of its settings goes only with --force,
                // as one of its text does.
                if (item == null)
                {
                    if (record.Category == "ide_changed") return null;
                    if (onDisk) return Refused(_call, _work.Data, record.Category + " " + path + ": the settings of " + owner
                        + ", which has no text in the folder; remove the file too, or put the text back");
                    if (record.IdeChanged && !force)
                        return Refused(_call, _work.Data, path + ": deleted on disk with the text of " + owner + ", changed in the IDE; cts import --force deletes the object");
                    _work.NativeGone.Add(record);
                    return null;
                }
                // Settings only the IDE changed: sync writes them to disk, import leaves them.
                if (record.Category == "ide_changed" && !force) return null;
                if (record.IdeChanged && record.Merged == null && !force)
                {
                    var take = Take(record);
                    if (take == "ide") { _work.NativeIdeTaken.Add(record); return null; }
                    if (take == null)
                    {
                        if (onDisk) FileConflict(record);
                        else Conflict(record, "", IdeText(path));
                        return null;
                    }
                    // The disk's settings go in; the IDE's file is kept on refs/cts/overwritten first.
                    _work.ForceRecords.Add(record);
                }
                XElement disk = null;
                if (onDisk)
                {
                    var content = record.Merged != null ? new System.Text.UTF8Encoding(false).GetString(record.Merged) : File.ReadAllText(ViewFile(path));
                    var invalid = NativeEntryProblem(content);
                    if (invalid != null) return Refused(_call, _work.Data, path + ": " + invalid);
                    disk = XElement.Parse(content.TrimStart('﻿'));
                }
                // An object this import makes again has none of the IDE's settings to check.
                if (_work.IdeByPath.ContainsKey(owner))
                {
                    var ide = IdeText(path);
                    var problem = SettingsProblem(disk, ide.Length == 0 ? null : XElement.Parse(ide));
                    if (problem != null) return Refused(_call, _work.Data, record.Category + " " + path + ": " + problem);
                }
                if (record.Merged != null) _work.Merged.Add(record.Name);
                _work.SettingsWrites.Add(new SettingsWrite { Record = record, Key = item.Key, Clear = !onDisk });
                return null;
            }

            // The file at *path* as the IDE renders it, "" for none.
            string IdeText(string path) => _work.IdeFiles != null && _work.IdeFiles.TryGetValue(path, out var bytes)
                ? new System.Text.UTF8Encoding(false).GetString(bytes).TrimStart('﻿') : "";
        }

        // Why the settings *disk* holds (null for none) cannot go to an object
        // whose settings are *ide*: a field of its object, which only the
        // whole object carries, or a build field the IDE has and the file
        // lacks, which a property write cannot clear.  Null when they can.
        static string SettingsProblem(XElement disk, XElement ide)
        {
            var fields = FieldTexts(disk);
            var held = FieldTexts(ide);
            var differ = fields.Keys.Union(held.Keys, StringComparer.Ordinal)
                .Where(name => !fields.ContainsKey(name) || !held.ContainsKey(name) || !SameXml(fields[name], held[name]))
                .OrderBy(name => name, StringComparer.Ordinal).ToList();
            if (differ.Count > 0)
                return (differ.Count == 1 ? "the field " + differ[0] + " of its object differs" : "the fields " + string.Join(", ", differ) + " of its object differ")
                    + " from the IDE's, and an import carries only a text object's properties (its access rights, ...): make that change in the IDE, or undo it on disk";
            var build = BuildFieldsOf(ide);
            if (build.Count > 0 && BuildFieldsOf(disk).Count == 0)
                return "the IDE's build properties set " + string.Join(", ", build) + ", which the file lacks and an import cannot clear: "
                    + "clear them in the IDE (the object's Properties, Build), or put them back in the file";
            return null;
        }

        // The fields of *entry*'s object outside its text, by name.
        static Dictionary<string, string> FieldTexts(XElement entry) => entry == null ? new Dictionary<string, string>()
            : TextSettings.Fields(entry).GroupBy(field => (string)field.Attribute("Name") ?? "", StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().ToString(SaveOptions.DisableFormatting), StringComparer.Ordinal);

        // The build fields *entry* sets that the pragma does not hold.
        static List<string> BuildFieldsOf(XElement entry) => entry == null ? new List<string>()
            : TextSettings.Properties(entry).Where(property => TextSettings.Key(property) == StPragma.BuildProperty).SelectMany(TextSettings.BuildFields).ToList();

        static bool SameXml(string left, string right) => ExportCommand.SameContent("settings.xml",
            System.Text.Encoding.UTF8.GetBytes(left), System.Text.Encoding.UTF8.GetBytes(right));
    }
}
