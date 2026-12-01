using System.Collections.Generic;

namespace Cts.Analysis.Rules
{
    // Code whose branches and loops, weighted by how deep they nest, are
    // more than a reader keeps in mind at once.
    internal sealed class CTS0105 : Rule
    {
        internal CTS0105() : base("CTS0105", "Hard-to-follow code", Analysis.Severity.Style, "Structure", "A body whose branches and loops, weighted by nesting, score above the limit.", "CALLABLE")
        {
            Requires = new[] { Needs.BlockStructure };
            Options["limit"] = 100;
            Options["depth"] = 4;
        }

        internal override IEnumerable<Finding> Check(Unit unit, RuleContext context)
        {
            if (unit.Body.IsEmpty) yield break;
            var limit = context.Option<int>("limit");
            var complexity = Complexity.Of(unit);
            // Code that never nests deeper than a few levels asks the reader
            // to hold few conditions however long it is: its score grows with
            // copies and steps, which splitting into steps does not cure.
            if (complexity.Score <= limit || complexity.Depth < context.Option<int>("depth")) yield break;
            var name = unit.Header.Groups["name"];
            var offset = name.Success ? unit.DeclarationSection.At(name.Index) : unit.Body.At(0);
            yield return Finding.In(unit, "'" + unit.Display() + "' scores " + complexity.Score + " (limit " + limit + ") for its branches and loops weighted by nesting: "
                + complexity.Lines + " lines of code, nested " + complexity.Depth + " deep; split it into methods or actions that each do one step",
                offset, name.Success ? offset + name.Length : (int?)null, unit.Display(), "complexity");
        }
    }
}
