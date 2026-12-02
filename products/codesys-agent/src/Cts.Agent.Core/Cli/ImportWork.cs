using System.Collections.Generic;
using Cts.Sync;

namespace Cts.Cli
{
    internal static partial class ImportCommand
    {
        // The data planned for one import and consumed by its apply phase.
        internal sealed class ImportWork
        {
            internal bool Syncing, Settling;
            internal IDictionary<string, object> Data;
            internal IDictionary<string, byte[]> IdeFiles;
            internal IList<StViewObject> IdeObjects;
            internal List<CompareRecord> Changed;
            internal string OtherProject, Folder, View;
            // The view's files before the planner read them, to tell a file changed meanwhile.
            internal ViewStamps Stamps;
            internal bool HasBase;
            internal string ToolNote;
            internal StViewResult Parsed;
            internal Dictionary<string, TreeObject> IdeNodes;
            internal Dictionary<string, string> IdeByPath, IdePathByGuid;
            internal List<CompareRecord> ForceRecords, StRecords, FolderRecords, Deleted, NativeRecords, CsvRecords;
            // The deleted objects below another deleted one, which go with it.
            internal List<CompareRecord> DeletedMembers;
            internal List<IDictionary<string, object>> FieldReadBack, Conflicts;
            // The objects both changed whose IDE text an earlier sync recorded, left as they are on both sides.
            internal List<CompareRecord> IdeOlderLeft;
            internal List<CompareRecord> NativeDeletes, NativeGone, NativeImports, NativeReplaces, NativeIdeTaken;
            internal List<TextListPlan> CsvPlans;
            internal List<AddedText> AddedItems;
            // The accessors a property's create made, each with its property's file.
            internal List<(string Name, string Path)> CreatedAccessors;
            internal List<string> Updated, ForcedDeletes, ForcedDeletedNames, CreatedFolders, ForcedCreated, CsvGone, Merged, IdeNewTextFiles;
            internal List<StViewObject> ForcedCreateItems, IdeNewTextObjects;
            internal List<TextWrite> Writes;
            internal List<MergeFileEdit> MergeFiles, IdeToDisk;
            internal List<RenameText> Renames;
            internal List<MemberFolder> MemberFolders;
            // The folders below a POU whose file the disk deleted, which go once their members are out.
            internal List<MemberFolder> GoneMemberFolders;
            // The IDE's tree as the plan read it, the folders below a POU in it.
            internal IDictionary<string, object> IdeTree;
            // The IDE's folders the import deletes, deepest first, and of them those whose last object leaves.
            internal List<string> FolderDeletes, EmptiedFolders, FolderForms;
            internal Dictionary<string, string> Created;
            // The IDE export of each native to replace before the write.
            internal Dictionary<string, IDictionary<string, object>> NativeBefore;
            // The .xml files that hold a text object's settings, each with that object's key, and the settings to carry.
            internal Dictionary<string, string> SettingsFiles;
            internal List<SettingsWrite> SettingsWrites;
            // The settings files of members the text puts into another folder below their POU: each object's guid, the file and its name there.
            internal List<(string Guid, string From, string To)> SettingsMoves;
        }

        // A text object's settings .xml to carry into the IDE: its properties set
        // as the file has them, or, for a file the disk removed (*Clear*), taken out.
        internal sealed class SettingsWrite
        {
            internal CompareRecord Record;
            internal string Key;
            internal bool Clear;
            // Whether the plan checked the file against the IDE's object: one the
            // import makes or renames had none there yet, so the read-back checks it.
            internal bool Checked;
            // The object's guid in the IDE, once the import found or made it.
            internal string Guid;
        }
    }
}
