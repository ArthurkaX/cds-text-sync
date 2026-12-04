using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Cts.Agent;
using Cts.Sync;

namespace Cts.Cli
{
    // Import shares compare's single B/D/I snapshot and its object records.
    // Structural writes follow the shared planner's object records and tree view.
    internal static partial class ImportCommand
    {
        internal static Answer Build(IDictionary<string, object> data)
        {
            if (data.ContainsKey("summary"))
            {
                var summary = data["summary"] as IDictionary<string, object>;
                // A rename or move is a deleted and an added file that are one object: shown once, as itself.
                var renames = Items(data.TryGetValue("renames", out var rawRenames) ? rawRenames : null);
                var renamedFiles = new HashSet<string>(renames.SelectMany(rename => new[] { Convert.ToString(rename["from"]), Convert.ToString(rename["to"]) }), StringComparer.OrdinalIgnoreCase);
                var renamedObjects = renames.Sum(rename => JsonMap.Int(rename, "objects"));
                var answer = new Answer().Add("modified", JsonMap.Int(summary, "modified")).Add("added", JsonMap.Int(summary, "added") - renamedObjects)
                    .Add("deleted", JsonMap.Int(summary, "deleted") - renamedObjects).Add("not_importable", JsonMap.Int(summary, "not_importable"))
                    .Add("ide_changed", JsonMap.Int(summary, "ide_changed"));
                // Changed on disk and in the IDE, which compare counts too and the modified rows say.
                if (JsonMap.Int(summary, "both") > 0) answer.Add("both", JsonMap.Int(summary, "both"));
                if (renames.Count > 0) answer.Add("renamed", renames.Count);
                var conflicts = Items(data.TryGetValue("conflicts", out var rawConflicts) ? rawConflicts : null);
                if (conflicts.Count > 0) answer.Add("conflicts", conflicts.Count);
                if (data.ContainsKey("refused")) answer.Detail("would be refused: " + data["refused"]).Failed().WithExitCode(1);
                foreach (var conflict in conflicts) answer.Detail("conflict " + conflict["name"] + " " + conflict["path"] + ": changed in the IDE and on disk, the same lines");
                foreach (var name in Values(data, "merges")) answer.Detail("merges " + Name(name) + ": changed in the IDE and on disk, apart; the import merges them");
                foreach (var name in Values(data, "ide_older")) answer.Detail("ide-older " + Name(name) + ": changed on disk, and the IDE holds an older version of it (a project file saved before the last import); "
                    + "the import leaves it as it is on both sides: cts import --take " + Name(name) + "=disk or --force gives the IDE the folder's text");
                if (conflicts.Count > 0) answer.Detail(data["conflict_next"]);
                var objects = data["objects"] as IDictionary<string, object>;
                List<IDictionary<string, object>> Rows(string category) => objects != null && objects.TryGetValue(category, out var raw)
                    ? Items(raw).Where(row => !renamedFiles.Contains(Convert.ToString(row["path"]))).ToList() : new List<IDictionary<string, object>>();
                foreach (var category in new[] { "modified", "added", "deleted", "not_importable", "ide_changed" })
                    foreach (var item in Rows(category))
                        answer.Detail(category == "ide_changed" ? ComparePlanner.IdeChangedLine(item) : category + " " + item["name"] + " " + item["path"] + ComparePlanner.ChangedInIdeToo(category, item));
                foreach (var rename in renames) answer.Detail("renamed " + rename["from"] + " -> " + rename["to"] + ": the object keeps its GUID");
                foreach (var name in Values(data, "would_delete")) answer.Detail("would delete " + name + " in the IDE");
                // What the import makes and, under --force, deletes, which no row
                // above names already: each row names one object of the list.
                var deletedRows = Rows("deleted");
                foreach (var name in Values(data, "deleted_objects"))
                    if (!Consumed(deletedRows, row => string.Equals(Convert.ToString(row["name"]), Convert.ToString(name), StringComparison.Ordinal)))
                        answer.Detail("would delete " + name + " in the IDE");
                var addedRows = Rows("added");
                foreach (var made in Items(data.TryGetValue("created_objects", out var rawMade) ? rawMade : null))
                    if (!Consumed(addedRows, row => Names(row, made))) answer.Detail("would create " + made["name"] + " " + made["path"]);
                foreach (var path in Values(data, "overwritten_ide_changes")) answer.Detail("would overwrite the IDE's change of " + path);
                foreach (var move in Items(data.TryGetValue("moved_settings", out var rawMoves) ? rawMoves : null))
                    answer.Detail("would move " + move["from"] + " -> " + move["to"] + ": the settings follow their object to the folder its Folder pragma names");
                if (objects != null && objects.TryGetValue("ide_changed", out var changed) && Items(changed) is var ideRows && ideRows.Any())
                    answer.Detail(ComparePlanner.IdeChangedNext(ideRows));
                return answer;
            }
            var createdText = Values(data, "created_text_objects");
            var updatedText = Values(data, "updated_text_objects");
            var createdNative = Values(data, "created_native_objects");
            var updatedNative = Values(data, "updated_native_objects");
            var updatedFields = Values(data, "updated_field_objects");
            var updatedSettings = Values(data, "updated_settings");
            var deleted = Values(data, "deleted_objects");
            var created = Values(data, "created_objects");
            var output = new Answer().Add("text", updatedText.Count + createdText.Count + updatedFields.Count + updatedSettings.Count)
                .Add("native", createdNative.Count + updatedNative.Count);
            if (created.Count > 0) output.Add("created", created.Count);
            if (deleted.Count > 0) output.Add("deleted", deleted.Count);
            var renamed = Values(data, "renamed_objects");
            if (renamed.Count > 0) output.Add("renamed", renamed.Count);
            foreach (var key in new[] { "merged", "to_disk", "overwritten_ide_changes", "changed_meanwhile" })
                if (Values(data, key).Count > 0) output.Add(key == "overwritten_ide_changes" ? "overwritten" : key, Values(data, key).Count);
            var ideKept = Items(data.TryGetValue("ide_changed", out var rawKept) ? rawKept : null);
            if (ideKept.Count > 0) output.Add("ide_changed", ideKept.Count);
            var ideLeft = Items(data.TryGetValue("ide_left", out var rawLeft) ? rawLeft : null);
            var ideOlder = Values(data, "ide_older");
            if (ideOlder.Count > 0) output.Add("ide_older", ideOlder.Count);
            if (data.TryGetValue("timings", out var timings) && timings is IDictionary<string, object> times && times.TryGetValue("total_s", out var seconds)) output.Add("s", seconds);
            output.Add("saved", data.ContainsKey("saved") && Equals(data["saved"], true));
            // First, as the line cannot say it: why the run is partial, and the way on.
            if (ideLeft.Count > 0) { output.Detail(IdeLeftLine(ideLeft, ideOlder)); output.Detail(IdeLeftNext(ideLeft, ideOlder)); }
            // A sync names the side each change came from.
            var syncing = Equals(data.ContainsKey("syncing") ? data["syncing"] : null, true);
            foreach (var key in new[] { "created_text_objects", "updated_text_objects", "created_native_objects", "updated_field_objects", "updated_settings", "updated_native_objects", "deleted_objects", "renamed_objects" })
                foreach (var item in Values(data, key)) output.Detail((syncing ? "disk -> IDE " : "") + Label(key) + " " + Name(item));
            foreach (var key in new[] { "unapplied_objects", "conflicts", "overwritten_ide_changes", "merged", "to_disk", "ide_removed", "ide_new_members" })
                foreach (var item in Values(data, key))
                    output.Detail(Tag(key, syncing) + " " + Name(item)
                        + (key == "conflicts" && item is IDictionary<string, object> conflict && conflict.ContainsKey("path") ? " " + conflict["path"] : "")
                        + (key == "unapplied_objects" && item is IDictionary<string, object> miss ? ": " + UnappliedCause(miss) : ""));
            foreach (var library in Items(data.ContainsKey("libraries_not_loaded") ? data["libraries_not_loaded"] : null))
                output.Detail("library not loaded " + library["name"] + ": " + library["error"] + " (" + library["hint"] + ")");
            foreach (var item in ideKept) output.Detail(ComparePlanner.IdeChangedLine(item));
            if (ideKept.Count > 0 && ideLeft.Count == 0) output.Detail(ComparePlanner.IdeChangedNext(ideKept));
            foreach (var path in Values(data, "changed_meanwhile")) output.Detail(ChangedMeanwhile(path));
            if (data.TryGetValue("partial_reason", out var partialReason)) output.Detail(partialReason);
            if (data.TryGetValue("save_dialog", out var saveDialog)) output.Detail("not saved yet: " + saveDialog + "; the save finishes once it is answered (cts dialog answer)");
            else if (data.TryGetValue("save_error", out var saveError)) output.Detail("not saved: " + saveError + "; cts save saves it");
            if (Equals(data.ContainsKey("partial") ? data["partial"] : null, true)) output.Partial().WithExitCode(2);
            return output;
        }

