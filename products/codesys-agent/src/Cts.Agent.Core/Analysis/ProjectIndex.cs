using System;
using System.Collections.Generic;
using System.Globalization;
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
        // The literal an assignment stores (TRUE, 0, 2.5, 16#FF, INT#5), in upper
        // case; null for any other value or another kind of access.
        internal string Constant;
        // Handed to a VAR_IN_OUT the callee neither reads nor writes: the
        // code names the variable and reaches none of it.
        internal bool Handed;
        // A write made once only: in the arm of an IF that needs a latch of
        // the program or block (IF NOT xInit THEN ... xInit := TRUE;
        // END_IF), which nothing sets back.
        internal bool Once;
        // A write in an arm of an IF or CASE, here or in the callee, so it
        // runs only when a condition holds, not on every call.
        internal bool Conditional;
        // The callee whose VAR_IN_OUT takes the variable and reaches the
        // part; null where this code reaches it itself.
        internal Unit Through;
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
        readonly ExecutionGraph _graph;
        // What a callee does with a VAR_IN_OUT, by its id and the parameter.
        readonly Dictionary<string, Use> _uses = new Dictionary<string, Use>(StringComparer.OrdinalIgnoreCase);

        internal GlobalAccessIndex(Snapshot snapshot, ExecutionGraph graph)
        {
            _snapshot = snapshot;
            _graph = graph;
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

        // Selectors with each index a number ("[3]", "[-1]", "[1,2]") or any
        // element ("[]"), an index that holds brackets of its own
        // ("a[b[i]]") taken whole.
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
                var index = Regex.Replace(selectors.Substring(i + 1, Math.Max(0, Math.Min(end, selectors.Length) - i - 1)), @"\s+", "");
                text.Append(Numbered.IsMatch(index) ? "[" + index + "]" : "[]");
                i = end;
            }
            return text.ToString();
        }

        static readonly Regex Step = new Regex(@"\[[^\]]*\]|\.[^.\[]+");
        static readonly Regex Numbered = new Regex(@"^-?\d+(?:,-?\d+)*$");

        // Two parts of one variable overlap: one holds the other, any
        // element meeting every element ("[1][]" and "[][2]" overlap).
        internal static bool Overlap(string a, string b)
        {
            var one = Step.Matches(a);
            var other = Step.Matches(b);
            for (var i = 0; i < Math.Min(one.Count, other.Count); i++)
                if (!Same(one[i].Value, other[i].Value) && !(one[i].Value[0] == '[' && other[i].Value[0] == '[' && (one[i].Value == "[]" || other[i].Value == "[]"))) return false;
            return true;
        }

        // The part is the other or holds it: all of it holds every field,
        // any element "[]" holds "[3]", but "[3]" does not hold "[]" and is
        // not "[4]".
        internal static bool Holds(string outer, string inner)
        {
            var steps = Step.Matches(outer);
            var below = Step.Matches(inner);
            if (steps.Count > below.Count) return false;
            for (var i = 0; i < steps.Count; i++)
                if (!Same(steps[i].Value, below[i].Value) && !(steps[i].Value == "[]" && below[i].Value[0] == '[')) return false;
            return true;
        }

        // Each path from a variable of the code's own in its text: the part
        // below the name, where the path starts and where its selectors end.
        internal static IEnumerable<Tuple<string, int, int>> Named(string text, string name) =>
            Paths(text).Where(path => path.Parts[0].Equals(name, StringComparison.OrdinalIgnoreCase)).Select(path => Tuple.Create(Below(text, path, 1), path.Start, path.Selectors));

        static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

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
            var handed = _graph.InOut(unit).ToList();
            var once = Once(unit);
            foreach (var path in Paths(text))
            {
                var resolved = Resolve(path.Parts, locals, out var qualified, out var used);
                if (resolved == null) continue;
                GlobalAccess Access(string field, bool write) => new GlobalAccess
                {
                    Unit = unit, Global = resolved.Item1, Member = resolved.Item2, Target = string.Join(".", path.Parts), Field = field, Write = write,
                    Offset = section.At(path.Start), EndOffset = section.At(path.End),
                    Confidence = qualified ? "high" : "medium",
                };
                var field = Below(text, path, used);
                var argument = handed.FirstOrDefault(each => each.Start == path.Start && each.End == path.Selectors);
                if (argument == null)
                {
                    // An element or a field below it written is the variable
                    // written. An address handed on (ADR) is mostly a copy's
                    // source, so it is no write.
                    var direct = Access(field, StBlocks.AssignedAt(text, path.Start, path.Selectors));
                    direct.Constant = Stored(text, path.Selectors);
                    direct.Once = direct.Write && once.Any(arm => arm.Item1 <= direct.Offset && direct.Offset < arm.Item2);
                    direct.Conditional = direct.Write && Conditional(unit, direct.Offset);
                    found.Add(direct);
                    continue;
                }
                // Through a VAR_IN_OUT the callee's writes and reads of the
                // parameter reach the variable, each part it reaches once.
                var use = Uses(argument.Callee, argument.Parameter);
                var writes = Outermost(use.Writes.Select(write => write.Part).ToList());
                var reads = Outermost(use.Reads).Where(read => !writes.Any(write => Holds(write, read))).ToList();
                if (writes.Count + reads.Count == 0)
                {
                    var untouched = Access(field, false);
                    untouched.Handed = true;
                    found.Add(untouched);
                    continue;
                }
                foreach (var part in writes.Select(part => Access(field + part, true)).Concat(reads.Select(part => Access(field + part, false))))
                {
                    part.Through = argument.Callee;
                    if (part.Write)
                    {
                        part.Constant = use.Stored(part.Field.Substring(field.Length));
                        part.Once = once.Any(arm => arm.Item1 <= part.Offset && part.Offset < arm.Item2);
                        part.Conditional = Conditional(unit, part.Offset) || use.Conditional(part.Field.Substring(field.Length));
                    }
                    found.Add(part);
                }
            }
            return found;
        }

        // A variable path in implementation text: its names, where it
        // starts, where the names end and where its selectors do.
        sealed class NamedPath
        {
            internal string[] Parts;
            internal int Start, End, Selectors;
        }

        // Each path the text names that may be a variable: not a field of
        // something else (a[i].x, p^.x) and not an argument's name
        // (fb(x := 1), fb(Q => y)).
        static IEnumerable<NamedPath> Paths(string text)
        {
            foreach (Match match in PathName.Matches(text))
            {
                if (StBlocks.Before(text, match.Index) == '.') continue;
                var end = match.Index + match.Length;
                if (StBlocks.LabelsArgument(text, end) || StBlocks.Before(text, match.Index) is char open && (open == '(' || open == ',') && StBlocks.AssignsAt(text, end)) continue;
                yield return new NamedPath { Parts = match.Groups["path"].Value.Split('.').Select(part => part.Trim()).ToArray(), Start = match.Index, End = end, Selectors = StBlocks.SelectorsEnd(text, end) };
            }
        }

        static readonly Regex Literal = new Regex(@"\G\s*:=\s*(?<value>(?:[A-Z_]\w*#)?(?:TRUE|FALSE|[+-]?\d[\d_]*(?:\.[\d_]+)?(?:E[+-]?\d+)?|\d+#[0-9A-F_]+))\s*;", RegexOptions.IgnoreCase);

        // The literal assigned to the name whose selectors end at end, if a
        // literal is all the statement stores.
        static string Stored(string text, int end)
        {
            var match = Literal.Match(text, end);
            return match.Success ? match.Groups["value"].Value.ToUpperInvariant() : null;
        }

        // Whether offset stands in an arm of an IF or CASE of the unit's body.
        static bool Conditional(Unit unit, int offset) => unit.Tree.Descendants()
            .Any(block => (block.Kind == "IF" || block.Kind == "CASE") && block.Branches.Any(branch => branch.Body <= offset && offset < branch.End));

        // The BOOL a literal stores: TRUE or 1, FALSE or 0; null for another.
        internal static bool? Flag(string literal)
        {
            var value = literal == null ? null : Value(literal);
            return value == "1" ? true : value == "0" ? false : (bool?)null;
        }

        // A literal's value however it is written: INT#15, 16#0F, 2#1111,
        // 15.0 and 1_5 are 15, TRUE is 1 (a part that holds both is a BOOL).
        // A number too large to read stays as written.
        internal static string Value(string literal)
        {
            var text = literal.Replace("_", "").ToUpperInvariant();
            var hash = text.IndexOf('#');
            if (hash > 0 && !char.IsDigit(text[0])) text = text.Substring(hash + 1);
            if (text == "TRUE" || text == "FALSE") return text == "TRUE" ? "1" : "0";
            hash = text.IndexOf('#');
            if (hash > 0)
            {
                if (!int.TryParse(text.Substring(0, hash), NumberStyles.None, CultureInfo.InvariantCulture, out var radix) || radix < 2) return text;
                ulong number = 0;
                foreach (var digit in text.Substring(hash + 1))
                {
                    var at = "0123456789ABCDEF".IndexOf(digit);
                    if (at < 0 || at >= radix || number > (ulong.MaxValue - (ulong)at) / (ulong)radix) return text;
                    number = number * (ulong)radix + (ulong)at;
                }
                return number.ToString(CultureInfo.InvariantCulture);
            }
            if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return text;
            return value == 0 ? "0" : value.ToString("0.############################", CultureInfo.InvariantCulture);
        }

        // A condition's operand that needs a BOOL to hold one value: NOT x,
        // NOT(x), x, x = TRUE, x = FALSE.
        static readonly Regex Test = new Regex(@"^(?:(?<not>NOT)\s*\(\s*(?<name>[A-Za-z_]\w*)\s*\)|(?<not>NOT)\s+(?<name>[A-Za-z_]\w*)|(?<name>[A-Za-z_]\w*)(?:\s*=\s*(?<value>TRUE|FALSE))?)$", RegexOptions.IgnoreCase);
        static readonly Regex Either = new Regex(@"\b(?:OR|XOR|OR_ELSE)\b", RegexOptions.IgnoreCase);
        static readonly Regex And = new Regex(@"\bAND(?:_THEN)?\b", RegexOptions.IgnoreCase);
        // Whether a latch, by its program or block and name, keeps the value it is set to.
        readonly Dictionary<string, bool> _latched = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // Where the unit's code runs once, as absolute offsets: each arm of
        // an IF that needs a BOOL variable of its program or block (VAR) to
        // hold the value it starts with, the arm storing the other on every
        // way through it, and no code storing the first again. A block's
        // latch is one per instance, and each instance runs the arm once.
        // An arm that needs the other value (IF xStart THEN xStart :=
        // FALSE) waits for a trigger set from outside the code, a
        // visualization or a watch list, and runs again on each.
        List<Tuple<int, int>> Once(Unit unit)
        {
            var arms = new List<Tuple<int, int>>();
            var home = unit.Kind == Kinds.Program || unit.Kind == Kinds.FunctionBlock ? unit : _snapshot.InstanceOwner(unit);
            if (home == null || home.Kind != Kinds.Program && home.Kind != Kinds.FunctionBlock) return arms;
            // A method's or action's own variable hides the block's.
            var hidden = new HashSet<string>(unit == home ? Enumerable.Empty<string>() : unit.Members().Select(member => member.Name), StringComparer.OrdinalIgnoreCase);
            var latches = home.Members().Where(member => member.Scope == "VAR" && member.Type.Trim().Equals("BOOL", StringComparison.OrdinalIgnoreCase) && !hidden.Contains(member.Name))
                .GroupBy(member => member.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => Flag(string.IsNullOrWhiteSpace(group.First().Initial) ? "FALSE" : group.First().Initial.Trim().ToUpperInvariant()), StringComparer.OrdinalIgnoreCase);
            if (latches.Count == 0) return arms;
            var text = unit.Body.Text;
            foreach (var block in unit.Tree.Descendants().Where(block => block.Kind == "IF" && block.End.HasValue))
                foreach (var branch in block.Branches)
                {
                    var condition = Guards.ConditionOf(branch.Label);
                    if (condition == null || Either.IsMatch(condition)) continue;
                    foreach (var test in And.Split(condition).Select(operand => Test.Match(operand.Trim())).Where(test => test.Success && latches.ContainsKey(test.Groups["name"].Value)))
                    {
                        var name = test.Groups["name"].Value;
                        var set = test.Groups["not"].Success || test.Groups["value"].Value.Equals("FALSE", StringComparison.OrdinalIgnoreCase);
                        if (latches[name] != !set) continue;
                        var sets = Paths(text).Where(path => path.Parts.Length == 1 && path.Parts[0].Equals(name, StringComparison.OrdinalIgnoreCase)
                            && StBlocks.AssignsAt(text, path.Selectors) && Flag(Stored(text, path.Selectors)) == set).Select(path => unit.Body.At(path.Start)).ToList();
                        if (block.Covers(sets, branch.Body, branch.End) && Latched(home, name, set)) arms.Add(Tuple.Create(branch.Body, branch.End));
                    }
                }
            return arms;
        }

        // Whether only set is ever stored in the latch: its program's or
        // block's code assigns it that literal alone and hands it to no
        // VAR_IN_OUT or ADR, no other code writes it by a path
        // (PRG_Main.xInit := FALSE), no block extends the block, and no
        // instance of it is made anew on each call (a function's VAR, a
        // VAR_TEMP, an input).
        bool Latched(Unit home, string name, bool set)
        {
            var key = home.Id + "\n" + name + "\n" + set;
            if (_latched.TryGetValue(key, out var known)) return known;
            var type = new Regex(@"(?<![\w.])(?:\w+\.)*" + Regex.Escape(Snapshot.LastSegment(home.QualifiedName)) + @"\b", RegexOptions.IgnoreCase);
            var kept = !_snapshot.Units.Any(unit => unit.Kind == Kinds.FunctionBlock
                    && Snapshot.LastSegment(StDeclarations.PouHeader(unit.Declaration).Key).Equals(Snapshot.LastSegment(home.QualifiedName), StringComparison.OrdinalIgnoreCase)
                || unit.Members().Any(member => type.IsMatch(member.Type ?? "") && (member.Scope == "VAR_TEMP" || member.Scope == "VAR_INPUT" || member.Scope == "VAR_OUTPUT"
                    || member.Scope == "VAR" && unit.Kind != Kinds.Program && unit.Kind != Kinds.FunctionBlock)));
            foreach (var unit in _snapshot.Units.Where(unit => Kinds.IsCallable(unit.Kind) && unit.Body.Text.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                if (!kept) break;
                var own = unit == home || _snapshot.InstanceOwner(unit) == home;
                var text = unit.Body.Text;
                var handed = _graph.InOut(unit).ToList();
                foreach (var path in Paths(text).Where(path => path.Parts[path.Parts.Length - 1].Equals(name, StringComparison.OrdinalIgnoreCase) && (path.Parts.Length == 1) == own))
                    if (handed.Any(argument => argument.Start == path.Start)
                        || StBlocks.WrittenAt(text, path.Start, path.Selectors) && (!own || Flag(Stored(text, path.Selectors)) != set)) kept = false;
            }
            return _latched[key] = kept;
        }

        // The part of the variable a path reaches past its first *used* names.
        static string Below(string text, NamedPath path, int used) =>
            Indexes(string.Concat(path.Parts.Skip(used).Select(part => "." + part)) + Regex.Replace(text.Substring(path.End, path.Selectors - path.End), @"\s+", "")).Replace("^", "");

        // The parts of a VAR_IN_OUT a callee writes and those it reads, below
        // the parameter: "" for all of it, ".x", "[]".
        sealed class Use
        {
            internal readonly List<Store> Writes = new List<Store>();
            internal readonly List<string> Reads = new List<string>();

            // The literal every write of the part stores, null when one
            // stores another value or a part below it is written.
            internal string Stored(string part)
            {
                var held = Writes.Where(write => Holds(part, write.Part)).ToList();
                var literals = held.Select(write => write.Literal == null ? null : Value(write.Literal)).Distinct().ToList();
                return held.All(write => write.Part.Equals(part, StringComparison.OrdinalIgnoreCase)) && literals.Count == 1 ? literals[0] : null;
            }

            internal bool Conditional(string part) => Writes.Where(write => Holds(part, write.Part)).All(write => write.Conditional);
        }

        // A callee's write of a part of its parameter: the literal it stores
        // (null for another value), whether a condition guards it.
        sealed class Store
        {
            internal string Part, Literal;
            internal bool Conditional;
        }

        // What callee does with its VAR_IN_OUT parameter, in its own code
        // and in the callees it hands the parameter on to; a block's methods
        // and actions see it too.
        Use Uses(Unit callee, string parameter) => Uses(callee, parameter, new List<string>(), out _);

        // The same, *walking* the callees asked about on the way here. A
        // callee that hands the parameter back to one of them adds nothing
        // more there; *back* is how far up the walk that reached (its count
        // when it reached none), and a use that leans on an unfinished one
        // above is not kept: asked first, it would miss what that one does.
        Use Uses(Unit callee, string parameter, List<string> walking, out int back)
        {
            var key = callee.Id + "\n" + parameter;
            back = walking.Count;
            if (_uses.TryGetValue(key, out var known)) return known;
            var at = walking.IndexOf(key);
            if (at >= 0) { back = at; return null; }
            walking.Add(key);
            var use = new Use();
            var code = new[] { callee }.Concat(callee.Kind == Kinds.FunctionBlock ? _snapshot.OwnedBy(callee.QualifiedName) : Enumerable.Empty<Unit>());
            foreach (var unit in code.Where(each => Kinds.IsCallable(each.Kind) && !each.Body.IsEmpty))
            {
                // A method's own variable of that name hides the block's.
                if (unit != callee && unit.Members().Any(member => member.Name.Equals(parameter, StringComparison.OrdinalIgnoreCase))) continue;
                var text = unit.Body.Text;
                var handed = _graph.InOut(unit).ToList();
                foreach (var path in Paths(text).Where(each => each.Parts[0].Equals(parameter, StringComparison.OrdinalIgnoreCase)))
                {
                    var below = Below(text, path, 1);
                    var argument = handed.FirstOrDefault(each => each.Start == path.Start && each.End == path.Selectors);
                    if (argument == null)
                    {
                        if (StBlocks.AssignedAt(text, path.Start, path.Selectors))
                            use.Writes.Add(new Store { Part = below, Literal = Stored(text, path.Selectors), Conditional = Conditional(unit, unit.Body.At(path.Start)) });
                        else use.Reads.Add(below);
                        continue;
                    }
                    var further = Uses(argument.Callee, argument.Parameter, walking, out var reached);
                    back = Math.Min(back, reached);
                    if (further == null) continue;
                    var guarded = Conditional(unit, unit.Body.At(path.Start));
                    use.Writes.AddRange(further.Writes.Select(write => new Store { Part = below + write.Part, Literal = write.Literal, Conditional = guarded || write.Conditional }));
                    use.Reads.AddRange(further.Reads.Select(part => below + part));
                }
            }
            walking.RemoveAt(walking.Count - 1);
            if (back >= walking.Count) _uses[key] = use;
            return use;
        }

        // The parts no other of them holds, each once.
        static List<string> Outermost(List<string> parts) =>
            parts.Distinct(StringComparer.OrdinalIgnoreCase).Where(part => !parts.Any(other => !other.Equals(part, StringComparison.OrdinalIgnoreCase) && Holds(other, part))).ToList();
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
