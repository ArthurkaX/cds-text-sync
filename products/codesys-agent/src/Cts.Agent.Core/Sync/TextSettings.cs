using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Cts.Agent;

namespace Cts.Sync
{
    // The settings of a text object its `.st` cannot hold, which its `.xml`
    // beside the text keeps: its MetaObject properties (access rights, ...)
    // and the fields of its object outside the text and the cts pragma.
    internal static class TextSettings
    {
        static readonly HashSet<string> TextParts = new HashSet<string> { "Implementation", "Interface" };
        // Ids the IDE makes for an object of its own, a new one on each create.
        static readonly HashSet<string> Bookkeeping = new HashSet<string> { "UniqueIdGenerator", "IsGet", "GuidImplicitDUT", "GuidImplicitGVL", "guidinit", "guidcyclic" };
        // Fields of a persistent variable list a new one has; another value stays beside it.
        static readonly Dictionary<string, string> Defaults = new Dictionary<string, string> { { "dymmattributecount", "0" } };
        static readonly HashSet<string> Empty = new HashSet<string> { "ChildObjectGuids" };

        internal static bool Outside(XElement entry) => Properties(entry).Any() || Fields(entry).Any();

        // The MetaObject properties of *entry* the pragma does not hold: all
        // but the folder placement, and the build property only when it has a
        // field the pragma cannot say.
        internal static IEnumerable<XElement> Properties(XElement entry)
        {
            var properties = Child(Child(entry, "MetaObject"), "Properties");
            if (properties == null) yield break;
            foreach (var property in properties.Elements())
            {
                var key = Key(property);
                if (key == ObjectKinds.FolderPlacementProperty) continue;
                if (key == StPragma.BuildProperty && BuildFields(property).Count == 0) continue;
                yield return property;
            }
        }

        // The fields of a build property the pragma does not hold, by name.
        internal static List<string> BuildFields(XElement property)
        {
            var value = property.Elements().FirstOrDefault(e => e.Name.LocalName == "Value");
            var fields = value?.Descendants().Where(e => e.Attribute("Name") != null).ToList() ?? new List<XElement>();
            return fields.Where(field => !InPragma("BuildProperty", field) && !((string)field.Attribute("Name") == "Undefines" && !field.Elements().Any()))
                .Select(field => (string)field.Attribute("Name")).ToList();
        }

        // The fields of *entry*'s object outside its text and the pragma.
        internal static IEnumerable<XElement> Fields(XElement entry)
        {
            var obj = Child(entry, "Object");
            if (obj == null) yield break;
            foreach (var field in obj.Elements())
            {
                var name = (string)field.Attribute("Name") ?? "";
                if (TextParts.Contains(name) || Bookkeeping.Contains(name) || InPragma("", field)) continue;
                if (Empty.Contains(name) && !field.Elements().Any()) continue;
                if (Defaults.TryGetValue(name, out var initial) && !field.HasElements && field.Value.Trim() == initial) continue;
                // An unset field (a persistent list's persvarlist, a GVL's NetVarProperties) holds no setting.
                if (field.Name.LocalName == "Null") continue;
                yield return field;
            }
        }

        // A MetaObject property's type guid, lower case without braces.
        internal static string Key(XElement property) =>
            property.Elements().FirstOrDefault(e => e.Name.LocalName == "Key")?.Value.Trim().Trim('{', '}').ToLowerInvariant() ?? "";

        // Whether the cts pragma carries *field* (a setting whose value fits in it).
        internal static bool InPragma(string prop, XElement field) =>
            !field.HasElements && StPragma.Fits(field.Value)
            && StPragma.Settings.Any(setting => setting.Prop == prop && setting.Name == (string)field.Attribute("Name"));

        internal static XElement Child(XElement element, string name) { return element?.Elements().FirstOrDefault(e => (string)e.Attribute("Name") == name); }
    }
}
