using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cts.Agent;
using Cts.Sync;

namespace Cts.Cli
{
    internal static partial class ImportCommand
    {
        // Plans import decisions without applying IDE or disk writes.
        sealed partial class ImportPlanner
        {
            readonly CliCall _call;
            readonly ImportWork _work;
            readonly IList<StViewObject> _baseObjects;
            //: --take KEY=SIDE, each object's side; _every the side of the rest (a plain --take SIDE), else null.
            readonly List<KeyValuePair<string, string>> _takes = new List<KeyValuePair<string, string>>();
            string _every;
            bool _tool;
            HashSet<string> _addedKeys;
            // The files of folders below a POU the import may delete, planned after the text.
            List<CompareRecord> _goneFolders;
            //: The objects both changed that a --take settles whole, not merged: the IDE holds an earlier sync's text.
            HashSet<CompareRecord> _unmerged;
            List<string> _folderCreateKeys;

            internal ImportPlanner(CliCall call, bool syncing, bool settling, ComparePlan plan)
            {
                _call = call;
                _baseObjects = plan.BaseObjects;
                _work = new ImportWork
                {
                    Syncing = syncing || settling,
                    Settling = settling,
                    Data = plan.Payload,
                    IdeFiles = plan.IdeFiles,
                    IdeObjects = plan.IdeObjects,
                    Changed = plan.Records.Where(record => !settling || record.Category == "modified" && record.IdeChanged).ToList()
                };
            }

            internal IDictionary<string, object> Plan(out ImportWork work)
            {
                work = _work;
                // Everything in this method only reads; dry runs meet the refusals, merges and conflicts the import would.
                var stop = Check();
                if (stop != null) return stop;
                Collect();
                stop = PlanTextLists() ?? PlanNatives() ?? PlanAdded() ?? PlanIdeNew() ?? PlanModified() ?? PlanIdeEdits() ?? PlanForced()
                    ?? ReadNativeMeta();
                if (stop != null) return stop;
                // A folder below a POU goes by what the import does to the members in it.
                MatchRenames();
                PlanFolderDeletes();
                stop = PlanGoneFolders();
                if (stop == null) PlanSettingsMoves();
                return stop;
            }

            internal IDictionary<string, object> DryRunAnswer()
            {
                if (_work.Merged.Count > 0) _work.Data["merges"] = _work.Merged;
                if (_work.Conflicts.Count > 0) { _work.Data["conflicts"] = _work.Conflicts; _work.Data["conflict_next"] = ConflictNext(_call); }
                if (_work.IdeOlderLeft.Count > 0) _work.Data["ide_older"] = _work.IdeOlderLeft.Select(record => record.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                _work.Data["created_objects"] = Creates();
                // Without a sync base too: --force deletes the objects kept as XML only the IDE has.
                if (_call.Options.Params.ContainsKey("force")) Forced();
                else
                {
                    // What an emptied folder deletes in the IDE, which no row of the plan names as deleted.
                    var shown = new HashSet<string>(_work.FolderRecords.Where(record => record.Category == "deleted").Select(record => FolderKey(record.Path)), StringComparer.OrdinalIgnoreCase);
                    var deletes = _work.FolderDeletes.Where(key => !shown.Contains(key)).Select(key => key + "/").ToList();
                    if (deletes.Count > 0) _work.Data["would_delete"] = deletes;
                }
                // A renamed object counts its members, which it takes along.
                if (_work.Renames.Count > 0) _work.Data["renames"] = _work.Renames.Where(rename => !rename.WithParent).Select(rename => (object)new Dictionary<string, object>
                    {
                        { "from", rename.DeletedRecord.Path }, { "to", rename.Item.File },
                        { "objects", 1 + _work.Renames.Count(member => member.WithParent && member.Item.Key.StartsWith(rename.Item.Key + "/", StringComparison.OrdinalIgnoreCase)) },
                    }).ToList();
                if (_work.SettingsMoves.Count > 0) _work.Data["moved_settings"] = _work.SettingsMoves.Select(move => (object)new Dictionary<string, object> { { "from", move.From }, { "to", move.To } }).ToList();
                return _work.Data;
            }

            // --force with a sync base: the disk's side goes over every change of the IDE.
            bool Force => _work.HasBase && _call.Options.Params.ContainsKey("force");

            // --force leaves nothing as only the IDE changed it, so the dry run
            // names, in place of compare's rows of those, what the import
            // overwrites and deletes, under the keys its answer names them by.
            void Forced()
            {
                ((IDictionary<string, object>)_work.Data["objects"])["ide_changed"] = new List<IDictionary<string, object>>();
                ((IDictionary<string, object>)_work.Data["summary"]).Remove("ide_changed");
                if (_work.ForceRecords.Count > 0) _work.Data["overwritten_ide_changes"] = Overwritten(_work.ForceRecords);
                _work.Data["deleted_objects"] = DeletedObjects(_work, new string[0]);
            }

            // What the import makes, by the names and files its answer gives
            // under created_objects, in its order: the text objects new on disk
            // and, with --force, those the IDE deleted, then the accessors a
            // property among them gets from its text, the folders, the folders
            // below a POU the IDE lacks, and the objects kept as XML, the
            // containers first.
            List<object> Creates()
            {
                var made = _work.ForcedCreateItems.OrderBy(item => item.Path.Length).Concat(_work.AddedItems.Select(pair => pair.Item)).ToList();
                return _work.AddedItems.Select(pair => Made(pair.Record.Name, pair.Record.Path))
                    .Concat(_work.ForcedCreateItems.Select(item => Made(item.Path.Last(), item.File)))
                    .Concat(made.Where(item => CreateKind(item.Kind) == "property").SelectMany(item => PropertyAccessors(_work.Parsed, item).Keys.Select(name => Made(name, item.File))))
                    .Concat(_work.FolderRecords.Where(record => record.Category == "added").Select(record => FolderKey(record.Path))
                        .OrderBy(key => key.Count(ch => ch == '/')).Select(key => Made(Path.GetFileName(key), key)))
                    .Concat(MemberFoldersMade().Select(folder => Made(folder.Name, folder.File)))
                    .Concat(_work.NativeImports.OrderBy(record => !IsFolderRecord(record)).ThenBy(record => record.Path.Count(ch => ch == '/'))
                        .Select(record => Made(NativeMetaValue(File.ReadAllText(ViewFile(record.Path)), "Name"), record.Path))).ToList();
            }

            // The guid of the folder whose file is *path*; null for no folder's file there.
            string FileFolderGuid(string path) => File.Exists(ViewFile(path)) && FolderFileAt(path) ? NativeMetaValue(File.ReadAllText(ViewFile(path)), "Guid") : null;

            // The folders below a POU the import makes, each level the IDE
            // lacks once (not one it has by the guid the level's file names,
            // which it renames or moves): of the folders whose files the disk
            // holds, then of those the Folder pragma of a member it writes,
            // renames or makes puts the member into.  A POU it makes has none yet.
            IEnumerable<(string Name, string File)> MemberFoldersMade()
            {
                var written = _work.Writes.Select(write => (write.Item, Ide: IdeObjectOf(_work, write.Guid, write.Item)))
                    .Concat(_work.Renames.Select(rename => (rename.Item, Ide: IdeObjectOf(_work, rename.Guid, rename.Item))))
                    .Concat(_work.ForcedCreateItems.Concat(_work.AddedItems.Select(pair => pair.Item)).Select(item => (Item: item, Ide: IdeObjectOf(_work, null, item))));
                var wanted = _work.MemberFolders.Select(folder => (folder.Owner, folder.Folder))
                    .Concat(written.Where(pair => MovesFolder(pair.Item, pair.Ide)).Select(pair => (Owner: OwnerKey(pair.Item), pair.Item.Folder)));
                var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (owner, folder) in wanted)
                {
                    var guid = _work.IdeByPath.TryGetValue(owner, out var held) ? held
                        : _work.Renames.FirstOrDefault(rename => string.Equals(rename.Item.Key, owner, StringComparison.OrdinalIgnoreCase))?.Guid;
                    foreach (var level in MemberFolderLevels(_work.Parsed, owner, folder, guid == null ? null : Lineage(_work.IdeTree, guid)?.Last()))
                        if (level.Node == null && FolderBelowPou(_work.IdeTree, FileFolderGuid(level.File), guid) == null && made.Add(level.File)) yield return (level.Name, level.File);
                }
            }