        // Takes the first of *rows* that *names* the object out of them; false for none.
        static bool Consumed(List<IDictionary<string, object>> rows, Func<IDictionary<string, object>, bool> names)
        {
            var row = rows.FirstOrDefault(names);
            return row != null && rows.Remove(row);
        }

        // Whether the compare row *row* names the object the import makes as
        // *made*: its file, the folder's file for a folder (Name/.cds-object.xml,
        // Name.xml), and for a text file, which holds several objects, its name.
        static bool Names(IDictionary<string, object> row, IDictionary<string, object> made)
        {
            var path = Convert.ToString(row["path"]);
            var file = Convert.ToString(made["path"]);
            if (path.EndsWith(".st", StringComparison.OrdinalIgnoreCase))
                return string.Equals(path, file, StringComparison.OrdinalIgnoreCase) && string.Equals(Convert.ToString(row["name"]), Convert.ToString(made["name"]), StringComparison.Ordinal);
            return new[] { file, file + "/.cds-object.xml", file + ".xml" }.Any(candidate => string.Equals(path, candidate, StringComparison.OrdinalIgnoreCase));
        }

        // Why the IDE did not take *miss*: the agent's error, else the parts it read back otherwise.
        static string UnappliedCause(IDictionary<string, object> miss) => miss.TryGetValue("error", out var error)
            ? Convert.ToString(error)
            : "the IDE read back another " + string.Join(" and ", Values(miss, "parts")) + " than the import wrote";

        // Objects the IDE changed or deleted since the last sync, which the import
        // left so: their IDE text an earlier sync recorded (*older*) for each that
        // has text, the IDE went back in time; else it holds edits of its own.
        static bool WentBack(ICollection<IDictionary<string, object>> left, ICollection<object> older) =>
            older.Count > 0 && older.Count == left.Where(item => !Equals(JsonMap.Value(item, "ide_deleted"), true))
                .Select(item => Convert.ToString(item["name"])).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        static string IdeLeftLine(ICollection<IDictionary<string, object>> left, ICollection<object> older)
        {
            var deleted = left.Count(item => Equals(JsonMap.Value(item, "ide_deleted"), true));
            var names = string.Join(", ", left.Take(5).Select(item => item["name"])) + (left.Count > 5 ? " and " + (left.Count - 5) + " more" : "");
            if (WentBack(left, older))
                return "the IDE holds an older version of " + older.Count + " object(s)" + (deleted > 0 ? " and lacks " + deleted + " the folder has" : "")
                    + ", as after reopening a project file saved before the last import; the import left them so and the IDE does not hold the folder's code: " + names;
            return "the IDE changed " + left.Count + " object(s) since the last sync" + (deleted > 0 ? " (" + deleted + " deleted)" : "")
                + " and the import left them as the IDE has them, so the IDE does not hold the folder's code: " + names
                + (older.Count > 0 ? "; " + older.Count + " of them hold an older version, as after reopening a project file saved before the last import" : "");
        }

