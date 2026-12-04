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
        // The planner's text lists, alarm groups and objects kept as XML.
        sealed partial class ImportPlanner
        {
            // Each changed text list (.csv): the rows to remove and insert, read against the IDE's fields;
            // one both sides changed carries their rows merged, or is a conflict --take settles.
            IDictionary<string, object> PlanTextLists()
            {
                _work.CsvPlans = new List<TextListPlan>();
                _work.CsvGone = new List<string>();
                _work.FieldReadBack = new List<IDictionary<string, object>>();
                // A list only the IDE changed goes to disk after the import; --force gives the IDE the file's rows.
                foreach (var record in _work.CsvRecords.Where(record => record.Category != "ide_changed" || Force && !ComparePlanner.IdeDeleted(record)))
                {
                    var path = record.Path;
                    // A new object's .csv goes to the IDE with its .xml (a text list's
                    // rows put back), a deleted one's with it.
                    var xml = Path.ChangeExtension(path, ".xml");
                    if ((record.Category == "added" || record.Category == "deleted") && _work.NativeRecords.Any(native => native.Category == record.Category
                            && string.Equals(native.Path, xml, StringComparison.OrdinalIgnoreCase)))
                    {
                        var header = record.Category == "added" ? Csv.Parse(File.ReadAllText(Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar)))).FirstOrDefault() : null;
                        if (record.Category == "added" && TextListRows.IsTextList(NativeMetaValue(File.ReadAllText(Path.Combine(_work.View, xml.Replace('/', Path.DirectorySeparatorChar))), "TypeGuid"))
                            && (header == null || !header.Contains("TextID")))
                            return Refused(_call, _work.Data, "added " + path + ": the csv has no TextID column");
                        if (record.Category == "deleted") _work.CsvGone.Add(path);
                        continue;
                    }
                    // A text list whose .xml is replaced too gets its rows with it, in the
                    // .xml's languages: the IDE's languages are about to change.
                    if (record.Category == "modified" && !record.IdeChanged && _work.NativeRecords.Any(native => native.Category == "modified" && !native.IdeChanged
                            && string.Equals(native.Path, xml, StringComparison.OrdinalIgnoreCase))
                        && TextListRows.IsTextList(NativeMetaValue(File.ReadAllText(Path.Combine(_work.View, xml.Replace('/', Path.DirectorySeparatorChar))), "TypeGuid")))
                        continue;
                    var changed = record.Category == "modified" || record.Category == "ide_changed";
                    var alarms = changed ? PlanAlarmGroup(record, path) : null;
                    if (alarms != null)
                    {
                        // Both sides' messages are not merged: the import is refused, a settling sync leaves the group.
                        if (record.IdeChanged && !_call.Options.Params.ContainsKey("force"))
                        {
                            if (_work.Settling) continue;
                            return Refused(_call, _work.Data, "changed in the IDE since the last sync: " + record.Name + " (cts import --force)");
                        }
                        if (alarms.Error != null) return Refused(_call, _work.Data, path + ": " + alarms.Error);
                        if (alarms.DiskLeaves.Count > 0) _work.CsvPlans.Add(alarms);
                        continue;
                    }
                    var key = Path.ChangeExtension(path, null).Replace('\\', '/');
                    if (!changed || !_work.IdeNodes.TryGetValue(key, out var node)
                        || !new[] { "textlist", "global_text_list" }.Contains(TypeKinds.All.Kind(node.Type), StringComparer.OrdinalIgnoreCase))
                        return Refused(_call, _work.Data, record.Category + " " + path + ": not a changed text list");
                    if (!File.Exists(Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar))))
                        return Refused(_call, _work.Data, "cannot read " + path);
                    if (record.IdeChanged && record.Merged == null && !_call.Options.Params.ContainsKey("force"))
                    {
                        record.Guid = node.Guid; record.HasGuid = true;
                        var take = Take(record);
                        if (take == null) { FileConflict(record); continue; }
                        if (take == "ide") { _work.NativeIdeTaken.Add(record); continue; }
                        // The disk's rows go in; the IDE's list is kept on refs/cts/overwritten first.
                        _work.ForceRecords.Add(record);
                    }
                    IDictionary<string, object> fieldsReply;
                    try { fieldsReply = _call.Call("objects.fields", new Dictionary<string, object> { { "guid", node.Guid } }); }
                    catch (CliFailure error) when (error.Declined)
                    {
                        _work.FieldReadBack.Add(new Dictionary<string, object> { { "guid", node.Guid }, { "name", record.Name }, { "path", path }, { "error", error.Message } });
                        continue;
                    }
                    var leaves = FlattenFields(fieldsReply.TryGetValue("fields", out var rawFields) ? rawFields : null);
                    var csvPlan = PlanTextList(record.Merged != null ? new System.Text.UTF8Encoding(false).GetString(record.Merged)
                        : File.ReadAllText(Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar))), leaves);
                    if (csvPlan.Error != null) return Refused(_call, _work.Data, csvPlan.Error);
                    csvPlan.Merged = record.Merged;
                    if (record.Merged != null) _work.Merged.Add(record.Name);
                    csvPlan.Guid = node.Guid;
                    csvPlan.Path = path;
                    csvPlan.Name = Convert.ToString(fieldsReply.ContainsKey("name") ? fieldsReply["name"] : record.Name);
                    if (csvPlan.Removes.Count == 0 && csvPlan.Inserts.Count == 0 && !csvPlan.DiskLeaves.Any(pair =>
                        pair.Value != null && !string.Equals(Convert.ToString(leaves.ContainsKey(pair.Key) ? leaves[pair.Key] : null), pair.Value, StringComparison.Ordinal)))
                        csvPlan.UnappliedError = "the csv differs outside the texts the agent carries";
                    _work.CsvPlans.Add(csvPlan);
                }
                return null;
            }

            // The messages a changed alarm group's .csv (its .xml beside it
            // names the group and its message list) carries; null for a csv of
            // another object.
            TextListPlan PlanAlarmGroup(CompareRecord record, string path)
            {
                var full = Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar));
                var xml = Path.ChangeExtension(full, ".xml");
                if (!File.Exists(xml) || !File.Exists(full)) return null;
                var group = XDocument.Parse(File.ReadAllText(xml).TrimStart('\uFEFF')).Root;
                var messages = ViewExport.AlarmMessagesGuid(group);
                if (messages == null || group.Descendants().All(element => (string)element.Attribute("Name") != "Alarms")) return null;
                var reply = _call.Call("objects.fields", new Dictionary<string, object> { { "guid", messages } });
                var plan = PlanAlarmMessages(File.ReadAllText(full), _work.IdeFiles != null && _work.IdeFiles.TryGetValue(path, out var ide) ? ide : null,
                    FlattenFields(reply.TryGetValue("fields", out var fields) ? fields : null));
                plan.Guid = messages;
                plan.Group = NativeMetaValue(File.ReadAllText(xml), "Guid");
                plan.Path = path;
                plan.Name = record.Name;
                plan.XmlPath = Directory.GetFiles(Path.GetDirectoryName(xml), "*.xml")
                    .Where(file => string.Equals(GuidKey(NativeMetaValue(File.ReadAllText(file), "Guid") ?? ""), messages, StringComparison.Ordinal))
                    .Select(file => ExportCommand.Relative(_work.View, file)).FirstOrDefault();
                return plan;
            }

            // Each native (.xml) record: delete, import, replace or refuse; one both sides changed in the same element is a conflict.
            IDictionary<string, object> PlanNatives()
            {
                _work.NativeDeletes = new List<CompareRecord>();
                _work.NativeGone = new List<CompareRecord>();
                _work.GoneMemberFolders = new List<MemberFolder>();
                _goneFolders = new List<CompareRecord>();
                _work.NativeImports = new List<CompareRecord>();
                _work.NativeReplaces = new List<CompareRecord>();
                _work.SettingsWrites = new List<SettingsWrite>();
                foreach (var record in _work.NativeRecords)
                {
                    var path = record.Path;
                    var fullPath = Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar));
                    if (_work.SettingsFiles.TryGetValue(path, out var owner))
                    {
                        var refusal = PlanSettings(record, owner);
                        if (refusal != null) return refusal;
                        continue;
                    }
                    if (!File.Exists(fullPath) && (record.Category == "ide_changed" || record.Category == "modified"))
                    {
                        var missingKey = NativeKey(path);
                        // The IDE's tree holds a folder below a POU by guid only: --force deletes it as one the disk deleted.
                        var memberFolder = MemberFolderNodes(record) != null;
                        if (!memberFolder)
                        {
                            if (!InIde(record, fullPath, ref missingKey, out var missingGuid)) { _work.NativeGone.Add(record); continue; }
                            if (!record.HasGuid) { record.Guid = missingGuid; record.HasGuid = true; }
                        }
                        if (_call.Options.Params.ContainsKey("force")) { (memberFolder ? _goneFolders : _work.NativeDeletes).Add(record); continue; }
                        // ide_changed without a file is an object the IDE added: import leaves it, sync writes it to disk.
                        // A modified one was deleted on disk and changed in the IDE: sync reports it with the conflicts below.
                        if (record.Category == "ide_changed" || _work.Syncing) continue;
                        return Refused(_call, _work.Data, path + ": deleted on disk, changed in the IDE; cts import --force deletes it, cts sync reports it as a conflict");
                    }
                    var key = NativeKey(path);
                    if (record.Category == "modified" || record.Category == "added")
                    {
                        var content = File.ReadAllText(fullPath);
                        var invalid = NativeEntryProblem(content);
                        if (invalid != null) return Refused(_call, _work.Data, path + ": " + invalid);
                    }
                    var found = InIde(record, fullPath, ref key, out var guid);
                    if (record.Category == "deleted")
                    {
                        if (!found)
                        {
                            _goneFolders.Add(record);
                            continue;
                        }
                        if (path.EndsWith(".cds-object.xml", StringComparison.OrdinalIgnoreCase))
                            return Refused(_call, _work.Data, "removed " + path + ": a container goes with the objects below it");
                        if (_work.IdeByPath.Keys.Any(candidate => candidate.StartsWith(key + "/", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(_work.IdeNodes[candidate].Type, "413e2a7d-adb1-4d2c-be29-6ae6e4fab820", StringComparison.OrdinalIgnoreCase)))
                            return Refused(_call, _work.Data, "removed " + path + ": objects below it in the IDE");
                        record.Guid = guid; record.HasGuid = true;
                        _work.NativeDeletes.Add(record);
                    }
                    else if (record.Category == "added")
                    {
                        if (found)
                        {
                            record.Guid = guid; record.HasGuid = true;
                            _work.NativeReplaces.Add(record);
                        }
                        else
                        {
                            var refusal = PlanNew(record, path, key);
                            if (refusal != null) return refusal;
                        }
                    }
                    else if (record.Category == "modified")
                    {
                        if (!found) return Refused(_call, _work.Data, path + ": not in the IDE");
                        record.Guid = guid; record.HasGuid = true;
                        _work.NativeReplaces.Add(record);
                        if (record.Merged != null) _work.Merged.Add(record.Name);
                    }
                    else if (record.Category == "ide_changed" && _work.HasBase && _call.Options.Params.ContainsKey("force"))
                    {
                        // --force: the file's object goes back into the IDE as the disk holds it, made again when the IDE deleted it.
                        if (!found)
                        {
                            var refusal = PlanNew(record, path, key);
                            if (refusal != null) return refusal;
                            continue;
                        }
                        record.Guid = guid; record.HasGuid = true;
                        if (File.Exists(Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar)))) _work.NativeReplaces.Add(record);
                        else _work.NativeDeletes.Add(record);
                    }
                }
                // --take: a disk side goes into the IDE as the other replaces do, after the IDE's
                // went on refs/cts/overwritten; an IDE side is written to its file.  The rest stays.
                if (!_call.Options.Params.ContainsKey("force"))
                    foreach (var record in _work.NativeReplaces.Where(record => record.IdeChanged && record.Merged == null).ToList())
                    {
                        var take = Take(record);
                        if (take == "disk") { _work.ForceRecords.Add(record); continue; }
                        _work.NativeReplaces.Remove(record);
                        if (take == "ide") _work.NativeIdeTaken.Add(record);
                        else FileConflict(record);
                    }
                // A member's file renamed for another folder (FB.Service.M_Cfc.xml to FB.M_Cfc.xml) holds the
                // object the new file replaces and moves: the old file only leaves the sync base.
                foreach (var gone in _work.NativeDeletes.Where(gone => gone.HasGuid && _work.NativeReplaces.Any(record => GuidKey(record.Guid) == GuidKey(gone.Guid))).ToList())
                {
                    _work.NativeDeletes.Remove(gone);
                    _work.NativeGone.Add(gone);
                }
                foreach (var record in _work.NativeReplaces) PlanFolderMove(record);
                return null;
            }

            // A member of a POU whose file lies in another folder below the POU
            // than the IDE's object (FB.Service.M_Cfc.xml for the one right below
            // FB): a replace leaves an object where it is, so it moves there.
            void PlanFolderMove(CompareRecord record)
            {
                var lineage = Lineage(_work.IdeTree, Convert.ToString(record.Guid).Trim().Trim('{', '}'));
                var at = lineage?.FindLastIndex(node => ProjectModel.HoldsMembers(node.TryGetValue("type", out var type) ? Convert.ToString(type) : null)) ?? -1;
                if (at < 0 || at == lineage.Count - 1 || !_work.IdePathByGuid.TryGetValue(GuidKey(Convert.ToString(lineage[at]["guid"])), out var owner)) return;
                var folders = lineage.Skip(at + 1).Take(lineage.Count - at - 2).ToList();
                if (!folders.All(IsFolderNode)) return;
                var inFolder = FolderOfMember(record.Path);
                var disk = inFolder != null && string.Equals(inFolder.Value.Folder.Owner, owner, StringComparison.OrdinalIgnoreCase) ? inFolder.Value.Folder.Folder : "";
                if (string.Equals(string.Join("/", folders.Select(node => Convert.ToString(node["name"]))), disk, StringComparison.OrdinalIgnoreCase)) return;
                record.ParentKey = owner;
                record.Folder = disk;
            }

            // A native file the IDE has no object for, made from the file below its folder.
            IDictionary<string, object> PlanNew(CompareRecord record, string path, string key)
            {
                var full = Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full)) return Refused(_call, _work.Data, path + ": deleted on disk, changed in the IDE; cts import --force deletes it, cts sync keeps the IDE's");
                var xml = File.ReadAllText(full);
                var name = NativeMetaValue(xml, "Name");
                if (!string.Equals(name, Path.GetFileName(key), StringComparison.OrdinalIgnoreCase))
                    return Refused(_call, _work.Data, "added " + path + ": its object is named '" + name + "', not as the file");
                var parent = NativeParentKey(key, xml);
                var inFolder = FolderOfMember(path);
                if (inFolder != null && string.Equals(inFolder.Value.Folder.Owner, parent, StringComparison.OrdinalIgnoreCase))
                {
                    record.ParentKey = parent;
                    record.Folder = inFolder.Value.Folder.Folder;
                }
                else if (parent.Length == 0) record.ParentGuid = "";
                else if (_work.IdeByPath.TryGetValue(parent, out var parentGuid)) record.ParentGuid = parentGuid;
                else if (NewContainerAt(parent) || OwnerFileOnDisk(path, parent) || At(_work.Parsed.Objects, parent) != null
                    || _work.FolderRecords.Any(container => container.Category == "added" && string.Equals(FolderKey(container.Path), parent, StringComparison.OrdinalIgnoreCase)))
                    record.ParentKey = parent;
                else return Refused(_call, _work.Data, "added " + path + ": none of its folders " + (Path.GetDirectoryName(path) ?? "").Replace('\\', '/') + " is in the IDE");
                record.Key = key;
                _work.NativeImports.Add(record);
                return null;
            }

            // Whether the disk holds, beside the file *path*, the file of the
            // object *parent* it is a member of (FB.P_Open.xml for
            // FB.P_Open.Get.xml, FB.Service.P_Open.xml for FB.Service.P_Open.Get.xml
            // in a folder below FB): one the import makes too, before its members.
            bool OwnerFileOnDisk(string path, string parent)
            {
                var stem = NativeStem(path);
                var dot = stem.LastIndexOf('.');
                if (dot <= stem.LastIndexOf('/') + 1) return false;
                var owner = stem.Substring(0, dot) + ".xml";
                return File.Exists(ViewFile(owner)) && string.Equals(NativeKey(owner), parent, StringComparison.OrdinalIgnoreCase);
            }

            // The IDE object a native file holds.  Same-named siblings share one
            // IDE path, their files told apart by a __<guid> suffix, so the
            // object is the one of the file's GUID (or the IDE's, for a file
            // gone) when the IDE has it at the file's place; else the one at
            // the file's path.
            bool InIde(CompareRecord record, string fullPath, ref string key, out string guid)
            {
                var own = File.Exists(fullPath) ? NativeMetaValue(File.ReadAllText(fullPath), "Guid") : IdeGuid(record);
                if (!string.IsNullOrWhiteSpace(own) && _work.IdePathByGuid.TryGetValue(GuidKey(own), out var idePath)
                    && (string.Equals(key, idePath, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, idePath + "__" + GuidKey(own).Substring(0, 8), StringComparison.OrdinalIgnoreCase)
                        || string.Equals(record.Path, MemberFileInFolder(own), StringComparison.OrdinalIgnoreCase)))
                {
                    key = idePath; guid = own.Trim();
                    return true;
                }
                return _work.IdeByPath.TryGetValue(key, out guid);
            }

            // The file of the IDE's member *guid* kept as XML in a folder below
            // its POU (FB_Valve.Service.M_Cfc.xml), whose IDE path has no
            // folder; null for any other object.
            string MemberFileInFolder(string guid)
            {
                var lineage = Lineage(_work.IdeTree, guid);
                var at = lineage?.FindLastIndex(node => ProjectModel.HoldsMembers(node.TryGetValue("type", out var type) ? Convert.ToString(type) : null)) ?? -1;
                if (at < 0 || at >= lineage.Count - 2 || !_work.IdePathByGuid.TryGetValue(GuidKey(Convert.ToString(lineage[at]["guid"])), out var ownerKey)) return null;
                var ownerFile = At(_work.IdeObjects, ownerKey)?.File;
                return ownerFile == null ? null
                    : ProjectModel.BesideOwner(Path.ChangeExtension(ownerFile, null).Replace('\\', '/'), lineage.Skip(at + 1).Select(node => Convert.ToString(node["name"])));
            }

            // The IDE path of the object a native file holds: a member of a POU
            // kept as XML lies beside it as Owner.Member.xml, the object
            // Owner/Member, which the IDE has or whose owner the IDE or the disk
            // (Owner.xml, a POU the import makes again) has; one in a folder
            // below the POU as Owner.Folder.Member.xml, the IDE's path without
            // the folder.  A file the disk deleted is found by the IDE's guid
            // (InIde), as it may have been a folder's.  A folder is
            // no member, and one below a POU is planned apart: a folder's file
            // here is of a folder in the file's directory, whatever its name
            // starts with.
            string NativeKey(string path)
            {
                if (path.EndsWith("/.cds-object.xml", StringComparison.OrdinalIgnoreCase)) return FolderKey(path);
                var key = Path.ChangeExtension(path, null).Replace('\\', '/');
                if (!File.Exists(ViewFile(path))) return DottedKey(key);
                if (FolderFileAt(path)) return key;
                var inFolder = FolderOfMember(path);
                if (inFolder != null) return inFolder.Value.Folder.Owner + "/" + inFolder.Value.Name.Replace('.', '/');
                return DottedKey(key);
            }

            // The IDE path of a member's file beside its owner's, dir/FB/M_Cfc for dir/FB.M_Cfc, when the IDE or the disk has the owner; else *key*.
            string DottedKey(string key)
            {
                var directory = ParentKey(key);
                var dotted = (directory.Length == 0 ? "" : directory + "/") + Path.GetFileName(key).Replace('.', '/');
                return _work.IdeByPath.ContainsKey(key) || dotted == key || !_work.IdeByPath.ContainsKey(dotted) && !_work.IdeByPath.ContainsKey(ParentKey(dotted))
                    && !OwnerStems(key).Any(owner => NativePouFile(owner + ".xml")) ? key : dotted;
            }
        }
    }
}
