using System.Globalization;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>Several tickets opened since yesterday tell the problem that is asked about, and none is settled: its cause may be common to all of them.
/// Nothing proves it. A technician reads it before going from desk to desk. Neither the model nor a requester receives it.</summary>
/// <param name="Cases">The first one opened comes first.</param>
internal sealed record SharedTrouble(IReadOnlyList<OpenCase> Cases)
{
    /// <summary>When the first one was opened, as GLPI writes it.</summary>
    internal DateTime Since => Cases[0].Opened!.Value;

    /// <summary>How close two descriptions of one trouble are, and how close each one stays to most of the others. The words of a question are too far from
    /// those of a ticket to count with: at the closeness that finds a trouble, they bring back everything that speaks of the same thing.</summary>
    private const double Same = .70, Linked = .66;
    private const int Least = 3, Tried = 60, Compared = 100;
    // The last tickets that GLPI numbered: more than a day of a large service.
    private const int Latest = 1500;
    // The tickets before them say what is usual.
    private const int Past = 2000;
    // GLPI and this computer do not always tell the same hour.
    private static readonly TimeSpan Recent = TimeSpan.FromHours(24), Ahead = TimeSpan.FromHours(2);

    internal static async Task<SharedTrouble?> FindAsync(TicketLibraryStore store, LibraryQuestion question, string searched, byte[]? vector, IReadOnlyList<OpenCase> listed, DateTime now, CancellationToken ct)
    {
        if (vector is null || RelaisExamVeil.Active) return null;
        var held = question.Ticket?.Key;
        var list = listed.Where(item => item.Key != held).DistinctBy(item => item.Key).ToDictionary(item => item.Key, StringComparer.Ordinal);
        var (highest, open) = await store.RelaisLatestOpenAsync(question.Installation, RelaisVectors.Model, Latest, ct).ConfigureAwait(false);
        open.RemoveAll(item => item.Key == held);
        async Task<OpenCase?> ReadAsync(string key) => OpenCase.Latest(list.GetValueOrDefault(key), await store.GetAsync(key, ct).ConfigureAwait(false)) is { Opened: { } opened } item
            && opened > now - Recent && opened < now + Ahead ? item : null;

        // The closest ticket of the day says the problem as people tell it. The others are compared with this one, and not with the question.
        RelaisOpenVector? first = null;
        foreach (var item in open.Select(item => (Item: item, Closeness: RelaisVectors.Cosine(vector, item.Vector))).Where(pair => pair.Closeness >= RelaisThresholds.TicketAgain)
            .OrderByDescending(pair => pair.Closeness).ThenByDescending(pair => pair.Item.Number).Take(Tried).Select(pair => pair.Item))
            if (await ReadAsync(item.Key).ConfigureAwait(false) is not null) { first = item; break; }
        if (first is null) return null;
        var alike = new List<(OpenCase Case, byte[] Vector)>();
        foreach (var item in open.Where(item => RelaisVectors.Cosine(first.Vector, item.Vector) >= Same).OrderByDescending(item => item.Number).Take(Compared))
            if (await ReadAsync(item.Key).ConfigureAwait(false) is { } read) alike.Add((read, item.Vector));
        // A ticket close to the first one alone tells something else that shares its words.
        while (alike.Count >= Least)
        {
            var links = alike.Select(one => alike.Count(other => other.Vector != one.Vector && RelaisVectors.Cosine(one.Vector, other.Vector) >= Linked)).ToList();
            var fewest = links.Min();
            if (2 * fewest > alike.Count - 1) break;
            alike.RemoveAt(links.IndexOf(fewest));
        }

        var cases = alike.Select(item => item.Case).ToList();
        // The list shows tickets that this computer has not copied yet: only their titles can be compared.
        foreach (var item in list.Values.Where(item => open.All(one => one.Key != item.Key) && OpenCase.Names(item.Title, searched)).ToList())
            if (await ReadAsync(item.Key).ConfigureAwait(false) is { } read) cases.Add(read);
        if (cases.Count < Least) return null;

        // Forgotten passwords and empty toners come back every day, and have nothing in common. GLPI numbers its tickets in order: the share that such
        // tickets had among those before says how many of them the same time usually brings. One more is counted with them: where little is known of the
        // days before, nothing can be told unusual.
        static long Number(OpenCase item) => long.TryParse(item.Ticket.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        var from = cases.Min(Number);
        var created = Math.Max(highest, cases.Max(Number)) - from + 1;
        var (known, same) = await store.RelaisUsualAsync(question.Installation, RelaisVectors.Model, from, Past, first.Vector, Same, ct).ConfigureAwait(false);
        var usual = (same + 1d) / (known + 1) * created;
        return cases.Count < usual + 3 * Math.Sqrt(usual) ? null : new(cases.OrderBy(item => item.Opened).ThenBy(Number).ToList());
    }
}