        static string IdeLeftNext(ICollection<IDictionary<string, object>> left, ICollection<object> older) => WentBack(left, older)
            ? "Next: cts import --force gives the IDE the folder's text (the IDE's goes on refs/cts/overwritten first); cts compare lists the objects"
            : left.All(item => Equals(JsonMap.Value(item, "ide_deleted"), true))
            ? "Next: cts import --force creates them again from the files; if the deletes are right, cts sync removes their files (git keeps them); cts compare lists them"
            : "Next: cts compare shows them (cts read-object NAME --body one's IDE text); if the folder is right, cts import --force gives the IDE its text (the IDE's goes on refs/cts/overwritten first); if the IDE's edits are right, cts sync writes them into the files";

        internal static string ChangedMeanwhile(object path) =>
            "changed-meanwhile " + path + ": changed on disk while cts ran, so cts left that change on disk and out of the sync base; the next cts compare shows it";
        static List<object> Values(IDictionary<string, object> values, string key) => values != null && values.TryGetValue(key, out var value) && value is System.Collections.IEnumerable items && !(value is string) ? items.Cast<object>().ToList() : new List<object>();
        static string Name(object value) => value is IDictionary<string, object> item ? Convert.ToString(item.ContainsKey("name") ? item["name"] : item.ContainsKey("view_path") ? item["view_path"] : item.ContainsKey("guid") ? item["guid"] : "?") : Convert.ToString(value);
        static string Tag(string key, bool syncing) => key == "unapplied_objects" ? "unapplied" : key == "overwritten_ide_changes" ? "overwrote-ide" : key == "conflicts" ? "conflict"
            : key == "ide_removed" ? (syncing ? "IDE -> disk removed" : "ide-removed") : key == "ide_new_members" ? (syncing ? "IDE -> disk new-member" : "ide-new")
            : key == "to_disk" ? (syncing ? "IDE -> disk" : "to-disk") : key;
        static string Label(string key) => key == "created_text_objects" ? "created" : key == "updated_text_objects" || key == "updated_field_objects" ? "updated" : key == "created_native_objects" ? "created-native" : key == "updated_native_objects" ? "updated-native" : key == "renamed_objects" ? "renamed" : key == "updated_settings" ? "updated-settings" : "deleted";

        static bool IsFolderRecord(CompareRecord record) => record.Path.EndsWith("/.cds-object.xml", StringComparison.OrdinalIgnoreCase)
            && (record.Category == "added" || record.Category == "deleted" || record.Category == "ide_changed");
        // The description a device's file or MetaObject names, "type|id|version";
        // "" for any other object.
        static string DeviceDescription(string xml)
        {
            var identification = XDocument.Parse(xml.TrimStart('\uFEFF')).Descendants()
                .FirstOrDefault(element => (string)element.Attribute("Name") == "DeviceIdentification");
            if (identification == null) return "";
            return string.Join("|", new[] { "Type", "Id", "Version" }.Select(name =>
                identification.Elements().FirstOrDefault(element => (string)element.Attribute("Name") == name)?.Value.Trim() ?? ""));
        }

        static string FolderKey(string containerPath) => (Path.GetDirectoryName(containerPath) ?? "").Replace('\\', '/');
        // An objects.create below the object *parentGuid*; "" is the project
        // root, where an object of the view's top (a shared POU) goes.
        static Dictionary<string, object> Below(string parentGuid, Dictionary<string, object> parameters)
        {
            if (parentGuid.Length == 0) parameters["root"] = true;
            else parameters["parent_guid"] = parentGuid;
            return parameters;
        }

        static string ParentKey(string key) => (Path.GetDirectoryName(key) ?? "").Replace('\\', '/');

        // The view key a new native object *key* goes below; "" is the project
        // root, which the view's top stands for, and POUs/ too for the kinds
        // export writes there (a Library Manager, Project Settings).
        static string NativeParentKey(string key, string xml)
        {
            var parent = ParentKey(key);
            return parent.Equals("POUs", StringComparison.OrdinalIgnoreCase) && SnapshotReader.UnderPous(NativeMetaValue(xml, "TypeGuid")) ? "" : parent;
        }