            // Refusals that need nothing but the plan: another project's base, no base for a merge, no merge tool.
            IDictionary<string, object> Check()
            {
                _work.OtherProject = SyncBase.OtherProject(Convert.ToString(_work.Data["sync_folder"]), _call.Hello.ProjectPath);
                if (_work.Syncing && _work.OtherProject != null)
                    return Refused(_call, _work.Data, "the last sync of this folder was with " + _work.OtherProject + ", so a merge has no common base with the open project: "
                        + "cts compare shows how they differ; cts import gives the project the disk's text, cts export gives the disk the project's");
                var refusal = Refusal(_call, _work.Data, _work.Changed);
                if (refusal != null) return Refused(_call, _work.Data, refusal);
                _work.HasBase = Equals(_work.Data.ContainsKey("base") ? _work.Data["base"] : null, true);
                if (_work.Syncing && !_work.HasBase) return Refused(_call, _work.Data, "no sync base yet: run cts export first");
                // --take: the side a conflict takes, one object's or every one's; the rest goes as without it.
                var takes = _call.Options.Params.TryGetValue("take", out var given) ? ((IEnumerable<object>)given).Select(Convert.ToString) : Enumerable.Empty<string>();
                foreach (var take in takes)
                {
                    var equals = take.LastIndexOf('=');
                    var side = equals < 0 ? take : take.Substring(equals + 1);
                    if (side != "disk" && side != "ide") return Refused(_call, _work.Data, "--take takes KEY=disk|ide or disk|ide, not " + take);
                    if (equals < 0) { _every = side; continue; }
                    var key = take.Substring(0, equals).Replace('\\', '/').Trim('/');
                    var both = _work.Changed.Where(record => record.IdeChanged).ToList();
                    // A text list's .xml and .csv are one object, so by its name a take settles both.
                    var named = both.Where(record => Names(record, key)).ToList();
                    if (named.Count == 0)
                        return Refused(_call, _work.Data, "--take " + take + ": no object there changed both in the IDE and on disk"
                            + (both.Count == 0 ? "" : "; those that did: " + string.Join(", ", both.Take(5).Select(record => record.Name + " (" + Key(record) + ")"))
                                + (both.Count > 5 ? " and " + (both.Count - 5) + " more" : "")));
                    // A name two objects share settles neither: the key tells them apart.
                    if (named.Select(record => record.ObjectPath ?? Path.ChangeExtension(record.Path, null)).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1
                        && !named.Any(record => Key(record).Equals(key, StringComparison.OrdinalIgnoreCase) || string.Equals(record.Path, key, StringComparison.OrdinalIgnoreCase)))
                        return Refused(_call, _work.Data, "--take " + take + ": objects of other places have that name, give one's key: " + string.Join(", ", named.Select(Key)));
                    _takes.Add(new KeyValuePair<string, string>(key, side));
                }
                _tool = _call.Options.Params.ContainsKey("conflict_tool") && !_call.Options.Params.ContainsKey("dry_run");
                return null;
            }

            // The side *record* takes when its edits overlap: its own --take KEY=SIDE, else a plain --take SIDE; null for none.
            string Take(CompareRecord record) => _takes.Where(pair => Names(record, pair.Key)).Select(pair => pair.Value).FirstOrDefault() ?? _every;

            // *record* left as it is, named with both its texts as a person
            // settles them, so a window can show where they differ.
            void Conflict(CompareRecord record, string disk, string ide) =>
                _work.Conflicts.Add(new Dictionary<string, object> { { "name", record.Name }, { "path", record.Path }, { "key", Key(record) },
                    { "disk", disk }, { "ide", ide } });

            // A file's text on disk and in the IDE, for a conflict of a whole file (an .xml, a .csv).
            void FileConflict(CompareRecord record) => Conflict(record,
                File.ReadAllText(Path.Combine(_work.View, record.Path.Replace('/', Path.DirectorySeparatorChar))).TrimStart('\uFEFF'),
                _work.IdeFiles != null && _work.IdeFiles.TryGetValue(record.Path, out var ide) ? new System.Text.UTF8Encoding(false).GetString(ide).TrimStart('\uFEFF') : "");

            // The key a conflict of *record* names: its object's view path, or its file for one with no text form.
            static string Key(CompareRecord record) => record.ObjectPath ?? record.Path;

            // Does *key* name *record*: its object's view path, its file, or its name, as the conflict line shows them?
            static bool Names(CompareRecord record, string key) => string.Equals(record.ObjectPath, key, StringComparison.OrdinalIgnoreCase)
                || string.Equals(record.Path, key, StringComparison.OrdinalIgnoreCase) || string.Equals(record.Name, key, StringComparison.OrdinalIgnoreCase);

