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
    /// <summary>When it was opened, as GLPI writes it. Null when neither the list nor the copy says it.</summary>
    internal DateTime? Opened { get; init; }
    internal string Key => TicketLibraryRules.Key(Ticket);

    private const int Most = 3, Tried = 8;

    private static HashSet<string> Telling(string text) => RelaisMessage.Distinctive(text).Select(term => term.Key).ToHashSet(StringComparer.Ordinal);

    // « Imprimante du quai : commande de toner » shares two words with a breakdown of this printer. A title tells it when half of its words do.
    private static double Named(string title, HashSet<string> asked, int enough)
    {
        var words = Telling(Safeguards.Calm(title).Text);
        var shared = words.Count(asked.Contains);
        return shared >= enough && 2 * shared >= words.Count ? (double)shared / words.Count : 0;
    }

    /// <summary>Whether a title alone tells what is asked: one word in common is not enough to say it.</summary>
    internal static bool Names(string title, string searched) => Named(title, Telling(searched), 2) > 0;

    /// <summary>The open tickets of a list, when it was read in this GLPI.</summary>
    internal static IReadOnlyList<OpenCase> InList(ExtractionResult list, AppSettings settings, string installation)
    {
        if (list.SourceUrl.Length == 0 || ObjectIdentity.Installation(list.SourceUrl) != installation) return [];
        var columns = DashboardService.ResolveColumns(list.Headers, settings.Dashboard).ToDictionary(column => column.Role, column => column.Index, StringComparer.Ordinal);
        if (columns.GetValueOrDefault("title") is not { } title || columns.GetValueOrDefault("status") is not { } status) return [];
        string Cell(string[] row, int column, string role) => DashboardService.NormalizeValue(row[column], role, list.Headers[column], settings.Dashboard);
        var created = columns.GetValueOrDefault("created");
        DateTime? Dated(string[] row) => created is { } column && DashboardService.TrySourceDate(Cell(row, column, "created"), settings.Dashboard, DateTimeOffset.Now.Offset, out var at) ? at : null;
        var open = new List<OpenCase>();
        foreach (var row in list.Rows)
        {
            if (row.Length != list.Headers.Count) continue;
            var state = Cell(row, status, "status");
            if (LibraryCollectionScopePlanner.ParseStatusCode(state) is not (>= 1 and <= 4)) continue;
            try { open.Add(new(TicketReferenceResolver.Resolve(list, row, settings), Cell(row, title, "title"), state) { Seen = list.ExtractedAt, Listed = true, Opened = Dated(row) }); }
            // The settings name no column that numbers these tickets: no row has a number.
            catch (InvalidOperationException) { return open; }
        }
        return open;
    }

    /// <summary>The ticket as GLPI showed it last, in the list or in the copy of this computer. Null when it is settled, or when neither holds it.</summary>
    internal static OpenCase? Latest(OpenCase? item, TicketLibraryDocument? copy)
    {
        // The list and the copy were not read at the same time. The last one says whether the ticket is still open.
        var last = copy is not null && (item is null || copy.Seed.ObservedAt > item.Seen) ? copy.Seed : null;
        if (last is null ? item is null : last.StatusCode is not (>= 1 and <= 4)) return null;
        var ticket = item?.Ticket ?? copy!.Seed.Ticket;
        var calm = Safeguards.Calm(last?.Title ?? item!.Title).Text;
        var told = copy is null ? DateTime.MinValue : TicketInHand.Opened(TicketInHand.Rows(copy));
        return new(ticket, calm.Length > 0 ? calm : "Ticket " + ticket.Id, last?.Status ?? item!.Status)
        {
            Seen = last?.ObservedAt ?? item!.Seen, Listed = item is not null,
            Opened = item?.Opened ?? (told > DateTime.MinValue ? told : (DateTime?)null)
        };
    }

    /// <summary>The open tickets that tell what is asked, the closest first: their title names it, or their requester described the same thing in the
    /// same words. They come from the list that the application read last, and from the copies of this computer.</summary>
    internal static async Task<IReadOnlyList<OpenCase>> FindAsync(TicketLibraryStore store, LibraryQuestion question, string searched, byte[]? vector, IReadOnlyList<OpenCase> listed, CancellationToken ct)
    {
        var asked = Telling(searched);
        if (asked.Count == 0) return [];
        var enough = Math.Min(2, asked.Count);
        var list = listed.Where(item => !RelaisExamVeil.HidesKey(item.Key)).DistinctBy(item => item.Key).ToDictionary(item => item.Key, StringComparer.Ordinal);
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (key, item) in list)
            if (Named(item.Title, asked, enough) is > 0 and var share) scores[key] = share;
        foreach (var (key, title, closeness) in await store.RelaisOpenTicketsAsync(question.Installation, RelaisVectors.Model, vector, ct).ConfigureAwait(false))
            if (Math.Max(scores.GetValueOrDefault(key), Named(title, asked, enough)) + (closeness is >= RelaisThresholds.TicketAgain and var near ? near : 0) is > 0 and var score) scores[key] = score;

        var found = new List<OpenCase>();
        // Of two tickets as close, the last one opened: it tells the present state of things.
        foreach (var key in scores.Keys.Where(key => key != question.Ticket?.Key).OrderByDescending(key => scores[key]).ThenByDescending(key => key.Length).ThenByDescending(key => key, StringComparer.Ordinal).Take(Tried))
        {
            var copy = await store.GetAsync(key, ct).ConfigureAwait(false);
            if (Latest(list.GetValueOrDefault(key), copy) is not { } open) continue;
            // The meaning finds what speaks of the same things. Its words say that it is the same problem.
            if (Named(open.Title, asked, enough) == 0 && (copy is null || TicketLibraryResolutionService.RelaisContentWords(open.Title + "\n" + RelaisTicketView.Description(copy)).Count(asked.Contains) < enough)) continue;
            found.Add(open);
            if (found.Count == Most) break;
        }
        return found;
    }
}