        static IEnumerable<string> EmptiedFolders(string view, IEnumerable<CompareRecord> deleted, IDictionary<string, TreeObject> ideNodes)
        {
            var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deletedKeys = deleted.Select(record => record.ObjectPath
                ?? Path.Combine(Path.GetDirectoryName(record.Path) ?? "", record.Name).Replace('\\', '/')).ToList();
            foreach (var record in deleted)
            {
                var directory = Path.GetDirectoryName(record.Path);
                while (!string.IsNullOrEmpty(directory))
                {
                    var key = directory.Replace('\\', '/');
                    var full = Path.Combine(view, directory.Replace('/', Path.DirectorySeparatorChar));
                    var descendants = ideNodes.Where(pair => pair.Key.StartsWith(key + "/", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(pair.Value.Type, ObjectKinds.FolderType, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Key).ToList();
                    var allObjectsDeleted = descendants.Count > 0 && descendants.All(objectKey => deletedKeys.Any(deletedKey =>
                        objectKey.Equals(deletedKey, StringComparison.OrdinalIgnoreCase)
                        || objectKey.StartsWith(deletedKey.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase)));
                    // A directory holding no file but folders' own is gone for git (a move leaves it empty on Windows).
                    // A folder whose Name.xml is on disk stays: the disk has it empty.
                    if (allObjectsDeleted && ideNodes.TryGetValue(key, out var folder) && string.Equals(folder.Type, ObjectKinds.FolderType, StringComparison.OrdinalIgnoreCase)
                        && !File.Exists(full + ".xml")
                        && (!Directory.Exists(full)
                            || !Directory.GetFiles(full, "*", SearchOption.AllDirectories).Any(file => !Path.GetFileName(file).Equals(".cds-object.xml", StringComparison.OrdinalIgnoreCase))))
                        candidates.Add(key);
                    directory = Path.GetDirectoryName(directory);
                }
            }
            return candidates;
        }

        static ComparePlan Plan(CliCall call) => ComparePlanner.TypedPlan(call);

        internal sealed class AddedText
        {
            internal CompareRecord Record;
            internal StViewObject Item;
        }

        internal sealed class TextWrite
        {
            internal string Guid;
            internal StViewObject Item;
        }

        // A folder below a POU whose file the disk has, Owner.Outer.Inner.xml
        // (*Path*): made below the POU *Owner* (its key) with the members,
        // *Folder* its path below the POU ("Outer/Inner"); or one whose file
        // the disk deleted, the IDE's *Guid*.
        internal sealed class MemberFolder
        {
            internal string Owner, Folder, Path, Guid;
        }

        internal sealed class RenameText
        {
            internal string Guid;
            internal StViewObject Item;
            internal CompareRecord DeletedRecord;
            internal string ParentGuid;		// The folder it moves into, "" for the project root; null when it stays in its own
            internal bool WithParent;		// A member that moves with its renamed owner: only its text is written
        }

        internal sealed class MergeFileEdit
        {
            internal string Guid;
            internal StViewObject Original;
            internal StViewObject Merged;
        }

        static void Apply(CliCall call, IList<CompareRecord> deleted,
            IEnumerable<string> forcedDeletes, IList<RenameText> renames,
            IList<TextWrite> writes)
        {
            foreach (var record in deleted)
            {
                call.Call("objects.delete", new Dictionary<string, object> { { "guid", record.Guid } });
            }
            foreach (var guid in forcedDeletes.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                call.Call("objects.delete", new Dictionary<string, object> { { "guid", guid } });
            }
            foreach (var rename in renames)
            {
                if (rename.WithParent) { writes.Add(new TextWrite { Guid = rename.Guid, Item = rename.Item }); continue; }
                if (rename.ParentGuid != null)
                    call.Call("objects.move", Below(rename.ParentGuid, new Dictionary<string, object> { { "guid", rename.Guid } }));
                if (!string.Equals(rename.DeletedRecord.Name, rename.Item.Path.Last(), StringComparison.Ordinal))
                    call.Call("objects.rename", new Dictionary<string, object> { { "guid", rename.Guid }, { "name", rename.Item.Path.Last() } });
                writes.Add(new TextWrite { Guid = rename.Guid, Item = rename.Item });
            }
        }

        static string CarryBase(string folder, string view, IList<string> carriedFiles, bool whole, ViewStamps stamps)
        {
            string baseName = null;
            if (carriedFiles.Count > 0 || whole)
            {
                var gitDir = GitRepository.Run(folder, "rev-parse --absolute-git-dir").Trim();
                var current = GitRun.In(folder, "rev-parse -q --verify refs/cts/base^{commit}");
                var viewRelative = ExportCommand.Relative(folder, view);
                var carried = new HashSet<string>(carriedFiles.Select(path => viewRelative == "." ? path : viewRelative.TrimEnd('/') + "/" + path), StringComparer.OrdinalIgnoreCase);
                // Every file the import did not carry keeps its base entry, a new one
                // the IDE did not take too: the base takes nothing else from the disk.
                var tracked = !whole && current.ExitCode == 0
                    ? GitRepository.Run(folder, "ls-tree -r --name-only " + current.Output.Trim()).Split('\n').Select(path => path.Trim()).Where(path => path.Length > 0)
                        .Concat(Directory.Exists(view) ? Directory.EnumerateFiles(view, "*", SearchOption.AllDirectories)
                            .Select(path => (viewRelative == "." ? "" : viewRelative.TrimEnd('/') + "/") + path.Substring(view.TrimEnd(Path.DirectorySeparatorChar).Length + 1).Replace(Path.DirectorySeparatorChar, '/')) : Enumerable.Empty<string>())
                    : Enumerable.Empty<string>();
                baseName = SyncBase.Record(folder, viewRelative, tracked.Where(path => !carried.Contains(path)).Distinct(StringComparer.Ordinal).ToList(), stamps, carried);
                var stampPath = Path.Combine(gitDir, "cts", "ide-stamp.json");
                if (File.Exists(stampPath)) File.Delete(stampPath);
            }
            return baseName;
        }

        static IDictionary<string, object> BuildPayload(CliCall call, IDictionary<string, object> data,
            IList<AddedText> addedItems, IList<(string Name, string Path)> createdAccessors,
            IList<string> createdFolders, IList<string> updated,
            IList<StViewObject> forcedCreateItems, IList<string> forcedCreated, IList<RenameText> renames,
            IList<string> settings, IList<IDictionary<string, object>> readBack, IList<CompareRecord> forceRecords,
            string baseName)
        {
            var output = new Dictionary<string, object>
            {
                { "created_text_objects", addedItems.Select(pair => pair.Record.Name).Concat(createdAccessors.Select(accessor => accessor.Name)).Concat(forcedCreated).ToList() }, { "created_native_objects", createdFolders.Select(Path.GetFileName).ToList() },
                { "updated_text_objects", updated },
                { "updated_field_objects", new List<string>() }, { "updated_native_objects", new List<string>() },
                { "created_objects", addedItems.Select(pair => Made(pair.Record.Name, pair.Record.Path))
                    .Concat(forcedCreateItems.Select(item => Made(item.Path.Last(), item.File)))
                    .Concat(createdAccessors.Select(accessor => Made(accessor.Name, accessor.Path)))
                    .Concat(createdFolders.Select(key => Made(Path.GetFileName(key), key))).ToList() },
                { "renamed_objects", renames.Where(rename => !rename.WithParent).Select(rename => rename.Item.Key).ToList() }, { "settings", settings },
                { "saved", false }, { "unapplied_objects", readBack }, { "base", baseName ?? data["base"] },
            };
            if (forceRecords.Count > 0) output["overwritten_ide_changes"] = Overwritten(forceRecords);
            if (data.TryGetValue("timings", out var resultTimings)) output["timings"] = resultTimings;
            if (data.TryGetValue("libraries_not_loaded", out var notLoaded)) output["libraries_not_loaded"] = notLoaded;
            if (readBack.Count > 0)
            {
                output["partial"] = true;
                // Each unapplied object names its own cause; this says what they share.
                output["partial_reason"] = readBack.Count + " object(s) unapplied, " + string.Join(", ", readBack.Select(item => item["name"]))
                    + ": their files stay out of the sync base, so cts compare lists them again";
                if (call.Options.Params.ContainsKey("allow_unapplied"))
                {
                    output["partial"] = false;
                    output["partial_acknowledged"] = output["partial_reason"];
                }
            }
            return output;
        }

        // An object the import makes, as its answer names it, and its dry run under --force.
        static object Made(string name, string path) => new Dictionary<string, object> { { "name", name }, { "path", path } };

        // The IDE's changes --force overwrites: each object's view path, its file's for one without.
        static List<string> Overwritten(IEnumerable<CompareRecord> forceRecords) =>
            forceRecords.Select(record => string.IsNullOrEmpty(record.ObjectPath) ? record.Path : record.ObjectPath).Distinct().ToList();

        // The IDE's objects the import deletes, by name, as its answer names them
        // and its dry run under --force beforehand; a folder below a POU the IDE
        // did not let go (its guid among *unapplied*) stays out.
        static List<string> DeletedObjects(ImportWork work, ICollection<string> unapplied) =>
            work.Deleted.Select(item => item.Name).Concat(work.NativeDeletes.Select(item => item.Name)).Concat(work.ForcedDeletedNames).Concat(work.FolderDeletes.Select(Path.GetFileName))
                .Concat(work.GoneMemberFolders.Where(folder => !unapplied.Contains(folder.Guid)).Select(folder => Path.GetFileNameWithoutExtension(folder.Path))).ToList();

        static string Refusal(CliCall call, IDictionary<string, object> data, IList<CompareRecord> changed)
        {
            if (changed.Count > 0)
            {
                var status = call.Call("project.status", new Dictionary<string, object>());
                var plc = status.TryGetValue("plc", out var plcValue) ? plcValue as IDictionary<string, object> : null;
                if (plc != null && Equals(plc.ContainsKey("online") ? plc["online"] : null, true))
                {
                    return "The IDE is online with the PLC; editing the project while online is not supported. Run `cts disconnect`, then repeat `cts " + call.Command.Words + "`.";
                }
            }

            var notImportable = changed.Where(record => record.Category == "not_importable").ToList();
            if (notImportable.Count > 0)
            {
                var first = notImportable[0];
                var reason = first.Path + ": " + Convert.ToString(first.Reason ?? "not importable");
                return notImportable.Count == 1 ? reason : reason + " (and " + (notImportable.Count - 1) + " more: cts compare lists them)";
            }
            var refused = changed.FirstOrDefault(record => !new[] { "modified", "added", "deleted", "ide_changed" }.Contains(record.Category));
            if (refused != null)
            {
                return "import cannot carry " + refused.Category + " object " + refused.Name;
            }
            var hasBase = Equals(data.ContainsKey("base") ? data["base"] : null, true);
            refused = changed.FirstOrDefault(record => hasBase && record.IdeChanged
                && !new[] { ".xml", ".st", ".csv" }.Any(kind => record.Path.EndsWith(kind, StringComparison.OrdinalIgnoreCase)));
            if (refused != null && !call.Options.Params.ContainsKey("force"))
            {
                return "changed in the IDE since the last sync: " + refused.Name + " (cts import --force)";
            }
            if (changed.Count > 0)
            {
                var permissions = call.Call("project.permissions", new Dictionary<string, object>());
                var deny = permissions.TryGetValue("deny", out var rawDeny) && rawDeny is System.Collections.IEnumerable deniedValues
                    ? deniedValues.Cast<object>().Select(Convert.ToString).ToList() : new List<string>();
                if (permissions.TryGetValue("config_error", out var configError)) return Convert.ToString(configError);
                var needsTextWrite = changed.Any(record => record.Category == "modified" || record.Category == "added"
                    || record.Category == "ide_changed" && hasBase && call.Options.Params.ContainsKey("force"));
                var deletedRecords = changed.Where(record => record.Category == "deleted").ToList();
                var addedRecords = changed.Where(record => record.Category == "added").ToList();
                // An added file in the deleted one's folder may be its rename, one of its name elsewhere its move.
                var needsDelete = deletedRecords.Any(deleted => !addedRecords.Any(added =>
                    string.Equals(Path.GetDirectoryName(added.Path), Path.GetDirectoryName(deleted.Path), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileName(added.Path), Path.GetFileName(deleted.Path), StringComparison.OrdinalIgnoreCase)))
                    || hasBase && call.Options.Params.ContainsKey("force") && changed.Any(record =>
                        ComparePlanner.IdeAdded(record)
                        || record.Category == "modified" && record.IdeChanged);
                var needsSave = call.Options.Params.ContainsKey("save") && (needsTextWrite || needsDelete);
                var requiredKeys = new List<string>();
                if (needsTextWrite) requiredKeys.Add("sync_import_text");
                if (needsDelete) requiredKeys.Add("delete_pou");
                if (needsSave) requiredKeys.Add("save_project");
                foreach (var key in requiredKeys)
                {
                    var blocked = deny.FirstOrDefault(item => item == key || item.Length > 0 && key.StartsWith(item, StringComparison.Ordinal));
                    if (blocked != null)
                    {
                        var reason = blocked == key ? "Forbidden by the deny list (deny list includes '" + key + "')"
                            : "Forbidden by the deny list (pattern '" + blocked + "' matches '" + key + "')";
                        if (key == "delete_pou" && deletedRecords.Count > 0) reason += ": it would delete " + Names(deletedRecords) + " from the project";
                        if (key == "delete_pou") reason += "; nothing was imported, the other changes neither";
                        return reason + "  See `cts permissions`.";
                    }
                }
            }
            return null;
        }

        internal static IDictionary<string, object> Execute(CliCall call) => Run(call, string.Equals(call.Command.Name, "sync", StringComparison.OrdinalIgnoreCase));

        // `cts import`, or with *syncing* `cts sync`.
        internal static IDictionary<string, object> Run(CliCall call, bool syncing) => new ImportRun(call, syncing, false).Execute();

        // After `cts export --tool`: the text objects the disk changed too,
        // merged, or settled side by side, the IDE's text on the right.
        internal static IDictionary<string, object> Settle(CliCall call) => new ImportRun(call, false, true).Execute();

        // A refusal writes nothing: --dry-run shows it under the plan, an import fails with it.
        // The first few records' names, and how many more there are.
        // What to do with objects both sides changed in the same lines.
        static string ConflictNext(CliCall call) => "Keep the disk text: cts " + call.Command.Words + " --take disk. Keep the IDE text: cts "
            + call.Command.Words + " --take ide. One object: --take KEY=disk or KEY=ide, KEY its name, its file or the key its conflict names; the side's text goes to both.";

        static string Names(IList<CompareRecord> records)
        {
            var names = string.Join(", ", records.Take(5).Select(record => record.Name));
            return records.Count > 5 ? names + " and " + (records.Count - 5) + " more" : names;
        }

        static IDictionary<string, object> Refused(CliCall call, IDictionary<string, object> data, string reason)
        {
            if (!call.Options.Params.ContainsKey("dry_run")) throw new CliFailure("import", "refused", reason, null, 1);
            data["refused"] = reason;
            return data;
        }

        // The rows of a JSON array (the agent's replies carry List<object>).
        // The nodes of the IDE's tree from *node* down to the one of *guid*,
        // that one last; null where the tree has none.
        static List<IDictionary<string, object>> Lineage(IDictionary<string, object> node, string guid)
        {
            if (node.TryGetValue("guid", out var own) && GuidKey(Convert.ToString(own)) == GuidKey(guid)) return new List<IDictionary<string, object>> { node };
            var below = Items(node.TryGetValue("children", out var raw) ? raw : null).Select(child => Lineage(child, guid)).FirstOrDefault(found => found != null);
            below?.Insert(0, node);
            return below;
        }

        static bool IsFolderNode(IDictionary<string, object> node) =>
            string.Equals(node.TryGetValue("type", out var type) ? Convert.ToString(type) : null, ObjectKinds.FolderType, StringComparison.OrdinalIgnoreCase);

        // The nodes in a folder of the IDE's tree, down through the folders in
        // it: what is below a member (a property's accessors) goes with it.
        static IEnumerable<IDictionary<string, object>> Below(IDictionary<string, object> node) =>
            Items(node.TryGetValue("children", out var raw) ? raw : null).SelectMany(child => new[] { child }.Concat(IsFolderNode(child) ? Below(child) : Enumerable.Empty<IDictionary<string, object>>()));

        static List<IDictionary<string, object>> Items(object raw) => (raw as System.Collections.IEnumerable)?.OfType<IDictionary<string, object>>().ToList() ?? new List<IDictionary<string, object>>();

        // The object at key; none for a null key.
        static StViewObject At(IEnumerable<StViewObject> objects, string key) =>
            key == null ? null : objects?.FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));