            // The records by kind, the disk's parsed text and the IDE's tree; a new native object's
            // missing folders become folder records.
            void Collect()
            {
                _work.Conflicts = new List<IDictionary<string, object>>();
                _work.Merged = new List<string>();
                _work.NativeIdeTaken = new List<CompareRecord>();
                _work.Folder = Convert.ToString(_work.Data["sync_folder"]);
                _work.View = ViewFolder.Of(_work.Folder);
                _work.ForceRecords = Force ? _work.Changed.Where(record => !IsFolderRecord(record) && (record.Category == "ide_changed"
                    || record.IdeChanged)).ToList() : new List<CompareRecord>();
                // --force: a folder the IDE deleted (or renamed) is made again; one only the IDE
                // has goes once the forced deletes emptied it.
                if (Force)
                    foreach (var record in _work.Changed.Where(record => IsFolderRecord(record) && ComparePlanner.IdeDeleted(record)))
                        record.Category = "added";
                _work.Stamps = ViewStamps.Take(_work.View);
                _work.Parsed = StViewReader.Read(_work.View);
                // An object both changed whose IDE text an earlier sync recorded: the IDE went
                // back to it (a project file saved before the last import, reopened) and made no
                // edit, so a merge would take the lines it lost out of the folder too. It is left
                // as it is on both sides, unless --force gives it the disk's text or --take names
                // its side, which it takes whole, as a conflict's.
                var older = _work.HasBase && !_call.Options.Params.ContainsKey("force")
                    ? IdeOlder(_work, _work.Changed.Where(record => record.IdeChanged)) : new List<CompareRecord>();
                _work.IdeOlderLeft = older.Where(record => Take(record) == null).ToList();
                _unmerged = new HashSet<CompareRecord>(older.Except(_work.IdeOlderLeft));
                foreach (var record in _unmerged) record.Merged = null;
                var planned = _work.Changed.Except(_work.IdeOlderLeft).ToList();
                _work.StRecords = planned.Where(record => record.Path.EndsWith(".st", StringComparison.OrdinalIgnoreCase)).ToList();
                _work.FolderRecords = _work.Changed.Where(record => IsFolderRecord(record) && !NewContainer(record)).ToList();
                _work.Deleted = _work.StRecords.Where(record => record.Category == "deleted").OrderByDescending(record => RecordDepth(record, _work.Parsed)).ToList();
                _work.IdeTree = _call.Call("project.tree", new Dictionary<string, object>());
                _work.IdeNodes = TreeObjects(_work.IdeTree, out _work.IdePathByGuid);
                _work.IdeByPath = _work.IdeNodes.ToDictionary(pair => pair.Key, pair => pair.Value.Guid, StringComparer.OrdinalIgnoreCase);
                _work.NativeRecords = planned.Where(record => (!IsFolderRecord(record) || NewContainer(record))
                    && !record.Path.EndsWith(".st", StringComparison.OrdinalIgnoreCase)
                    && record.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).ToList();
                _work.CsvRecords = planned.Where(record => record.Path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)).ToList();
                // A text object's settings .xml is not an object of its own.
                _work.SettingsFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var record in _work.Changed.Where(record => record.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
                {
                    var owner = SettingsKey(record.Path);
                    if (owner != null) _work.SettingsFiles[record.Path] = owner;
                }
                // A folder's file is Name/.cds-object.xml while objects lie below it and Name.xml while
                // it is empty, so a side that empties a folder or fills it changes the file, not the
                // folder: a branch whose folder is empty, the IDE deleting the last objects below one.
                // One of the two files on disk, the other gone, and a folder the IDE has there: that
                // folder stays, only the objects below it change; both files go to the sync base.
                _work.FolderForms = new List<string>();
                foreach (var container in _work.FolderRecords.ToList())
                {
                    var key = FolderKey(container.Path);
                    var own = _work.NativeRecords.FirstOrDefault(record => string.Equals(record.Path, key + ".xml", StringComparison.OrdinalIgnoreCase));
                    if (own == null || !_work.IdeNodes.TryGetValue(key, out var node)
                        || !string.Equals(node.Type, ObjectKinds.FolderType, StringComparison.OrdinalIgnoreCase)) continue;
                    // What only the IDE changed, sync writes to disk and import leaves, unless --force.
                    if (!Force && (container.Category == "ide_changed" || own.Category == "ide_changed")) continue;
                    var onDisk = new[] { container.Path, own.Path }.Where(path => File.Exists(ViewFile(path))).ToList();
                    if (onDisk.Count != 1 || !FolderFileAt(onDisk[0])) continue;
                    _work.FolderRecords.Remove(container);
                    _work.NativeRecords.Remove(own);
                    _work.ForceRecords.Remove(own);
                    _work.FolderForms.Add(container.Path);
                    _work.FolderForms.Add(own.Path);
                }
                // --force: a container the IDE changed whose file the disk still has (a device that
                // lists one module less after the IDE deleted a device below it) gets the disk's
                // file, after the objects below it are made again; only one the IDE alone has goes.
                if (Force)
                    foreach (var container in _work.FolderRecords.Where(record => record.Category == "ide_changed" && File.Exists(ViewFile(record.Path))).ToList())
                    {
                        _work.FolderRecords.Remove(container);
                        _work.NativeRecords.Add(container);
                        _work.ForceRecords.Add(container);
                    }
                // A folder below a POU is made below it with the members, after a new POU is made;
                // one the IDE has stays, its file as the IDE writes it, and --force makes one the
                // IDE deleted again.  The IDE's tree leaves such folders out (a member's path has
                // none), so the folder's file, not the native objects' path, places it.
                _work.MemberFolders = new List<MemberFolder>();
                foreach (var record in _work.NativeRecords.Where(record => record.Category == "added" || record.Category == "modified"
                    || Force && record.Category == "ide_changed").ToList())
                {
                    var folder = MemberFolderAt(record.Path);
                    if (folder == null) continue;
                    _work.NativeRecords.Remove(record);
                    _work.ForceRecords.Remove(record);
                    _work.MemberFolders.Add(folder);
                }
                // An empty folder's file is Name.xml, not Name/.cds-object.xml: a new one is made as the other folders are.
                foreach (var record in _work.NativeRecords.Where(record => record.Category == "added" && NewEmptyFolder(record)).ToList())
                {
                    _work.NativeRecords.Remove(record);
                    _work.FolderRecords.Add(new CompareRecord { Category = "added", Path = NativeKey(record.Path) + "/.cds-object.xml", Name = record.Name });
                }
                foreach (var record in _work.NativeRecords.Where(record => record.Category == "added" && !_work.SettingsFiles.ContainsKey(record.Path)))
                {
                    var full = Path.Combine(_work.View, record.Path.Replace('/', Path.DirectorySeparatorChar));
                    var directory = NativeParentKey(Path.ChangeExtension(record.Path, null).Replace('\\', '/'), File.Exists(full) ? File.ReadAllText(full) : "");
                    if (directory.Length == 0) continue;
                    var segments = directory.Split('/');
                    for (var depth = 1; depth <= segments.Length; depth++)
                    {
                        var key = string.Join("/", segments.Take(depth));
                        if (!_work.IdeByPath.ContainsKey(key) && !NewContainerAt(key) && !_work.FolderRecords.Any(container =>
                            string.Equals(FolderKey(container.Path), key, StringComparison.OrdinalIgnoreCase)))
                            _work.FolderRecords.Add(new CompareRecord { Category = "added", Path = key + "/.cds-object.xml", Name = segments[depth - 1] });
                    }
                }
            }

            // A new directory whose .cds-object.xml is an object of its own (a
            // Trend Recording Manager), not a folder: it is imported as the natives are.
            bool NewContainer(CompareRecord record)
            {
                if (!IsFolderRecord(record) || record.Category != "added") return false;
                var full = Path.Combine(_work.View, record.Path.Replace('/', Path.DirectorySeparatorChar));
                var type = File.Exists(full) ? (NativeMetaValue(File.ReadAllText(full), "TypeGuid") ?? "").Trim().Trim('{', '}') : "";
                return type.Length > 0 && !string.Equals(type, ObjectKinds.FolderType, StringComparison.OrdinalIgnoreCase);
            }

            string ViewFile(string path) => Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar));

            // A file that does not parse is no folder's: PlanNatives refuses it, naming why.
            bool FolderFileAt(string path) => IsFolderFile(File.ReadAllText(ViewFile(path)));

