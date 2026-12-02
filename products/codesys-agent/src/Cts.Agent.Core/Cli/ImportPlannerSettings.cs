using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Cts.Agent;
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
            // object of its own.  A folder below a POU lies beside it as
            // Owner.Folder.xml too, and its name may be a member's
            // (Owner.Service.M_Toggle.xml beside the method M_Toggle): its
            // file holds a folder, which is never a text object's settings.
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
                var owner = new[] { key }.Concat(members).FirstOrDefault(candidate =>
                    new[] { _work.Parsed.Objects, _work.IdeObjects, _baseObjects }.Any(objects => At(objects, candidate) != null));
                if (owner == null) return null;
                var content = File.Exists(ViewFile(path)) ? File.ReadAllText(ViewFile(path)) : IdeText(path);
                return NativeEntryProblem(content) == null && string.Equals((NativeMetaValue(content, "TypeGuid") ?? "").Trim('{', '}'), ObjectKinds.FolderType, StringComparison.OrdinalIgnoreCase)
                    ? null : owner;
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
                // as one of its text does, also settings the IDE gave it after the last
                // sync.  Settings of an object the IDE made or deleted are sync's.
                if (item == null)
                {
                    var deletes = At(_baseObjects, owner) != null && _work.IdeByPath.ContainsKey(owner);
                    if (record.Category == "ide_changed" && !deletes) return null;
                    if (onDisk) return Refused(_call, _work.Data, record.Category + " " + path + ": the settings of " + owner
                        + ", which has no text in the folder; remove the file too, or put the text back");
                    if ((record.IdeChanged || record.Category == "ide_changed") && !force)
                        return Refused(_call, _work.Data, path + ": the IDE changed the settings of " + owner + ", whose text the disk deleted; cts import --force deletes the object");
                    _work.NativeGone.Add(record);
                    return null;
                }
                // Settings only the IDE changed: sync writes them to disk, import leaves them.
                if (record.Category == "ide_changed" && !force) return null;
                if (record.IdeChanged && record.Merged == null && !force)
                {
                    var take = Take(record);
                    if (take == "ide")
                    {
                        // The file is written from the object the IDE has there; one without a guid goes, as the IDE's deleted object's.
                        if (!record.HasGuid && _work.IdeByPath.TryGetValue(owner, out var held)) { record.Guid = held; record.HasGuid = true; }
                        _work.NativeIdeTaken.Add(record);
                        return null;
                    }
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
                // An object this import makes, or renames, has none of the IDE's settings here to check.
                var known = _work.IdeByPath.ContainsKey(owner);
                if (known)
                {
                    var ide = IdeText(path);
                    var problem = SettingsProblem(disk, ide.Length == 0 ? null : XElement.Parse(ide));
                    if (problem != null) return Refused(_call, _work.Data, record.Category + " " + path + ": " + problem);
                }
                if (record.Merged != null) _work.Merged.Add(record.Name);
                _work.SettingsWrites.Add(new SettingsWrite { Record = record, Key = item.Key, Clear = !onDisk, Checked = known });
                return null;
            }

            // A member the text puts into another folder below its POU, or out
            // of one, takes its settings file along, and a property its
            // accessors': the file beside the POU's under the IDE's folder
            // (Owner.Member.xml) becomes the one export writes under the text's
            // (Owner.Folder.Member.xml).
            void PlanSettingsMoves()
            {
                _work.SettingsMoves = new List<(string Guid, string From, string To)>();
                foreach (var write in _work.Writes.Where(write => IsStMember(write.Item.Kind) && !write.Item.IsAccessor))
                {
                    var ide = At(_work.IdeObjects, write.Item.Key);
                    if (ide == null || string.Equals(ide.Folder, write.Item.Folder, StringComparison.Ordinal)) continue;
                    var stem = Path.ChangeExtension(write.Item.File, null).Replace('\\', '/');
                    foreach (var member in _work.IdeObjects.Where(item => string.Equals(item.Key, ide.Key, StringComparison.OrdinalIgnoreCase)
                        || item.Key.StartsWith(ide.Key + "/", StringComparison.OrdinalIgnoreCase)))
                    {
                        var below = member.Path.Skip(ide.Path.Length - 1).ToList();
                        var from = ProjectModel.BesideOwner(stem, FolderNames(ide.Folder).Concat(below));
                        var to = ProjectModel.BesideOwner(stem, FolderNames(write.Item.Folder).Concat(below));
                        if (File.Exists(ViewFile(from)) && !File.Exists(ViewFile(to)) && _work.IdeByPath.TryGetValue(member.Key, out var guid))
                            _work.SettingsMoves.Add((guid, from, to));
                    }
                }
            }

            static IEnumerable<string> FolderNames(string folder) => folder.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);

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