        // The IDE's object a write of *item* to the object *guid* goes to: a
        // renamed object's is at its old key, one this import makes (no guid
        // the IDE has) at *item*'s.
        static StViewObject IdeObjectOf(ImportWork work, string guid, StViewObject item) =>
            At(work.IdeObjects, guid != null && work.IdePathByGuid.TryGetValue(GuidKey(guid), out var idePath) ? idePath : item.Key);

        // Whether writing the member *item* over the IDE's *ide* puts it into another folder below its POU.
        static bool MovesFolder(StViewObject item, StViewObject ide) => item.Path.Length > 1 && item.Folder != (ide?.Folder ?? "");

        // The POU (or other owner) the member *item* is below.
        static string OwnerKey(StViewObject item) => string.Join("/", item.Path.Take(item.Path.Length - 1));

        // Each level of the folder *folder* ("Outer/Inner") below the POU
        // *owner*, the outer first: its name, the file export writes for it
        // beside the POU's, and its node below the POU's *ownerNode* in the
        // IDE's tree, null from the first level the IDE lacks on.
        static IEnumerable<(string Name, string File, IDictionary<string, object> Node)> MemberFolderLevels(StViewResult parsed, string owner, string folder,
            IDictionary<string, object> ownerNode)
        {
            var stem = OwnerStem(parsed, owner);
            var names = folder.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var below = ownerNode;
            for (var depth = 1; depth <= names.Length; depth++)
            {
                var name = names[depth - 1];
                below = Items(below != null && below.TryGetValue("children", out var raw) ? raw : null).FirstOrDefault(child =>
                    string.Equals(Convert.ToString(child["name"]), name, StringComparison.OrdinalIgnoreCase) && IsFolderNode(child));
                yield return (name, ProjectModel.BesideOwner(stem, names.Take(depth)), below);
            }
        }

