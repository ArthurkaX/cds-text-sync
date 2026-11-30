using System.Collections.Generic;
using System.Linq;

namespace Cts.Analysis.Rules
{
    // A global variable the code of two or more tasks of one application
    // assigns: a task that interrupts another's update loses or mixes the
    // values.
    internal sealed class CTS0102 : Rule
    {
        internal CTS0102() : base("CTS0102", "Global written from several tasks", Analysis.Severity.Suspicious, "Concurrency", "A global variable is assigned by code that two or more tasks run.", Analysis.Kinds.Gvl, Analysis.Kinds.GvlPersistent)
        {
            Requires = new[] { Needs.Declarations, Needs.ExecutionGraph };
        }

        internal override bool PerUnit => false;

        internal override IEnumerable<Finding> Check(RuleContext context)
        {
            var visible = new HashSet<string>(context.Units.Select(unit => unit.Id));
            foreach (var shared in context.Tasks.Globals.Where(shared => visible.Contains(shared.Gvl.Id)))
                foreach (var writers in TaskAccess.ByApplication(shared.Writers).Where(group => group.Count > 1))
                {
                    // One program run by several tasks is CTS0104's.
                    var code = writers.SelectMany(task => shared.ByTask[task].Where(access => access.Write).Select(access => access.Unit)).Distinct().ToList();
                    if (code.Count == 1 && code[0].Kind == Analysis.Kinds.Program) continue;
                    var offset = shared.Gvl.MemberOffset(shared.Member);
                    yield return Finding.In(shared.Gvl,
                        "'" + shared.Path + "' is written by " + writers.Count + " tasks: " + shared.Sites(writers, access => access.Write)
                        + "; a task that interrupts another's update loses or mixes the values",
                        offset, offset + shared.Member.Name.Length, shared.Member.Name, shared.Member.Name + " : " + shared.Member.Type);
                }
        }
    }
}
