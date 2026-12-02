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

        // Caller -> callees, caller -> names that resolved to nothing, both
        // by lower-case qualified name; caller -> library symbols it calls
        // (an instance's type, a qualified function) as written; and every
        // call's unit offset.
        internal readonly Dictionary<string, SortedSet<string>> Calls = new Dictionary<string, SortedSet<string>>();
        internal readonly Dictionary<string, SortedSet<string>> Unresolved = new Dictionary<string, SortedSet<string>>();
        internal readonly Dictionary<string, SortedSet<string>> LibraryCalls = new Dictionary<string, SortedSet<string>>();
        internal readonly Dictionary<string, List<Tuple<string, int, string>>> Sites = new Dictionary<string, List<Tuple<string, int, string>>>();
        readonly Snapshot _snapshot;
        readonly Dictionary<string, HashSet<string>> _names = new Dictionary<string, HashSet<string>>();
        readonly Dictionary<string, string> _globalTypes = new Dictionary<string, string>();

        internal ExecutionGraph(Snapshot snapshot)
        {
            _snapshot = snapshot;
            foreach (var unit in snapshot.Units.Where(unit => unit.Kind != Kinds.Unknown))
            {
                Index(Key(unit.QualifiedName), Key(unit.QualifiedName));
                Index(Short(unit.QualifiedName), Key(unit.QualifiedName));
            }
            foreach (var unit in snapshot.Units.Where(unit => Kinds.IsGlobals(unit.Kind)))
                foreach (var member in unit.Members().Where(m => !string.IsNullOrEmpty(m.Name) && !string.IsNullOrEmpty(m.Type.Trim())))
                    _globalTypes[Key(unit.QualifiedName + "." + member.Name)] = member.Type.Trim();
            foreach (var unit in snapshot.Units.Where(unit => Kinds.IsCallable(unit.Kind))) Collect(unit);
        }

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

        // Where unit calls a project object: its key and the call's offset.
        internal IEnumerable<Tuple<string, int>> CallSites(Unit unit)
        {
            var key = Key(unit.QualifiedName);
            if (!Calls.TryGetValue(key, out var callees) || !Sites.TryGetValue(key, out var sites)) return Enumerable.Empty<Tuple<string, int>>();
            return sites.Where(site => callees.Contains(site.Item1)).Select(site => Tuple.Create(site.Item1, site.Item2));
        }

        // The variables unit hands to a project callee's VAR_IN_OUT (not
        // CONSTANT), whole or a member or element of one: the callee may
        // change them (Logger(io := table), Copy(table[1])).
        internal IEnumerable<string> InOutArguments(Unit unit) => InOut(unit).Where(argument => !argument.Constant).Select(argument => argument.Name);

        // Each variable, whole or a member or element of one, unit hands to
        // a project callee's VAR_IN_OUT.
        internal IEnumerable<InOutArgument> InOut(Unit unit)
        {
            if (!Sites.TryGetValue(Key(unit.QualifiedName), out var sites)) yield break;
            var text = unit.Body.Text;
            // A property's use has no arguments.
            foreach (var site in sites.Where(site => site.Item3.EndsWith("(", StringComparison.Ordinal)))
            {
                var callee = _snapshot.ByName(site.Item1).FirstOrDefault(found => Kinds.IsCallable(found.Kind));
                if (callee == null) continue;
                var parameters = callee.VarBlocks.Where(block => block.Scope == "VAR_INPUT" || block.Scope == "VAR_IN_OUT")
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
                        yield return new InOutArgument { Callee = callee, Parameter = parameter.Item1, Constant = parameter.Item3, Name = variable, Instance = Called(site.Item3), Start = start, End = start + value.Length };
                }
            }
        }

        // Each call unit makes of a method or action of a project block
        // through an instance, and each use of a property's accessor; THIS^
        // and a bare name call the code's own.
        internal IEnumerable<InstanceCall> InstanceCalls(Unit unit)
        {
            var key = Key(unit.QualifiedName);
            if (!Calls.TryGetValue(key, out var callees) || !Sites.TryGetValue(key, out var sites)) yield break;
            foreach (var site in sites.Where(site => callees.Contains(site.Item1)))
            {
                var member = _snapshot.ByName(site.Item1).FirstOrDefault(found => found.Kind == Kinds.Method || found.Kind == Kinds.Action || found.Kind == Kinds.PropertyGet || found.Kind == Kinds.PropertySet);
                if (member == null || _snapshot.InstanceOwner(member)?.Kind != Kinds.FunctionBlock) continue;
                if (!Through(site.Item3)) continue;
                var called = Called(site.Item3);
                yield return new InstanceCall { Member = member, Instance = called.Substring(0, called.LastIndexOf('.')), Start = site.Item2, End = site.Item2 + site.Item3.TrimEnd('(').TrimEnd().Length };
            }
        }

        // What the unit's code calls by its name, THIS^ or SUPER^: of a
        // block's code, the methods, actions and accessors of the instance
        // that runs it.
        internal IEnumerable<string> OwnCalls(Unit unit)
        {
            var key = Key(unit.QualifiedName);
            if (!Calls.TryGetValue(key, out var callees) || !Sites.TryGetValue(key, out var sites)) return Enumerable.Empty<string>();
            return sites.Where(site => callees.Contains(site.Item1) && !Through(site.Item3)).Select(site => site.Item1).Distinct(StringComparer.Ordinal);
        }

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
        // however its indexes nest (a[b[i]].x), else null: an expression,
        // or what a pointer points to.
        static string Variable(string value)
        {
            var name = Name.Match(value);
            return name.Success && StBlocks.SelectorsEnd(value, name.Length) == value.Length && value.IndexOf('^') < 0 ? name.Value : null;
        }

        string ResolveType(string name) => Resolve(name) ?? (_names.TryGetValue(Short(name), out var set) && set.Count == 1 ? set.First() : null);

        void Collect(Unit unit)
        {
            var section = unit.Body;
            if (section.IsEmpty) return;
            var caller = Key(unit.QualifiedName);
            var locals = new Dictionary<string, string>();
            foreach (var member in unit.Members().Where(m => m.Name.Length > 0 && m.Type.Length > 0)) locals[Key(member.Name)] = member.Type.Trim();
            // An accessor's owner is the block or program of its property.
            var owner = _snapshot.InstanceOwner(unit);
            if (owner != null)
                foreach (var member in owner.Members().Where(m => m.Name.Length > 0 && m.Type.Length > 0)) locals[Key(member.Name)] = member.Type.Trim();
            // The declared type of a local, a GVL variable, or a member of
            // one or of a program, however deep (MAIN.fbDrive.fbTimer).
            string InstanceType(string path)
            {
                if (locals.TryGetValue(Key(path), out var type)) return type;
                if (_globalTypes.TryGetValue(Key(path), out var global)) return global;
                var dot = path.LastIndexOf('.');
                if (dot < 0) return null;
                var holder = InstanceType(path.Substring(0, dot)) ?? (Program(path.Substring(0, dot)) ? path.Substring(0, dot) : null);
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
                    if (method != null) Add(caller, method, section.At(match.Index), match.Value); else AddUnresolved(caller, name, section.At(match.Index), match.Value);
                    continue;
                }
                if (head == "THIS" || head == "SUPER") continue;
                var own = parts.Length == 1 ? Scopes(owner ?? unit).Select(scope => Resolve(scope + "." + name)).FirstOrDefault(found => found != null) : null;
                if (own != null) { Add(caller, own, section.At(match.Index), match.Value); continue; }
                var callee = Resolve(name);
                if (callee != null) { Add(caller, callee, section.At(match.Index), match.Value); continue; }
                var instance = InstanceType(name);
                if (instance != null)
                {
                    var fbType = ResolveType(instance);
                    if (fbType != null) Add(caller, fbType, section.At(match.Index), match.Value);
                    // A declared instance of a type not in the view (a library
                    // FB) is not an unresolved call.
                    else if (!locals.ContainsKey(Key(name)) && !Library.IsFunctionBlock(instance)) AddUnresolved(caller, instance, section.At(match.Index), match.Value);
                    else AddLibrary(caller, instance);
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
                        if (method != null) { Add(caller, method, section.At(match.Index), match.Value); continue; }
                        var fbType = ResolveType(type);
                        if (fbType != null) Add(caller, fbType, section.At(match.Index), match.Value);
                        if (!Library.IsFunctionBlock(type)) AddUnresolved(caller, type + "." + parts[parts.Length - 1], section.At(match.Index), match.Value);
                        else AddLibrary(caller, type);
                        continue;
                    }
                }
                if (Library.IsFunction(name) || Library.IsFunctionBlock(name))
                {
                    // A bare standard function (LEFT, ADR) says little; a
                    // namespace-qualified one names its library.
                    if (parts.Length > 1 || Library.IsFunctionBlock(name)) AddLibrary(caller, name);
                    continue;
                }
                if (_snapshot.LibraryProvides(name)) AddLibrary(caller, name);
                else AddUnresolved(caller, name, section.At(match.Index), match.Value);
            }

            // A property read runs its Get, one written its Set, in the
            // caller's task: fbAxis.P, PROG.P, THIS^.P, SUPER^.P, and P in
            // the code of its block or program. In its own accessors P is
            // the value.
            var text = section.Text;
            var itself = unit.Kind == Kinds.PropertyGet || unit.Kind == Kinds.PropertySet ? Snapshot.LastSegment(unit.OwnerName ?? "") : null;
            foreach (var path in GlobalAccessIndex.Paths(text))
            {
                var parts = path.Parts;
                var head = parts[0].ToUpperInvariant();
                IEnumerable<string> scopes = null;
                string property = null;
                var names = 1;
                var end = 0;
                if (head == "THIS" || head == "SUPER")
                {
                    var after = Dereferenced.Match(text, path.End);
                    if (!after.Success) continue;
                    scopes = Scopes(owner ?? unit).Skip(head == "SUPER" ? 1 : 0);
                    property = after.Groups["name"].Value;
                    end = after.Index + after.Length;
                }
                else
                {
                    // The first part past an instance that names a property.
                    for (var at = 1; at < parts.Length && property == null; at++)
                    {
                        var holder = InstanceType(string.Join(".", parts.Take(at))) ?? (at == 1 && Program(parts[0]) ? parts[0] : null);
                        var block = holder == null ? null : _snapshot.ByName(Snapshot.LastSegment(holder)).FirstOrDefault(each => each.Kind == Kinds.FunctionBlock || each.Kind == Kinds.Program);
                        if (block == null || !Scopes(block).Any(scope => Accessor(scope, parts[at], false) != null || Accessor(scope, parts[at], true) != null)) continue;
                        scopes = Scopes(block);
                        property = parts[at];
                        names = at + 1;
                    }
                    if (property == null && !locals.ContainsKey(Key(parts[0])) && !parts[0].Equals(itself, StringComparison.OrdinalIgnoreCase))
                    {
                        scopes = Scopes(owner ?? unit);
                        property = parts[0];
                    }
                }
                if (property == null) continue;
                if (end == 0) end = path.Start + Regex.Match(text.Substring(path.Start), @"^[A-Za-z_]\w*(?:\s*\.\s*[A-Za-z_]\w*){" + (names - 1) + "}").Length;
                // Only the property itself written, not a part of what it gives, runs the Set.
                var set = text.Substring(end, path.Selectors - end).Trim().Length == 0 && StBlocks.AssignedAt(text, path.Start, path.Selectors);
                var accessor = scopes.Select(scope => Accessor(scope, property, set)).FirstOrDefault(found => found != null);
                if (accessor != null) Add(caller, accessor, section.At(path.Start), text.Substring(path.Start, end - path.Start));
            }
        }

        static readonly Regex Dereferenced = new Regex(@"\G\s*\^\s*\.\s*(?<name>[A-Za-z_]\w*)");

        // The key of the Set or the Get of the block's property, or null.
        string Accessor(string block, string property, bool set) => Resolve(block + "." + property + (set ? ".set" : ".get"));

        bool Program(string name) => _snapshot.ByName(name).Any(unit => unit.Kind == Kinds.Program);

        // The type of member name of the program or function block type.
        string MemberType(string type, string name)
        {
            var holder = _snapshot.ByName(Snapshot.LastSegment(type)).FirstOrDefault(unit => unit.Kind == Kinds.Program || unit.Kind == Kinds.FunctionBlock || unit.Kind == Kinds.Struct);
            return holder == null ? null : Snapshot.Fields(holder).Where(field => Key(field.Item1) == Key(name) && field.Item2.Length > 0).Select(field => field.Item2.Trim()).FirstOrDefault();
        }

        // A function block and the blocks it extends, nearest first: where a
        // bare call to a method or action of its own resolves.
        IEnumerable<string> Scopes(Unit block)
        {
            var seen = new HashSet<string>();
            for (var current = block; current != null && seen.Add(Key(current.QualifiedName));)
            {
                yield return current.QualifiedName;
                var extends = ExtendsName.Match(current.Declaration ?? "");
                current = extends.Success ? _snapshot.ByName(Snapshot.LastSegment(extends.Groups[1].Value)).FirstOrDefault(unit => unit.Kind == Kinds.FunctionBlock) : null;
            }
        }

        void Add(string caller, string callee, int offset, string text)
        {
            if (!Calls.TryGetValue(caller, out var set)) Calls[caller] = set = new SortedSet<string>(StringComparer.Ordinal);
            set.Add(callee);
            Site(caller, callee, offset, text);
        }

        void AddUnresolved(string caller, string name, int offset, string text)
        {
            Site(caller, name, offset, text);
            if (!Unresolved.TryGetValue(caller, out var set)) Unresolved[caller] = set = new SortedSet<string>(StringComparer.Ordinal);
            set.Add(name);
        }

        void AddLibrary(string caller, string name)
        {
            if (!LibraryCalls.TryGetValue(caller, out var set)) LibraryCalls[caller] = set = new SortedSet<string>(StringComparer.Ordinal);
            set.Add(name);
        }

        void Site(string caller, string name, int offset, string text)
        {
            if (!Sites.TryGetValue(caller, out var list)) Sites[caller] = list = new List<Tuple<string, int, string>>();
            list.Add(Tuple.Create(name, offset, text));
        }
    }
}