        // The nodes from the project's down to the folder *guid* when it is
        // below the POU *pou* in *tree*; null for none.
        static List<IDictionary<string, object>> FolderBelowPou(IDictionary<string, object> tree, string guid, string pou)
        {
            var lineage = guid == null || pou == null ? null : Lineage(tree, guid);
            return lineage != null && lineage.Count > 2 && IsFolderNode(lineage.Last())
                && lineage.Any(node => node.TryGetValue("guid", out var held) && GuidKey(Convert.ToString(held)) == GuidKey(pou)) ? lineage : null;
        }

        // The file of the POU *owner* without its extension, which the files of
        // its members and folders extend: its .st's, or its key for one kept as XML.
        static string OwnerStem(StViewResult parsed, string owner)
        {
            var ownerFile = At(parsed.Objects, owner)?.File;
            return ownerFile == null ? owner : NativeStem(ownerFile);
        }

        static string NativeStem(string path) => Path.ChangeExtension(path, null).Replace('\\', '/');

        static StViewObject FindViewObject(StViewResult parsed, CompareRecord record) =>
            At(parsed.Objects, record.ObjectPath) ?? parsed.Objects.FirstOrDefault(candidate =>
                candidate.File.Equals(record.Path, StringComparison.OrdinalIgnoreCase)
                && string.Equals(candidate.Path.LastOrDefault(), record.Name, StringComparison.OrdinalIgnoreCase));

