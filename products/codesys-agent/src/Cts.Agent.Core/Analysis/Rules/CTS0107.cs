using System;
using System.Collections.Generic;
using System.Linq;

namespace Cts.Analysis.Rules
{
    // Two folders that use each other, where one side does so only a few
    // times: those few references tie the folders into one, and are the
    // ones to cut.
    internal sealed class CTS0107 : Rule
    {
        internal CTS0107() : base("CTS0107", "Folders that use each other", Analysis.Severity.Style, "Structure", "A folder refers to another only a few times while that one refers back to it many times.", "POU")
        {
            Requires = new[] { Needs.Declarations, Needs.ExecutionGraph };
            Options["few"] = 3;
            Options["many"] = 10;
        }

        internal override bool PerUnit => false;

        internal override IEnumerable<Finding> Check(RuleContext context)
        {
            var few = context.Option<int>("few");
            var many = context.Option<int>("many");
            var visible = new HashSet<string>(context.Units.Select(unit => unit.Id));
            var structure = context.Structure;
            foreach (var loop in structure.Loops())
            {
                var back = ProjectStructure.Distinct(loop.Back);
                var forth = ProjectStructure.Distinct(loop.Forth);
                if (back > few || forth < many) continue;
                // One finding per object that makes the use, naming each.
                foreach (var uses in loop.Back.Where(reference => visible.Contains(reference.From.Id)).GroupBy(reference => reference.From.Id, StringComparer.Ordinal))
                {
                    var each = uses.GroupBy(reference => reference.Key).Select(group => group.OrderBy(one => one.Offset).First()).OrderBy(one => one.Offset).ToList();
                    var reference = each[0];
                    var targets = each.Select(one => "'" + one.Target.Display() + "'").Distinct(StringComparer.Ordinal).ToList();
                    yield return Finding.In(reference.From, "folder '" + ProjectStructure.Name(loop.Few) + "' uses '" + ProjectStructure.Name(loop.Many) + "' " + (back == 1 ? "only here" : "in " + back + " places")
                        + " (" + string.Join("; ", each.Select(What)) + "), while '" + ProjectStructure.Name(loop.Many) + "' uses '" + ProjectStructure.Name(loop.Few) + "' in " + forth + (forth == 1 ? " place" : " places")
                        + ": the two folders depend on each other; '" + reference.Holder.Display() + "' belongs in '" + ProjectStructure.Name(loop.Many) + "', or " + TaskAccess.List(targets)
                        + " in '" + ProjectStructure.Name(loop.Few) + "', or what " + (targets.Count == 1 ? "it gives is" : "they give is") + " handed in through an input",
                        reference.Offset, null, reference.Name, reference.Kind);
                }
            }
        }

        static string What(FolderReference reference) =>
            reference.Kind == FolderReference.Call ? "calls '" + reference.Name + "'"
            : reference.Kind == FolderReference.Global ? "uses the global '" + reference.Name + "'"
            : "uses the type '" + reference.Name + "'";
    }
}
