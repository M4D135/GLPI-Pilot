using System.Text;

namespace GlpiPilot.Core;

/// <summary>Defence for a model that writes thought tags despite the final-answer suffix. A partial streamed tag is held back.</summary>
internal static class RelaisGenerationOutput
{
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
