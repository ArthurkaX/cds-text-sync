using System.Collections.Generic;
using System.Linq;

namespace Cts.Analysis.Rules
{
    // One program, or one function block instance a GVL declares, run by
    // two or more tasks of one application: its variables are one set both
    // change, and a task can interrupt the other in the middle of its code.
    internal sealed class CTS0104 : Rule
    {
        internal CTS0104() : base("CTS0104", "Program or global instance run from several tasks", Analysis.Severity.Danger, "Concurrency", "A program or a GVL's function block instance runs in two or more tasks and shares its state between them.", Analysis.Kinds.Program, Analysis.Kinds.Gvl, Analysis.Kinds.GvlPersistent)
        {
            Requires = new[] { Needs.Declarations, Needs.ExecutionGraph };
        }

        internal override bool PerUnit => false;

        internal override IEnumerable<Finding> Check(RuleContext context)
        {
            foreach (var program in context.Units.Where(unit => unit.Kind == Analysis.Kinds.Program))
                foreach (var tasks in TaskAccess.ByApplication(context.Tasks.Running(program)).Where(group => group.Count > 1))
                {
                    var header = program.Header;
                    var name = header.Success ? header.Groups["name"].Value : Snapshot.LastSegment(program.QualifiedName);
                    int? offset = header.Success ? program.DeclarationStart + header.Groups["name"].Index : (int?)null;
                    yield return Finding.In(program,
                        "PROGRAM '" + name + "' runs in " + tasks.Count + " tasks: " + TaskAccess.List(tasks.Select(task => task.Describe()))
                        + "; they share its variables, and one can interrupt the other mid-cycle",
                        offset, offset + name.Length, name, "PROGRAM");
                }
            var visible = new HashSet<string>(context.Units.Select(unit => unit.Id));
            var blocks = ProjectLookup.FunctionBlockTypes(context);
            foreach (var shared in context.Tasks.Globals.Where(shared => visible.Contains(shared.Gvl.Id) && ProjectLookup.IsFunctionBlockType(shared.Member.Type, blocks)))
                foreach (var callers in TaskAccess.ByApplication(shared.With(IsCall)).Where(group => group.Count > 1))
                {
                    var offset = shared.Gvl.MemberOffset(shared.Member);
                    yield return Finding.In(shared.Gvl,
                        "instance '" + shared.Path + "' is called by " + callers.Count + " tasks: " + shared.Sites(callers, IsCall)
                        + "; its state is one set both change, and one can interrupt the other mid-call",
                        offset, offset + shared.Member.Name.Length, shared.Member.Name, shared.Member.Name + " : " + shared.Member.Type);
                }
        }

        // The access is a call: of the instance or of one of its methods.
        static bool IsCall(GlobalAccess access)
        {
            var text = access.Unit.Text ?? "";
            var at = access.EndOffset;
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
            return at < text.Length && text[at] == '(';
        }
    }
}