        static int RecordDepth(CompareRecord record, StViewResult parsed) => FindViewObject(parsed, record)?.Path.Length ?? 0;

        // A view file of an object the import wrote, to take from the IDE.
        sealed class IdeFile
        {
            internal string Guid;
            internal string Path;
            //: The object's .csv: a text list's, or an alarm group's with its messages.
            internal bool Csv;
            //: A text object's settings .xml, which goes when the object has no settings outside its text.
            internal bool Settings;
        }

        // The files of the objects the import wrote, as `cts export` writes them
        // from the IDE now: the IDE completes what it was given (a new object's
        // place, computed properties), and the
        // file and the base must hold that.  A file that already is so stays, as
        // it does for cts export: one the IDE differs from only in its bookkeeping
        // (a visualization's UniqueIdGenerator, which every import of it raises)
        // too, so a branch switch leaves the files it carried as they are.
        static List<string> WriteIdeFiles(CliCall call, string view, ViewStamps stamps, IList<IdeFile> files)
        {
            var written = new List<string>();
            if (files.Count == 0) return written;
            var snapshot = Path.Combine(Path.GetTempPath(), "cts-import-" + System.Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                var guids = files.Where(file => file.Guid != null).Select(file => file.Guid).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (guids.Length > 0) call.Call("project.export", new Dictionary<string, object> { { "path", snapshot }, { "guids", guids } });
                var entries = guids.Length > 0 ? SnapshotReader.Read(snapshot).Nodes : new Dictionary<string, Cts.Sync.ProjectNode>();
                // An alarm group's .csv needs the text list of its messages too.
                var messages = files.Where(file => file.Csv && file.Guid != null && entries.ContainsKey(GuidKey(file.Guid))).Select(file => ViewExport.AlarmMessagesGuid(entries[GuidKey(file.Guid)].Entry))
                    .Where(guid => guid != null && !entries.ContainsKey(guid)).Distinct().ToArray();
                if (messages.Length > 0)
                {
                    call.Call("project.export", new Dictionary<string, object> { { "path", snapshot }, { "guids", messages } });
                    foreach (var pair in SnapshotReader.Read(snapshot).Nodes) entries[pair.Key] = pair.Value;
                }
                foreach (var file in files.GroupBy(file => file.Path, StringComparer.OrdinalIgnoreCase).Select(group => group.First()))
                {
                    var full = Path.Combine(view, file.Path.Replace('/', Path.DirectorySeparatorChar));
                    // The settings of an object the IDE deleted: it has none, so the file goes.
                    if (file.Guid == null)
                    {
                        if (file.Settings && File.Exists(full) && stamps.Delete(full)) written.Add(file.Path);
                        continue;
                    }
                    if (!entries.TryGetValue(GuidKey(file.Guid), out var node)) continue;
                    if (file.Settings && !TextSettings.Outside(node.Entry))
                    {
                        if (File.Exists(full) && stamps.Delete(full)) written.Add(file.Path);
                        continue;
                    }
                    var bytes = file.Csv ? ViewExport.CsvBytes(node.Entry, entries.TryGetValue(ViewExport.AlarmMessagesGuid(node.Entry) ?? "", out var list) ? list.Entry : null)
                        : file.Settings || File.Exists(Path.ChangeExtension(full, ".st")) ? ViewExport.SettingsBytes(node.Entry)
                        : ViewExport.NativeBytes(node.Entry, TextListRows.IsTextList(node.Type) && (File.Exists(Path.ChangeExtension(full, ".csv"))
                            || files.Any(other => other.Csv && string.Equals(other.Path, Path.ChangeExtension(file.Path, ".csv"), StringComparison.OrdinalIgnoreCase))));
                    if (bytes == null) continue;
                    if (File.Exists(full) && ExportCommand.SameContent(file.Path, File.ReadAllBytes(full), bytes)) continue;
                    if (stamps.Write(full, bytes)) written.Add(file.Path);
                }
            }
            finally { File.Delete(snapshot); }
            return written;
        }

        static string GuidKey(string guid) => guid.Trim().Trim('{', '}').ToLowerInvariant();

