using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>A general sheet shipped with the application: common knowledge of a support desk, checked once, with nothing of any company.</summary>
internal sealed class RelaisSheet(int number, string title, string[] questions, string answer)
{
    internal string Key { get; } = Prefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    internal string Title => title;
    internal string Answer => answer;
    internal const string Prefix = "fiche:";
    /// <summary>What its vector reads, and the trace that tells when this changes.</summary>
    internal string VectorText { get; } = RelaisVectors.Cut(title + ". " + string.Join(' ', questions) + " " + answer);
    internal string ContentHash => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(VectorText))).ToLowerInvariant();

    // A word of the title counts three times, one of the questions twice.
    private readonly Dictionary<string, int> _words = Weigh((title, 3), (string.Join(' ', questions), 2), (answer, 1));
    internal int Length => _words.Values.Sum();
    internal int Weight(string word) => _words.GetValueOrDefault(word);
    internal IEnumerable<string> Words => _words.Keys;
    /// <summary>The words that say what the sheet is about, without those of its answer.</summary>
    internal bool IsAbout(string word) => _words.GetValueOrDefault(word) >= 2;
    // A proposed fix in the answer is not evidence that the sheet addresses that product.
    internal IReadOnlySet<string> Topics { get; } = TicketLibraryResolutionService
        .RelaisContentWords(title + " " + string.Join(' ', questions)).ToHashSet(StringComparer.Ordinal);
    internal IReadOnlyList<string> TitleWords { get; } = TicketLibraryResolutionService.RelaisContentWords(title);

    private static Dictionary<string, int> Weigh(params (string Text, int Weight)[] parts)
    {
        var words = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (text, weight) in parts)
            foreach (var word in TicketLibraryResolutionService.RelaisContentWords(text)) words[word] = words.GetValueOrDefault(word) + weight;
        return words;
    }
}

/// <summary>The sheets of the application, searched as tickets are but never ranked with them.</summary>
internal static class RelaisSheets
{
    private sealed record Entry(string Titre, string[]? Questions, string Reponse);
    private static readonly Lazy<IReadOnlyList<RelaisSheet>> Shipped = new(() =>
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resource = assembly.GetManifestResourceNames().SingleOrDefault(name => name.EndsWith("Resources.fiches-generales.json", StringComparison.Ordinal));
        if (resource is null) return [];
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    });
    internal static IReadOnlyList<RelaisSheet> All => Shipped.Value;

    internal static IReadOnlyList<RelaisSheet> Parse(string json) =>
        (JsonSerializer.Deserialize<Entry[]>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [])
        .Select((entry, index) => new RelaisSheet(index + 1, entry.Titre, entry.Questions ?? [], entry.Reponse)).ToArray();

    /// <summary>The sheets that share words with a text, the closest first (BM25).</summary>
    internal static List<RelaisSheet> ByWords(IReadOnlyList<RelaisSheet> sheets, string text)
    {
        if (sheets.Count == 0) return [];
        var words = TicketLibraryResolutionService.RelaisContentWords(text);
        double average = Math.Max(1, sheets.Average(sheet => sheet.Length));
        var rarity = words.ToDictionary(word => word, word =>
        {
            int holders = sheets.Count(sheet => sheet.Weight(word) > 0);
            return Math.Log(1 + (sheets.Count - holders + 0.5) / (holders + 0.5));
        }, StringComparer.Ordinal);
        double Score(RelaisSheet sheet) => words.Sum(word => sheet.Weight(word) is > 0 and var count
            ? rarity[word] * count * 2.2 / (count + 1.2 * (0.25 + 0.75 * sheet.Length / average)) : 0);
        return sheets.Select(sheet => (Sheet: sheet, Score: Score(sheet))).Where(x => x.Score > 0).OrderByDescending(x => x.Score).Select(x => x.Sheet).ToList();
    }

    /// <summary>Whether a message says a word of the title of a sheet, long enough to mean something, that at most one other title has.</summary>
    internal static bool NamedBy(RelaisSheet sheet, string message, IReadOnlyList<RelaisSheet> all)
    {
        var said = TicketLibraryResolutionService.RelaisContentWords(message);
        return sheet.TitleWords.Any(word => word.Length >= RelaisThresholds.RareCharacters && said.Contains(word)
            && all.Count(other => other.TitleWords.Contains(word)) <= RelaisThresholds.RareTitles);
    }

    /// <summary>The sheets closest to a message, by its words and by its vector when there is one, and how close each is by its meaning
    /// where that is known.</summary>
    internal static async Task<List<(RelaisSheet Sheet, double? Closeness)>> RankAsync(TicketLibraryStore store, IReadOnlyList<RelaisSheet> sheets, string words, byte[]? vector, CancellationToken ct,
        RelaisRecall? recall = null, RelaisMeaningRun? meaningRun = null,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank = null)
    {
        if (sheets.Count == 0) return [];
        var known = sheets.ToDictionary(sheet => sheet.Key, StringComparer.Ordinal);
        var meaning = new Dictionary<string, double>(StringComparer.Ordinal);
        if (vector is not null)
        {
            foreach (var row in (await store.RelaisSheetVectorsAsync(RelaisVectors.Model, ct).ConfigureAwait(false)).Values)
                if (known.TryGetValue(row.Source, out var sheet) && sheet.ContentHash == row.ContentHash) meaning[row.Source] = RelaisVectors.Cosine(vector, row.Vector);
            foreach (var sheet in sheets)
                if (!meaning.ContainsKey(sheet.Key) && RelaisShippedVectors.Of(sheet.VectorText, vector.Length) is { } shipped) meaning[sheet.Key] = RelaisVectors.Cosine(vector, shipped);
        }
        if (vector is not null) meaningRun?.Sheets(meaning.Keys);
        var candidates = RelaisSearch.Fuse(ByWords(sheets, RelaisRecall.Words(recall, words)).Select(sheet => sheet.Key).ToList(), meaning.OrderByDescending(m => m.Value).Select(m => m.Key).ToList(),
            worked: recall?.Worked.Where(known.ContainsKey).ToList()).Where(key => !RelaisRecall.Leaves(recall, key))
            .Select(key => (Sheet: known[key], Closeness: meaning.TryGetValue(key, out var closeness) ? closeness : (double?)null)).ToArray();
        // Keep sheets below the semantic threshold out of the reranker. The usual
        // subject, permission and evidence checks still decide what can be presented.
        return (await RelaisRankRun.OrderAsync(rank, words, candidates, entry => entry.Sheet.VectorText, ct,
            entry => entry.Closeness < RelaisThresholds.Sheet).ConfigureAwait(false)).ToList();
    }
}
