using System.Text.RegularExpressions;

namespace GlpiPilot.Assistant;

/// <summary>What a text can be quoted for: its words, by their roots, and its letters without case, accents or typography, for what must be
/// found exactly as it is written.</summary>
internal sealed class Evidence
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly Regex Clause = new(@"[.;:!?\n,]+| mais | puis | alors que ", Options);
    // Read on a plain text. What did not help, and what must not be done, is no remedy.
    private static readonly Regex Denial = new(@"\b(?:ne|n')(?: \S+| ?[a-z]+){1,4} (?:pas|plus|jamais|rien|aucune?)\b|\bne (?:pas|plus|jamais|rien)\b"
        + @"|\bsans (?:aucun )?(?:effet|succes|resultat|amelioration|changement)\b|\b(?:inutile|echec|echou\w+|toujours pareil|pas d'amelioration)\b", Options);
    private static readonly Regex Loose = new(@" (?![a-z0-9])|(?<![a-z0-9]) ", Options);
    private readonly string _exact;

    internal IReadOnlySet<string> Roots { get; }
    /// <summary>The words that this text only says of what failed or must not be done.</summary>
    internal IReadOnlySet<string> Denied { get; }

    internal Evidence(string text)
    {
        _exact = Exact(text);
        Roots = Widened(WordRoots.In(text));
        HashSet<string> denied = new(StringComparer.Ordinal), said = new(StringComparer.Ordinal);
        foreach (var clause in Clause.Split(text.Replace('\u00a0', ' ')))
            (Denies(clause) ? denied : said).UnionWith(WordRoots.In(clause));
        denied.ExceptWith(said);
        Denied = denied;
    }

    internal static bool Denies(string clause) => Denial.IsMatch(WordRoots.Plain(clause));

    // « Réinstallation » also says that something is installed.
    private static HashSet<string> Widened(HashSet<string> roots)
    {
        foreach (var root in roots.Where(root => root.Length >= 7 && root.StartsWith("re", StringComparison.Ordinal)).ToList()) roots.Add(root[2..]);
        return roots;
    }

    private static string Exact(string text) => Loose.Replace(WordRoots.Plain(text), "");

    /// <summary>The text holds this, letter for letter apart from case, accents and spacing, and not as a part of a longer word.</summary>
    internal bool Holds(string term)
    {
        var sought = Exact(term);
        if (sought.Length == 0) return true;
        for (var at = _exact.IndexOf(sought, StringComparison.Ordinal); at >= 0; at = _exact.IndexOf(sought, at + 1, StringComparison.Ordinal))
        {
            var end = at + sought.Length;
            if ((at == 0 || !char.IsLetterOrDigit(_exact[at - 1]) || !char.IsLetterOrDigit(sought[0]))
                && (end == _exact.Length || !char.IsLetterOrDigit(_exact[end]) || !char.IsLetterOrDigit(sought[^1]))) return true;
        }
        return false;
    }
}
