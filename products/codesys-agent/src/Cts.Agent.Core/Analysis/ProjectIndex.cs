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
        internal static readonly Regex QualifiedOnly = new Regex(@"\{\s*attribute\s+'qualified_only'\s*\}", RegexOptions.IgnoreCase);
        readonly Dictionary<string, Tuple<Unit, VarMember>> _qualified = new Dictionary<string, Tuple<Unit, VarMember>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Tuple<Unit, VarMember>> _bare = new Dictionary<string, Tuple<Unit, VarMember>>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The programs by the name code calls them, several when
        // applications each have one of that name.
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

        // A program's variables live as long as a global's, and any code
        // reaches them: PROG.x from anywhere, x from the program's own body,
        // actions, methods and accessors. Its VAR_TEMP is made anew on each
        // call and a VAR_IN_OUT is another's variable.
        static VarMember Kept(Unit program, string name) => program.Members()
            .FirstOrDefault(member => member.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && member.Scope != "VAR_TEMP" && member.Scope != "VAR_IN_OUT");

        // The program whose variables the unit's code names bare: the
        // program itself, or the one its method, action or accessor
        // belongs to.
        Unit Home(Unit unit)
        {
            var home = unit.Kind == Kinds.Program ? unit : _snapshot.InstanceOwner(unit);
            return home?.Kind == Kinds.Program ? home : null;
        }

        // The program a name calls from the unit: of several of that name,
        // the one of the unit's application.
        Unit Program(Unit unit, string name) => Snapshot.Nearest(_snapshot.Programs(name), unit);

        // The global a path in the unit's code starts with: GVL.x(.member),
        // PROG.x(.member), a bare x(.member) of the unit's program, else of
        // a GVL; past THIS^ (*self*) only the program's. *used*: how many
        // parts name it (GVL.x 2, x 1).
        Tuple<Unit, VarMember> Resolve(Unit unit, string[] parts, bool self, out bool qualified, out int used)
        {
            qualified = true;
            used = 1;
            var home = Home(unit);
            // A method's own variable hides its program's, not from THIS^.
            var hidden = !self && unit != home && unit.Members().Any(member => member.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
            if (home != null && !hidden && home.Members().Any(member => member.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase)))
            {
                var own = Kept(home, parts[0]);
                return own == null ? null : Tuple.Create(home, own);
            }
            if (self || Locals(unit).Contains(parts[0])) return null;
            for (var count = parts.Length; count > 1; count--)
                if (_qualified.TryGetValue(string.Join(".", parts.Take(count)), out var found)) { used = count; return found; }
            var program = parts.Length > 1 ? Program(unit, parts[0]) : null;
            var member = program == null ? null : Kept(program, parts[1]);
            if (member != null) { used = 2; return Tuple.Create(program, member); }
            qualified = false;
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
            var text = section.Text;
            var handed = _graph.InOut(unit).ToList();
            var once = Once(unit);
            foreach (var path in Variables(text))
            {
                var resolved = Resolve(unit, path.Parts, path.Self, out var qualified, out var used);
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
                    // source, so it is no write, nor is a property written
                    // (Fast.fbAxis.P := 5): its Set runs.
                    var direct = Access(field, StBlocks.AssignedAt(text, path.Start, path.Selectors) && !_graph.UsesProperty(unit, section.At(path.Start)));
                    direct.Constant = Stored(text, path.Selectors);
                    direct.Once = direct.Write && once.Any(arm => arm.Item1 <= direct.Offset && direct.Offset < arm.Item2);
                    direct.Conditional = direct.Write && Conditional(unit, direct.Offset);
                    found.Add(direct);
                    continue;
                }
                // Through a VAR_IN_OUT the callee's writes and reads of the
                // parameter reach the variable, each part it reaches once.
                var use = Uses(argument.Callee, argument.Parameter);
                var parts = Reached(use);
                if (parts.Count == 0)
                {
                    var untouched = Access(field, false);
                    untouched.Handed = true;
                    found.Add(untouched);
                    continue;
                }
                found.AddRange(parts.Select(part => Through(Access(field + part.Item1, part.Item2), argument.Callee, use, field, once)));
            }
            // A method or action called through an instance reaches what the
            // instance's VAR_IN_OUTs were given where the instance is called,
            // in the task of this call, not of that one.
            foreach (var call in _graph.InstanceCalls(unit))
                foreach (var bound in Bound(unit, call, new List<string>(), out _))
                {
                    var resolved = Resolve(bound.Item1, bound.Item2.Parts, bound.Item2.Self, out var qualified, out var used);
                    if (resolved == null) continue;
                    var field = Below(bound.Item1.Body.Text, bound.Item2, used);
                    found.AddRange(Reached(bound.Item3).Select(part => Through(new GlobalAccess
                    {
                        Unit = unit, Global = resolved.Item1, Member = resolved.Item2, Target = string.Join(".", bound.Item2.Parts), Field = field + part.Item1, Write = part.Item2,
                        Offset = call.Start, EndOffset = call.End, Confidence = qualified ? "high" : "medium",
                    }, call.Member, bound.Item3, field, once)));
                }
            return found;
        }

        // A method's or action's names include its block's or program's own.
        HashSet<string> Locals(Unit unit) => _locals.TryGetValue(unit, out var known) ? known
            : _locals[unit] = new HashSet<string>(_snapshot.MembersSeenBy(unit).Where(m => m.Name.Length > 0).Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<Unit, HashSet<string>> _locals = new Dictionary<Unit, HashSet<string>>();

        // The parts of a parameter a use reaches, each once: those written
        // (true), then those only read.
        static List<Tuple<string, bool>> Reached(Use use)
        {
            var writes = Outermost(use.Writes.Select(write => write.Part).ToList());
            var reads = Outermost(use.Reads).Where(read => !writes.Any(write => Holds(write, read)));
            return writes.Select(part => Tuple.Create(part, true)).Concat(reads.Select(part => Tuple.Create(part, false))).ToList();
        }

        // A part reached through callee's parameter, given as *field*: for a
        // write, the literal the callee stores, whether the write is made
        // once, and whether a condition guards it here or in the callee.
        GlobalAccess Through(GlobalAccess part, Unit callee, Use use, string field, List<Tuple<int, int>> once)
        {
            part.Through = callee;
            if (!part.Write) return part;
            var below = part.Field.Substring(field.Length);
            part.Constant = use.Stored(below);
            part.Once = once.Any(arm => arm.Item1 <= part.Offset && part.Offset < arm.Item2);
            part.Conditional = Conditional(part.Unit, part.Offset) || use.Conditional(below);
            return part;
        }

        // What each VAR_IN_OUT of the block the call's instance is was given
        // where the instance is called, for those the method or action uses:
        // the code that gives it, its path there and the use. *back* as Uses
        // has it.
        List<Tuple<Unit, NamedPath, Use>> Bound(Unit unit, InstanceCall call, List<string> walking, out int back)
        {
            back = walking.Count;
            var found = new List<Tuple<Unit, NamedPath, Use>>();
            var instance = Instance(unit, call.Instance);
            if (instance.Count == 0) return found;
            foreach (var parameter in _snapshot.InstanceOwner(call.Member).VarBlocks.Where(block => block.Scope == "VAR_IN_OUT").SelectMany(block => block.Members).Where(member => member.Name.Length > 0))
            {
                // What this instance was given, also by the code of a block
                // on its path; a call in a block's code reaches what that
                // inner instance of every instance of the block was given.
                var given = instance.SelectMany((key, at) => Bindings.TryGetValue(key + "\n" + ExecutionGraph.Key(parameter.Name), out var each)
                    ? each.Where(binding => at == 0 || binding.Item3 == key) : Enumerable.Empty<Tuple<Unit, NamedPath, string>>()).ToList();
                if (given.Count == 0) continue;
                // A method's own variable of that name hides the block's from
                // it, not from the methods it calls on its instance.
                bool Hides(Unit code) => code.Members().Any(member => member.Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase));
                var use = new Use();
                foreach (var entry in Hides(call.Member) ? Own(call.Member).Where(each => !Hides(each)) : new[] { call.Member })
                {
                    var each = Uses(entry, parameter.Name, walking, out var reached);
                    back = Math.Min(back, reached);
                    if (each == null) continue;
                    use.Writes.AddRange(each.Writes);
                    use.Reads.AddRange(each.Reads);
                }
                found.AddRange(given.Select(each => Tuple.Create(each.Item1, each.Item2, use)));
            }
            return found;
        }

        // Each call of a block instance that gives a VAR_IN_OUT a variable,
        // by each key of the instance and the parameter: the code, the
        // variable's path and the instance's first key.
        Dictionary<string, List<Tuple<Unit, NamedPath, string>>> Bindings => _bindings ?? (_bindings = Bind());
        Dictionary<string, List<Tuple<Unit, NamedPath, string>>> _bindings;

        Dictionary<string, List<Tuple<Unit, NamedPath, string>>> Bind()
        {
            var bindings = new Dictionary<string, List<Tuple<Unit, NamedPath, string>>>(StringComparer.Ordinal);
            foreach (var unit in _snapshot.Units.Where(unit => Kinds.IsCallable(unit.Kind) && !unit.Body.IsEmpty))
                foreach (var argument in _graph.InOut(unit).Where(argument => argument.Callee.Kind == Kinds.FunctionBlock))
                {
                    var instance = Instance(unit, argument.Instance);
                    var path = Variables(unit.Body.Text).FirstOrDefault(each => each.Start == argument.Start && each.Selectors == argument.End);
                    if (instance.Count == 0 || path == null) continue;
                    foreach (var key in instance.Select(each => each + "\n" + ExecutionGraph.Key(argument.Parameter)))
                    {
                        if (!bindings.TryGetValue(key, out var list)) bindings[key] = list = new List<Tuple<Unit, NamedPath, string>>();
                        list.Add(Tuple.Create(unit, path, instance[0]));
                    }
                }
            return bindings;
        }

        // The instance a path names, as keys: first its whole path from the
        // program, GVL or code that declares its first part
        // ("prg_main.linea.fbfill"), then from each block or structure on
        // the way ("fb_line.fbfill"), as the code of that block names the
        // one of whichever instance runs it; none when the path names no
        // variable of the project.
        List<string> Instance(Unit unit, string path)
        {
            var parts = path.Split('.');
            bool Named(VarMember each, int at) => each.Name.Equals(parts[at], StringComparison.OrdinalIgnoreCase);
            Unit holder;
            VarMember member;
            int next;
            var program = parts.Length > 1 ? Program(unit, parts[0]) : null;
            if (_snapshot.MembersSeenBy(unit).Any(each => Named(each, 0)))
            {
                holder = unit.Members().Any(each => Named(each, 0)) ? unit : _snapshot.InstanceOwner(unit);
                member = holder.Members().First(each => Named(each, 0));
                next = 1;
            }
            else if (program != null)
            {
                holder = program;
                member = program.Members().FirstOrDefault(each => Named(each, 1));
                next = 2;
            }
            else
            {
                var global = Resolve(unit, parts, false, out _, out next);
                holder = global?.Item1;
                member = global?.Item2;
            }
            var found = member == null ? null : Tuple.Create(member.Name, member.Type);
            var holders = new List<Unit> { holder };
            var names = new List<string> { found?.Item1 };
            for (; found != null && next < parts.Length; next++)
            {
                holder = _snapshot.ByName(Snapshot.LastSegment(found.Item2.Trim())).FirstOrDefault(each => each.Kind == Kinds.FunctionBlock || each.Kind == Kinds.Struct);
                found = holder == null ? null : Snapshot.Fields(holder).FirstOrDefault(each => each.Item1.Equals(parts[next], StringComparison.OrdinalIgnoreCase));
                holders.Add(holder);
                names.Add(found?.Item1);
            }
            return found == null ? new List<string>() : holders.Select((each, at) => ExecutionGraph.Key(each.QualifiedName + "." + string.Join(".", names.Skip(at)))).ToList();
        }

        // A variable path in implementation text: its names, where it
        // starts, where the names end and where its selectors do; *Self*
        // past THIS^ or SUPER^.
        internal sealed class NamedPath
        {
            internal string[] Parts;
            internal int Start, End, Selectors;
            internal bool Self;
        }

        // Each path the text names that may be a variable: not a field of
        // something else (a[i].x, p^.x) and not an argument's name
        // (fb(x := 1), fb(Q => y)).
        internal static IEnumerable<NamedPath> Paths(string text)
        {
            foreach (Match match in PathName.Matches(text))
            {
                if (StBlocks.Before(text, match.Index) == '.') continue;
                var end = match.Index + match.Length;
                if (StBlocks.LabelsArgument(text, end) || StBlocks.Before(text, match.Index) is char open && (open == '(' || open == ',') && StBlocks.AssignsAt(text, end)) continue;
                yield return new NamedPath { Parts = match.Groups["path"].Value.Split('.').Select(part => part.Trim()).ToArray(), Start = match.Index, End = end, Selectors = StBlocks.SelectorsEnd(text, end) };
            }
        }

        static readonly Regex Dereferenced = new Regex(@"\G\s*\^\s*\.\s*(?<names>[A-Za-z_]\w*(?:\s*\.\s*[A-Za-z_]\w*)*)");

        // The path past THIS^. or SUPER^. (THIS^.fbAxis.P is fbAxis.P), or
        // null where the path is not THIS or SUPER so followed.
        internal static NamedPath Past(string text, NamedPath path)
        {
            var head = path.Parts[0].ToUpperInvariant();
            var after = path.Parts.Length == 1 && (head == "THIS" || head == "SUPER") ? Dereferenced.Match(text, path.End) : null;
            if (after == null || !after.Success) return null;
            var names = after.Groups["names"];
            var end = names.Index + names.Length;
            return new NamedPath { Parts = Regex.Split(names.Value, @"\s*\.\s*"), Start = names.Index, End = end, Selectors = StBlocks.SelectorsEnd(text, end), Self = true };
        }

        // Each path the code names a variable by, THIS^.x as x: in a
        // program's code the program's, in a block's its own, also a
        // VAR_IN_OUT that binds the caller's variable.
        static IEnumerable<NamedPath> Variables(string text) => Paths(text).Select(path => Past(text, path) ?? path);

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
        // and in the callees it hands the parameter on to; of a block's
        // methods and actions, those its code calls: one called through an
        // instance runs in the task of that call.
        Use Uses(Unit callee, string parameter) => Uses(callee, parameter, new List<string>(), out _);

        // Callee and the methods and actions of its block it calls on its
        // own instance, however deep, that name the parameter as it does.
        List<Unit> Code(Unit callee, string parameter) => new[] { callee }.Concat(Own(callee).Where(next => Sees(next, callee, parameter))).ToList();

        // The methods and actions of its block the code calls on its own
        // instance, however deep.
        IEnumerable<Unit> Own(Unit code)
        {
            var block = code.Kind == Kinds.FunctionBlock ? code : _snapshot.InstanceOwner(code);
            if (block == null) yield break;
            var queue = new Queue<Unit>(new[] { code });
            var seen = new HashSet<Unit> { code };
            while (queue.Count > 0)
                foreach (var key in _graph.OwnCalls(queue.Dequeue()))
                {
                    var next = _snapshot.ByName(key).FirstOrDefault(each => Kinds.IsCallable(each.Kind) && _snapshot.InstanceOwner(each) == block);
                    if (next == null || !seen.Add(next)) continue;
                    yield return next;
                    queue.Enqueue(next);
                }
        }

        // Whether the code names by *parameter* what callee does: callee
        // itself, and for a variable of a block the block and its methods
        // and actions with no variable of their own of that name.
        bool Sees(Unit code, Unit callee, string parameter)
        {
            if (code == callee) return true;
            bool Declares(Unit unit) => unit.Members().Any(member => member.Name.Equals(parameter, StringComparison.OrdinalIgnoreCase));
            var block = callee.Kind == Kinds.FunctionBlock ? callee : _snapshot.InstanceOwner(callee);
            if (block?.Kind != Kinds.FunctionBlock || callee != block && Declares(callee)) return false;
            return code == block || _snapshot.InstanceOwner(code) == block && !Declares(code);
        }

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
            foreach (var unit in Code(callee, parameter).Where(each => !each.Body.IsEmpty))
            {
                var text = unit.Body.Text;
                var handed = _graph.InOut(unit).ToList();
                foreach (var path in Variables(text).Where(each => each.Parts[0].Equals(parameter, StringComparison.OrdinalIgnoreCase)))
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
                // An instance given the parameter, whose method or action
                // the code calls.
                foreach (var call in _graph.InstanceCalls(unit))
                {
                    var bound = Bound(unit, call, walking, out var reached);
                    back = Math.Min(back, reached);
                    var guarded = Conditional(unit, call.Start);
                    foreach (var each in bound.Where(each => each.Item2.Parts[0].Equals(parameter, StringComparison.OrdinalIgnoreCase) && Sees(each.Item1, callee, parameter)))
                    {
                        var below = Below(each.Item1.Body.Text, each.Item2, 1);
                        use.Writes.AddRange(each.Item3.Writes.Select(write => new Store { Part = below + write.Part, Literal = write.Literal, Conditional = guarded || write.Conditional }));
                        use.Reads.AddRange(each.Item3.Reads.Select(part => below + part));
                    }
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