        // Writes *item*'s text to the IDE's object *guid*, whose text *ide* is (null for one this run made).
        static void WriteText(CliCall call, string guid, StViewObject item, StViewObject ide)
        {
            var parameters = new Dictionary<string, object> { { "guid", guid } };
            // An action's declaration is its pragma line alone: it has no text to write.
            // An accessor's empty one is written: a Get or Set made on its own
            // comes with a VAR block the file does not have.
            var declaration = StripPragma(item.Declaration);
            if (!string.IsNullOrEmpty(declaration) || item.IsAccessor) parameters["declaration"] = declaration ?? "";
            // A file without the implementation marker has an empty body, as export
            // writes one, so the IDE's body goes; an abstract member has none to empty.
            if (item.Implementation != null || ide?.Implementation != null) parameters["implementation"] = item.Implementation ?? "";
            if (parameters.Count > 1) call.Call("objects.settext", parameters);
        }

        static List<IDictionary<string, object>> ReadBack(CliCall call, IList<TextWrite> writes)
        {
            var guids = writes.Select(pair => pair.Guid).ToArray();
            var reply = call.Call("objects.texts", new Dictionary<string, object> { { "guids", guids } });
            var records = reply.ContainsKey("objects") ? Items(reply["objects"]) : null;
            var byGuid = (records ?? Enumerable.Empty<IDictionary<string, object>>()).ToDictionary(item => Convert.ToString(item["guid"]), StringComparer.OrdinalIgnoreCase);
            return writes.Select(pair => new { pair, Parts = DifferentParts(pair, byGuid.TryGetValue(pair.Guid, out var got) ? got : null) }).Where(write => write.Parts.Length > 0)
                .Select(write => (IDictionary<string, object>)new Dictionary<string, object>
                {
                    { "guid", write.pair.Guid }, { "name", write.pair.Item.Path.LastOrDefault() }, { "path", write.pair.Item.File },
                    { "parts", write.Parts },
                }).GroupBy(item => Convert.ToString(item["guid"]), StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
        }

        // The parts of *write* the IDE's text *got* (null for none read back) holds otherwise.
        static string[] DifferentParts(TextWrite write, IDictionary<string, object> got)
        {
            if (got == null) return new[] { "declaration", "implementation" };
            var parts = new List<string>();
            if (!SameText(StripPragma(write.Item.Declaration), StripPragma(Convert.ToString(got.ContainsKey("declaration") ? got["declaration"] : null)))) parts.Add("declaration");
            if (!SameText(write.Item.Implementation, Convert.ToString(got.ContainsKey("implementation") ? got["implementation"] : null))) parts.Add("implementation");
            return parts.ToArray();
        }

        static bool SameText(string left, string right) => string.Equals(StText.Lf(left).Trim(),
            StText.Lf(right).Trim(), StringComparison.Ordinal);

        static string CreateKind(string kind)
        {
            switch ((kind ?? "").ToUpperInvariant())
            {
                case "PROGRAM": case "FUNCTION_BLOCK": case "FUNCTION": return "pou";
                case "INTERFACE": return "interface";
                case "VAR_GLOBAL": return "gvl";
                case "TYPE": return "dut";
                case "METHOD": return "method";
                case "PROPERTY": return "property";
                case "GET": case "SET": return "accessor";
                case "ACTION": return "action";
                default: return null;
            }
        }

        static Dictionary<string, string> PropertyAccessors(StViewResult parsed, StViewObject property)
        {
            return parsed.Objects.Where(item => item.Path.Length == property.Path.Length + 1
                    && item.Path.Take(property.Path.Length).SequenceEqual(property.Path, StringComparer.OrdinalIgnoreCase)
                    && item.IsAccessor)
                .ToDictionary(item => item.Path.Last(), item => item.Implementation ?? "\n", StringComparer.OrdinalIgnoreCase);
        }

        internal sealed class TreeObject
        {
            internal string Guid;
            internal string Type;
        }

        // Keyed by view path, each name as its file names it ("A/B" is A_B),
        // where same-named siblings share one key; pathByGuid keeps each of them.
        // A folder below a POU is not on the path: its members are the POU's,
        // as its file holds them, the folder in their pragma.
        static Dictionary<string, TreeObject> TreeObjects(IDictionary<string, object> tree, out Dictionary<string, string> pathByGuid)
        {
            var result = new Dictionary<string, TreeObject>(StringComparer.OrdinalIgnoreCase);
            pathByGuid = new Dictionary<string, string>(StringComparer.Ordinal);
            Visit(tree, new List<string>(), false, result, pathByGuid);
            return result;
        }

        static void Visit(IDictionary<string, object> node, IList<string> path, bool belowPou, IDictionary<string, TreeObject> result, IDictionary<string, string> pathByGuid)
        {
            if (!node.TryGetValue("children", out var raw) || !(Items(raw) is var children && children.Any())) return;
            foreach (var child in children)
            {
                var name = ProjectModel.SafeComponent(Convert.ToString(child.ContainsKey("object_name") ? child["object_name"] : child["name"]));
                var type = child.ContainsKey("type") ? Convert.ToString(child["type"]) : null;
                if (belowPou && string.Equals(type, ObjectKinds.FolderType, StringComparison.OrdinalIgnoreCase))
                {
                    Visit(child, path, true, result, pathByGuid);
                    continue;
                }
                // Keyed by view path: a project-level text list, library manager, ... sits under POUs/ there.
                var childPath = (path.Count == 0 && SnapshotReader.UnderPous(type) ? new[] { "POUs" } : path).Concat(new[] { name }).ToList();
                if (child.ContainsKey("guid"))
                {
                    result[string.Join("/", childPath)] = new TreeObject { Guid = Convert.ToString(child["guid"]), Type = type };
                    pathByGuid[GuidKey(Convert.ToString(child["guid"]))] = string.Join("/", childPath);
                }
                Visit(child, childPath, ProjectModel.HoldsMembers(type), result, pathByGuid);
            }
        }
    }
}
