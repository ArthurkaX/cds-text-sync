using System;
using System.Collections.Generic;
using System.Linq;

namespace Cts.Analysis.Rules
{
    // A global variable that the code of many different POUs assigns: no
    // one owns it, and finding who set it means reading them all.
    internal sealed class CTS0106 : Rule
    {
        internal CTS0106() : base("CTS0106", "Global written from many places", Analysis.Severity.Style, "Structure", "A global variable is assigned by the code of as many POUs as the limit or more.", Analysis.Kinds.Gvl, Analysis.Kinds.GvlPersistent)
        {
            Requires = new[] { Needs.Declarations, Needs.ExecutionGraph };
            Options["writers"] = 4;
        }

        internal override bool PerUnit => false;

        internal override IEnumerable<Finding> Check(RuleContext context)
        {
            var limit = context.Option<int>("writers");
            var visible = new HashSet<string>(context.Units.Select(unit => unit.Id));
            // Per variable, each POU and the parts of it the POU writes.
            var writes = new Dictionary<string, List<Tuple<string, string>>>(StringComparer.Ordinal);
            var members = new Dictionary<string, GlobalAccess>(StringComparer.Ordinal);
            foreach (var unit in context.Snapshot.Units.Where(unit => Analysis.Kinds.IsCallable(unit.Kind)))
            {
                // A method or action writes for its block or program.
                var owner = (context.Snapshot.InstanceOwner(unit) ?? unit).Display();
                foreach (var access in context.Globals.AccessesFor(unit).Where(access => access.Write && Analysis.Kinds.IsGlobals(access.Global.Kind) && visible.Contains(access.Global.Id)))
                {
                    var key = access.Global.Id + "|" + access.Member.Name.ToLowerInvariant();
                    if (!writes.TryGetValue(key, out var list)) { writes[key] = list = new List<Tuple<string, string>>(); members[key] = access; }
                    // Each bit has its own owner here, unlike for tasks.
                    list.Add(Tuple.Create(owner, access.Field ?? ""));
                }
            }
            foreach (var pair in writes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                // POUs that write different fields of a structure share
                // none of them: a part's writers are those of it and of what
                // holds it; the part the most POUs write counts, the deepest of equals.
                var part = pair.Value.Select(write => write.Item2).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(each => Tuple.Create(each, new SortedSet<string>(pair.Value.Where(write => GlobalAccessIndex.Holds(write.Item2, each)).Select(write => write.Item1), StringComparer.OrdinalIgnoreCase)))
                    .OrderByDescending(each => each.Item2.Count).ThenByDescending(each => each.Item1.Length).First();
                if (part.Item2.Count < limit) continue;
                var access = members[pair.Key];
                var member = access.Member;
                var offset = access.Global.MemberOffset(member);
                var names = part.Item2.Select(name => "'" + name + "'").ToList();
                var shown = names.Count <= 5 ? TaskAccess.List(names) : string.Join(", ", names.Take(4)) + " and " + (names.Count - 4) + " more";
                yield return Finding.In(access.Global, "'" + Snapshot.LastSegment(access.Global.QualifiedName) + "." + member.Name + part.Item1 + "' is assigned by " + names.Count + " POUs: " + shown
                    + "; give it one owner that writes it and let the others ask through a command variable or a call",
                    offset, offset + member.Name.Length, member.Name, member.Name + " : " + member.Type);
            }
        }
    }
}
