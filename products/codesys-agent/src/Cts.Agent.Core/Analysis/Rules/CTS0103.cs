using System.Collections.Generic;
using System.Linq;

namespace Cts.Analysis.Rules
{
    // A global structure, array or string one task writes and another reads:
    // the copy is not one machine instruction, so a reader that interrupts
    // the writer, or is interrupted by it, sees part old and part new.
    internal sealed class CTS0103 : Rule
    {
        internal CTS0103() : base("CTS0103", "Structured global shared between tasks", Analysis.Severity.Suspicious, "Concurrency", "A structure, array or string one task writes and another reads may be seen half updated.", Analysis.Kinds.Gvl, Analysis.Kinds.GvlPersistent)
        {
            Requires = new[] { Needs.Declarations, Needs.ExecutionGraph };
        }

        internal override bool PerUnit => false;

        internal override IEnumerable<Finding> Check(RuleContext context)
        {
            var visible = new HashSet<string>(context.Units.Select(unit => unit.Id));
            foreach (var shared in context.Tasks.Globals.Where(shared => visible.Contains(shared.Gvl.Id)))
            {
                var what = Structured(shared.Member.Type, context.Snapshot);
                if (what == null) continue;
                foreach (var tasks in TaskAccess.ByApplication(shared.ByTask.Keys))
                {
                    var writers = shared.Writers.Where(tasks.Contains).ToList();
                    // Two writers are CTS0102's.
                    if (writers.Count != 1) continue;
                    var readers = shared.Readers.Where(task => tasks.Contains(task) && task != writers[0]).ToList();
                    if (readers.Count == 0) continue;
                    var offset = shared.Gvl.MemberOffset(shared.Member);
                    yield return Finding.In(shared.Gvl,
                        "'" + shared.Path + "' is " + what + " written by task " + shared.Sites(writers, access => access.Write)
                        + " and read by " + shared.Sites(readers, access => !access.Write)
                        + "; a read that overlaps the write sees part old and part new values",
                        offset, offset + shared.Member.Name.Length, shared.Member.Name, shared.Member.Name + " : " + shared.Member.Type);
                }
            }
        }

        // "a structure", "an array", "a string", or null for a type one
        // access reads or writes whole.
        static string Structured(string type, Snapshot snapshot)
        {
            for (var depth = 0; depth < 8 && !string.IsNullOrWhiteSpace(type); depth++)
            {
                var shape = StDeclarations.ClassifyType(type);
                if (shape.Kind == "array") return "an array";
                if (shape.Kind == "scalar") return shape.Base == "STRING" || shape.Base == "WSTRING" ? "a string" : null;
                var named = snapshot.ByName(Snapshot.LastSegment(shape.Name)).FirstOrDefault(unit => Analysis.Kinds.Type.Contains(unit.Kind));
                if (named == null) return null;
                if (named.Kind == Analysis.Kinds.Struct || named.Kind == Analysis.Kinds.Union) return "a structure";
                if (named.Kind != Analysis.Kinds.Alias) return null;
                type = named.Dut?.Base;
            }
            return null;
        }
    }
}
