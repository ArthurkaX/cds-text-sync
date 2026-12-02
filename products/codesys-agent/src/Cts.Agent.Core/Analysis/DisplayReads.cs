using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Cts.Analysis
{
    // Reads of a global whose value reaches only a display: copied by a
    // plain assignment, through pure functions at most, into a global or a
    // function's VAR_IN_OUT that no code reads but such copies. A torn value
    // there is shown for a cycle and replaced; one that reaches a decision,
    // a call, an address or a variable of the program is not shown.
    internal sealed class DisplayReads
    {
        readonly Snapshot _snapshot;
        readonly ExecutionGraph _graph;
        readonly Func<Unit, List<GlobalAccess>> _accesses;
        // The part of a global a field reaches, as TaskAccess.Reach has it.
        readonly Func<VarMember, string, string> _part;
        readonly Dictionary<string, bool> _shows = new Dictionary<string, bool>(StringComparer.Ordinal);
        readonly Dictionary<string, bool> _pure = new Dictionary<string, bool>(StringComparer.Ordinal);
        Dictionary<string, List<GlobalAccess>> _byGlobal;

        internal DisplayReads(Snapshot snapshot, ExecutionGraph graph, Func<Unit, List<GlobalAccess>> accesses, Func<VarMember, string, string> part)
        {
            _snapshot = snapshot;
            _graph = graph;
            _accesses = accesses;
            _part = part;
        }

        // Whether code reads the global itself and only copies the value to a display.
        internal bool Shown(GlobalAccess read) =>
            !read.Write && !read.Handed && read.Through == null && Shows(read.Unit, read.Offset - read.Unit.Body.Base, 0);

        // A statement's start in the text before a read: past ';', a
        // keyword that opens a statement, or a CASE label.
        static readonly Regex Head = new Regex(@"\b(?:THEN|ELSE|DO|REPEAT|END_\w+)\b|:(?!=)", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
        static readonly Regex Target = new Regex(@"\G\s*[A-Za-z_]\w*");
        static readonly Regex Control = new Regex(@"=>|\b(?:IF|THEN|ELSIF|ELSE|CASE|OF|FOR|TO|BY|WHILE|REPEAT|UNTIL|DO|RETURN|EXIT|CONTINUE|JMP|END_\w+)\b", RegexOptions.IgnoreCase);
        // Operators and keywords a '(' follows: no call.
        static readonly Regex Keyword = new Regex(@"^(?:NOT|AND|AND_THEN|OR|OR_ELSE|XOR|MOD|IF|ELSIF|WHILE|UNTIL|CASE|RETURN|THEN|DO|TO|BY|OF|ELSE)$", RegexOptions.IgnoreCase);
        // Library functions that take or hand an address, or reach the
        // system: their result is no copy of a value.
        static readonly Regex Impure = new Regex(@"^(?:ADR|REF|DEREF|SYS\w*|CM\w*|COMPONENT_MANAGER\.\w*|IECTASK\w*)$", RegexOptions.IgnoreCase);
        // A bound or size of an array, no read of what it holds.
        static readonly Regex Bound = new Regex(@"\b(?:LOWER_BOUND|UPPER_BOUND|SIZEOF)\s*\(\s*\G", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);

        // Whether the read starting at start in unit's body is the value of a
        // plain assignment to a display.
        bool Shows(Unit unit, int start, int depth)
        {
            var key = unit.Id + "\n" + start;
            if (_shows.TryGetValue(key, out var known)) return known;
            // A copy that leads back to itself shows nothing for sure.
            _shows[key] = false;
            if (depth > 8) return false;
            var text = unit.Body.Text;
            var from = text.LastIndexOf(';', Math.Max(0, start - 1)) + 1;
            var to = text.IndexOf(';', start);
            if (to < 0) to = text.Length;
            var head = Head.Match(text, from, start - from);
            if (head.Success) from = head.Index + head.Length;
            var name = Target.Match(text, from);
            if (!name.Success) return false;
            var begin = name.Index + name.Length - name.Value.TrimStart().Length;
            var end = StBlocks.SelectorsEnd(text, name.Index + name.Length);
            var assign = text.IndexOf(":=", end, StringComparison.Ordinal);
            if (assign < 0 || assign > start || text.Substring(end, assign - end).Trim().Length > 0 || text.IndexOf('^', begin, end - begin) >= 0) return false;
            var value = text.Substring(assign + 2, to - assign - 2);
            if (Control.IsMatch(value)) return false;
            foreach (Match call in StCalls.Call.Matches(text.Substring(0, to), assign + 2))
                if (StBlocks.Before(text, call.Index) == '.' || !Pure(call.Groups["name"].Value, depth)) return false;
            return _shows[key] = Display(unit, text, begin, depth);
        }

        // Whether the path starting at begin, assigned in unit's body, is a
        // display: a global's part no code reads but to show it, or a part
        // of a function's VAR_IN_OUT bound to such a global.
        bool Display(Unit unit, string text, int begin, int depth)
        {
            var written = _accesses(unit).FirstOrDefault(access => access.Write && access.Through == null && access.Offset == unit.Body.At(begin));
            if (written != null)
            {
                var part = _part(written.Member, written.Field);
                return !Kept(written) && Of(written).Where(access => !access.Write && !access.Handed && GlobalAccessIndex.Overlap(_part(access.Member, access.Field), part))
                    .All(access => access.Unit == unit && access.Through == null && Shows(unit, access.Offset - unit.Body.Base, depth + 1));
            }
            var root = Regex.Match(text.Substring(begin), @"^[A-Za-z_]\w*").Value;
            if (unit.Kind != Kinds.Function || !unit.Members().Any(member => member.Scope == "VAR_IN_OUT" && member.Name.Equals(root, StringComparison.OrdinalIgnoreCase))
                || _graph.InOut(unit).Any(argument => argument.Name.Equals(root, StringComparison.OrdinalIgnoreCase))) return false;
            var paths = GlobalAccessIndex.Named(text, root).ToList();
            var below = paths.FirstOrDefault(path => path.Item2 == begin)?.Item1;
            if (below == null) return false;
            // Its own reads of the part copy it on, the bounds aside.
            if (!paths.Where(path => !StBlocks.AssignedAt(text, path.Item2, path.Item3) && !Bound.IsMatch(text, path.Item2) && GlobalAccessIndex.Overlap(path.Item1, below))
                .All(path => Shows(unit, path.Item2, depth + 1))) return false;
            // Each caller binds a global only the function reads.
            var bound = 0;
            foreach (var caller in _snapshot.Units.Where(each => Kinds.IsCallable(each.Kind)))
                foreach (var argument in _graph.InOut(caller).Where(argument => argument.Callee == unit && argument.Parameter.Equals(root, StringComparison.OrdinalIgnoreCase)))
                {
                    var globals = _accesses(caller).Where(access => access.Through == unit && access.Offset == caller.Body.At(argument.Start)).ToList();
                    if (globals.Count == 0 || globals.Any(Kept)
                        || globals.Any(global => Of(global).Any(access => !access.Write && !access.Handed && access.Through != unit))) return false;
                    bound++;
                }
            return bound > 0;
        }

        // Whether a call in a copied value only computes from its arguments:
        // an operator, a library function, or a project function that is.
        bool Pure(string name, int depth)
        {
            if (Keyword.IsMatch(name)) return true;
            var function = _snapshot.ByName(name).FirstOrDefault(unit => unit.Kind == Kinds.Function);
            if (function == null) return Library.IsFunction(name) && !Impure.IsMatch(name);
            if (_pure.TryGetValue(function.Id, out var known)) return known;
            _pure[function.Id] = false;
            if (depth > 8 || function.Members().Any(member => member.Scope == "VAR_IN_OUT" || member.Scope == "VAR_INPUT" && Regex.IsMatch(member.Type ?? "", @"^\s*(?:POINTER|REFERENCE)\s+TO\b", RegexOptions.IgnoreCase))
                || _accesses(function).Any(access => access.Write)) return false;
            var text = function.Body.Text;
            foreach (Match call in StCalls.Call.Matches(text))
                if (StBlocks.Before(text, call.Index) == '.' || !Pure(call.Groups["name"].Value, depth + 1)) return false;
            return _pure[function.Id] = true;
        }

        // A global placed at an address (AT %Q...) is an output, and a
        // program's variable keeps the value for the program: no display.
        static bool Kept(GlobalAccess access) => access.Global.Kind == Kinds.Program ||
            Regex.IsMatch(access.Global.DeclarationSection.Text, @"(?<![\w.])" + Regex.Escape(access.Member.Name) + @"\s+AT\s+%", RegexOptions.IgnoreCase);

        // Every access of the global in the project's code.
        List<GlobalAccess> Of(GlobalAccess access)
        {
            if (_byGlobal == null)
            {
                _byGlobal = new Dictionary<string, List<GlobalAccess>>(StringComparer.OrdinalIgnoreCase);
                foreach (var unit in _snapshot.Units.Where(unit => Kinds.IsCallable(unit.Kind)))
                    foreach (var each in _accesses(unit))
                    {
                        var key = each.Global.Id + "\n" + each.Member.Name;
                        if (!_byGlobal.TryGetValue(key, out var list)) _byGlobal[key] = list = new List<GlobalAccess>();
                        list.Add(each);
                    }
            }
            return _byGlobal.TryGetValue(access.Global.Id + "\n" + access.Member.Name, out var found) ? found : new List<GlobalAccess>();
        }
    }
}
