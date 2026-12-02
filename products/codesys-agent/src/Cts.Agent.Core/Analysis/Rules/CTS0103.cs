using System.Collections.Generic;
using System.Linq;

namespace Cts.Analysis.Rules
{
    // A global structure, array or string one task writes and another reads:
    // the copy is not one machine instruction, so a reader that interrupts
    // the writer, or is interrupted by it, sees part old and part new.
    internal sealed class CTS0103 : Rule
    {
        internal CTS0103() : base("CTS0103", "Structured global shared between tasks", Analysis.Severity.Suspicious, "Concurrency", "A structure, array or string one task writes and another reads may be seen half updated.", Analysis.Kinds.Gvl, Analysis.Kinds.GvlPersistent, Analysis.Kinds.Program)
        {
            Requires = new[] { Needs.Declarations, Needs.ExecutionGraph };
        }

        internal override bool PerUnit => false;

        internal override IEnumerable<Finding> Check(RuleContext context)
        {
            var visible = new HashSet<string>(context.Units.Select(unit => unit.Id));
            foreach (var hazard in context.Tasks.Hazards.Where(hazard => hazard.Kind == TaskHazard.Torn && visible.Contains(hazard.Unit.Id)))
            {
                var member = hazard.Shared.Member;
                var offset = hazard.Unit.MemberOffset(member);
                yield return Finding.In(hazard.Unit, "'" + hazard.Name + "' is " + hazard.What + " written by " + (hazard.Tasks.Count > 1 ? "tasks " : "task ") + hazard.Shared.Sites(hazard.Tasks, hazard.Which)
                    + " and read by " + hazard.Shared.Sites(hazard.Readers, hazard.Reads)
                    + "; a read that overlaps the write sees part old and part new values",
                    offset, offset + member.Name.Length, member.Name, member.Name + " : " + member.Type);
            }
        }
    }
}
