using System.IO;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>The words of the trade, that any model has read about. Asked what another one means, a small model makes it up: the name of a tool of the
/// service, of a server or of a person is looked up instead, and the person is told when nothing here speaks of it.</summary>
internal static class Notions
{
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(1);
    // « SRV-DEV-08 », « wi-fi », « .net », « c# » and « 802.1x » are one name each.
    private static readonly Regex Name = new(@"\.?[\p{L}\p{N}][\p{L}\p{N}\p{M}]*(?:[-_./+][\p{L}\p{N}]+)*[#+]*", Options, Longest);
    private static readonly Regex Sentence = new(@"(?<=[.!?…])\s+|\s*\n\s*", Options, Longest);
    // A long sentence holds words that no list has: only what looks like a name is one there.
    private const int LongestAsking = 12, LeastGuessed = 6, LeastSwapped = 3, LeastRooted = 5;

    private static readonly Lazy<HashSet<string>> Known = new(() =>
    {
        var assembly = typeof(Notions).Assembly;
        using var stream = assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(name => name.EndsWith("Resources.notions.txt", StringComparison.Ordinal)))!;
        using var reader = new StreamReader(stream);
        // A word of the sheets of the application names no tool of this service either.
        return new HashSet<string>(reader.ReadToEnd().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Concat(RelaisSheets.All.SelectMany(sheet => Name.Matches(sheet.Title + "\n" + sheet.Answer).Select(name => WordRoots.Plain(name.Value)))), StringComparer.Ordinal);
    });
    // « passerelles », « virtualisé »: one word has several endings.
    private static readonly Lazy<HashSet<string>> Roots = new(() => Known.Value.Where(word => word.Length >= LeastRooted).Select(WordRoots.Of).ToHashSet(StringComparer.Ordinal));

    /// <summary>The name that this message asks to explain and that nothing general explains, as it was typed. Empty when every word is known.</summary>
    internal static string Unknown(string message)
    {
        try
        {
            // What comes before the request, or after it, may hold any word.
            var parts = Sentence.Split(message.Trim());
            return parts.Where(part => parts.Length == 1 || TextRequest.Read(part) is { Kind: TextRequest.Explain }).Select(UnknownIn).FirstOrDefault(name => name.Length > 0) ?? "";
        }
        catch (RegexMatchTimeoutException) { return ""; }
    }

    private static string UnknownIn(string asked)
    {
        var names = Name.Matches(asked).ToList();
        bool Capital(int at) => char.IsUpper(names[at].Value[0]);
        bool Beside(int left) => names[left].Index + names[left].Length + 1 == names[left + 1].Index && asked[names[left + 1].Index - 1] == ' ';
        var at = names.FindIndex(name => !IsKnown(name.Value, name.Index == 0) && (names.Count <= LongestAsking || name.Index > 0 && name.Value.Any(letter => char.IsUpper(letter) || char.IsDigit(letter))));
        if (at < 0) return "";
        // « Vieux Chêne », « Orion 9 ».
        var (from, to) = (at, at);
        while (from > 1 && Capital(from - 1) && Beside(from - 1)) from--;
        while (to + 1 < names.Count && Beside(to) && (Capital(to + 1) || names[to + 1].Value.All(char.IsDigit))) to++;
        return asked[names[from].Index..(names[to].Index + names[to].Length)];
    }

    /// <summary>Whether this text speaks of that name. « SRV-PRD-17 » is also written « srv prd 17 ».</summary>
    internal static bool Named(string text, string name) => Regex.IsMatch(WordRoots.Plain(text), @"(?<![\w-])" + string.Join("[-_./ ]?", WordRoots.Plain(name).Split(['-', '_', '.', '/', ' '], StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape)) + @"(?![\w-])", Options, Longest);

    /// <summary>Whether the trade knows this word.</summary>
    internal static bool Holds(string word) => WordRoots.Plain(word) is var plain && (Known.Value.Contains(plain) || plain.Length >= LeastRooted && Roots.Value.Contains(WordRoots.Of(plain)));

    private static bool IsKnown(string name, bool first)
    {
        var plain = WordRoots.Plain(name);
        if (plain.Length < 2 || !plain.Any(char.IsLetter) || Holds(plain)) return true;
        var pieces = plain.Split(['-', '_', '.', '/', '+', '#'], StringSplitOptions.RemoveEmptyEntries);
        if (pieces.Length > 1)
            // « SRV-DEV-08 » numbers a machine, whatever its letters say. « AES-256 » is in the list.
            return Holds(string.Concat(pieces)) || !pieces.Any(piece => piece.All(char.IsDigit)) && pieces.All(piece => piece.Length < 2 || Holds(piece));
        // « DCHP », « firwall »: a known word with one slip. « CIBRE » is a name of its own.
        if (plain.Length >= LeastSwapped && Known.Value.Any(word => Swapped(word, plain))) return true;
        return plain.Length >= LeastGuessed && name.Skip(first ? 1 : 0).All(letter => !char.IsUpper(letter)) && Known.Value.Any(word => word[0] == plain[0] && Close(word, plain));
    }

    /// <summary>The same letters, two neighbours exchanged.</summary>
    private static bool Swapped(string word, string typed)
    {
        if (word.Length != typed.Length) return false;
        var at = Same(word, typed);
        return at + 1 < word.Length && word[at] == typed[at + 1] && word[at + 1] == typed[at] && word.AsSpan(at + 2).SequenceEqual(typed.AsSpan(at + 2));
    }

    /// <summary>One letter more, one less, or another one.</summary>
    private static bool Close(string word, string typed)
    {
        if (Math.Abs(word.Length - typed.Length) > 1) return false;
        var at = Same(word, typed);
        static ReadOnlySpan<char> Rest(string text, int from) => text.AsSpan(Math.Min(text.Length, from));
        return Rest(word, word.Length >= typed.Length ? at + 1 : at).SequenceEqual(Rest(typed, typed.Length >= word.Length ? at + 1 : at));
    }

    /// <summary>How many letters both begin with.</summary>
    private static int Same(string word, string typed)
    {
        var at = 0;
        while (at < word.Length && at < typed.Length && word[at] == typed[at]) at++;
        return at;
    }
}
