using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Cts.Analysis
{
    // The parentheses and arguments of a call in implementation text; a
    // string literal's parentheses and commas do not count.
    internal static class StCalls
    {
        // A named function-style call in implementation text.
        internal static readonly Regex Call = new Regex(@"\b(?<name>[A-Za-z_]\w*)\s*\(");
        // An ADR call naming a variable.
        internal static readonly Regex AddressOf = new Regex(@"\bADR\s*\(\s*(?<name>[A-Za-z_]\w*)\s*\)", RegexOptions.IgnoreCase);

        // The ')' closing the '(' at opening, else -1.
        internal static int Close(string text, int opening)
        {
            var depth = 0;
            for (var index = opening; index < text.Length; index++)
            {
                var character = text[index];
                if (character == '\'' || character == '"') index = QuoteEnd(text, index);
                else if (character == '(') depth++;
                else if (character == ')' && --depth == 0) return index;
            }
            return -1;
        }

        // The '(' of the innermost call left open before offset, else -1.
        internal static int Opening(string text, int offset)
        {
            var depth = 0;
            for (var index = offset - 1; index >= 0; index--)
            {
                if (text[index] == ')') depth++;
                else if (text[index] == '(' && depth-- == 0) return index;
            }
            return -1;
        }

        // Whether offset is inside the parentheses of a call: the innermost
        // '(' left open before it follows a name (F, inst.M).
        internal static bool InArgument(string text, int offset)
        {
            var opening = Opening(text, offset);
            return opening >= 0 && Callee.IsMatch(text, opening);
        }

        static readonly Regex Callee = new Regex(@"[A-Za-z_]\w*(?:\s*\.\s*[A-Za-z_]\w*)?\s*\G", RegexOptions.RightToLeft);

        // The comma-separated arguments of an argument list, trimmed; a
        // comma inside brackets (a[1, 2]) or a nested call parts none.
        internal static List<string> Arguments(string text) => Spans(text).Select(span => text.Substring(span.Key, span.Value)).ToList();

        // Where each comma-separated argument of an argument list starts,
        // and its length, its blanks trimmed.
        internal static List<KeyValuePair<int, int>> Spans(string text)
        {
            var spans = new List<KeyValuePair<int, int>>();
            void Add(int start, int end)
            {
                while (start < end && char.IsWhiteSpace(text[start])) start++;
                while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
                spans.Add(new KeyValuePair<int, int>(start, end - start));
            }
            var from = 0;
            var depth = 0;
            for (var index = 0; index < text.Length; index++)
            {
                var character = text[index];
                if (character == '\'' || character == '"') index = QuoteEnd(text, index);
                else if (character == '(' || character == '[') depth++;
                else if (character == ')' || character == ']') depth--;
                else if (character == ',' && depth == 0)
                {
                    Add(from, index);
                    from = index + 1;
                }
            }
            Add(from, text.Length);
            return spans;
        }

        // The closing quote of the literal opening at start ('$' escapes, doubled quotes).
        static int QuoteEnd(string text, int start)
        {
            var quote = text[start];
            for (var index = start + 1; index < text.Length; index++)
            {
                if (text[index] == '$') index++;
                else if (text[index] == quote)
                {
                    if (index + 1 < text.Length && text[index + 1] == quote) index++;
                    else return index;
                }
            }
            return text.Length;
        }
    }
}
