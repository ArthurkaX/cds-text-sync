using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Cts.Analysis
{
    // A variable handed to a callee's VAR_IN_OUT: the callee reaches it
    // through the parameter.
    internal sealed class InOutArgument
    {
        internal Unit Callee;
        // Instance: what the call names, as written (fbAxis, PRG_Main.fbAxis).
        internal string Parameter, Name, Instance;
        // A CONSTANT parameter the callee only reads.
        internal bool Constant;
        // Where the argument stands in the caller's body text.
        internal int Start, End;
    }

    // A call of a block's method or action through an instance
    // (fbAxis.Stop(), PRG_Main.fbAxis.Stop()), or a use of its property
    // (fbAxis.Speed): it runs in the caller's task.
    internal sealed class InstanceCall
    {
        internal Unit Member;
        // The instance as written; where the call's name starts and ends.
        internal string Instance;
        internal int Start, End;
    }

    // Who calls whom among the project's POUs, from the implementations:
    // calls resolve against project units and declared FB instances only, so
    // an unknown library or dynamic call adds no edge.
    internal sealed class ExecutionGraph
    {
        static readonly Regex Call = new Regex(@"\b(?<callee>[A-Za-z_]\w*(?:\s*\.\s*[A-Za-z_]\w*)*)\s*\(");
        static readonly HashSet<string> NonCalls = new HashSet<string> { "IF", "ELSIF", "FOR", "WHILE", "CASE", "REPEAT", "RETURN", "SEL", "MUX", "AND", "OR", "XOR", "NOT", "MOD", "TO", "BY", "DO", "THEN", "OF", "UNTIL" };
        static readonly Regex ExtendsName = new Regex(@"\bEXTENDS\s+([A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)", RegexOptions.IgnoreCase);

        // By the caller's id: the callees by lower-case qualified name, the
        // names that resolved to nothing, the library symbols it calls (an
        // instance's type, a qualified function) as written, and every call's
        // unit offset. Programs of one name in two applications share a name,
        // not a text, nor what it calls.
        readonly Dictionary<string, SortedSet<string>> _calls = new Dictionary<string, SortedSet<string>>();
        internal readonly Dictionary<string, SortedSet<string>> Unresolved = new Dictionary<string, SortedSet<string>>();
        internal readonly Dictionary<string, SortedSet<string>> LibraryCalls = new Dictionary<string, SortedSet<string>>();
        readonly Dictionary<string, List<Tuple<string, int, string>>> _sites = new Dictionary<string, List<Tuple<string, int, string>>>();
        readonly Snapshot _snapshot;
        readonly Dictionary<string, HashSet<string>> _names = new Dictionary<string, HashSet<string>>();
        readonly Dictionary<string, string> _globalTypes = new Dictionary<string, string>();
        // The GVL variables of each bare name, with their lists: a name may
        // repeat in the lists of other applications. A qualified_only
        // list's variables have no bare name.
        readonly Dictionary<string, List<Tuple<Unit, VarMember>>> _bare = new Dictionary<string, List<Tuple<Unit, VarMember>>>();
        // Each property use, by the caller's id and offset.
        readonly HashSet<string> _properties = new HashSet<string>(StringComparer.Ordinal);

        internal ExecutionGraph(Snapshot snapshot)
        {
            _snapshot = snapshot;
            foreach (var unit in snapshot.Units.Where(unit => unit.Kind != Kinds.Unknown))
            {
                Index(Key(unit.QualifiedName), Key(unit.QualifiedName));
                Index(Short(unit.QualifiedName), Key(unit.QualifiedName));
            }
            foreach (var unit in snapshot.Units.Where(unit => Kinds.IsGlobals(unit.Kind)))
                foreach (var member in unit.Members().Where(m => !string.IsNullOrEmpty(m.Name)))
                {
                    if (!string.IsNullOrEmpty(member.Type.Trim())) _globalTypes[Key(unit.QualifiedName + "." + member.Name)] = member.Type.Trim();
                    if (GlobalAccessIndex.QualifiedOnly.IsMatch(unit.Text ?? "")) continue;
                    if (!_bare.TryGetValue(Key(member.Name), out var declared)) _bare[Key(member.Name)] = declared = new List<Tuple<Unit, VarMember>>();
                    declared.Add(Tuple.Create(unit, member));
                }
            foreach (var unit in snapshot.Units.Where(unit => Kinds.IsCallable(unit.Kind))) Collect(unit);
        }

        // The GVL variables a bare name reaches from the unit: those of
        // the lists nearest it, of its own application where another
        // application declares the name too.
        internal List<Tuple<Unit, VarMember>> Bare(string name, Unit unit)
        {
            if (!_bare.TryGetValue(Key(name), out var declared)) return new List<Tuple<Unit, VarMember>>();
            var near = _snapshot.Nearby(declared.Select(each => each.Item1).Distinct(), unit.SourcePath);
            return declared.Where(each => near.Contains(each.Item1)).ToList();
        }

        // Every GVL variable a bare name reaches from the unit, of the
        // types *of* takes.
        internal IEnumerable<VarMember> BareGlobals(Unit unit, Func<VarMember, bool> of) =>
            _bare.Where(pair => pair.Value.Any(each => of(each.Item2))).SelectMany(pair => Bare(pair.Key, unit)).Select(each => each.Item2).Where(of);

        // Whether a bare name reaches a GVL variable from the unit, in one list or several.
        internal bool Declares(string name, Unit unit) => Bare(name, unit).Count > 0;

        internal static string Key(string name) => (name ?? "").Trim().ToLowerInvariant();
        static string Short(string name) => Snapshot.LastSegment(Key(name));

        void Index(string key, string name)
        {
            if (!_names.TryGetValue(key, out var set)) _names[key] = set = new HashSet<string>();
            set.Add(name);
        }

        internal string Resolve(string name) => _names.TryGetValue(Key(name), out var set) && set.Count == 1 ? set.First() : null;

        static readonly Regex NamedArgument = new Regex(@"^(?<parameter>[A-Za-z_]\w*)\s*:=\s*(?<value>.*)$", RegexOptions.Singleline);
        static readonly Regex Name = new Regex(@"^[A-Za-z_]\w*");

        // Where unit calls a project object: its key, the call's offset and
        // the call's text.
        internal IEnumerable<Tuple<string, int, string>> CallSites(Unit unit) =>
            _calls.TryGetValue(unit.Id, out var callees) ? _sites[unit.Id].Where(site => callees.Contains(site.Item1)) : Enumerable.Empty<Tuple<string, int, string>>();

        // The project object a call site of unit names: its application's
        // or the POU pool's.
        internal Unit Callee(Unit unit, string key) => _snapshot.Nearest(_snapshot.ByName(key).Where(found => Kinds.IsCallable(found.Kind)), unit);

        // The variables unit hands to a project callee's VAR_IN_OUT (not
        // CONSTANT), whole or a member or element of one: the callee may
        // change them (Logger(io := table), Copy(table[1])).
        internal IEnumerable<string> InOutArguments(Unit unit) => InOut(unit).Where(argument => !argument.Constant).Select(argument => argument.Name);

        // Each variable, whole or a member or element of one, unit hands to
        // a project callee's VAR_IN_OUT.
        internal IEnumerable<InOutArgument> InOut(Unit unit)
        {
            if (!_sites.TryGetValue(unit.Id, out var sites)) yield break;
            var text = unit.Body.Text;
            // A property's use has no arguments.
            foreach (var site in sites.Where(site => site.Item3.EndsWith("(", StringComparison.Ordinal)))
            {
                var callee = Callee(unit, site.Item1);
                if (callee == null) continue;
                var parameters = Family(callee).SelectMany(each => each.VarBlocks).Where(block => block.Scope == "VAR_INPUT" || block.Scope == "VAR_IN_OUT")
                    .SelectMany(block => block.Members.Select(member => Tuple.Create(member.Name, block.Scope == "VAR_IN_OUT", block.Constant))).ToList();
                var opening = site.Item2 - unit.Body.Base + site.Item3.Length - 1;
                var close = StCalls.Close(text, opening);
                if (close < 0) continue;
                var spans = StCalls.Spans(text.Substring(opening + 1, close - opening - 1));
                for (var index = 0; index < spans.Count; index++)
                {
                    var start = opening + 1 + spans[index].Key;
                    var argument = text.Substring(start, spans[index].Value);
                    var named = NamedArgument.Match(argument);
                    var parameter = named.Success
                        ? parameters.FirstOrDefault(item => item.Item1.Equals(named.Groups["parameter"].Value, StringComparison.OrdinalIgnoreCase))
                        : index < parameters.Count ? parameters[index] : null;
                    if (named.Success) start += named.Groups["value"].Index;
                    var value = named.Success ? named.Groups["value"].Value.TrimEnd() : argument;
                    var variable = Variable(value);
                    if (parameter != null && parameter.Item2 && variable != null)
                        yield return new InOutArgument { Callee = callee, Parameter = parameter.Item1, Constant = parameter.Item3, Name = variable.Parts[0], Instance = Called(site.Item3), Start = start + variable.Start, End = start + value.Length };
                }
            }
        }

        // Each call unit makes of a method or action of a project block
        // through an instance, and each use of a property's accessor; THIS^
        // and a bare name call the code's own.
        internal IEnumerable<InstanceCall> InstanceCalls(Unit unit)
        {
            foreach (var site in CallSites(unit))
            {
                var member = _snapshot.Nearest(_snapshot.ByName(site.Item1).Where(found => found.Kind == Kinds.Method || found.Kind == Kinds.Action || found.Kind == Kinds.PropertyGet || found.Kind == Kinds.PropertySet), unit);
                if (member == null || _snapshot.InstanceOwner(member)?.Kind != Kinds.FunctionBlock) continue;
                if (!Through(site.Item3)) continue;
                var called = Called(site.Item3);
                yield return new InstanceCall { Member = member, Instance = called.Substring(0, called.LastIndexOf('.')), Start = site.Item2, End = site.Item2 + site.Item3.TrimEnd('(').TrimEnd().Length };
            }
        }

        // What the unit's code calls by its name, THIS^ or SUPER^: of a
        // block's code, the methods, actions and accessors of the instance
        // that runs it.
        internal IEnumerable<string> OwnCalls(Unit unit) =>
            CallSites(unit).Where(site => !Through(site.Item3)).Select(site => site.Item1).Distinct(StringComparer.Ordinal);

        // Whether a call's text names an instance: fb.Stop, not Stop or THIS^.Stop.
        static bool Through(string call)
        {
            var called = Called(call);
            var head = called.Split('.')[0].TrimEnd('^').ToUpperInvariant();
            return called.IndexOf('.') >= 0 && head != "THIS" && head != "SUPER";
        }

        // The name a call's text calls: "fb . Stop (" is fb.Stop.
        static string Called(string call) => Regex.Replace(call.TrimEnd('('), @"\s+", "");

        // The variable a value is, whole or a member or element of one,
        // however its indexes nest (a[b[i]].x), THIS^.x as x: its path, else
        // null: an expression, or what a pointer points to.
        static GlobalAccessIndex.NamedPath Variable(string value)
        {
            var name = Name.Match(value);
            if (!name.Success) return null;
            var path = new GlobalAccessIndex.NamedPath { Parts = new[] { name.Value }, End = name.Length, Selectors = StBlocks.SelectorsEnd(value, name.Length) };
            path = GlobalAccessIndex.Past(value, path) ?? path;
            return path.Selectors == value.Length && value.IndexOf('^', path.Start) < 0 ? path : null;
        }

        string ResolveType(string name) => Resolve(name) ?? (_names.TryGetValue(Short(name), out var set) && set.Count == 1 ? set.First() : null);

        void Collect(Unit unit)
        {
            var section = unit.Body;
            if (section.IsEmpty) return;
            var locals = new Dictionary<string, string>();
            // An accessor's owner is the block or program of its property;
            // a variable of the unit's own hides the owner's.
            var owner = _snapshot.InstanceOwner(unit);
            foreach (var member in _snapshot.MembersSeenBy(unit).Where(m => m.Name.Length > 0 && m.Type.Length > 0)) locals[Key(member.Name)] = member.Type.Trim();
            // The declared type of a local, a GVL variable, or a member of
            // one or of a program, however deep (MAIN.fbDrive.fbTimer).
            string InstanceType(string path)
            {
                if (locals.TryGetValue(Key(path), out var type)) return type;
                if (_globalTypes.TryGetValue(Key(path), out var global)) return global;
                // A name the lists near the unit give two types is open.
                var bare = Bare(path, unit).Select(each => each.Item2.Type.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (bare.Count > 0) return bare.Count == 1 && bare[0].Length > 0 ? bare[0] : null;
                var dot = path.LastIndexOf('.');
                if (dot < 0) return null;
                var prefix = path.Substring(0, dot);
                var holder = InstanceType(prefix) is string held ? Block(held, unit) : Program(prefix, unit);
                return holder == null ? null : MemberType(holder, path.Substring(dot + 1));
            }

            foreach (Match match in Call.Matches(section.Text))
            {
                var name = string.Join(".", match.Groups["callee"].Value.Split('.').Select(part => part.Trim()));
                var parts = name.Split('.');
                if (NonCalls.Contains(parts[parts.Length - 1].ToUpperInvariant())) continue;
                var head = parts[0].ToUpperInvariant();
                if ((head == "THIS" || head == "SUPER") && parts.Length > 1)
                {
                    var target = unit.OwnerName;
                    if (head == "SUPER" && unit.OwnerName != null)
                    {
                        var extends = ExtendsName.Match(owner?.Declaration ?? "");
                        if (extends.Success) target = extends.Groups[1].Value;
                    }
                    var method = Resolve(target != null ? target + "." + parts[parts.Length - 1] : parts[parts.Length - 1]);
                    if (method != null) Add(unit, method, section.At(match.Index), match.Value); else AddUnresolved(unit, name, section.At(match.Index), match.Value);
                    continue;
                }
                if (head == "THIS" || head == "SUPER") continue;
                var own = parts.Length == 1 ? Scopes(owner ?? unit).Select(scope => Resolve(scope + "." + name)).FirstOrDefault(found => found != null) : null;
                if (own != null) { Add(unit, own, section.At(match.Index), match.Value); continue; }
                var callee = Resolve(name);
                if (callee != null) { Add(unit, callee, section.At(match.Index), match.Value); continue; }
                var instance = InstanceType(name);
                if (instance != null)
                {
                    var fbType = ResolveType(instance);
                    if (fbType != null) Add(unit, fbType, section.At(match.Index), match.Value);
                    // A declared instance of a type not in the view (a library
                    // FB) is not an unresolved call.
                    else if (!locals.ContainsKey(Key(name)) && !Library.IsFunctionBlock(instance)) AddUnresolved(unit, instance, section.At(match.Index), match.Value);
                    else AddLibrary(unit, instance);
                    continue;
                }
                if (parts.Length > 1)
                {
                    var prefix = string.Join(".", parts.Take(parts.Length - 1));
                    var type = InstanceType(prefix);
                    if (type != null)
                    {
                        // A method call runs the method, not the block's body.
                        var method = Resolve(type + "." + parts[parts.Length - 1]);
                        if (method != null) { Add(unit, method, section.At(match.Index), match.Value); continue; }
                        var fbType = ResolveType(type);
                        if (fbType != null) Add(unit, fbType, section.At(match.Index), match.Value);
                        if (!Library.IsFunctionBlock(type)) AddUnresolved(unit, type + "." + parts[parts.Length - 1], section.At(match.Index), match.Value);
                        else AddLibrary(unit, type);
                        continue;
                    }
                }
                if (Library.IsFunction(name) || Library.IsFunctionBlock(name))
                {
                    // A bare standard function (LEFT, ADR) says little; a
                    // namespace-qualified one names its library.
                    if (parts.Length > 1 || Library.IsFunctionBlock(name)) AddLibrary(unit, name);
                    continue;
                }
                if (_snapshot.LibraryProvides(name)) AddLibrary(unit, name);
                else AddUnresolved(unit, name, section.At(match.Index), match.Value);
            }

            // A property read runs its Get, one written its Set, in the
            // caller's task: fbAxis.P, PROG.P, THIS^.P, SUPER^.P,
            // THIS^.fbAxis.P, and P in the code of its block or program. In
            // its own accessors P is the value.
            var text = section.Text;
            var itself = unit.Kind == Kinds.PropertyGet || unit.Kind == Kinds.PropertySet ? Snapshot.LastSegment(unit.OwnerName ?? "") : null;
            foreach (var path in GlobalAccessIndex.Paths(text))
            {
                var names = path.Parts;
                var head = names[0].ToUpperInvariant();
                var self = head == "THIS" || head == "SUPER";
                var start = path.Start;
                if (self)
                {
                    var past = GlobalAccessIndex.Past(text, path);
                    if (past == null) continue;
                    names = past.Parts;
                    start = past.Start;
                }
                IEnumerable<string> scopes = null;
                string property = null;
                var used = 1;
                // The first name past an instance that names a property, the
                // first of THIS^ or SUPER^ the block's own.
                for (var at = self ? 0 : 1; at < names.Length && property == null; at++)
                {
                    var block = self ? names.Take(at).Aggregate(owner ?? unit, (holder, name) => holder != null && MemberType(holder, name) is string member ? Block(member, unit) : null)
                        : InstanceType(string.Join(".", names.Take(at))) is string typed ? Block(typed, unit) : at == 1 ? Program(names[0], unit) : null;
                    if (block == null || block.Kind == Kinds.Struct) continue;
                    var family = Scopes(block).Skip(head == "SUPER" && at == 0 ? 1 : 0).ToList();
                    if (!family.Any(scope => Accessor(scope, names[at], false) != null || Accessor(scope, names[at], true) != null)) continue;
                    scopes = family;
                    property = names[at];
                    used = at + 1;
                }
                // A bare P, or P.x, unless the name is the code's own variable
                // or a type, list or program of the project (Mode.Run).
                if (property == null && !self && !locals.ContainsKey(Key(names[0])) && !names[0].Equals(itself, StringComparison.OrdinalIgnoreCase)
                    && (names.Length == 1 || !_snapshot.ByName(names[0]).Any(each => each.OwnerName == null) && _snapshot.Programs(names[0]).Count == 0))
                {
                    scopes = Scopes(owner ?? unit);
                    property = names[0];
                }
                if (property == null) continue;
                var end = start + Regex.Match(text.Substring(start), @"^[A-Za-z_]\w*(?:\s*\.\s*[A-Za-z_]\w*){" + (used - 1) + "}").Length;
                // Only the property itself written, not a part of what it gives, runs the Set.
                var set = text.Substring(end, path.Selectors - end).Trim().Length == 0 && StBlocks.AssignedAt(text, path.Start, path.Selectors);
                var accessor = scopes.Select(scope => Accessor(scope, property, set)).FirstOrDefault(found => found != null);
                if (accessor == null) continue;
                // THIS^.fbAxis.P calls through fbAxis as fbAxis.P does.
                var from = self && used > 1 ? start : path.Start;
                Add(unit, accessor, section.At(from), text.Substring(from, end - from));
                _properties.Add(unit.Id + "\n" + section.At(from));
            }
        }

        // Whether the unit's code reads or writes a property at the offset:
        // a call of its accessor, no use of the variable that holds it.
        internal bool UsesProperty(Unit unit, int offset) => _properties.Contains(unit.Id + "\n" + offset);

        // The key of the Set or the Get of the block's property, or null.
        string Accessor(string block, string property, bool set) => Resolve(block + "." + property + (set ? ".set" : ".get"));

        // The program a name calls from the unit, of several the one of its application.
        Unit Program(string name, Unit unit) => _snapshot.Nearest(_snapshot.Programs(name), unit);

        // The function block or structure a type names, seen from the unit.
        Unit Block(string type, Unit unit) =>
            _snapshot.Nearest(_snapshot.ByName(Snapshot.LastSegment(type)).Where(each => each.Kind == Kinds.FunctionBlock || each.Kind == Kinds.Struct), unit);

        // The type of member name of the program, function block, the blocks
        // it extends, or structure.
        string MemberType(Unit holder, string name) => Family(holder).SelectMany(Snapshot.Fields)
            .Where(field => Key(field.Item1) == Key(name) && field.Item2.Length > 0).Select(field => field.Item2.Trim()).FirstOrDefault();

        // A function block and the blocks it extends, nearest first: where a
        // bare call to a method or action of its own resolves.
        IEnumerable<string> Scopes(Unit block) => Family(block).Select(each => each.QualifiedName);

        // A function block and the blocks it extends, nearest first; any
        // other unit alone.
        internal IEnumerable<Unit> Family(Unit block)
        {
            var seen = new HashSet<string>();
            for (var current = block; current != null && seen.Add(Key(current.QualifiedName));)
            {
                yield return current;
                var extends = ExtendsName.Match(current.Declaration ?? "");
                current = extends.Success ? _snapshot.Nearest(_snapshot.ByName(Snapshot.LastSegment(extends.Groups[1].Value)).Where(unit => unit.Kind == Kinds.FunctionBlock), current) : null;
            }
        }

        void Add(Unit caller, string callee, int offset, string text)
        {
            Named(_calls, caller).Add(callee);
            Site(caller, callee, offset, text);
        }

        void AddUnresolved(Unit caller, string name, int offset, string text)
        {
            Site(caller, name, offset, text);
            Named(Unresolved, caller).Add(name);
        }

        void AddLibrary(Unit caller, string name) => Named(LibraryCalls, caller).Add(name);

        static SortedSet<string> Named(Dictionary<string, SortedSet<string>> names, Unit caller)
        {
            if (!names.TryGetValue(caller.Id, out var set)) names[caller.Id] = set = new SortedSet<string>(StringComparer.Ordinal);
            return set;
        }

        void Site(Unit caller, string name, int offset, string text)
        {
            if (!_sites.TryGetValue(caller.Id, out var list)) _sites[caller.Id] = list = new List<Tuple<string, int, string>>();
            list.Add(Tuple.Create(name, offset, text));
        }
    }
}