            // Whether *path* is the file of a POU kept as XML (a ladder one),
            // whose members and folders lie beside it as they do beside a POU's .st.
            bool NativePouFile(string path)
            {
                if (!File.Exists(ViewFile(path))) return false;
                var xml = File.ReadAllText(ViewFile(path));
                return NativeEntryProblem(xml) == null && ProjectModel.HoldsMembers((NativeMetaValue(xml, "TypeGuid") ?? "").Trim().Trim('{', '}'));
            }

            // The stems a file *stem* beside its POU's may extend, the longest
            // first: dir/FB.Service.Old gives dir/FB.Service and dir/FB.
            static IEnumerable<string> OwnerStems(string stem)
            {
                for (var dot = stem.LastIndexOf('.'); dot > stem.LastIndexOf('/') + 1; dot = stem.LastIndexOf('.', dot - 1))
                    yield return stem.Substring(0, dot);
            }

            static bool IsFolderFile(string xml) => NativeEntryProblem(xml) == null
                && string.Equals((NativeMetaValue(xml, "TypeGuid") ?? "").Trim().Trim('{', '}'), ObjectKinds.FolderType, StringComparison.OrdinalIgnoreCase);

            // A folder's file beside a POU's, Owner.Folder.xml (Owner.Outer.Inner.xml),
            // as export writes a folder below a POU: the POU whose file's name it
            // extends and the folder's path below it; null for any other file.
            // A name may hold a dot or lose a character to the file name, so the
            // path is the names the files hold, each level's file found by the
            // guid of the folder above it; only a level whose file is gone is
            // read from the file name.  A folder whose file names the POU's
            // container as its parent (Owner.Backup beside Owner) lies beside
            // the POU, not below it.
            MemberFolder MemberFolderAt(string path)
            {
                if (path.EndsWith("/.cds-object.xml", StringComparison.OrdinalIgnoreCase) || !File.Exists(ViewFile(path)) || !FolderFileAt(path)) return null;
                var stem = Path.ChangeExtension(path, null).Replace('\\', '/');
                var owner = _work.Parsed.Objects.Where(item => CreateKind(item.Kind) == "pou" || CreateKind(item.Kind) == "interface")
                    .Select(item => new { item.Key, Stem = Path.ChangeExtension(item.File, null).Replace('\\', '/') })
                    .Concat(OwnerStems(stem).Where(owned => NativePouFile(owned + ".xml")).Select(owned => new { Key = owned, Stem = owned }))
                    .Where(item => stem.StartsWith(item.Stem + ".", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(item => item.Stem.Length).FirstOrDefault();
                if (owner == null) return null;
                // The folders' files beside the POU's by guid: name and the guid of the node above.
                var levels = Directory.GetFiles(ViewFile(ParentKey(stem)), Path.GetFileName(owner.Stem) + ".*.xml")
                    .Select(file => ExportCommand.Relative(_work.View, file)).Where(FolderFileAt)
                    .Select(file => File.ReadAllText(ViewFile(file)))
                    .Select(xml => new { Guid = GuidKey(NativeMetaValue(xml, "Guid") ?? ""), Name = NativeMetaValue(xml, "Name"), Above = GuidKey(NativeMetaValue(xml, "ParentSVNodeGuid") ?? "") })
                    .GroupBy(level => level.Guid).ToDictionary(group => group.Key, group => group.First());
                var own = File.ReadAllText(ViewFile(path));
                var names = new List<string> { NativeMetaValue(own, "Name") };
                var above = GuidKey(NativeMetaValue(own, "ParentSVNodeGuid") ?? "");
                while (names.Count <= levels.Count && levels.TryGetValue(above, out var level))
                {
                    names.Insert(0, level.Name);
                    above = level.Above;
                }
                var container = ViewFile(ParentKey(stem) + "/.cds-object.xml");
                if (above.Trim('0', '-').Length == 0 || File.Exists(container) && above == GuidKey(NativeMetaValue(File.ReadAllText(container), "Guid") ?? "")) return null;
                var named = string.Concat(names.Select(name => "." + ProjectModel.SafeComponent(name)));
                var rest = stem.Substring(owner.Stem.Length);
                if (!_work.IdeByPath.TryGetValue(owner.Key, out var ownerGuid) || GuidKey(ownerGuid) != above)
                    if (rest.Length > named.Length && rest.EndsWith(named, StringComparison.OrdinalIgnoreCase))
                        names.InsertRange(0, rest.Substring(1, rest.Length - named.Length - 1).Split('.'));
                return new MemberFolder { Owner = owner.Key, Folder = string.Join("/", names), Path = path };
            }

            // The folder below a POU whose file a member's file *path* extends
            // (FB.Service.xml for FB.Service.M_Cfc.xml) and the rest of the
            // member's file name (M_Cfc; P_Open.Get for an accessor of a
            // property in it); null for a file in no such folder.
            (MemberFolder Folder, string Name)? FolderOfMember(string path)
            {
                var stem = NativeStem(path);
                foreach (var folderStem in OwnerStems(stem))
                {
                    var folder = MemberFolderAt(folderStem + ".xml");
                    if (folder != null) return (folder, stem.Substring(folderStem.Length + 1));
                }
                return null;
            }

            // The guid of the IDE's object of a native file the disk has not:
            // compare's, or the one the IDE's file names, as compare gives none
            // for an IDE unchanged since the last sync; null for none.
            string IdeGuid(CompareRecord record)
            {
                if (record.HasGuid) return record.Guid;
                var ideXml = IdeText(record.Path);
                return ideXml.Length > 0 && NativeEntryProblem(ideXml) == null ? NativeMetaValue(ideXml, "Guid") : null;
            }

            // The folder below a POU a native file the IDE has not at its path
            // holds, by the guid of the IDE's file: the nodes from the POU's
            // down to the folder's, the POU's first; null for any other file.
            List<IDictionary<string, object>> MemberFolderNodes(CompareRecord record)
            {
                var guid = IdeGuid(record);
                var lineage = string.IsNullOrWhiteSpace(guid) ? null : Lineage(_work.IdeTree, guid);
                var at = lineage?.FindLastIndex(node => ProjectModel.HoldsMembers(node.TryGetValue("type", out var type) ? Convert.ToString(type) : null)) ?? -1;
                if (at < 0 || at == lineage.Count - 1 || !lineage.Skip(at + 1).All(IsFolderNode)
                    || !_work.IdePathByGuid.ContainsKey(GuidKey(Convert.ToString(lineage[at]["guid"])))) return null;
                return lineage.Skip(at).ToList();
            }

            // The folders below a POU whose files the disk deleted (or, with
            // --force, the IDE alone has), planned once renames and writes are
            // known.
            IDictionary<string, object> PlanGoneFolders()
            {
                foreach (var record in _goneFolders)
                {
                    var refusal = PlanGone(record);
                    if (refusal != null) return refusal;
                }
                return null;
            }

            // A file the disk deleted whose object the IDE has not at its path:
            // gone on both sides, or a folder below a POU (Owner.Folder.xml).
            // As a folder whose directory the disk deleted, that one goes once
            // the members the text moves out of it are out, unless the disk has
            // no text of its POU (deleted, or deleted while the IDE edited it and
            // --force deletes it), which takes it along; a POU renamed on disk
            // keeps it below its new name.  Refused, in a dry run too, while the
            // text of a member keeps it there, while it holds a member this
            // import neither deletes nor moves out (one the disk does not have,
            // or one the IDE put into it), a folder whose file the disk still
            // has, or, without --force, a folder only the IDE has, which would go
            // with it.
            IDictionary<string, object> PlanGone(CompareRecord record)
            {
                var nodes = MemberFolderNodes(record);
                var ideOwner = nodes == null ? null : _work.IdePathByGuid[GuidKey(Convert.ToString(nodes[0]["guid"]))];
                var owner = ideOwner == null ? null : At(_work.Parsed.Objects, ideOwner) != null || NativePouFile(ideOwner + ".xml") ? ideOwner
                    : _work.Renames.FirstOrDefault(rename => string.Equals(rename.DeletedRecord.ObjectPath, ideOwner, StringComparison.OrdinalIgnoreCase))?.Item.Key;
                // A file renamed with its POU (FB_Pump.Service.xml) still holds the folder.
                var renamed = nodes != null && _work.MemberFolders.Any(other =>
                    GuidKey(NativeMetaValue(File.ReadAllText(ViewFile(other.Path)), "Guid") ?? "") == GuidKey(Convert.ToString(nodes.Last()["guid"])));
                if (owner == null || renamed)
                {
                    _work.NativeGone.Add(record);
                    return null;
                }
                var folder = string.Join("/", nodes.Skip(1).Select(node => Convert.ToString(node["name"])));
                var kept = _work.Parsed.Objects.Where(item => item.Key.StartsWith(owner + "/", StringComparison.OrdinalIgnoreCase) && InFolder(item.Folder, folder))
                    .Select(item => item.Path.Last()).ToList();
                if (kept.Count > 0)
                    return Refused(_call, _work.Data, "removed " + record.Path + ": " + string.Join(", ", kept) + " of " + Path.GetFileName(owner) + " still in the folder "
                        + folder + ", which its Folder pragma names; take the pragma out or put the file back");
                // The disk's folders inside it lie beside the POU's file, where the POU is now.
                var stem = OwnerStem(_work.Parsed, owner);
                var still = Directory.GetFiles(ViewFile(ParentKey(stem)), Path.GetFileName(stem) + ".*.xml").Select(file => MemberFolderAt(ExportCommand.Relative(_work.View, file)))
                    .Where(other => other != null && string.Equals(other.Owner, owner, StringComparison.OrdinalIgnoreCase) && other.Folder.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                    .Select(other => other.Path).ToList();
                if (still.Count > 0)
                    return Refused(_call, _work.Data, "removed " + record.Path + ": the folder " + folder + " of " + Path.GetFileName(owner) + " holds the folders of "
                        + string.Join(", ", still.Select(Path.GetFileName)) + ", which would go with it; remove those files too or put this one back");
                var inner = Below(nodes.Last()).Where(IsFolderNode).ToList();
                var gone = new HashSet<string>(_goneFolders.Select(MemberFolderNodes).Where(other => other != null).Select(other => GuidKey(Convert.ToString(other.Last()["guid"]))));
                var ideOnly = inner.Where(node => !gone.Contains(GuidKey(Convert.ToString(node["guid"])))).Select(node => Convert.ToString(node["name"])).ToList();
                if (ideOnly.Count > 0 && !_call.Options.Params.ContainsKey("force"))
                    return Refused(_call, _work.Data, "removed " + record.Path + ": the folder " + folder + " of " + Path.GetFileName(owner) + " holds " + string.Join(", ", ideOnly)
                        + " in the IDE, a folder the disk does not have, which would go with it; cts import --force deletes it along");
                var members = Below(nodes.Last()).Where(node => !IsFolderNode(node)).Select(node => GuidKey(Convert.ToString(node["guid"])))
                    .Where(member => !GoesOut(member, folder)).ToList();
                var alone = members.Where(member => !HasText(member)).Select(Name).ToList();
                if (alone.Count > 0)
                    return Refused(_call, _work.Data, "removed " + record.Path + ": the folder " + folder + " of " + Path.GetFileName(owner) + " holds " + string.Join(", ", alone)
                        + " in the IDE, which the disk does not have and the folder would take along");
                if (members.Count > 0)
                    return Refused(_call, _work.Data, "removed " + record.Path + ": the folder " + folder + " of " + Path.GetFileName(owner) + " holds " + string.Join(", ", members.Select(Name))
                        + " in the IDE, which the IDE put into it and this import leaves there; cts import --force takes the disk's text, or put the file back");
                _work.GoneMemberFolders.Add(new MemberFolder { Owner = owner, Folder = folder, Path = record.Path, Guid = Convert.ToString(nodes.Last()["guid"]) });
                return null;
                string Name(string member) => Path.GetFileName(_work.IdePathByGuid.TryGetValue(member, out var path) ? path : member);
            }

            static bool InFolder(string memberFolder, string folder) => ((memberFolder ?? "") + "/").StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

            // Whether this import deletes the member *guid*, writes its text with a Folder pragma outside *folder*, or moves it out as its XML file names.
            bool GoesOut(string guid, string folder) =>
                _work.Deleted.Concat(_work.DeletedMembers).Concat(_work.NativeDeletes).Any(record => record.HasGuid && GuidKey(record.Guid) == guid)
                || _work.ForcedDeletes.Any(deleted => GuidKey(deleted) == guid)
                || _work.Writes.Any(write => GuidKey(write.Guid) == guid && !InFolder(write.Item.Folder, folder))
                || _work.Renames.Any(rename => GuidKey(rename.Guid) == guid && !InFolder(rename.Item.Folder, folder))
                || _work.NativeReplaces.Any(record => record.Folder != null && GuidKey(record.Guid) == guid && !InFolder(record.Folder, folder));

            // Whether the disk has a text of the IDE's member *guid*, at its key or renamed with its POU.
            bool HasText(string guid) => _work.IdePathByGuid.TryGetValue(guid, out var path)
                && (At(_work.Parsed.Objects, path) != null || _work.Renames.Any(rename => GuidKey(rename.Guid) == guid));

            bool NewEmptyFolder(CompareRecord record)
            {
                if (record.Path.EndsWith("/.cds-object.xml", StringComparison.OrdinalIgnoreCase) || _work.IdeByPath.ContainsKey(NativeKey(record.Path))) return false;
                var full = Path.Combine(_work.View, record.Path.Replace('/', Path.DirectorySeparatorChar));
                return File.Exists(full) && IsFolderFile(File.ReadAllText(full));
            }

            bool NewContainerAt(string key) => _work.NativeRecords.Any(record => record.Category == "added"
                && record.Path.EndsWith("/.cds-object.xml", StringComparison.OrdinalIgnoreCase)
                && string.Equals(FolderKey(record.Path), key, StringComparison.OrdinalIgnoreCase));

            // Deleted text objects get their guids; new ones their kinds and parents, with the folders they need.
            IDictionary<string, object> PlanAdded()
            {
                // A member goes with its deleted owner: only the top objects of what the disk lost are deleted by guid.
                _work.DeletedMembers = _work.Deleted.Where(record => _work.Deleted.Any(owner => Under(record, owner.ObjectPath))).ToList();
                _work.Deleted = _work.Deleted.Except(_work.DeletedMembers).ToList();
                foreach (var record in _work.Deleted.Concat(_work.DeletedMembers))
                    if (!record.HasGuid && record.ObjectPath != null && _work.IdeByPath.TryGetValue(record.ObjectPath, out var deletedGuid)) { record.Guid = deletedGuid; record.HasGuid = true; }
                foreach (var record in _work.Deleted.Concat(_work.DeletedMembers))
                    if (string.IsNullOrEmpty(record.Guid)) return Refused(_call, _work.Data, "cannot identify IDE object to delete: " + record.Name);
                // The accessors of a new property come with it; one added to a property the IDE has is made on its own.
                var added = _work.StRecords.Where(record => record.Category == "added")
                    .Select(record => new AddedText { Record = record, Item = FindViewObject(_work.Parsed, record) }).ToList();
                _work.AddedItems = added.Where(pair => pair.Item == null || !pair.Item.IsAccessor
                        || !added.Any(owner => owner.Item != null && owner.Item.Key.Equals(ParentKey(pair.Item.Key), StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(pair => pair.Item?.Path.Length ?? int.MaxValue).ToList();
                if (_work.AddedItems.Any(pair => pair.Item == null)) return Refused(_call, _work.Data, "cannot parse a new .st object");
                _work.Created = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _work.CreatedAccessors = new List<(string Name, string Path)>();
                _work.Writes = new List<TextWrite>();
                _work.Updated = new List<string>();
                _work.ForcedDeletes = new List<string>();
                _work.ForcedDeletedNames = new List<string>();
                _work.CreatedFolders = new List<string>();
                _work.ForcedCreateItems = new List<StViewObject>();
                _work.ForcedCreated = new List<string>();
                // New directories need no marker file: infer their missing ancestors from added objects;
                // an ancestor this import creates as an object (a new POU's method) is no folder.
                _addedKeys = new HashSet<string>(_work.AddedItems.Select(pair => pair.Item.Key), StringComparer.OrdinalIgnoreCase);
                foreach (var pair in _work.AddedItems)
                {
                    var item = pair.Item;
                    for (var depth = 1; depth < item.Path.Length; depth++)
                    {
                        var key = string.Join("/", item.Path.Take(depth));
                        if (!_work.IdeByPath.ContainsKey(key) && !_addedKeys.Contains(key) && !NewContainerAt(key) && !_work.FolderRecords.Any(record => string.Equals(FolderKey(record.Path), key, StringComparison.OrdinalIgnoreCase))
                            && !_work.FolderRecords.Any(record => record.Category == "added" && string.Equals(FolderKey(record.Path), key, StringComparison.OrdinalIgnoreCase)))
                    _work.FolderRecords.Add(new CompareRecord { Category = "added", Path = key + "/.cds-object.xml", Name = Path.GetFileName(key) });
                    }
                }
                _folderCreateKeys = _work.FolderRecords.Where(record => record.Category == "added").Select(record => FolderKey(record.Path)).ToList();
                // Complete every refusal check before the first agent mutation.
                foreach (var key in _folderCreateKeys.OrderBy(key => key.Count(ch => ch == '/')))
                {
                    var parent = ParentKey(key);
                    if (parent.Length > 0 && !_work.IdeByPath.ContainsKey(parent) && !NewContainerAt(parent) && !_folderCreateKeys.Contains(parent, StringComparer.OrdinalIgnoreCase))
                        return Refused(_call, _work.Data, "no IDE parent for new folder " + key);
                }
                foreach (var pair in _work.AddedItems)
                {
                    var item = pair.Item;
                    if (CreateKind(pair.Record.Kind ?? item.Kind) == null) return Refused(_call, _work.Data, "cannot create object kind " + item.Kind + " for " + pair.Record.Name);
                    var parent = string.Join("/", item.Path.Take(item.Path.Length - 1));
                    if (parent.Length > 0 && !_work.IdeByPath.ContainsKey(parent) && !_addedKeys.Contains(parent) && !NewContainerAt(parent)
                        && !_folderCreateKeys.Contains(parent, StringComparer.OrdinalIgnoreCase))
                        return Refused(_call, _work.Data, "no IDE parent for new object " + item.Key);
                }
                return null;
            }

            // Text objects new in the IDE, which sync writes to disk.
            IDictionary<string, object> PlanIdeNew()
            {
                _work.MergeFiles = new List<MergeFileEdit>();
                _work.IdeToDisk = new List<MergeFileEdit>();
                _work.IdeNewTextFiles = new List<string>();
                _work.IdeNewTextObjects = new List<StViewObject>();
                if (_work.Syncing)
                {
                    var diskPaths = new HashSet<string>(_work.Parsed.Objects.Select(item => item.Key), StringComparer.OrdinalIgnoreCase);
                    var basePaths = new HashSet<string>((_baseObjects ?? new List<StViewObject>()).Select(item => item.Key), StringComparer.OrdinalIgnoreCase);
                    foreach (var item in (_work.IdeObjects ?? new List<StViewObject>()).Where(item => !diskPaths.Contains(item.Key)
                        && !basePaths.Contains(item.Key)))
                    {
                        if (_work.IdeFiles == null || !_work.IdeFiles.ContainsKey(item.File))
                            return Refused(_call, _work.Data, "cannot find exported IDE text for " + item.Key);
                        if (!IsStMember(item.Kind) && File.Exists(Path.Combine(_work.View, item.File.Replace('/', Path.DirectorySeparatorChar))))
                            return Refused(_call, _work.Data, item.Key + " is new in the IDE and its file " + item.File + " holds something else on disk; rename one of them");
                        if (!_work.IdeNewTextFiles.Contains(item.File, StringComparer.OrdinalIgnoreCase)) _work.IdeNewTextFiles.Add(item.File);
                        _work.IdeNewTextObjects.Add(item);
                    }
                }
                return null;
            }

            // Each modified text object: written as the disk has it, or merged with the IDE's edit, or a conflict.
            IDictionary<string, object> PlanModified()
            {
                foreach (var record in _work.StRecords.Where(record => record.Category == "modified"))
                {
                    var item = FindViewObject(_work.Parsed, record);
                    if (item == null && _call.Options.Params.ContainsKey("force") && record.IdeChanged)
                    {
                        var pathKey = record.ObjectPath;
                        var deletedGuid = record.Guid;
                        if (string.IsNullOrEmpty(deletedGuid) && pathKey != null) _work.IdeByPath.TryGetValue(pathKey, out deletedGuid);
                        if (string.IsNullOrEmpty(deletedGuid)) return Refused(_call, _work.Data, "cannot identify IDE object to delete: " + record.Name);
                        _work.ForcedDeletes.Add(deletedGuid); _work.ForcedDeletedNames.Add(record.Name);
                        continue;
                    }
                    if (item == null) return Refused(_call, _work.Data, record.IdeChanged
                        ? record.Name + ": deleted on disk, changed in the IDE; put its file back to keep it, or cts import --force deletes it"
                        : "cannot identify disk text for " + record.Name);
                    var guid = record.Guid;
                    if (string.IsNullOrEmpty(guid) && !_work.IdeByPath.TryGetValue(item.Key, out guid))
                        return Refused(_call, _work.Data, "cannot identify IDE object for " + record.Name);
                    if (record.IdeChanged && !_call.Options.Params.ContainsKey("force"))
                    {
                        var originalItem = item;
                        var key = item.Key;
                        var ideItem = At(_work.IdeObjects, key);
                        var baseItem = At(_baseObjects, key);
                        if (ideItem == null || baseItem == null) return Refused(_call, _work.Data, "cannot identify merge text for " + record.Name);
                        var mergedItem = _unmerged.Contains(record) ? null : MergeObject(item, baseItem, ideItem);
                        var take = Take(record);
                        if (mergedItem == null && _tool && take == null) mergedItem = SideBySide(item, ideItem);
                        if (mergedItem == null && take == "ide")
                        {
                            _work.IdeToDisk.Add(new MergeFileEdit { Guid = guid, Original = item, Merged = ideItem });
                            continue;
                        }
                        if (mergedItem == null && take != "disk")
                        {
                            var hasBody = item.Implementation != null || ideItem.Implementation != null;
                            Conflict(record, Settled(item, hasBody), Settled(ideItem, hasBody));
                            continue;
                        }
                        if (mergedItem == null)
                        {
                            // The disk's text goes in; the IDE's is kept on refs/cts/overwritten first.
                            _work.ForceRecords.Add(record);
                        }
                        else
                        {
                            item = mergedItem;
                            _work.MergeFiles.Add(new MergeFileEdit { Guid = guid, Original = originalItem, Merged = mergedItem });
                            _work.Merged.Add(record.Name);
                        }
                    }
                    _work.Writes.Add(new TextWrite { Guid = guid, Item = item });
                    _work.Updated.Add(record.Name);
                }
                return null;
            }

            // Edits only the IDE made, which sync writes into their files.
            IDictionary<string, object> PlanIdeEdits()
            {
                if (_work.Syncing && !_call.Options.Params.ContainsKey("force"))
                    foreach (var record in _work.StRecords.Where(record => record.Category == "ide_changed" && !ComparePlanner.IdeDeleted(record)))
                    {
                        var key = record.ObjectPath;
                        var diskItem = At(_work.Parsed.Objects, key);
                        var ideItem = At(_work.IdeObjects, key);
                        var baseItem = At(_baseObjects, key);
                        if (diskItem == null && baseItem == null && ideItem != null) continue;
                        if (diskItem == null || ideItem == null) return Refused(_call, _work.Data, "cannot identify IDE text to write for " + record.Name);
                        _work.IdeToDisk.Add(new MergeFileEdit { Guid = record.Guid, Original = diskItem, Merged = ideItem });
                    }
                return null;
            }

            // --force: the disk's text goes back over the IDE's edits; objects the IDE lacks are recreated.
            IDictionary<string, object> PlanForced()
            {
                foreach (var record in _work.ForceRecords.Where(record => record.Path.EndsWith(".st", StringComparison.OrdinalIgnoreCase)
                    && record.Category != "modified"))
                {
                    var objectPath = record.ObjectPath;
                    var ideObject = _work.IdeObjects?.FirstOrDefault(item => objectPath != null
                        ? string.Equals(item.Key, objectPath, StringComparison.OrdinalIgnoreCase)
                        : item.File.Equals(record.Path, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(item.Path.LastOrDefault(), record.Name, StringComparison.OrdinalIgnoreCase));
                    var diskVersion = At(_work.Parsed.Objects, objectPath);
                    if (ideObject == null)
                    {
                        if (diskVersion == null) return Refused(_call, _work.Data, "cannot identify disk text to restore: " + record.Name);
                        _work.ForcedCreateItems.Add(diskVersion);
                        continue;
                    }
                    diskVersion = diskVersion ?? At(_work.Parsed.Objects, ideObject.Key);
                    var guid = record.Guid;
                    if (string.IsNullOrEmpty(guid) && !_work.IdeByPath.TryGetValue(ideObject.Key, out guid))
                        return Refused(_call, _work.Data, "cannot identify IDE object to force-update: " + record.Name);
                    if (diskVersion == null) { _work.ForcedDeletes.Add(guid); _work.ForcedDeletedNames.Add(record.Name); }
                    else { _work.Writes.Add(new TextWrite { Guid = guid, Item = diskVersion }); _work.Updated.Add(record.Name); }
                }
                // A recreated property makes its accessors itself.
                _work.ForcedCreateItems.RemoveAll(item => item.IsAccessor && _work.ForcedCreateItems.Any(owner => owner.Key.Equals(ParentKey(item.Key), StringComparison.OrdinalIgnoreCase)));
                foreach (var item in _work.ForcedCreateItems)
                {
                    if (CreateKind(item.Kind) == null) return Refused(_call, _work.Data, "cannot recreate object kind " + item.Kind + " for " + item.Key);
                    var parent = item.Path.Length < 2 ? null : string.Join("/", item.Path.Take(item.Path.Length - 1));
                    var forcedParent = _work.ForcedCreateItems.Any(candidate => candidate.Key.Equals(parent, StringComparison.OrdinalIgnoreCase));
                    if (parent != null && !_work.IdeByPath.ContainsKey(parent) && !_folderCreateKeys.Contains(parent, StringComparer.OrdinalIgnoreCase) && !forcedParent && !_addedKeys.Contains(parent))
                        return Refused(_call, _work.Data, "no IDE parent to restore " + item.Key);
                }
                // A folder below a POU goes below the POU the IDE has, this import makes or --force makes again.
                foreach (var folder in _work.MemberFolders)
                {
                    if (!_work.IdeByPath.ContainsKey(folder.Owner) && !_addedKeys.Contains(folder.Owner)
                        && !_work.ForcedCreateItems.Any(item => item.Key.Equals(folder.Owner, StringComparison.OrdinalIgnoreCase))
                        && !_work.NativeImports.Any(record => string.Equals(record.Key, folder.Owner, StringComparison.OrdinalIgnoreCase)))
                        return Refused(_call, _work.Data, "no IDE parent for new folder " + folder.Path + ": its POU " + folder.Owner + " is not in the IDE");
                    // The file's content places the folder, so a file whose name puts it
                    // elsewhere would get a second file, the one export writes, beside it.
                    var exported = ProjectModel.BesideOwner(OwnerStem(_work.Parsed, folder.Owner), folder.Folder.Split('/'));
                    if (!exported.Equals(folder.Path, StringComparison.OrdinalIgnoreCase))
                        return Refused(_call, _work.Data, folder.Path + ": by its Name and ParentSVNodeGuid it holds the folder " + folder.Folder + " of " + Path.GetFileName(folder.Owner)
                            + ", whose file export names " + Path.GetFileName(exported) + ", not as the file; name the file so, or give it the ParentSVNodeGuid of the folder its name puts it in");
                }
                return null;
            }

            // A deleted and an added object of one kind whose texts match, but
            // for the names of the objects that left or came, or whose lines
            // are mostly the same, are one rename; best match first. The
            // members below a renamed object keep their guids by their path below it.
            void MatchRenames()
            {
                _work.Renames = new List<RenameText>();
                var addedKeys = new HashSet<string>(_work.AddedItems.Select(pair => pair.Item.Key), StringComparer.OrdinalIgnoreCase);
                var names = new HashSet<string>(_work.Deleted.Concat(_work.DeletedMembers).Select(record => record.Name)
                    .Concat(_work.AddedItems.Select(pair => pair.Item.Path.Last())), StringComparer.OrdinalIgnoreCase);
                var candidates =
                    from old in _work.Deleted
                    let oldObject = At(_work.IdeObjects, old.ObjectPath)
                    where oldObject != null
                    from pair in _work.AddedItems
                    where !addedKeys.Contains(ParentKey(pair.Item.Key)) && !pair.Item.IsAccessor
                        && string.Equals(oldObject.Kind, pair.Item.Kind, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(old.ObjectPath, pair.Item.Key, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(ApplicationOf(old.ObjectPath), ApplicationOf(pair.Item.Key), StringComparison.OrdinalIgnoreCase)
                    let score = RenameScore(oldObject, pair.Item, names)
                    where score >= 0.5
                    orderby score descending, RenameScore(old.Name, pair.Item.Path.Last()) descending
                    select new { Old = old, Pair = pair };
                var consumedAdded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var consumedDeleted = new HashSet<CompareRecord>();
                foreach (var candidate in candidates.ToList())
                {
                    if (consumedDeleted.Contains(candidate.Old) || consumedAdded.Contains(candidate.Pair.Item.Key)) continue;
                    _work.Renames.Add(new RenameText { Guid = candidate.Old.Guid, Item = candidate.Pair.Item, DeletedRecord = candidate.Old });
                    consumedDeleted.Add(candidate.Old); consumedAdded.Add(candidate.Pair.Item.Key);
                }
                foreach (var rename in _work.Renames.ToList())
                {
                    var oldKey = rename.DeletedRecord.ObjectPath;
                    var members = _work.DeletedMembers.Where(record => Under(record, oldKey)).ToList();
                    foreach (var item in _work.Parsed.Objects.Where(candidate => candidate.Key.StartsWith(rename.Item.Key + "/", StringComparison.OrdinalIgnoreCase)).OrderBy(candidate => candidate.Path.Length))
                    {
                        var old = members.FirstOrDefault(record => !consumedDeleted.Contains(record)
                            && string.Equals(record.ObjectPath, oldKey + item.Key.Substring(rename.Item.Key.Length), StringComparison.OrdinalIgnoreCase)
                            && string.Equals(record.Kind, item.Kind, StringComparison.OrdinalIgnoreCase));
                        if (old == null) continue;
                        _work.Renames.Add(new RenameText { Guid = old.Guid, Item = item, DeletedRecord = old, WithParent = true });
                        consumedDeleted.Add(old); consumedAdded.Add(item.Key);
                    }
                    // A member the renamed object no longer has is deleted on its own, with what is below it.
                    var gone = members.Where(record => !consumedDeleted.Contains(record)).ToList();
                    _work.Deleted.AddRange(gone.Where(record => !gone.Any(owner => Under(record, owner.ObjectPath))));
                }
                _work.AddedItems = _work.AddedItems.Where(pair => !consumedAdded.Contains(pair.Item.Key)).ToList();
                _work.Deleted = _work.Deleted.Where(record => !consumedDeleted.Contains(record)).ToList();
                _work.DeletedMembers = _work.DeletedMembers.Where(record => !consumedDeleted.Contains(record)).ToList();
            }

            // The application *key* is in: the nearest one above it, or the nearest
            // container this import makes, which holds no object the IDE has; ""
            // for the POU pool every application shares.  An object moved to
            // another one is deleted and made there, not moved: the IDE keeps
            // compiling a moved object where it was.
            string ApplicationOf(string key)
            {
                for (var parent = ParentKey(key); parent.Length > 0; parent = ParentKey(parent))
                {
                    if (_work.IdeNodes.TryGetValue(parent, out var node))
                    {
                        if (TypeKinds.All.Kind(node.Type) == "application") return parent;
                    }
                    else if (NewContainerAt(parent)) return parent;
                }
                return "";
            }

            static bool Under(CompareRecord record, string ownerKey) =>
                ownerKey != null && record.ObjectPath != null && record.ObjectPath.StartsWith(ownerKey + "/", StringComparison.OrdinalIgnoreCase);

            // After the renames: the folders gone from disk, with --force the ones
            // only the IDE has, and the ones whose last object leaves.
            void PlanFolderDeletes()
            {
                _work.EmptiedFolders = EmptiedFolders(_work.View, _work.Deleted.Concat(_work.NativeDeletes).Concat(_work.Renames.Select(rename => rename.DeletedRecord)).ToList(), _work.IdeNodes).ToList();
                _work.FolderDeletes = _work.FolderRecords.Where(record => record.Category == "deleted"
                        || record.Category == "ide_changed" && Force)
                    .Select(record => FolderKey(record.Path))
                    .Concat(_work.EmptiedFolders)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(key => key.Count(ch => ch == '/')).ToList();
            }

            // The IDE's natives to replace: their MetaObject properties, so only
            // changed ones are set, and their text, to tell a write the IDE took.
            IDictionary<string, object> ReadNativeMeta()
            {
                _work.NativeBefore = new Dictionary<string, IDictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                if (_work.NativeReplaces.Count > 0)
                {
                    List<IDictionary<string, object>> exported;
                    try { exported = ExportedObjects(_call, _work.NativeReplaces.Select(record => Convert.ToString(record.Guid)).ToList()); }
                    catch (CliFailure error) when (error.Declined) { return Refused(_call, _work.Data, "cannot read native MetaObject properties: " + error.Message); }
                    foreach (var item in exported)
                        if (item.ContainsKey("guid") && item.ContainsKey("meta")) _work.NativeBefore[Convert.ToString(item["guid"]).Trim().Trim('{', '}')] = item;
                }
                // A device's description is not swapped as a property: the IDE's Update Device
                // also changes its parameters, the objects below it and its libraries.
                foreach (var record in _work.NativeReplaces)
                {
                    if (!_work.NativeBefore.TryGetValue(Convert.ToString(record.Guid).Trim().Trim('{', '}'), out var before)) continue;
                    var disk = File.ReadAllText(Path.Combine(_work.View, record.Path.Replace('/', Path.DirectorySeparatorChar)));
                    var wanted = DeviceDescription(disk);
                    if (wanted == DeviceDescription(Convert.ToString(before["meta"]))) continue;
                    var parts = wanted.Split('|');
                    var change = parts.Length == 3
                        ? "cts project change-device --device \"" + Path.GetFileName(FolderKey(record.Path)) + "\" --type " + parts[0]
                            + " --id \"" + parts[1] + "\" --version " + parts[2]
                        : "cts project change-device";
                    return Refused(_call, _work.Data, record.Path + ": the device is another type or version on disk; "
                        + change + " makes the IDE's device that one, then cts sync --take disk writes the rest of its settings");
                }
                return null;
            }

        }
    }
}
