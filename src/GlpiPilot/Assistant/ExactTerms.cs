using System.Text.RegularExpressions;

namespace GlpiPilot.Assistant;

/// <summary>What a reader would copy as it stands: a code, a version, a path, a command, a menu, a quoted label, a product name. One wrong
/// character makes it useless or harmful, so each of them must be written in the case it is taken from, or in the message.</summary>
internal static class ExactTerms
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly Regex Quoted = new("«\\s*([^«»\\n]{2,160}?)\\s*»|\"([^\"\\n]{2,160})\"|“([^”\\n]{2,160})”|`([^`\\n]{2,160})`", Options);
    private static readonly Regex Technical = new(string.Join('|',
        @"\\\\[^\s,;)»""]+", @"(?<![\p{L}\p{N}])[A-Za-z]:\\[^\s,;)»""]*", @"%[A-Za-z_]+%[^\s,;)»""]*",
        @"(?<![\p{L}\p{N}])HK(?:LM|CU|CR|U|CC|EY_[A-Z_]+)(?![\p{L}\p{N}])[^\s,;)»""]*",
        // The option of a command, but not the hyphen of a sentence.
        @"(?<=\s)(?:/[A-Za-z][\w:-]*|--?[a-z][\w-]+)",
        // A name with dots: a file, a site, a version.
        @"(?<![\p{L}\p{N}])[\p{L}\p{N}_-]+(?:\.[\p{L}\p{N}_-]+)+",
        // Anything that holds a digit.
        @"(?<![\p{L}\p{N}])[\p{L}\p{N}]*\d[\p{L}\p{N}]*(?:[:/\\-][\p{L}\p{N}]+)*"), Options);
    private static readonly Regex Menu = new(@"([\p{L}\p{N}]+)[^\p{L}\p{N}\n]{0,3}\s*(?:>|→|›)\s*[^\p{L}\p{N}\n]{0,2}([\p{L}\p{N}]+)", Options);
    private static readonly Regex Word = new(@"[\p{L}\p{N}]+", Options);
    // Names that every workstation has: they tell nothing that a case should confirm.
    private static readonly HashSet<string> Everywhere = new(StringComparer.OrdinalIgnoreCase)
        { "Windows", "Microsoft", "PC", "Internet", "USB", "WiFi", "Wi", "Fi", "OK", "Office", "GLPI", "Web" };

    /// <summary>The terms of a text that must be found letter for letter.</summary>
    internal static List<string> In(string text)
    {
        var found = Quoted.Matches(text).Select(match => match.Groups.Values.Skip(1).First(group => group.Success).Value).ToList();
        found.AddRange(Technical.Matches(text).Select(match => match.Value.TrimEnd('.', ':', '-', '/')).Where(term => term.Length > 0));
        // Cut at its spaces, a number to call would only be a few digits that any text holds.
        found.AddRange(Telephone.Matches(text).Select(match => match.Value).Where(Leads));
        foreach (Match menu in Menu.Matches(text)) found.AddRange([menu.Groups[1].Value, menu.Groups[2].Value]);
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // A site, a mail, a shared folder, a program to run, a number to call. A code of error leads nowhere.
    private static readonly Regex Leading = new(@"://|@|^\\\\|\.\p{L}{2,}(?:$|[/:])|^(?!\d{1,3}(?:\.\d{1,3}){3}$|\d{4}-\d{2}-\d{2})[+]?\d(?:[\s./-]?\d){7,}$", Options);
    private static readonly Regex Telephone = new(@"(?<![\p{L}\p{N}+])[+]?\d(?:[ \u00A0\u202F./-]?\d){7,14}(?![\p{L}\p{N}])", Options);

    /// <summary>Whoever follows this term goes somewhere, runs something or calls somebody.</summary>
    internal static bool Leads(string term) => Leading.IsMatch(term);

    /// <summary>The names of a text: words with a capital that no sentence starts with, and words written in capitals.</summary>
    internal static List<string> Names(string text)
    {
        var names = new List<string>();
        foreach (Match word in Word.Matches(text))
        {
            if (Everywhere.Contains(word.Value) || word.Length < 2) continue;
            var capitals = word.Value.Count(char.IsUpper);
            if (capitals > 1 || capitals == 1 && char.IsUpper(word.Value[0]) && !Starts(text, word.Index)) names.Add(word.Value);
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool Starts(string text, int at)
    {
        for (var i = at - 1; i >= 0; i--)
            if (!char.IsWhiteSpace(text[i])) return ".!?:;…•(\n".Contains(text[i]);
            else if (text[i] == '\n') return true;
        return true;
    }
}
