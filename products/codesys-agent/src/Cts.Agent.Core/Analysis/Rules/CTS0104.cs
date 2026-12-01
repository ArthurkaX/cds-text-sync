using System.Collections.Generic;
using System.Linq;

namespace Cts.Analysis.Rules
{
    // One program, or one function block instance a GVL or a program declares, run by
    // two or more tasks of one application: its variables are one set both
    // change, and a task can interrupt the other in the middle of its code.
    internal sealed class CTS0104 : Rule
    {
        internal CTS0104() : base("CTS0104", "Program or global instance run from several tasks", Analysis.Severity.Danger, "Concurrency", "A program, or a function block instance of a GVL or a program, runs in two or more tasks and shares its state between them.", Analysis.Kinds.Program, Analysis.Kinds.Gvl, Analysis.Kinds.GvlPersistent)
        {
            Requires = new[] { Needs.Declarations, Needs.ExecutionGraph };
        }

        internal override bool PerUnit => false;

        internal override IEnumerable<Finding> Check(RuleContext context)
        {
            var visible = new HashSet<string>(context.Units.Select(unit => unit.Id));
            foreach (var hazard in context.Tasks.Hazards.Where(hazard => (hazard.Kind == TaskHazard.Program || hazard.Kind == TaskHazard.Instance) && visible.Contains(hazard.Unit.Id)))
            {
                if (hazard.Kind == TaskHazard.Program)
                {
                    var header = hazard.Unit.Header;
                    int? at = header.Success ? hazard.Unit.DeclarationStart + header.Groups["name"].Index : (int?)null;
                    yield return Finding.In(hazard.Unit,
                        "PROGRAM '" + hazard.Name + "' runs in " + hazard.Tasks.Count + " tasks: " + TaskAccess.List(hazard.Tasks.Select(task => task.Describe()))
                        + "; they share its variables, and one can interrupt the other mid-cycle",
                        at, at + hazard.Name.Length, hazard.Name, "PROGRAM");
                    continue;
                }
                var member = hazard.Shared.Member;
                var offset = hazard.Unit.MemberOffset(member);
                yield return Finding.In(hazard.Unit, "instance '" + hazard.Name + "' is called by " + hazard.Tasks.Count + " tasks: " + hazard.Shared.Sites(hazard.Tasks, hazard.Which)
                    + "; its state is one set both change, and one can interrupt the other mid-call",
                    offset, offset + member.Name.Length, member.Name, member.Name + " : " + member.Type);
            }
        }
    }
}
