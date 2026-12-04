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
        // Applies the planned changes to the IDE and disk.
        sealed partial class ImportApply
        {
            readonly CliCall _call;
            readonly ImportWork _work;
            List<IDictionary<string, object>> _readBack, _nativeApplyMisses;
            List<NativeWrite> _nativeWrites;
            List<string> _settings, _updatedFieldObjects;
            // The folders below a POU a member's pragma or a folder's file names, each with its
            // Owner.Folder.xml; the names and files of those this import made.
            readonly List<IdeFile> _memberFolders = new List<IdeFile>();
            readonly List<(string Name, string Path)> _madeMemberFolders = new List<(string Name, string Path)>();

            internal ImportApply(CliCall call, ImportWork work)
            {
                _call = call;
                _work = work;
            }

            // What the IDE deleted leaves the disk: its .xml and .csv go; a .st
            // only the IDE changed goes with its last object, or becomes the
            // IDE's render of it when that holds the rest of the file's objects.
            // Returns the files it wrote or removed.
            List<string> RemoveIdeDeleted()
            {
                var touched = new List<string>();
                foreach (var record in _work.NativeRecords.Concat(_work.CsvRecords).Concat(_work.FolderRecords).Where(ComparePlanner.IdeDeleted))
                {
                    if (_work.Stamps.Delete(record.Path)) touched.Add(record.Path);
                }
                foreach (var file in _work.StRecords.Where(ComparePlanner.IdeDeleted).Select(record => record.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
                {
                    if (_work.StRecords.Any(record => record.Path.Equals(file, StringComparison.OrdinalIgnoreCase) && record.Category != "ide_changed")) continue;
                    var gone = new HashSet<string>(_work.StRecords.Where(record => ComparePlanner.IdeDeleted(record) && record.Path.Equals(file, StringComparison.OrdinalIgnoreCase)).Select(record => record.ObjectPath), StringComparer.OrdinalIgnoreCase);
                    var kept = _work.Parsed.Objects.Where(item => item.File.Equals(file, StringComparison.OrdinalIgnoreCase) && !gone.Contains(item.Key)).Select(item => item.Key).ToList();
                    if (kept.Count == 0 ? _work.Stamps.Delete(file)
                        : _work.IdeFiles != null && _work.IdeFiles.TryGetValue(file, out var bytes)
                            && new HashSet<string>(kept, StringComparer.OrdinalIgnoreCase).SetEquals((_work.IdeObjects ?? new List<StViewObject>()).Where(item => item.File.Equals(file, StringComparison.OrdinalIgnoreCase)).Select(item => item.Key))
                            && _work.Stamps.Write(file, bytes))
                        touched.Add(file);
                }
                // A folder the IDE deleted goes once its files did.
                foreach (var record in _work.FolderRecords.Where(ComparePlanner.IdeDeleted).OrderByDescending(record => record.Path.Count(ch => ch == '/')))
                {
                    var folder = Path.Combine(_work.View, FolderKey(record.Path).Replace('/', Path.DirectorySeparatorChar));
                    if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                }
                return touched;
            }

            // Refused when an object this import writes, deletes or renames is
            // not as the plan read it: someone edited it in the IDE meanwhile
            // (a merge window stays open as long as it takes), and writing the
            // plan would lose that edit. Nothing is written yet. A plan that
            // took the IDE for its base (the IDE's journal said nothing changed)
            // holds no object's TimeStamp: the journal must still say so.
            internal IDictionary<string, object> RefuseIdeEdited()
            {
                if (Equals(_work.Data.TryGetValue("ide", out var ide) ? ide : null, "unchanged"))
                {
                    var now = _call.Call("hello", new Dictionary<string, object>());
                    return Equals(now.TryGetValue("ide_stamp", out var stamp) ? stamp : null, _call.Hello.Data.TryGetValue("ide_stamp", out var planned) ? planned : null) ? null
                        : Refused(_call, _work.Data, "the project changed in the IDE since cts read it; nothing was written: run it again to carry that change too");
                }
                var touched = _work.Changed.Where(record => record.HasGuid && record.Timestamp.HasValue
                    && (record.Category != "ide_changed" || _work.ForceRecords.Contains(record)))
                    .GroupBy(record => record.Guid, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
                if (touched.Count == 0) return null;
                var known = touched.ToDictionary(record => record.Guid, record => (object)record.Timestamp.Value, StringComparer.OrdinalIgnoreCase);
                List<IDictionary<string, object>> exported;
                try { exported = ExportedObjects(_call, touched.Select(record => record.Guid).ToList(), known); }
                catch (CliFailure failure) when (failure.Message.Contains("unknown object"))
                {
                    return Refused(_call, _work.Data, "an object this import changes is gone from the IDE since cts read it: run it again");
                }
                var same = new HashSet<Guid>(exported.Where(item => Equals(item.TryGetValue("unchanged", out var flag) ? flag : null, true))
                    .Select(item => Guid.Parse(Convert.ToString(item["guid"]))));
                var edited = touched.Where(record => !same.Contains(Guid.Parse(record.Guid))).Select(record => record.Name).Distinct().ToList();
                if (edited.Count == 0) return null;
                return Refused(_call, _work.Data, "edited in the IDE since cts read it: " + string.Join(", ", edited.Take(10)) + (edited.Count > 10 ? " and " + (edited.Count - 10) + " more" : "")
                    + "; nothing was written: run it again to carry that edit too");
            }

            // --force keeps the IDE's text on refs/cts/overwritten before anything is written.
            internal IDictionary<string, object> Preserve()
            {
                if (_work.ForceRecords.Count > 0)
                {
                    if (_work.IdeFiles == null) return Refused(_call, _work.Data, "cannot preserve the IDE's text before --force");
                    var viewRelative = ExportCommand.Relative(_work.Folder, _work.View);
                    var preserve = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                    foreach (var record in _work.ForceRecords)
                    {
                        var objectPath = record.ObjectPath;
                        var ide = objectPath == null ? null : At(_work.IdeObjects, objectPath);
                        // An object the IDE deleted (or moved away) has no text here to keep.
                        if (record.IdeDeleted || objectPath != null && ide == null) continue;
                        var path = string.IsNullOrEmpty(ide?.File) ? record.Path : ide.File;
                        if (!_work.IdeFiles.TryGetValue(path, out var bytes)) return Refused(_call, _work.Data, "cannot preserve the IDE's text for " + record.Name);
                        preserve[viewRelative == "." ? path : viewRelative.TrimEnd('/') + "/" + path] = bytes;
                    }
                    try { SyncBase.KeepOverwritten(_work.Folder, viewRelative, preserve); }
                    catch (Exception error) when (error is InvalidOperationException || error is IOException || error is UnauthorizedAccessException)
                    { return Refused(_call, _work.Data, "the IDE's text could not be saved to refs/cts/overwritten: " + error.Message); }
                }
                return null;
            }

            // The native deletes, then the new folders and the new containers (a
            // device, an application, a Trend Recording Manager), outer ones
            // first, so objects can be created or moved into them.  A native
            // delete is of an object with nothing below it, so it never takes a
            // text object along.
            void CreatePlaces()
            {
                foreach (var record in _work.NativeDeletes)
                    _call.Call("objects.delete", new Dictionary<string, object> { { "guid", record.Guid } });
                _nativeApplyMisses = new List<IDictionary<string, object>>();
                _nativeWrites = new List<NativeWrite>();
                var places = _work.FolderRecords.Where(record => record.Category == "added").Select(record => new { Key = FolderKey(record.Path), Container = (CompareRecord)null })
                    .Concat(_work.NativeImports.Where(IsContainer).Select(record => new { Key = FolderKey(record.Path), Container = record }));
                // A container the IDE did not take leaves the folders below it out too.
                var missed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var place in places.OrderBy(place => place.Key.Count(ch => ch == '/')).ToList())
                {
                    if (place.Container != null)
                    {
                        ImportNative(place.Container);
                        if (!_work.Created.ContainsKey(place.Key)) missed.Add(place.Key);
                        continue;
                    }
                    var parent = ParentKey(place.Key);
                    var parentGuid = parent.Length == 0 ? "" : _work.Created.TryGetValue(parent, out var newlyCreatedParent) ? newlyCreatedParent
                        : _work.IdeByPath.TryGetValue(parent, out var existingParent) ? existingParent : null;
                    if (parentGuid == null && missed.Contains(parent)) { missed.Add(place.Key); continue; }
                    if (parentGuid == null) throw new InvalidOperationException("validated new folder parent is missing: " + place.Key);
                    var parameters = Below(parentGuid, new Dictionary<string, object> { { "kind", "folder" }, { "name", Path.GetFileName(place.Key) } });
                    var own = FolderFile(place.Key);
                    if (own != null) parameters["guid"] = FolderGuid(own);
                    var reply = _call.Call("objects.create", parameters);
                    _work.Created[place.Key] = Convert.ToString(reply["guid"]);
                    _work.CreatedFolders.Add(place.Key);
                }
            }

            // The folder's file, view-relative: Name/.cds-object.xml, or Name.xml for an
            // empty one; null for a folder inferred from the directories.  A folder made
            // again keeps the guid it names, the one the files below it name.
            string FolderFile(string key) => new[] { key + "/.cds-object.xml", key + ".xml" }.FirstOrDefault(candidate => FolderGuid(candidate) != null);

            // The guid a folder's file on disk names, view-relative *path*; null for no folder's file there.
            string FolderGuid(string path)
            {
                var full = Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full)) return null;
                var xml = File.ReadAllText(full);
                return string.Equals((NativeMetaValue(xml, "TypeGuid") ?? "").Trim().Trim('{', '}'), ObjectKinds.FolderType, StringComparison.OrdinalIgnoreCase)
                    && Guid.TryParse(NativeMetaValue(xml, "Guid"), out var guid) ? guid.ToString() : null;
            }

            static bool IsContainer(CompareRecord record) => record.Path.EndsWith("/.cds-object.xml", StringComparison.OrdinalIgnoreCase);

            // The text objects: the places they go into, deletes, renames and
            // moves, recreated and new objects, every text write and build flag,
            // then the read-back.
            internal void ApplyTexts()
            {
                CreatePlaces();
                foreach (var rename in _work.Renames)
                {
                    // A member that goes along with its renamed owner keeps its guid
                    // there, which its settings find by its new key.
                    _work.IdeByPath[rename.Item.Key] = rename.Guid;
                    if (rename.WithParent) continue;
                    // A new member of the renamed object is made below it.
                    _work.Created[rename.Item.Key] = rename.Guid;
                    var parent = ParentKey(rename.Item.Key);
                    if (string.Equals(ParentKey(Convert.ToString(rename.DeletedRecord.ObjectPath)), parent, StringComparison.OrdinalIgnoreCase)) continue;
                    rename.ParentGuid = parent.Length == 0 ? "" : _work.Created.TryGetValue(parent, out var created) ? created
                        : _work.IdeByPath.TryGetValue(parent, out var existing) ? existing
                        : throw new InvalidOperationException("validated move target is missing: " + parent);
                }
                Apply(_call, _work.Deleted, _work.ForcedDeletes, _work.Renames, _work.Writes);
                foreach (var item in _work.ForcedCreateItems.OrderBy(item => item.Path.Length))
                {
                    CreateWithText(item, "restore");
                    _work.ForcedCreated.Add(item.Path.Last());
                }
                foreach (var item in _work.AddedItems.Select(pair => pair.Item))
                {
                    // A new container the IDE did not take leaves what is below it out too.
                    var parent = ParentKey(item.Key);
                    if (parent.Length > 0 && !_work.Created.ContainsKey(parent) && !_work.IdeByPath.ContainsKey(parent))
                    {
                        _nativeApplyMisses.Add(new Dictionary<string, object> { { "guid", "" }, { "name", item.Path.Last() }, { "path", item.File }, { "error", "its container " + parent + " was not created" } });
                        continue;
                    }
                    CreateWithText(item, "new object");
                }
                PlaceMemberFolders(_work.MemberFolders.Where(folder => !OfNativeImport(folder)));
                foreach (var pair in _work.Writes) WriteText(_call, pair.Guid, pair.Item, IdeObject(pair));
                // The pragma's settings the IDE does not have yet, a removed one
                // back to its default.
                _settings = new List<string>();
                foreach (var pair in _work.Writes)
                {
                    var ide = IdeObject(pair);
                    foreach (var setting in StPragma.Settings)
                    {
                        var value = StPragma.Value(pair.Item.Settings, setting);
                        if (value == StPragma.Value(ide?.Settings, setting)) continue;
                        _call.Call("objects.setfield", new Dictionary<string, object> { { "guid", pair.Guid }, { "prop", setting.Prop }, { "path", setting.Name }, { "value", value } });
                        _settings.Add(setting.Name);
                    }
                    if (MovesFolder(pair.Item, ide))
                    {
                        MoveToFolder(pair.Guid, pair.Item);
                        _settings.Add("Folder");
                    }
                }
                // A member kept as XML whose file names another folder below its
                // POU moves there (its file replaces it later, which leaves it where it is).
                foreach (var record in _work.NativeReplaces.Where(record => record.Folder != null))
                    _call.Call("objects.move", new Dictionary<string, object> { { "guid", GuidKey(record.Guid) }, { "parent_guid", MemberFolder(record.ParentKey, record.Folder) } });
                // A folder below a POU the disk deleted goes once the members are
                // out, the inner ones first; one that still holds a member stays.
                var tree = _work.GoneMemberFolders.Count == 0 ? null : _call.Call("project.tree", new Dictionary<string, object>());
                foreach (var folder in _work.GoneMemberFolders.OrderByDescending(folder => folder.Folder.Count(ch => ch == '/')))
                {
                    var node = Lineage(tree, folder.Guid)?.Last();
                    if (node == null) continue;
                    var held = Below(node).Where(inside => !IsFolderNode(inside)).Select(inside => Convert.ToString(inside["name"])).ToList();
                    if (held.Count == 0) _call.Call("objects.delete", new Dictionary<string, object> { { "guid", folder.Guid } });
                    else _nativeApplyMisses.Add(new Dictionary<string, object> { { "guid", folder.Guid }, { "name", folder.Folder }, { "path", folder.Path }, { "error", "it still holds " + string.Join(", ", held) } });
                }
                _readBack = _work.Writes.Count == 0 ? new List<IDictionary<string, object>>() : ReadBack(_call, _work.Writes);
            }

            // The folders below a POU whose files the disk holds; a folder the IDE
            // has keeps its guid, which its file on disk takes.
            void PlaceMemberFolders(IEnumerable<MemberFolder> folders)
            {
                foreach (var folder in folders)
                {
                    var guid = MemberFolder(folder.Owner, folder.Folder);
                    if (guid == null)
                        _nativeApplyMisses.Add(new Dictionary<string, object> { { "guid", "" }, { "name", folder.Folder }, { "path", folder.Path }, { "error", "its POU " + folder.Owner + " is not in the project" } });
                    else if (!_memberFolders.Any(item => string.Equals(item.Path, folder.Path, StringComparison.OrdinalIgnoreCase)))
                        _memberFolders.Add(new IdeFile { Guid = guid, Path = folder.Path });
                }
            }

            // Whether the POU of *folder* is one kept as XML this import makes, so the folder waits for it.
            bool OfNativeImport(MemberFolder folder) => _work.NativeImports.Any(record => string.Equals(record.Key, folder.Owner, StringComparison.OrdinalIgnoreCase));

            StViewObject IdeObject(TextWrite write) => IdeObjectOf(_work, write.Guid, write.Item);

            // Puts the member *guid* into the folder below its POU its pragma
            // names; out of any folder for none.
            void MoveToFolder(string guid, StViewObject item)
            {
                var owner = OwnerKey(item);
                var target = MemberFolder(owner, item.Folder) ?? throw new InvalidOperationException("validated owner is missing: " + owner);
                _call.Call("objects.move", new Dictionary<string, object> { { "guid", guid }, { "parent_guid", target } });
            }

            // The guid of the folder *folder* ("Outer/Inner") below the POU *owner*,
            // the POU's own for none, null for a POU the IDE lacks.  The levels the
            // POU lacks are made, each with the guid its file names when the disk
            // has one, and get their file beside the POU's file, as export writes it;
            // one the POU has under that guid is renamed and moved there instead.
            string MemberFolder(string owner, string folder)
            {
                var target = _work.Created.TryGetValue(owner, out var made) ? made : _work.IdeByPath.TryGetValue(owner, out var held) ? held : null;
                if (target == null || folder.Length == 0) return target;
                var pou = target;
                var tree = _call.Call("project.tree", new Dictionary<string, object>());
                foreach (var level in MemberFolderLevels(_work.Parsed, owner, folder, Lineage(tree, target)?.Last()))
                {
                    if (level.Node != null)
                    {
                        target = Convert.ToString(level.Node["guid"]);
                        continue;
                    }
                    var own = FolderGuid(level.File);
                    // The POU's folder of the file's guid under another name or
                    // elsewhere below the POU (a branch renamed or moved it) goes there.
                    var lineage = FolderBelowPou(tree, own, pou);
                    if (lineage != null)
                    {
                        if (!string.Equals(Convert.ToString(lineage.Last()["name"]), level.Name, StringComparison.Ordinal))
                            _call.Call("objects.rename", new Dictionary<string, object> { { "guid", own }, { "name", level.Name } });
                        if (GuidKey(Convert.ToString(lineage[lineage.Count - 2]["guid"])) != GuidKey(target))
                            _call.Call("objects.move", new Dictionary<string, object> { { "guid", own }, { "parent_guid", target } });
                        target = own;
                        _memberFolders.Add(new IdeFile { Guid = target, Path = level.File });
                        continue;
                    }
                    var parameters = new Dictionary<string, object> { { "kind", "folder" }, { "name", level.Name }, { "parent_guid", target } };
                    if (own != null) parameters["guid"] = own;
                    target = Convert.ToString(_call.Call("objects.create", parameters)["guid"]);
                    _memberFolders.Add(new IdeFile { Guid = target, Path = level.File });
                    _madeMemberFolders.Add((level.Name, level.File));
                }
                return target;
            }

            // Creates *item* with its text below its parent, one this run made or
            // one the IDE has; the planning checked both exist.
            IDictionary<string, object> Create(StViewObject item, string what)
            {
                var key = item.Key;
                var parent = item.Path.Length < 2 ? null : string.Join("/", item.Path.Take(item.Path.Length - 1));
                var parentGuid = parent == null ? "" : _work.Created.TryGetValue(parent, out var newParent) ? newParent
                    : _work.IdeByPath.TryGetValue(parent, out var existingParent) ? existingParent : null;
                if (parentGuid == null) throw new InvalidOperationException("validated " + what + " parent is missing: " + key);
                var kind = CreateKind(item.Kind);
                if (kind == null) throw new InvalidOperationException("validated " + what + " kind is missing: " + item.Kind);
                var parameters = Below(parentGuid, new Dictionary<string, object> { { "kind", kind }, { "name", item.Path.Last() } });
                // VAR_GLOBAL does not tell persistent or task-local variables from
                // a GVL: the pragma's TypeGuid does, and names the exact type.
                var typed = TypeKinds.All.Kind(item.TypeGuid);
                if (kind == "gvl" && TypeKinds.All.IsAmbiguous(typed, item.TypeGuid))
                {
                    parameters["kind"] = typed;
                    parameters["type_guid"] = item.TypeGuid.Trim().Trim('{', '}');
                }
                var declaration = StripPragma(item.Declaration);
                if (!string.IsNullOrWhiteSpace(declaration)) parameters["declaration"] = declaration;
                if (item.Implementation != null) parameters["implementation"] = item.Implementation;
                if (kind == "property") parameters["accessors"] = PropertyAccessors(_work.Parsed, item);
                var reply = _call.Call("objects.create", parameters);
                _work.Created[key] = Convert.ToString(reply["guid"]);
                return reply;
            }

            // Creates *item* and queues its text, and a property's accessors,
            // which its factory makes, with theirs.
            void CreateWithText(StViewObject item, string what)
            {
                var reply = Create(item, what);
                _work.Writes.Add(new TextWrite { Guid = Convert.ToString(reply["guid"]), Item = item });
                if (reply.TryGetValue("accessors", out var rawAccessors) && Items(rawAccessors) is var accessors && accessors.Any())
                    foreach (var accessor in accessors)
                    {
                        _work.CreatedAccessors.Add((Convert.ToString(accessor["name"]), item.File));
                        var accessorView = _work.Parsed.Objects.FirstOrDefault(candidate => candidate.Path.Length == item.Path.Length + 1
                            && candidate.Path.Take(item.Path.Length).SequenceEqual(item.Path, StringComparer.OrdinalIgnoreCase)
                            && string.Equals(candidate.Path.Last(), Convert.ToString(accessor["name"]), StringComparison.OrdinalIgnoreCase));
                        if (accessorView != null) _work.Writes.Add(new TextWrite { Guid = Convert.ToString(accessor["guid"]), Item = accessorView });
                    }
            }

            // The native objects below the places: imports, replaces.
            internal void ApplyNatives()
            {
                // A member of a POU kept as XML goes below the POU, imported first.
                foreach (var record in _work.NativeImports.Where(record => !IsContainer(record)).OrderBy(record => record.Path.Count(ch => ch == '/'))
                    .ThenBy(record => record.ParentKey?.Count(ch => ch == '/') ?? -1))
                    ImportNative(record);
                PlaceMemberFolders(_work.MemberFolders.Where(OfNativeImport));
                foreach (var record in _work.NativeReplaces)
                {
                    var path = record.Path;
                    var full = Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar));
                    // Both sides' edits, merged: the file gets them first, unless it changed
                    // meanwhile; then the object waits for the next sync.
                    if (record.Merged != null && !_work.Stamps.Write(full, (byte[])record.Merged)) continue;
                    var csv = CsvOf(path);
                    // The IDE's object at this place has another guid (a project's library
                    // manager it made again along with a visualization manager): an object
                    // keeps its guid, so the file takes the IDE's, as for one made meanwhile.
                    var text = File.ReadAllText(full);
                    var own = NativeMetaValue(text, "Guid")?.Trim('{', '}');
                    var ideGuid = Convert.ToString(record.Guid).Trim().Trim('{', '}');
                    if (!string.IsNullOrEmpty(own) && Guid.TryParse(ideGuid, out _) && !string.Equals(own, ideGuid, StringComparison.OrdinalIgnoreCase))
                        text = PlaceNative(_work.Stamps, full, text, own, ideGuid, NativeMetaValue(text, "ParentGuid"));
                    var content = WithRows(csv, text);
                    var parameters = new Dictionary<string, object> { { "guid", record.Guid }, { "xml", content } };
                    _work.NativeBefore.TryGetValue(Convert.ToString(record.Guid).Trim().Trim('{', '}'), out var before);
                    if (before != null)
                    {
                        var properties = NativePropertyChangesFromMeta(content, Convert.ToString(before["meta"]));
                        if (properties.Count > 0) parameters["properties"] = properties;
                    }
                    IDictionary<string, object> replaced;
                    try { replaced = _call.Call("objects.replace", parameters); }
                    catch (CliFailure error) when (error.Declined)
                    {
                        _nativeApplyMisses.Add(new Dictionary<string, object> { { "guid", Convert.ToString(record.Guid) }, { "name", record.Name }, { "path", path }, { "error", error.Message } });
                        continue;
                    }
                    // A Library Manager's libraries the IDE could not load: the build names what is missing.
                    foreach (var library in Items(replaced != null && replaced.ContainsKey("libraries") ? replaced["libraries"] : null))
                    {
                        if (!_work.Data.ContainsKey("libraries_not_loaded")) _work.Data["libraries_not_loaded"] = new List<object>();
                        library["hint"] = LibCommand.NotLoadedHint(full, Convert.ToString(library["name"]));
                        ((List<object>)_work.Data["libraries_not_loaded"]).Add(library);
                    }
                    _nativeWrites.Add(new NativeWrite { Guid = Convert.ToString(record.Guid), Name = record.Name, Path = path, Content = content, Before = JsonMap.Text(before, "object"), Csv = csv });
                }
            }

            // The files the disk and the IDE already agree on, though the base
            // does not (a file moved on both sides, one edit made on each): the
            // base takes them, so cts build does not name them as not imported.
            // A container file only the IDE has stays as it is: the export
            // writes it.  A settling sync plans only some differences, so it
            // takes none.
            IEnumerable<string> Agreed()
            {
                if (_work.Settling || !_work.HasBase || _work.IdeFiles == null) return Enumerable.Empty<string>();
                var differing = new HashSet<string>(_work.Changed.Select(record => record.Path), StringComparer.OrdinalIgnoreCase);
                return SyncBase.Changed(_work.Folder, ExportCommand.Relative(_work.Folder, _work.View), SyncBase.BaseRef)
                    .Where(file => !differing.Contains(file.Key) && (file.Value != null || !_work.IdeFiles.ContainsKey(file.Key)))
                    .Select(file => file.Key).ToList();
            }

            const string TrendRecordingType = "abf325da-edef-4010-9b49-0de4ec1bb653";

            // The object *guid* as its file has it; false, with the miss noted, when the IDE declines.
            bool Replace(string guid, string name, string path, string csv, string content)
            {
                try { _call.Call("objects.replace", new Dictionary<string, object> { { "guid", guid }, { "xml", WithRows(csv, content) } }); }
                catch (CliFailure error) when (error.Declined)
                {
                    _nativeApplyMisses.Add(new Dictionary<string, object> { { "guid", guid }, { "name", name }, { "path", path }, { "error", error.Message } });
                    return false;
                }
                return true;
            }

            // The view key of a native file: a container's folder, else the file without its extension.
            // Imports one new native object below its parent, the IDE's or one
            // this run made; a container's guid is the place for what is below it.
            void ImportNative(CompareRecord record)
            {
                var path = record.Path;
                var full = Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar));
                var content = File.ReadAllText(full);
                var csv = CsvOf(path);
                string parentGuid;
                if (record.Folder != null) parentGuid = MemberFolder(record.ParentKey, record.Folder);
                else if (record.ParentKey == null) parentGuid = Convert.ToString(record.ParentGuid);
                else _work.Created.TryGetValue(record.ParentKey, out parentGuid);
                if (parentGuid == null)
                {
                    _nativeApplyMisses.Add(new Dictionary<string, object> { { "guid", "" }, { "name", record.Name }, { "path", path }, { "error", "its container " + record.ParentKey + " was not created" } });
                    return;
                }
                IDictionary<string, object> reply;
                var replaced = false;
                try
                {
                    reply = _call.Call("objects.import", Below(parentGuid, new Dictionary<string, object> { { "xml", WithRows(csv, content) } }));
                }
                catch (CliFailure error) when (error.Declined)
                {
                    // The IDE made it along with an earlier one (a Trend Recording Manager its task): the file replaces it.
                    var made = TreeObjects(_call.Call("project.tree", new Dictionary<string, object>()), out _);
                    if (!made.TryGetValue(ContainerOrSelf(path), out var node))
                    {
                        _nativeApplyMisses.Add(new Dictionary<string, object> { { "guid", "" }, { "name", record.Name }, { "path", path }, { "error", error.Message } });
                        return;
                    }
                    reply = new Dictionary<string, object> { { "guid", node.Guid } };
                    content = PlaceNative(_work.Stamps, full, content, NativeMetaValue(content, "Guid"), node.Guid, parentGuid);
                    // One the IDE made as the file has it needs no write, and some it does not take
                    // (a visualization manager's style image pool: "No modification of styles imagepool").
                    if (!IdeHolds(_call, node.Guid, path, content) && !Replace(node.Guid, record.Name, path, csv, content)) return;
                    replaced = true;
                }
                var guid = Convert.ToString(reply["guid"]);
                parentGuid = Convert.ToString(reply.ContainsKey("parent_guid") ? reply["parent_guid"] : parentGuid);
                content = PlaceNative(_work.Stamps, full, content, NativeMetaValue(content, "Guid"), guid, parentGuid);
                // A Trend Recording the IDE makes stores every 10 s whatever its file says; a replace sets the file's interval.
                if (!replaced && string.Equals(NativeMetaValue(content, "TypeGuid").Trim('{', '}'), TrendRecordingType, StringComparison.OrdinalIgnoreCase)
                    && !Replace(guid, record.Name, path, csv, content)) return;
                if (IsContainer(record)) _work.Created[FolderKey(path)] = guid;
                else if (record.Key != null) _work.Created[record.Key] = guid;
                _nativeWrites.Add(new NativeWrite { Guid = guid, Name = NativeMetaValue(content, "Name"), Path = path, Content = content, Created = true, Csv = csv });
            }

            static string ContainerOrSelf(string path) => path.EndsWith("/.cds-object.xml", StringComparison.OrdinalIgnoreCase)
                ? FolderKey(path) : Path.ChangeExtension(path, null).Replace('\\', '/');

            // The .csv beside the .xml at *path*, null when it has none.
            string CsvOf(string path)
            {
                var csv = Path.ChangeExtension(path, ".csv").Replace('\\', '/');
                return File.Exists(Path.Combine(_work.View, csv.Replace('/', Path.DirectorySeparatorChar))) ? csv : null;
            }

            // *content* as the IDE is given it: a text list's with the rows of its *csv*.
            string WithRows(string csv, string content) => csv == null || !TextListRows.IsTextList(NativeMetaValue(content, "TypeGuid")) ? content
                : TextListRows.With(content, File.ReadAllText(Path.Combine(_work.View, csv.Replace('/', Path.DirectorySeparatorChar)))) ?? content;

            // The text lists, row by row, each read back.
            internal void ApplyTextLists()
            {
                _updatedFieldObjects = new List<string>();
                foreach (var planFields in _work.CsvPlans)
                {
                    if (planFields.UnappliedError != null)
                    {
                        _work.FieldReadBack.Add(new Dictionary<string, object> { { "guid", planFields.Guid }, { "name", planFields.Name }, { "path", planFields.Path }, { "error", planFields.UnappliedError } });
                        continue;
                    }
                    try
                    {
                    // Both sides' rows, merged: the file gets them first, unless it changed
                    // meanwhile; then the list waits for the next sync.
                    var full = Path.Combine(_work.View, planFields.Path.Replace('/', Path.DirectorySeparatorChar));
                    if (planFields.Merged != null && !_work.Stamps.Write(full, planFields.Merged)) continue;
                    // Planned again against the IDE as it is now: the object's .xml, imported
                    // above, may already hold the rows the csv adds.
                    var text = File.ReadAllText(full);
                    var ideLeaves = FlattenFields(JsonMap.Value(_call.Call("objects.fields", new Dictionary<string, object> { { "guid", planFields.Guid } }), "fields"));
                    var plan = planFields.Group != null ? PlanAlarmMessages(text, _work.IdeFiles[planFields.Path], ideLeaves) : PlanTextList(text, ideLeaves);
                    if (plan.Error != null)
                    {
                        _work.FieldReadBack.Add(new Dictionary<string, object> { { "guid", planFields.Guid }, { "name", planFields.Name }, { "path", planFields.Path }, { "error", plan.Error } });
                        continue;
                    }
                    foreach (var index in plan.Removes)
                        _call.Call("objects.listremove", new Dictionary<string, object> { { "guid", planFields.Guid }, { "path", "TextList" }, { "index", index } });
                    foreach (var insert in plan.Inserts)
                        _call.Call("objects.listadd", new Dictionary<string, object> { { "guid", planFields.Guid }, { "path", "TextList" }, { "at", insert.At }, { "fields", insert.Fields } });
                    var currentLeaves = FlattenFields(JsonMap.Value(_call.Call("objects.fields", new Dictionary<string, object> { { "guid", planFields.Guid } }), "fields"));
                    var currentPlan = planFields.Group != null ? plan : PlanTextList(text, currentLeaves);
                    if (currentPlan.Error != null)
                    {
                        _work.FieldReadBack.Add(new Dictionary<string, object> { { "guid", planFields.Guid }, { "name", planFields.Name }, { "path", planFields.Path }, { "error", currentPlan.Error } });
                        continue;
                    }
                    foreach (var pair in currentPlan.DiskLeaves)
                        if (pair.Value != null && !string.Equals(Convert.ToString(currentLeaves.ContainsKey(pair.Key) ? currentLeaves[pair.Key] : null), pair.Value, StringComparison.Ordinal))
                            _call.Call("objects.setfield", new Dictionary<string, object> { { "guid", planFields.Guid }, { "path", pair.Key }, { "value", pair.Value } });
                    _updatedFieldObjects.Add(planFields.Name);
                    var readReply = _call.Call("objects.fields", new Dictionary<string, object> { { "guid", planFields.Guid } });
                    var readLeaves = FlattenFields(readReply.TryGetValue("fields", out var readFields) ? readFields : null);
                    var miss = currentPlan.DiskLeaves.FirstOrDefault(pair => pair.Value != null
                        && !string.Equals(Convert.ToString(readLeaves.ContainsKey(pair.Key) ? readLeaves[pair.Key] : null), pair.Value, StringComparison.Ordinal));
                    if (miss.Key != null)
                        _work.FieldReadBack.Add(new Dictionary<string, object> { { "guid", planFields.Guid }, { "name", planFields.Name }, { "path", planFields.Path }, { "parts", new[] { miss.Key } } });
                    }
                    catch (CliFailure error) when (error.Declined)
                    {
                        _work.FieldReadBack.Add(new Dictionary<string, object> { { "guid", planFields.Guid }, { "name", planFields.Name }, { "path", planFields.Path }, { "error", error.Message } });
                    }
                }
            }

            // What landed goes to disk and the sync base; the answer names it all.
            internal IDictionary<string, object> Finish()
            {
                var nativeReadBack = ReadBackNative(_call, _nativeWrites);
                _readBack.AddRange(nativeReadBack);
                _readBack.AddRange(_nativeApplyMisses);
                _readBack.AddRange(_work.FieldReadBack);
                foreach (var key in _work.FolderDeletes)
                    if (_work.IdeByPath.TryGetValue(key, out var folderGuid)) _call.Call("objects.delete", new Dictionary<string, object> { { "guid", folderGuid } });
                // A folder its last object's delete emptied keeps at most its own file on disk; that goes with it.
                foreach (var key in _work.EmptiedFolders.OrderByDescending(key => key.Count(ch => ch == '/')))
                {
                    var folder = Path.Combine(_work.View, key.Replace('/', Path.DirectorySeparatorChar));
                    if (!Directory.Exists(folder)) continue;
                    _work.Stamps.Delete(key + "/.cds-object.xml");
                    if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                }
                var unappliedGuids = new HashSet<string>(_readBack.Select(item => Convert.ToString(item["guid"])), StringComparer.OrdinalIgnoreCase);
                var landedLists = _work.CsvPlans.Where(item => !_work.FieldReadBack.Any(miss => Equals(miss["guid"], item.Guid))).ToList();
                // A container the IDE changed or added (a new device, its application)
                // has its .cds-object.xml like any native object.
                // A conflict that took the IDE's side (--take) goes to its file in an import too.
                var ideNativeFiles = (_work.Syncing
                    ? _work.NativeRecords.Concat(_work.FolderRecords).Where(record => record.Category == "ide_changed" && !string.IsNullOrEmpty(record.Guid))
                    : Enumerable.Empty<CompareRecord>())
                    .Concat(_work.NativeIdeTaken).Select(record => new IdeFile { Guid = record.Guid, Path = record.Path, Csv = record.Path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase),
                        Settings = _work.SettingsFiles.ContainsKey(record.Path) }).ToList();
                if (_work.Syncing)
                    ideNativeFiles.AddRange(_work.CsvRecords.Where(record => record.Category == "ide_changed" && !string.IsNullOrEmpty(record.Guid))
                        .Select(record => new IdeFile { Guid = record.Guid, Path = record.Path, Csv = true }));
                var landedFiles = _nativeWrites.Where(item => !unappliedGuids.Contains(item.Guid)).Select(item => new IdeFile { Guid = item.Guid, Path = item.Path })
                    .Concat(_nativeWrites.Where(item => item.Csv != null && !unappliedGuids.Contains(item.Guid)).Select(item => new IdeFile { Guid = item.Guid, Path = item.Csv, Csv = true }))
                    .Concat(landedLists.Where(item => item.Group == null || item.XmlPath != null)
                        .Select(item => new IdeFile { Guid = item.Guid, Path = item.XmlPath ?? Path.ChangeExtension(item.Path, ".xml") }))
                    .Concat(landedLists.Select(item => new IdeFile { Guid = item.Group ?? item.Guid, Path = item.Path, Csv = true }))
                    .Concat(_settingsLanded.Where(write => !unappliedGuids.Contains(write.Guid)).Select(write => new IdeFile { Guid = write.Guid, Path = write.Record.Path, Settings = true }))
                    .ToList();
                // A folder the import made gets its file as export writes it, so the next export adds none;
                // a file already there (a renamed folder's) still names the old folder's guid and name.
                var newFolders = _work.CreatedFolders.Select(key => new IdeFile { Guid = _work.Created[key], Path = FolderFile(key) ?? key + "/.cds-object.xml" }).ToList();
                // A member the text moved to another folder below its POU takes its settings file
                // along: the old one goes, also when the disk changed it, and the IDE's lands at its new name.
                var movedSettings = _work.SettingsMoves.Where(move => !unappliedGuids.Contains(move.Guid))
                    .SelectMany(move => new[] { new IdeFile { Path = move.From, Settings = true }, new IdeFile { Guid = move.Guid, Path = move.To, Settings = true } });
                var toDisk = WriteIdeFiles(_call, _work.View, _work.Stamps, movedSettings.Concat(landedFiles).Concat(ideNativeFiles).Concat(newFolders).Concat(_memberFolders).ToList());
                foreach (var path in _work.IdeNewTextFiles)
                {
                    var full = Path.Combine(_work.View, path.Replace('/', Path.DirectorySeparatorChar));
                    var members = _work.IdeNewTextObjects.Where(item => item.File.Equals(path, StringComparison.OrdinalIgnoreCase)
                        && IsStMember(item.Kind)
                        && (!item.IsAccessor || !_work.IdeNewTextObjects.Any(parent => parent.Kind == "PROPERTY"
                            && parent.Path.Length + 1 == item.Path.Length && item.Path.Take(parent.Path.Length).SequenceEqual(parent.Path, StringComparer.OrdinalIgnoreCase))))
                        .OrderBy(item => item.DeclarationLine).ToList();
                    if (File.Exists(full) && members.Count > 0)
                        foreach (var member in members) AppendNewMember(_work.Stamps, full, _work.IdeFiles[path], member);
                    else _work.Stamps.Write(full, _work.IdeFiles[path]);
                }
                foreach (var edit in _work.MergeFiles.Where(edit => !unappliedGuids.Contains(edit.Guid)))
                    ReplaceObjectParts(_work.View, _work.Stamps, edit.Original, edit.Merged);
                foreach (var edit in _work.IdeToDisk.Where(edit => !unappliedGuids.Contains(edit.Guid)))
                    ReplaceObjectParts(_work.View, _work.Stamps, edit.Original, edit.Merged);
                var ideRemovedFiles = _work.Syncing && !_call.Options.Params.ContainsKey("force") ? RemoveIdeDeleted() : new List<string>();
                var carriedFiles = _work.Writes.Where(pair => !unappliedGuids.Contains(pair.Guid)).Select(pair => pair.Item.File)
                    .Concat(_nativeWrites.Where(item => !unappliedGuids.Contains(item.Guid)).SelectMany(item => new[] { item.Path, item.Csv }).Where(path => path != null))
                    .Concat(_work.CsvGone)
                    .Concat(_work.CsvPlans.Where(item => !_work.FieldReadBack.Any(miss => Equals(miss["guid"], item.Guid))).Select(item => item.Path))
                    .Concat(_work.Deleted.Select(record => record.Path))
                    .Concat(_work.NativeDeletes.Select(record => record.Path))
                    .Concat(_work.NativeGone.Select(record => record.Path))
                    .Concat(_work.GoneMemberFolders.Where(folder => !unappliedGuids.Contains(folder.Guid)).Select(folder => folder.Path))
                    .Concat(_settingsLanded.Where(write => !unappliedGuids.Contains(write.Guid)).Select(write => write.Record.Path))
                    .Concat(ideNativeFiles.Select(item => item.Path))
                    .Concat(ideRemovedFiles)
                    .Concat(_work.Renames.Select(rename => rename.DeletedRecord.Path))
                    .Concat(_work.ForceRecords.Where(record => _work.ForcedDeletedNames.Contains(record.Name)).Select(record => record.Path))
                    .Concat(_work.FolderRecords.Select(record => record.Path))
                    .Concat(newFolders.Select(item => item.Path))
                    .Concat(_memberFolders.Select(item => item.Path))
                    .Concat(_work.EmptiedFolders.Select(key => key + "/.cds-object.xml"))
                    .Concat(_work.FolderForms)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var partialFile in _work.Writes.Where(pair => unappliedGuids.Contains(pair.Guid)).Select(pair => pair.Item.File))
                    carriedFiles.RemoveAll(path => path.Equals(partialFile, StringComparison.OrdinalIgnoreCase));
                foreach (var partialFile in _nativeWrites.Where(item => unappliedGuids.Contains(item.Guid)).Select(item => item.Path))
                    carriedFiles.RemoveAll(path => path.Equals(partialFile, StringComparison.OrdinalIgnoreCase));
                foreach (var partialFile in _work.CsvPlans.Where(item => _work.FieldReadBack.Any(miss => Equals(miss["guid"], item.Guid))).Select(item => item.Path))
                    carriedFiles.RemoveAll(path => path.Equals(partialFile, StringComparison.OrdinalIgnoreCase));
                foreach (var conflictFile in _work.Conflicts.Select(conflict => Convert.ToString(conflict["path"]))
                    .Distinct(StringComparer.OrdinalIgnoreCase))
                    carriedFiles.RemoveAll(path => path.Equals(conflictFile, StringComparison.OrdinalIgnoreCase));
                carriedFiles.AddRange(toDisk);
                carriedFiles.AddRange(_work.IdeNewTextFiles);
                carriedFiles.AddRange(_work.IdeToDisk.Select(edit => edit.Original.File));
                carriedFiles.AddRange(Agreed());
                // From another project file's sync, an import that carried every
                // difference makes the disk this project's base.
                var takesOver = _work.OtherProject != null && _work.Conflicts.Count == 0 && unappliedGuids.Count == 0;
                var baseName = CarryBase(_work.Folder, _work.View, carriedFiles, takesOver, _work.Stamps);
                if (takesOver) SyncBase.SaveProject(_work.Folder, _call.Hello.ProjectPath);
                var output = BuildPayload(_call, _work.Data, _work.AddedItems, _work.CreatedAccessors, _work.CreatedFolders, _work.Updated,
                    _work.ForcedCreateItems, _work.ForcedCreated, _work.Renames, _settings, _readBack, _work.ForceRecords, baseName);
                output["syncing"] = _work.Syncing;
                if (_work.Stamps.Changed.Count > 0) output["changed_meanwhile"] = _work.Stamps.Changed.ToList();
                output["to_disk"] = toDisk;
                if (_work.IdeToDisk.Count > 0) output["to_disk"] = toDisk.Concat(_work.IdeToDisk.Select(edit => edit.Original.File)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (_work.IdeNewTextObjects.Count > 0) output["to_disk"] = ((IEnumerable<string>)output["to_disk"])
                    .Concat(_work.IdeNewTextObjects.Select(item => item.Key)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                // The .xml beside a .st the IDE needs no more removes settings, not the object.
                var ideRemoved = _work.Changed.Where(record => ComparePlanner.IdeDeleted(record) && !_work.SettingsFiles.ContainsKey(record.Path)).Select(record => record.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (_work.Syncing && ideRemoved.Count > 0) output["ide_removed"] = ideRemoved;
                // What only the IDE changed stays as the IDE has it: the run names it, as compare does.
                var ideKept = _work.Syncing || _call.Options.Params.ContainsKey("force") ? new List<IDictionary<string, object>>()
                    : _work.Changed.Where(record => record.Category == "ide_changed").Select(record => record.Answer()).ToList();
                if (ideKept.Count > 0) output["ide_changed"] = ideKept;
                // One the IDE changed or deleted leaves it with other code than the folder's, so the run is
                // partial; one only the IDE has does not, the folder takes it when cts sync runs.
                // So does one both changed that the planner left, its IDE text an earlier sync's.
                var left = ideKept.Count == 0 ? new List<CompareRecord>()
                    : _work.Changed.Where(record => record.Category == "ide_changed" && !ComparePlanner.IdeAdded(record)).ToList();
                var older = IdeOlder(_work, left).Concat(_work.IdeOlderLeft).Select(record => record.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                left.AddRange(_work.IdeOlderLeft);
                if (left.Count > 0)
                {
                    output["ide_left"] = left.Select(record => record.Answer()).ToList();
                    if (older.Count > 0) output["ide_older"] = older;
                    output["partial"] = true;
                }
                output["merged"] = _work.Merged;
                if (_work.Conflicts.Count > 0)
                {
                    output["conflicts"] = _work.Conflicts;
                    output["partial"] = true;
                    output["partial_reason"] = _work.Conflicts.Count + " object(s) changed both in the IDE and on disk since the last sync, left as they are: "
                        + string.Join(", ", _work.Conflicts.Select(item => item["name"]))
                        + ". " + ConflictNext(_call) + (_work.ToolNote == null ? "" : " " + _work.ToolNote + ".");
                }
                output["created_native_objects"] = _work.CreatedFolders.Select(Path.GetFileName).Concat(_madeMemberFolders.Select(folder => folder.Name))
                    .Concat(_nativeWrites.Where(item => item.Created).Select(item => item.Name)).ToList();
                output["updated_native_objects"] = _nativeWrites.Where(item => !item.Created).Select(item => item.Name).ToList();
                output["updated_field_objects"] = _updatedFieldObjects;
                output["updated_settings"] = _updatedSettings;
                output["deleted_objects"] = DeletedObjects(_work, unappliedGuids);
                var createdObjects = output["created_objects"] as IList<object>;
                if (createdObjects != null)
                    createdObjects = createdObjects.Concat(_madeMemberFolders.Select(folder => Made(folder.Name, folder.Path)))
                        .Concat(_nativeWrites.Where(item => item.Created).Select(item => Made(item.Name, item.Path))).ToList();
                if (createdObjects != null) output["created_objects"] = createdObjects;
                if (_work.Conflicts.Count == 0 && unappliedGuids.Count == 0 && !output.ContainsKey("ide_left") && !_work.Settling) ProjectSource.Mark(_call, _work.Folder, _work.View, output);
                if (_call.Options.Params.ContainsKey("save") && _readBack.Count == 0 && _work.Conflicts.Count == 0
                    && (_work.Writes.Count > 0 || _work.Deleted.Count > 0 || _work.ForcedDeletes.Count > 0 || _work.FolderDeletes.Count > 0 || _work.Renames.Count > 0 || _settings.Count > 0
                        || _nativeWrites.Count > 0 || _work.NativeDeletes.Count > 0 || _work.GoneMemberFolders.Count > 0 || _work.CreatedFolders.Count > 0 || _madeMemberFolders.Count > 0 || _updatedFieldObjects.Count > 0
                        || _updatedSettings.Count > 0))
                {
                    try { _call.Call("project.save", new Dictionary<string, object>()); output["saved"] = true; }
                    catch (CliFailure error) when (error.Declined) { output["save_error"] = error.Message; }
                }
                return output;
            }
        }
    }
}
