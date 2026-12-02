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
                // One finding per object that makes the uses, a block with its
                // methods and actions, naming each. A program a task runs uses
                // the rest from above: what reaches back up into it is what
                // ties the two.
                foreach (var uses in loop.Back.Where(reference => visible.Contains(reference.From.Id) && !structure.Started(reference.Holder)).GroupBy(reference => reference.Holder))
                {
                    var each = uses.GroupBy(reference => reference.Key).Select(group => group.OrderBy(one => one.Offset).First())
                        .OrderBy(one => one.From != uses.Key).ThenBy(one => one.From.SourcePath, StringComparer.Ordinal).ThenBy(one => one.From.LineBase).ThenBy(one => one.Offset).ToList();
                    var reference = each[0];
                    yield return Finding.In(reference.From, "folder '" + ProjectStructure.Name(loop.Few) + "' uses '" + ProjectStructure.Name(loop.Many) + "' " + (back == 1 ? "only here" : "in " + back + " places")
                        + " (" + string.Join("; ", each.Select(What).Distinct(StringComparer.Ordinal)) + "), while '" + ProjectStructure.Name(loop.Many) + "' uses '" + ProjectStructure.Name(loop.Few) + "' in " + forth + (forth == 1 ? " place" : " places")
                        + ": the two folders depend on each other; " + Advice(structure, loop, reference.Holder),
                        reference.Offset, null, reference.Name, reference.Kind);
                }
            }
        }

        // The move that unties the loop, what else it unties, and
        // for a global, a program's variable, a property or a call, the input that
        // can bring what it gives instead.
        static string Advice(ProjectStructure structure, FolderLoop loop, Unit holder)
        {
            string Quoted(IEnumerable<Unit> units) => TaskAccess.List(units.Select(unit => "'" + unit.Display() + "'"));
            var few = "'" + ProjectStructure.Name(loop.Few) + "'";
            var many = "'" + ProjectStructure.Name(loop.Many) + "'";
            var move = structure.Untie(loop, holder);
            // A type cannot be handed in, nor anything to a program a task calls.
            var part = loop.Back.Where(reference => reference.Holder == holder).GroupBy(reference => reference.Key).Select(group => group.First()).ToList();
            var caller = structure.References().Any(reference => reference.Target == holder && reference.Kind == FolderReference.Call && structure.Folder(reference.From) == loop.Many);
            var input = holder.Kind == Analysis.Kinds.Program || part.Any(reference => reference.Kind == FolderReference.Type) ? null
                : (caller ? many + ", which calls it, hands in " : "its caller hands in ")
                    + TaskAccess.List(part.Select(reference => Property(reference) is string property ? "'" + property + "'"
                        : reference.Kind == FolderReference.Call ? "what '" + reference.Name + "' gives" : "'" + reference.Name + "'").Distinct(StringComparer.Ordinal))
                    + " through an input or a VAR_IN_OUT";
            if (move == null)
                return "no one move of '" + holder.Display() + "' or of what it uses unties them" + (input == null ? "" : "; " + input);
            var plural = move.Objects.Count > 1;
            var types = move.Objects.All(unit => Analysis.Kinds.Type.Contains(unit.Kind)) ? (plural ? "the types " : "the type ") : "";
            var users = structure.FoldersUsing(move.Objects);
            var text = move.Objects.Contains(holder) ? (move.Into == loop.Many ? "move '" + holder.Display() + "' into " + many : "move '" + holder.Display() + "' out of " + few + ", best into '" + ProjectStructure.Name(move.Into) + "'")
                : move.Shared ? "move " + types + Quoted(move.Objects) + " out of " + many + " into a folder of shared types: " + users + (users == 1 ? " folder uses " : " folders use ") + (plural ? "them" : "it")
                : "move " + types + Quoted(move.Objects) + " into " + few + (types.Length == 0 ? "" : users == 1 ? ", which alone uses " + (plural ? "them" : "it") : ", which uses " + (plural ? "them" : "it") + " most");
            var also = move.Undone.Where(each => each.Pair != loop.Pair).ToList();
            if (also.Count > 0)
            {
                // The folder all the loops undone share, as a rule the one the objects left.
                var shared = new[] { loop.Few, loop.Many }.FirstOrDefault(folder => also.All(each => each.Few == folder || each.Many == folder));
                text += "; that also unties " + (shared != null
                    ? "'" + ProjectStructure.Name(shared) + "' from " + TaskAccess.List(also.Select(each => "'" + ProjectStructure.Name(each.Few == shared ? each.Many : each.Few) + "'"))
                    : TaskAccess.List(also.Select(each => "'" + ProjectStructure.Name(each.Few) + "' from '" + ProjectStructure.Name(each.Many) + "'")));
            }
            return text + (input == null ? "" : ", or " + input);
        }

        // A property's name where the reference is a call of its Get or Set:
        // the code uses the property, it calls no accessor by name.
        static string Property(FolderReference reference) =>
            reference.Kind == FolderReference.Call && (reference.To.Kind == Analysis.Kinds.PropertyGet || reference.To.Kind == Analysis.Kinds.PropertySet)
                ? reference.Name.Substring(0, reference.Name.LastIndexOf('.')) : null;

        static string What(FolderReference reference) =>
            Property(reference) is string property ? "uses the property '" + property + "'"
            : reference.Kind == FolderReference.Call ? "calls '" + reference.Name + "'"
            : reference.Kind == FolderReference.Global ? "uses the global '" + reference.Name + "'"
            : reference.Kind == FolderReference.Variable ? "uses the program variable '" + reference.Name + "'"
            : "uses the type '" + reference.Name + "'";
    }
}
