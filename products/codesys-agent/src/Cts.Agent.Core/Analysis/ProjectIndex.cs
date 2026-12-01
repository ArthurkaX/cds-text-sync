using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Cts.Analysis
{
    // Names of the standard IEC 61131-3 and CODESYS library symbols.
    internal static class Library
    {
        static readonly HashSet<string> Functions = new HashSet<string>
        {
            "ABS", "ACOS", "ASIN", "ATAN", "COS", "EXP", "LN", "LOG", "SIN", "SQRT", "TAN",
            "SEL", "MAX", "MIN", "LIMIT", "MUX", "GT", "GE", "EQ", "LE", "LT", "NE",
            "SHL", "SHR", "ROL", "ROR", "LEFT", "RIGHT", "MID", "LEN", "FIND", "REPLACE", "INSERT", "DELETE",
            "CONCAT", "MOVE", "DEREF", "ADR", "REF", "SIZEOF",
            "TO_STRING", "TO_WSTRING", "TRUNC", "INT", "REAL", "LREAL", "DINT", "UDINT",
            "WORD", "DWORD", "BYTE", "BOOL", "TIME", "DATE", "DT", "TOD",
            "STRING", "WSTRING", "LOWER_BOUND", "UPPER_BOUND", "TRUNC_INT",
            "WCONCAT", "WLEFT", "WRIGHT", "WMID", "WLEN", "WFIND", "WREPLACE", "WINSERT", "WDELETE",
            "SYSMEMCPY", "SYSSOCKBIND", "SYSSOCKCLOSE", "SYSSOCKCREATE", "SYSSOCKGETOPTION", "SYSSOCKHTONS", "SYSSOCKINETADDR",
            "SYSSOCKIOCTL", "SYSSOCKRECVFROM", "SYSSOCKSENDTO", "SYSSOCKSETOPTION", "SYSSOCKSHUTDOWN", "SYSSOCKPING",
            "CMADDCOMPONENT2", "COMPONENT_MANAGER.CMADDCOMPONENT2", "CMPLOG.LOGADD2", "IECTASKGETCURRENT", "IECTASKGETINFO3", "SYSTIMEGETMS",
        };

        internal static readonly string[] FunctionBlocks = { "TON", "TOF", "TP", "LTON", "LTOF", "LTP", "R_TRIG", "F_TRIG", "SR", "RS", "CTU", "CTD", "CTUD", "PID", "INTEGRAL", "DERIVATIVE" };
        static readonly Regex Conversion = new Regex(@"^[A-Z][A-Z0-9]*_TO_[A-Z][A-Z0-9]*$");

        // A library function, IEC conversions (DINT_TO_LREAL, TO_...) included.
        internal static bool IsFunction(string name)
        {
            var upper = (name ?? "").Trim().ToUpperInvariant();
            return Functions.Contains(upper) || upper.StartsWith("TO_", StringComparison.Ordinal) || Conversion.IsMatch(upper);
        }

        internal static bool IsFunctionBlock(string name) => FunctionBlocks.Contains(Snapshot.LastSegment(name).ToUpperInvariant());
    }

    // One read or write of a project global in an implementation.
    internal sealed class GlobalAccess
    {
        internal Unit Unit, Global;
        internal VarMember Member;
        internal string Target;
        // The part of the variable reached, below it: "" for all of it,
        // ".cmd.start", "[2].speed", "[].speed" (an index other than a
        // number: any element), ".3" for a bit.
        internal string Field;
        internal bool Write;
        internal int Offset, EndOffset;
        // Qualified paths are explicit; a bare name is resolved by being unique.
        internal string Confidence;
    }

    internal sealed class GlobalAccessIndex
    {
        static readonly Regex PathName = new Regex(@"\b(?<path>[A-Za-z_]\w*(?:\s*\.\s*[A-Za-z_]\w*)*)\b");
        static readonly Regex QualifiedOnly = new Regex(@"\{\s*attribute\s+'qualified_only'\s*\}", RegexOptions.IgnoreCase);
        readonly Dictionary<string, Tuple<Unit, VarMember>> _qualified = new Dictionary<string, Tuple<Unit, VarMember>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Tuple<Unit, VarMember>> _bare = new Dictionary<string, Tuple<Unit, VarMember>>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Snapshot _snapshot;

        internal GlobalAccessIndex(Snapshot snapshot)
        {
            _snapshot = snapshot;
            foreach (var unit in snapshot.Units.Where(unit => Kinds.IsGlobals(unit.Kind)))
                foreach (var member in unit.Members().Where(m => m.Name.Length > 0))
                {
                    _qualified[unit.QualifiedName + "." + member.Name] = Tuple.Create(unit, member);
                    // A qualified_only list's variables have no bare name.
                    if (QualifiedOnly.IsMatch(unit.Text ?? "")) continue;
                    if (_bare.TryGetValue(member.Name, out var known) && known.Item1.Id != unit.Id) _ambiguous.Add(member.Name);
                    else _bare[member.Name] = Tuple.Create(unit, member);
                }
        }

        // The global a path starts with: GVL.x(.member), else a bare x(.member).
        // *used*: how many parts name it (GVL.x 2, x 1).
        Tuple<Unit, VarMember> Resolve(string[] parts, HashSet<string> locals, out bool qualified, out int used)
        {
            qualified = false;
            used = 1;
            if (locals.Contains(parts[0])) return null;
            for (var count = parts.Length; count > 1; count--)
                if (_qualified.TryGetValue(string.Join(".", parts.Take(count)), out var found)) { qualified = true; used = count; return found; }
            return _ambiguous.Contains(parts[0]) ? null : _bare.TryGetValue(parts[0], out var bare) ? bare : null;
        }

        // Selectors with each index a number ("[3]") or any element ("[]"),
        // an index that holds brackets of its own ("a[b[i]]") taken whole.
        static string Indexes(string selectors)
        {
            var text = new StringBuilder();
            for (var i = 0; i < selectors.Length; i++)
            {
                if (selectors[i] != '[') { text.Append(selectors[i]); continue; }
                var depth = 0;
                var end = i;
                for (; end < selectors.Length; end++)
                    if (selectors[end] == '[') depth++;
                    else if (selectors[end] == ']' && --depth == 0) break;
                var index = selectors.Substring(i + 1, Math.Max(0, Math.Min(end, selectors.Length) - i - 1));
                text.Append(index.Length > 0 && index.All(char.IsDigit) ? "[" + index + "]" : "[]");
                i = end;
            }
            return text.ToString();
        }

        static readonly Regex Step = new Regex(@"\[[^\]]*\]|\.[^.\[]+");

        // Two parts of one variable overlap: one holds the other.
        internal static bool Overlap(string a, string b) => Holds(a, b) || Holds(b, a);

        // The part is the other or holds it: all of it holds every field, an
        // element "[]" may be any "[3]", "[3]" is not "[4]".
        internal static bool Holds(string outer, string inner)
        {
            var steps = Step.Matches(outer);
            var below = Step.Matches(inner);
            if (steps.Count > below.Count) return false;
            for (var i = 0; i < steps.Count; i++)
            {
                string a = steps[i].Value, b = below[i].Value;
                if (!a.Equals(b, StringComparison.OrdinalIgnoreCase) && !(a[0] == '[' && b[0] == '[' && (a == "[]" || b == "[]"))) return false;
            }
            return true;
        }

        // Every global variable a bare name reaches, a name two GVLs declare
        // once.
        internal IEnumerable<VarMember> Members => _bare.Values.Select(global => global.Item2);

        // A global variable a bare name reaches exists, in one GVL or several.
        internal bool Declares(string name) => _bare.ContainsKey(name);

        internal List<GlobalAccess> AccessesFor(Unit unit)
        {
            var found = new List<GlobalAccess>();
            if (!Kinds.IsCallable(unit.Kind) || unit.Body.IsEmpty) return found;
            var section = unit.Body;
            // A method's or action's names include its block's or program's own.
            var locals = new HashSet<string>(_snapshot.MembersSeenBy(unit).Where(m => m.Name.Length > 0).Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
            var text = section.Text;
            foreach (Match match in PathName.Matches(text))
            {
                // A field of something else (a[i].x, p^.x) or an argument's
                // name (fb(x := 1), fb(Q => y)) is no global.
                if (StBlocks.Before(text, match.Index) == '.') continue;
                var end = match.Index + match.Length;
                if (StBlocks.LabelsArgument(text, end) || StBlocks.Before(text, match.Index) is char open && (open == '(' || open == ',') && StBlocks.AssignsAt(text, end)) continue;
                var parts = match.Groups["path"].Value.Split('.').Select(part => part.Trim()).ToArray();
                var resolved = Resolve(parts, locals, out var qualified, out var used);
                if (resolved == null) continue;
                var selectors = StBlocks.SelectorsEnd(text, end);
                var below = string.Concat(parts.Skip(used).Select(part => "." + part)) + Regex.Replace(text.Substring(end, selectors - end), @"\s+", "");
                found.Add(new GlobalAccess
                {
                    Unit = unit, Global = resolved.Item1, Member = resolved.Item2, Target = string.Join(".", parts),
                    Field = Indexes(below).Replace("^", ""),
                    // An element or a field below it written is the variable
                    // written. An address handed on (ADR) is mostly a copy's
                    // source, so it is no write.
                    Write = StBlocks.AssignedAt(text, match.Index, selectors),
                    Offset = section.At(match.Index), EndOffset = section.At(match.Index + match.Length),
                    Confidence = qualified ? "high" : "medium",
                });
            }
            return found;
        }
    }

    // FB types, global members and pointers several rules look up.
    internal static class ProjectLookup
    {
        static readonly Regex Pointer = new Regex(@"^POINTER\s+TO\s+(?<base>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        // Lower-case names of the FB types among *units* and the standard ones.
        internal static HashSet<string> FunctionBlockTypes(IEnumerable<Unit> units)
        {
            var names = new HashSet<string>(Library.FunctionBlocks.Select(n => n.ToLowerInvariant()));
            foreach (var unit in units.Where(unit => unit.Kind == Kinds.FunctionBlock))
            {
                names.Add(unit.QualifiedName.ToLowerInvariant());
                names.Add(Snapshot.LastSegment(unit.QualifiedName).ToLowerInvariant());
            }
            return names;
        }

        internal static bool IsFunctionBlockType(string type, HashSet<string> names)
        {
            var text = (type ?? "").Trim().ToLowerInvariant();
            return text.Length > 0 && (names.Contains(text) || names.Contains(Snapshot.LastSegment(text)) || Library.IsFunctionBlock(text));
        }

        // Global members by lower-case name; a name two GVLs declare is left out.
        internal static Dictionary<string, Tuple<Unit, VarMember>> GlobalMembers(RuleContext context)
        {
            var found = new Dictionary<string, Tuple<Unit, VarMember>>();
            var ambiguous = new HashSet<string>();
            foreach (var unit in context.Units.Where(unit => Kinds.IsGlobals(unit.Kind)))
                foreach (var member in unit.Members().Where(m => m.Name.Length > 0))
                {
                    var key = member.Name.ToLowerInvariant();
                    if (found.TryGetValue(key, out var known) && known.Item1.Id != unit.Id) ambiguous.Add(key);
                    else found[key] = Tuple.Create(unit, member);
                }
            return found.Where(p => !ambiguous.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
        }

        // The pointed-to type in lower case, null for a non-pointer.
        internal static string PointerBase(string type)
        {
            var match = Pointer.Match((type ?? "").Trim());
            return match.Success ? Regex.Replace(match.Groups["base"].Value.Trim(), @"\s+", " ").ToLowerInvariant() : null;
        }

        // The unit's own pointer members and the globals' (the unit's win).
        internal static Dictionary<string, Tuple<string, string>> PointerMembers(Unit unit, RuleContext context)
        {
            var result = new Dictionary<string, Tuple<string, string>>();
            foreach (var member in context.Snapshot.MembersSeenBy(unit))
            {
                var pointed = PointerBase(member.Type);
                if (member.Name.Length > 0 && pointed != null && !result.ContainsKey(member.Name.ToLowerInvariant())) result[member.Name.ToLowerInvariant()] = Tuple.Create(member.Name, pointed);
            }
            foreach (var global in context.Units.Where(u => Kinds.IsGlobals(u.Kind)))
                foreach (var member in global.Members())
                {
                    var pointed = PointerBase(member.Type);
                    var key = member.Name.ToLowerInvariant();
                    if (member.Name.Length > 0 && pointed != null && !result.ContainsKey(key)) result[key] = Tuple.Create(member.Name, pointed);
                }
            return result;
        }
    }
}
