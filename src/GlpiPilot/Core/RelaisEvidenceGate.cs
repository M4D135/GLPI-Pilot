using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Only complete original passages are admitted as generated factual wording. Lexical overlap cannot prove entailment.</summary>
internal static class RelaisEvidenceGate
{
    private static readonly Regex Citation = new(@"\[(\d{1,2})\]", RegexOptions.CultureInvariant);
    private static readonly Regex Step = new(@"^\s*(?:\d+[.)]|[-*•])\s+", RegexOptions.CultureInvariant);

    internal static bool Accept(string answer, IReadOnlyList<string> numberedSources)
    {
        if (string.IsNullOrWhiteSpace(answer) || numberedSources.Count == 0) return false;
        var paragraphs = answer.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // A single original can span several lines with its reference on the last line.
        // Check the whole copy before trying independent, separately cited passages.
        return paragraphs.Length > 0 && (paragraphs.Length > 1 && WholePassage(answer) || paragraphs.All(WholePassage));

        bool WholePassage(string paragraph)
        {
            var cited = Citation.Matches(paragraph).Select(match => int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).Distinct().ToArray();
            if (cited.Length == 0 || cited.Any(number => number < 1 || number > numberedSources.Count)) return false;
            var original = Normalize(Step.Replace(Citation.Replace(paragraph, ""), ""));
            if (original.Length == 0) return false;
            // Matching a substring or even a whole sentence can drop its condition, its negation or its attribution.
            // Preserve a whole evidence passage. Otherwise the caller displays the original sources directly.
            return cited.All(number => string.Equals(original, Normalize(numberedSources[number - 1]), StringComparison.Ordinal));
        }
    }

    // On rejection, keep only the original passages that a complete paragraph actually reproduced.
    // The caller quotes those passages again and regenerates the card numbers from the retained list.
    internal static IReadOnlyList<int> MatchingReferences(string answer, IReadOnlyList<string> numberedSources)
    {
        var retained = new List<int>();
        foreach (var paragraph in answer.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var original = Normalize(Step.Replace(Citation.Replace(paragraph, ""), ""));
            foreach (Match match in Citation.Matches(paragraph))
            {
                var number = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (number >= 1 && number <= numberedSources.Count && !retained.Contains(number) &&
                    original.Length > 0 && original == Normalize(numberedSources[number - 1])) retained.Add(number);
            }
        }
        return retained;
    }

    private static string Normalize(string value) => Regex.Replace(value.Replace('’', '\'').Replace('\u00a0', ' '), @"\s+", " ", RegexOptions.CultureInvariant)
        .Trim().Trim('«', '»', '“', '”', '"').Trim();
}
