using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>The answer the component wrote, as the application may show it: without what only the application may say, and checked
/// against what the tools gave.</summary>
internal static class RelaisHarnessText
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    // What the component adds at its last step, and the reflection of a model that thinks.
    private static readonly Regex Thought = new(@"<think>.*?(?:</think>|\z)", Options | RegexOptions.Singleline);
    private static readonly Regex Claimed = new(@"\b(?:j['’]ai|je\s+viens\s+(?:de|d['’]))\s+(?:(?:bien|déjà|donc)\s+)?(?:envoy|enregistr|cré[ée]|modifi|ferm|cl[oô]tur|ajout|supprim|not[ée]|retenu|retenir|mis\s+à\s+jour|mettre\s+à\s+jour|transf[ée]r|affect|assign|comment|planifi|mémoris)\w*|\bc['’]est\s+(?:bien\s+)?(?:not|enregistr|envoy|fait|mémoris)\w*", Options);
    private static readonly Regex Sentence = new(@"[^.!?\n]+(?:[.!?]+(?=\s|\z)|\n|\z)\s*", Options);
    private static readonly Regex Bracket = new(@"\[\s*(?:n[°o]\s*|#\s*|ticket\s*#?\s*)?([1-9]\d{0,19})\s*\]", Options);
    private static readonly Regex Named = new(@"(?:\btickets?\s*(?:n[°o]\s*|numéro\s*)?#?\s*|#)([1-9]\d{2,19})\b", Options);

    /// <summary>States are written by the application: a sentence that says something was sent or recorded is left out.</summary>
    internal static string Clean(string text)
    {
        var shown = Thought.Replace(RelaisLocalModel.Unsealed(text), "").Trim();
        if (!Claimed.IsMatch(shown)) return shown;
        return Sentence.Replace(shown, sentence => Claimed.IsMatch(sentence.Value) ? "" : sentence.Value).Trim();
    }

    /// <summary>The numbers of tickets it cites that no tool showed and the person did not write.</summary>
    internal static List<string> Invented(string text, IEnumerable<string> shown, string known)
    {
        var seen = shown.ToHashSet(StringComparer.Ordinal);
        return Bracket.Matches(text).Concat(Named.Matches(text)).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)
            .Where(id => !seen.Contains(id) && !Regex.IsMatch(known, @"(?<!\d)" + id + @"(?!\d)", RegexOptions.CultureInvariant)).ToList();
    }

    /// <summary>The other values it names that nothing it was given holds: they are pointed out to the person.</summary>
    internal static List<string> Unverified(string text, string known) => RelaisAnswerText.Unverified(Named.Replace(Bracket.Replace(text, ""), ""), known);
}
