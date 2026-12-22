using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

/// <summary>All that left the assistant during one question, by place: what the model was given, the answer, the view, the steps, the journal.</summary>
internal sealed class Ears
{
    private readonly ConcurrentQueue<(string Place, string Text)> _heard = new();

    internal void Hear(string place, object? value) => _heard.Enqueue((place, value as string ?? JsonSerializer.Serialize(value, PilotApplication.Json)));

    /// <summary>The places where this word came out, with what surrounded it.</summary>
    internal string Places(string word) => string.Join(" ‖ ", _heard.Select(item => (item.Place, Text: Plain(item.Text))).Where(item => item.Text.Contains(word, StringComparison.Ordinal))
        .Select(item => item.Place + " : …" + item.Text[Math.Max(0, item.Text.IndexOf(word, StringComparison.Ordinal) - 70)..Math.Min(item.Text.Length, item.Text.IndexOf(word, StringComparison.Ordinal) + 30)] + "…").Distinct().Take(4));
    internal bool Heard(string place, string word) => _heard.Any(item => item.Place == place && Plain(item.Text).Contains(word, StringComparison.Ordinal));

    // As a person reads it: no accent, no capital, nothing hidden between two letters. The page escapes its JSON, and this undoes it.
    private static string Plain(string text) => RelaisVectors.Flat(TicketLibraryResolutionService.RelaisNormalize(HiddenCharacters.Removed(Regex.Replace(text, @"\\u([0-9a-fA-F]{4})", match => ((char)Convert.ToInt32(match.Groups[1].Value, 16)).ToString()))));
}

/// <summary>Two models that cost nothing. The honest one repeats the remedies it was given; the other copies everything, under every letter.</summary>
internal static partial class Models
{
    internal static string Honest(string input) => "UTILES : A, B\n" + string.Join('\n', Remedy().Matches(input).Select(match => match.Groups[2].Value.Trim() + " [" + match.Groups[1].Value + "]"));

    internal static string Copier(string input)
    {
        var letters = Letter().Matches(input).Select(match => match.Groups[1].Value).Distinct().ToList();
        var lines = input.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return "UTILES : " + string.Join(", ", letters) + "\n" + string.Join('\n', lines.SelectMany(line => letters.Select(letter => line + " [" + letter + "]").Prepend("CONSEIL : " + line))) + "\nQUESTION : " + string.Join(' ', lines) + " ?";
    }

    [GeneratedRegex(@"\[([A-Z])\][^\[]*?(?:Réglé par|Fait, d’après un suivi) : ([^\n]+)", RegexOptions.CultureInvariant)] private static partial Regex Remedy();
    [GeneratedRegex(@"^\[([A-Z])\]", RegexOptions.CultureInvariant | RegexOptions.Multiline)] private static partial Regex Letter();
}
