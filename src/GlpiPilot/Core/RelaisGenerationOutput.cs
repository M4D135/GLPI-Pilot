using System.Text;

namespace GlpiPilot.Core;

/// <summary>Defence for a model that writes thought tags despite the final-answer suffix. A partial streamed tag is held back.</summary>
internal static class RelaisGenerationOutput
{
    // A late closing tag can erase the selection that the grammar required.
    internal static bool Complete(string text, string? grammar)
    {
        if (text.Length == 0) return false;
        if (grammar == RelaisPrompts.General.Grammar) return text == "Connu : non" || text.StartsWith("Connu : oui\n", StringComparison.Ordinal);
        if (grammar is null || !grammar.StartsWith("root ::= \"Utiles : \"", StringComparison.Ordinal)) return true;
        if (text == "Utiles : aucun") return grammar.Contains("\"aucun\"", StringComparison.Ordinal);
        const string prefix = "Utiles : ", range = "\nn ::= [1-";
        int line = text.IndexOf('\n'), at = grammar.IndexOf(range, StringComparison.Ordinal);
        if (line <= prefix.Length || !text.StartsWith(prefix, StringComparison.Ordinal) || at < 0) return false;
        int pieces = grammar[at + range.Length] - '0';
        var numbers = text[prefix.Length..line].Split(", ");
        return numbers.Length <= pieces && numbers.All(n => n.Length == 1 && n[0] >= '1' && n[0] - '0' <= pieces);
    }

    internal static string Visible(string text)
    {
        const string open = "<think>", close = "</think>";
        var visible = new StringBuilder();
        int at = 0;
        while (at < text.Length)
        {
            int begin = text.IndexOf(open, at, StringComparison.OrdinalIgnoreCase);
            // Some engines omit the opening marker at the beginning of a thought. Everything before an
            // unmatched close is ambiguous, but a matched block must preserve the answer on either side.
            int closing = text.IndexOf(close, at, StringComparison.OrdinalIgnoreCase);
            if (closing >= 0 && (begin < 0 || closing < begin))
            {
                visible.Clear();
                at = closing + close.Length;
                continue;
            }
            if (begin < 0)
            {
                var rest = text.AsSpan(at);
                int held = 0;
                for (int length = 1; length < open.Length && length <= rest.Length; length++)
                    if (rest[^length..].Equals(open.AsSpan(0, length), StringComparison.OrdinalIgnoreCase)) held = length;
                visible.Append(rest[..(rest.Length - held)]);
                break;
            }
            visible.Append(text.AsSpan(at, begin - at));
            int end = text.IndexOf(close, begin + open.Length, StringComparison.OrdinalIgnoreCase);
            if (end < 0) break;
            at = end + close.Length;
        }
        return visible.ToString();
    }
}
