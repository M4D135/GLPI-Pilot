using System.Globalization;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Tickets that a question names by their number and whose solution says nothing to it. An open ticket has none to quote: its state at the
/// last reading and its own words are what the library can tell of it. A number that the library does not hold is said to be missing.</summary>
internal sealed record RelaisNamedTickets(string Said, IReadOnlyList<RelaisTicketMention> Shown)
{
    private const int Listed = 5;
    private static readonly Regex State = new(@"\b(?:etat|statut|avancement)\b", RegexOptions.CultureInvariant);

    /// <summary>« Où en est le ticket 12 ? », « Quel est le statut du ticket 12 ? »: its state is the whole answer.</summary>
    internal static bool AsksState(string question) => RelaisPresent.Asks(question) || State.IsMatch(TicketLibraryResolutionService.RelaisNormalize(question));

    internal static async Task<RelaisNamedTickets> ReadAsync(TicketLibraryStore store, string installation, IReadOnlyList<string> ids, IReadOnlySet<string> terms, CancellationToken ct)
    {
        var held = new List<TicketLibraryDocument>();
        var missing = new List<string>();
        foreach (var id in ids.Take(Listed))
            if (await store.GetAsync(ObjectIdentity.Key(installation, "Ticket", id), ct).ConfigureAwait(false) is { } document) held.Add(document);
            else missing.Add(id);
        RelaisJournal.Note("dossier", () => new { tickets = held.Select(ticket => new { cle = ticket.Key, titre = ticket.Seed.Title, etat = Name(ticket.Seed), releve = Day(ticket.Seed.ObservedAt) }), absents = missing });
        return new(string.Join(' ', held.Select(ticket => Told(ticket.Seed)).Concat(missing.Select(id => "Le ticket #" + id + " n’est pas dans la bibliothèque de ce poste."))),
            held.Select(ticket => Mention(ticket, terms)).ToList());
    }

    // What was read is dated: the ticket may have moved since.
    private static string Told(TicketLibrarySeed seed)
    {
        var ticket = "le ticket #" + seed.Ticket.Id;
        if (Name(seed) is not { Length: > 0 } state) return "L" + ticket[1..] + " est dans la bibliothèque, sans son état.";
        return "Au relevé du " + Day(seed.ObservedAt) + ", " + ticket + (seed.StatusCode is 5 or 6 ? " est « " + state + " », mais la bibliothèque n’en garde pas de solution vérifiée."
            : " n’est pas résolu : il est « " + state + " ».");
    }
    private static string Name(TicketLibrarySeed seed) => seed.Status.Trim() is { Length: > 0 } status ? status : seed.StatusCode switch
    {
        1 => "Nouveau", 2 => "En cours (attribué)", 3 => "En cours (planifié)", 4 => "En attente", 5 => "Résolu", 6 => "Clos", _ => ""
    };
    private static string Day(DateTimeOffset date) => date.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    // The problem, then the follow-ups: the one that speaks of the question, and the last one dated.
    private static RelaisTicketMention Mention(TicketLibraryDocument ticket, IReadOnlySet<string> terms)
    {
        var passages = new List<RelaisMentionPassage>();
        void Add(string section, string text)
        {
            var passage = Said(text) > 0 ? TicketLibraryRelaisAssistant.Passage(text, terms) : RelaisIncidentDescriptions.Start(text);
            if (passage.Length > 0 && passages.All(kept => kept.Texte != passage)) passages.Add(new(section, passage));
        }
        int Said(string text) => TicketLibraryResolutionService.RelaisContentWords(text).Where(terms.Contains).Distinct(StringComparer.Ordinal).Count();

        Add("Description du ticket", RelaisTicketView.Description(ticket));
        var follows = (ticket.Detail?.Sections ?? []).Where(section => section.Kind == "timeline").SelectMany(section => section.Data.Rows)
            .Where(row => row.Length > 3 && (TicketReadingService.Contains(row[0], "Suivi") || TicketReadingService.Contains(row[0], "Tâche")) && row[3].Trim().Length > 0)
            .Select(row => (Kind: row[0].Trim(), Text: row[3].Trim(), Date: TicketReadingService.TryDate(row[1], out var date) ? date : (DateTime?)null)).ToList();
        static string Titled(string kind, DateTime? date) => kind + (date is { } day ? " du " + day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "");
        if (follows.OrderByDescending(follow => Said(follow.Text)).ThenByDescending(follow => follow.Date).FirstOrDefault() is { Text: not null } near && Said(near.Text) > 0) Add(Titled(near.Kind, near.Date), near.Text);
        if (follows.Where(follow => follow.Date is not null).OrderByDescending(follow => follow.Date).FirstOrDefault() is { Text: not null } last) Add(Titled(last.Kind, last.Date), last.Text);
        return new(ticket.Key, ticket.Seed.Ticket, ticket.Seed.Title, ticket.Seed.LastModifiedAt) { Passages = passages };
    }
}
