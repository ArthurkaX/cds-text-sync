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
        // The settings of text objects: the properties their .xml holds, set
        // on the object once its text is in (and once it is made again).
        sealed partial class ImportApply
        {
            List<SettingsWrite> _settingsLanded;
            List<string> _updatedSettings;

            // Each planned settings file: the properties that differ from the
            // IDE's object go to it as the file has them (`objects.setproperties`),
            // the ones a removed file held leave it.  The build property goes
            // only for a field the pragma cannot say, with the pragma's fields
            // as the text set them.  Read back after.
            internal void ApplySettings()
            {
                _settingsLanded = new List<SettingsWrite>();
                _updatedSettings = new List<string>();
                var disks = new Dictionary<SettingsWrite, XElement>();
                foreach (var write in _work.SettingsWrites)
                {
                    write.Guid = (_work.Created.TryGetValue(write.Key, out var made) ? made : _work.IdeByPath.TryGetValue(write.Key, out var held) ? held : null)?.Trim().Trim('{', '}');
                    if (write.Guid == null)
                    {
                        _nativeApplyMisses.Add(SettingsMiss(write, "", "its object " + write.Key + " was not made"));
                        continue;
                    }
                    var full = Path.Combine(_work.View, write.Record.Path.Replace('/', Path.DirectorySeparatorChar));
                    // Both sides' edits, merged: the file gets them first, unless it changed meanwhile.
                    if (write.Record.Merged != null && !_work.Stamps.Write(full, write.Record.Merged)) continue;
                    disks[write] = write.Clear ? null : XDocument.Parse(File.ReadAllText(full).TrimStart('﻿'), LoadOptions.PreserveWhitespace).Root;
                }
                if (disks.Count == 0) return;
                var current = SettingsObjects(disks.Keys);
                if (current == null) return;
                var sent = new List<SettingsWrite>();
                foreach (var pair in disks)
                {
                    var write = pair.Key;
                    if (!current.TryGetValue(write.Guid, out var ide))
                    {
                        _nativeApplyMisses.Add(SettingsMiss(write, write.Guid, "the IDE has no object " + write.Guid));
                        continue;
                    }
                    var disk = pair.Value == null ? null : new XElement(pair.Value);
                    TakePragmaBuild(disk, ide);
                    var changes = SettingsChanges(disk, ide);
                    if (changes.Count > 0)
                    {
                        var parameters = new Dictionary<string, object> { { "guid", write.Guid }, { "properties", changes } };
                        var properties = TextSettings.Child(TextSettings.Child(disk, "MetaObject"), "Properties");
                        if (properties != null) parameters["xml"] = SettingsEntry(disk, ide, properties);
                        try { _call.Call("objects.setproperties", parameters); }
                        catch (CliFailure error) when (error.Declined)
                        {
                            _nativeApplyMisses.Add(SettingsMiss(write, write.Guid, error.Message));
                            continue;
                        }
                        sent.Add(write);
                    }
                    _settingsLanded.Add(write);
                }
                // What the IDE holds now: each property as the file has it, and an
                // object made or renamed, which the plan could not check, has the
                // fields of the file's object too.
                var after = SettingsObjects(_settingsLanded);
                if (after == null) { _settingsLanded.Clear(); return; }
                foreach (var write in _settingsLanded.ToList())
                {
                    var disk = disks[write] == null ? null : new XElement(disks[write]);
                    var problem = !after.TryGetValue(write.Guid, out var now) ? "the IDE has no object " + write.Guid
                        : write.Checked ? null : SettingsProblem(disk, now);
                    if (problem == null && now != null)
                    {
                        TakePragmaBuild(disk, now);
                        var left = SettingsChanges(disk, now);
                        if (left.Count > 0) problem = "the IDE did not take the properties " + string.Join(", ", left) + ReplacedRights(disk, now, left);
                    }
                    if (problem == null)
                    {
                        if (sent.Contains(write)) _updatedSettings.Add(write.Record.Name);
                        continue;
                    }
                    _settingsLanded.Remove(write);
                    _nativeApplyMisses.Add(SettingsMiss(write, write.Guid, problem));
                }
            }

            // The IDE's entries of *writes*' objects by guid; null when the IDE
            // declined, each write then a miss.
            Dictionary<string, XElement> SettingsObjects(ICollection<SettingsWrite> writes)
            {
                if (writes.Count == 0) return new Dictionary<string, XElement>();
                List<IDictionary<string, object>> exported;
                try { exported = ExportedObjects(_call, writes.Select(write => write.Guid).Distinct(StringComparer.OrdinalIgnoreCase).ToList()); }
                catch (CliFailure error) when (error.Declined)
                {
                    foreach (var write in writes) _nativeApplyMisses.Add(SettingsMiss(write, write.Guid, error.Message));
                    return null;
                }
                return exported.Where(item => item.ContainsKey("meta") && item.ContainsKey("object"))
                    .GroupBy(item => Convert.ToString(item["guid"]).Trim('{', '}'), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => new XElement("Single",
                        XElement.Parse(Convert.ToString(group.First()["meta"]).Trim().TrimStart('﻿'), LoadOptions.PreserveWhitespace),
                        XElement.Parse(Convert.ToString(group.First()["object"]).Trim().TrimStart('﻿'), LoadOptions.PreserveWhitespace)),
                        StringComparer.OrdinalIgnoreCase);
            }

            static IDictionary<string, object> SettingsMiss(SettingsWrite write, string guid, string error) => new Dictionary<string, object>
                { { "guid", guid }, { "name", write.Record.Name }, { "path", write.Record.Path }, { "error", error } };
        }

        // The properties (type guids) *disk*'s settings (null for none) hold
        // otherwise than the IDE's object *ide*: all but the folder placement,
        // which the pragma and the folders say, and the build property only
        // when the file sets a field of it the pragma cannot say.
        static List<string> SettingsChanges(XElement disk, XElement ide)
        {
            var mine = SettingsProperties(disk);
            var held = SettingsProperties(ide);
            return mine.Keys.Union(held.Keys, StringComparer.Ordinal)
                .Where(key => key != ObjectKinds.FolderPlacementProperty
                    && (key != StPragma.BuildProperty || mine.ContainsKey(key) && TextSettings.BuildFields(mine[key]).Count > 0)
                    && (!mine.ContainsKey(key) || !held.ContainsKey(key)
                        || !SameXml(mine[key].ToString(SaveOptions.DisableFormatting), held[key].ToString(SaveOptions.DisableFormatting))))
                .OrderBy(key => key, StringComparer.Ordinal).ToList();
        }

        // Why the IDE holds the properties *left* otherwise than the file
        // *disk*: it gave a verb of the access rights another right id.  Each
        // object kind has ids of its own (a GVL's Modify is not a method's),
        // and rights copied from another kind's file go in under this kind's.
        // "" for none.
        static string ReplacedRights(XElement disk, XElement ide, ICollection<string> left)
        {
            var mine = SettingsProperties(disk);
            var held = SettingsProperties(ide);
            var replaced = left.Where(key => mine.ContainsKey(key) && held.ContainsKey(key)).SelectMany(key =>
            {
                var ids = RightIds(held[key]);
                return RightIds(mine[key]).Where(pair => ids.TryGetValue(pair.Key, out var id) && !string.Equals(id, pair.Value, StringComparison.OrdinalIgnoreCase))
                    .Select(pair => pair.Key + " " + pair.Value + " as " + ids[pair.Key]);
            }).ToList();
            return replaced.Count == 0 ? "" : ": it took the access rights under its own right ids, " + string.Join(", ", replaced)
                + "; a right's id is per object kind, so rights copied from another kind's settings file name ids this object lacks: put the IDE's ids in the file in place of those";
        }

        // The right id an access rights property gives each verb (Modify, View, ...).
        static Dictionary<string, string> RightIds(XElement property) =>
            property.Descendants().Where(element => element.Name.LocalName == "Dictionary2" && (string)element.Attribute("Name") == "VerbToPermissionId")
                .SelectMany(verbs => verbs.Elements()).Select(entry => entry.Elements().Select(part => part.Value.Trim()).ToList()).Where(parts => parts.Count == 2)
                .GroupBy(parts => parts[0], StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First()[1], StringComparer.Ordinal);

        static Dictionary<string, XElement> SettingsProperties(XElement entry) =>
            (TextSettings.Child(TextSettings.Child(entry, "MetaObject"), "Properties")?.Elements() ?? Enumerable.Empty<XElement>())
                .Where(property => TextSettings.Key(property).Length > 0)
                .GroupBy(TextSettings.Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        // The build fields the pragma holds stay as the text set them: the
        // file's build property takes the IDE's values of those, its default
        // where the IDE has none (the text said none), and one the file lacks
        // goes in, as the IDE reads the whole property from the file.  A value
        // of the IDE's the pragma cannot say (a define with a quote) the text
        // never set: the file's value of that field stands.
        static void TakePragmaBuild(XElement disk, XElement ide)
        {
            if (disk == null) return;
            SettingsProperties(disk).TryGetValue(StPragma.BuildProperty, out var mine);
            SettingsProperties(ide).TryGetValue(StPragma.BuildProperty, out var held);
            var value = mine?.Elements().FirstOrDefault(element => element.Name.LocalName == "Value");
            if (value == null) return;
            var heldValue = held?.Elements().FirstOrDefault(element => element.Name.LocalName == "Value");
            foreach (var setting in StPragma.Settings.Where(setting => setting.Prop == "BuildProperty"))
            {
                var field = BuildField(value, setting.Name);
                var same = BuildField(heldValue, setting.Name);
                if (field == null && same != null) (value.Elements().FirstOrDefault() ?? value).Add(new XElement(same));
                else if (field != null && TextSettings.InPragma("BuildProperty", field) && (same == null || TextSettings.InPragma("BuildProperty", same)))
                    field.Value = same?.Value ?? setting.Default;
            }
        }

        static XElement BuildField(XElement value, string name) =>
            value?.Descendants().FirstOrDefault(element => !element.HasElements && (string)element.Attribute("Name") == name);

        // The entry `objects.setproperties` reads the properties from: the
        // IDE's object as it is, its MetaObject holding the file's *properties*.
        static string SettingsEntry(XElement disk, XElement ide, XElement properties)
        {
            var meta = new XElement(TextSettings.Child(ide, "MetaObject"));
            var held = TextSettings.Child(meta, "Properties");
            if (held != null) held.ReplaceWith(new XElement(properties));
            else meta.Add(new XElement(properties));
            return new XElement(disk.Name, disk.Attributes(), meta, new XElement(TextSettings.Child(ide, "Object"))).ToString(SaveOptions.DisableFormatting);
        }
    }
}
