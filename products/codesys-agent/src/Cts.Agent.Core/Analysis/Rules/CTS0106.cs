using System;
using System.Collections.Generic;
using System.Linq;

namespace Cts.Analysis.Rules
{
    // A global variable that the code of many different POUs assigns: no
    // one owns it, and finding who set it means reading them all.
    internal sealed class CTS0106 : Rule
    {
        internal CTS0106() : base("CTS0106", "Global written from many places", Analysis.Severity.Style, "Structure", "A global variable is assigned by the code of more POUs than the limit.", Analysis.Kinds.Gvl, Analysis.Kinds.GvlPersistent)
        {
            Requires = new[] { Needs.Declarations, Needs.ExecutionGraph };
            Options["writers"] = 4;
        }

        internal override bool PerUnit => false;

        internal override IEnumerable<Finding> Check(RuleContext context)
        {
            var limit = context.Option<int>("writers");
            var visible = new HashSet<string>(context.Units.Select(unit => unit.Id));
            var writers = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            var members = new Dictionary<string, GlobalAccess>(StringComparer.Ordinal);
            foreach (var unit in context.Snapshot.Units.Where(unit => Analysis.Kinds.IsCallable(unit.Kind)))
            {
                // A method or action writes for its block or program.
                var owner = (context.Snapshot.InstanceOwner(unit) ?? unit).Display();
                foreach (var access in context.Globals.AccessesFor(unit).Where(access => access.Write && visible.Contains(access.Global.Id)))
                {
                    var key = access.Global.Id + "|" + access.Member.Name.ToLowerInvariant();
                    if (!writers.TryGetValue(key, out var names)) { writers[key] = names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase); members[key] = access; }
                    names.Add(owner);
                }
            }
            foreach (var pair in writers.Where(pair => pair.Value.Count >= limit).OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                var access = members[pair.Key];
                var member = access.Member;
                var offset = access.Global.MemberOffset(member);
                var names = pair.Value.Select(name => "'" + name + "'").ToList();
                var shown = names.Count <= 5 ? TaskAccess.List(names) : string.Join(", ", names.Take(4)) + " and " + (names.Count - 4) + " more";
                yield return Finding.In(access.Global, "'" + Snapshot.LastSegment(access.Global.QualifiedName) + "." + member.Name + "' is assigned by " + names.Count + " POUs: " + shown
                    + "; give it one owner that writes it and let the others ask through a command variable or a call",
                    offset, offset + member.Name.Length, member.Name, member.Name + " : " + member.Type);
            }
        }
    }
}
