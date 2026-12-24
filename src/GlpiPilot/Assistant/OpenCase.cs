using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>A ticket that is not settled yet and tells the same problem: others have it now, or somebody is already on it. It proves no remedy. A
/// technician reads it beside the answer. Neither the model nor a requester receives it.</summary>
internal sealed record OpenCase(TicketReference Ticket, string Title, string Status)
{
    /// <summary>When GLPI showed this state.</summary>
    internal DateTimeOffset? Seen { get; init; }
    /// <summary>The list that the application shows holds this ticket, and opens it. Else this computer only keeps a copy of it.</summary>
    internal bool Listed { get; init; }
    internal string Key => TicketLibraryRules.Key(Ticket);

    private const int Most = 3, Opened = 8;

    private static HashSet<string> Telling(string text) => RelaisMessage.Distinctive(text).Select(term => term.Key).ToHashSet(StringComparer.Ordinal);

    /// <summary>The open tickets that tell what is asked, the closest first: their title names it, or their requester described the same thing in the
    /// same words. They come from the list that the application read last, and from the copies of this computer.</summary>
    internal static async Task<IReadOnlyList<OpenCase>> FindAsync(TicketLibraryStore store, LibraryQuestion question, string searched, byte[]? vector, IReadOnlyList<OpenCase> listed, CancellationToken ct)
    {
        var asked = Telling(searched);
        if (asked.Count == 0) return [];
        var enough = Math.Min(2, asked.Count);
        // « Imprimante du quai : commande de toner » shares two words with a breakdown of this printer. A title tells it when half of its words do.
        double Named(string title)
        {
            var words = Telling(Safeguards.Calm(title).Text);
            var shared = words.Count(asked.Contains);
            return shared >= enough && 2 * shared >= words.Count ? (double)shared / words.Count : 0;
        }
        var list = listed.Where(item => !RelaisExamVeil.HidesKey(item.Key)).DistinctBy(item => item.Key).ToDictionary(item => item.Key, StringComparer.Ordinal);
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (key, item) in list)
            if (Named(item.Title) is > 0 and var share) scores[key] = share;
        foreach (var (key, title, closeness) in await store.RelaisOpenTicketsAsync(question.Installation, RelaisVectors.Model, vector, ct).ConfigureAwait(false))
            if (Math.Max(scores.GetValueOrDefault(key), Named(title)) + (closeness is >= RelaisThresholds.TicketAgain and var near ? near : 0) is > 0 and var score) scores[key] = score;

        var found = new List<OpenCase>();
        // Of two tickets as close, the last one opened: it tells the present state of things.
        foreach (var key in scores.Keys.Where(key => key != question.Ticket?.Key).OrderByDescending(key => scores[key]).ThenByDescending(key => key.Length).ThenByDescending(key => key, StringComparer.Ordinal).Take(Opened))
        {
            var (item, copy) = (list.GetValueOrDefault(key), await store.GetAsync(key, ct).ConfigureAwait(false));
            // The list and the copy were not read at the same time. The last one says whether the ticket is still open.
            var last = copy is not null && (item is null || copy.Seed.ObservedAt > item.Seen) ? copy.Seed : null;
            if (last is null ? item is null : last.StatusCode is not (>= 1 and <= 4)) continue;
            var title = last?.Title ?? item!.Title;
            // The meaning finds what speaks of the same things. Its words say that it is the same problem.
            if (Named(title) == 0 && (copy is null || TicketLibraryResolutionService.RelaisContentWords(title + "\n" + RelaisTicketView.Description(copy)).Count(asked.Contains) < enough)) continue;
            var calm = Safeguards.Calm(title).Text;
            found.Add(new(item?.Ticket ?? copy!.Seed.Ticket, calm.Length > 0 ? calm : "Ticket " + (item?.Ticket ?? copy!.Seed.Ticket).Id, last?.Status ?? item!.Status) { Seen = last?.ObservedAt ?? item!.Seen, Listed = item is not null });
            if (found.Count == Most) break;
        }
        return found;
    }
}
