using System.Collections.Generic;
using System.Linq;

namespace Cts.Analysis.Rules
{
    // A global variable the code of two or more tasks of one application
    // assigns: a task that interrupts another's update loses or mixes the
    // values.
    internal sealed class CTS0102 : Rule
    {
        internal CTS0102() : base("CTS0102", "Global written from several tasks", Analysis.Severity.Suspicious, "Concurrency", "A global variable is assigned by code that two or more tasks run.", Analysis.Kinds.Gvl, Analysis.Kinds.GvlPersistent, Analysis.Kinds.Program)
        {
            Requires = new[] { Needs.Declarations, Needs.ExecutionGraph };
        }

        internal override bool PerUnit => false;

        internal override IEnumerable<Finding> Check(RuleContext context)
        {
            var visible = new HashSet<string>(context.Units.Select(unit => unit.Id));
            foreach (var hazard in context.Tasks.Hazards.Where(hazard => hazard.Kind == TaskHazard.Written && visible.Contains(hazard.Unit.Id)))
            {
                var member = hazard.Shared.Member;
                var offset = hazard.Unit.MemberOffset(member);
                yield return Finding.In(hazard.Unit, "'" + hazard.Name + "' is written by " + hazard.Tasks.Count + " tasks: " + hazard.Shared.Sites(hazard.Tasks, hazard.Which)
                    + "; a task that interrupts another's update loses or mixes the values",
                    offset, offset + member.Name.Length, member.Name, member.Name + " : " + member.Type);
            }
        }
    }
}
