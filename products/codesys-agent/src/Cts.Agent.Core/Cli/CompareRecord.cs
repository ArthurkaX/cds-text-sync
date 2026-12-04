using System.Collections.Generic;

namespace Cts.Cli
{
    internal sealed class CompareRecord
    {
        internal string Name;
        internal string Path;
        internal string Category;
        internal string Reason;
        internal IList<string> Parts;
        internal string Guid;
        internal bool HasGuid;
        internal bool IdeChanged;
        //: Only the base and the disk have it: the IDE deleted it.
        internal bool IdeDeleted;
        internal bool Merges;
        //: Both sides' edits joined, for the import to carry: an .xml by element, a .csv by line.
        internal byte[] Merged;
        internal string ObjectPath;
        internal long? Timestamp;
        internal string Kind;
        internal string ParentGuid;
        internal string ParentKey;
        //: A native object's view key, once the import plans to make it: what is below it goes below the object it made.
        internal string Key;
        //: The folder below its POU (ParentKey) a native member goes into, "Outer/Inner", "" for right below it; null for none.
        internal string Folder;

        internal IDictionary<string, object> Answer()
        {
            var answer = new Dictionary<string, object> { { "name", Name }, { "path", Path } };
            if (Reason != null) answer["reason"] = Reason;
            if (IdeChanged) answer["ide_changed"] = true;
            if (IdeDeleted) answer["ide_deleted"] = true;
            if (Merges) answer["merges"] = true;
            if (Guid != null) answer["guid"] = Guid;
            if (Parts != null && Parts.Count > 0) answer["parts"] = Parts;
            return answer;
        }
    }

    internal sealed class ComparePlan
    {
        internal IDictionary<string, object> Payload;
        internal IDictionary<string, object> Summary;
        internal IDictionary<string, byte[]> IdeFiles;
        internal IList<Cts.Sync.StViewObject> IdeObjects;
        internal IList<Cts.Sync.StViewObject> BaseObjects;
        internal IList<CompareRecord> Records;
    }
}
