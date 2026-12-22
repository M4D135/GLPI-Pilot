using System.Globalization;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>The last reading of the tickets named by number, including any missing from the library.</summary>
internal sealed record RelaisNamedTickets(string Said, IReadOnlyList<RelaisTicketMention> Shown, bool OnlyMissing)
{
    internal const int Listed = 10;
    private static readonly Regex State = new(@"\b(?:etat|statut|avancement)\b", RegexOptions.CultureInvariant);

    /// <summary>« Où en est le ticket 12 ? », « Quel est le statut du ticket 12 ? »: its state is the whole answer.</summary>
    internal static bool AsksState(string question)
    {
        var text = TicketLibraryResolutionService.RelaisNormalize(question);
        return (RelaisPresent.Asks(question) || State.IsMatch(text)) && !RelaisIncidentIntent.Procedure.IsMatch(text)
            && !RelaisAdministrativeClosure.RequestsProcedure(question);
    }

    internal static async Task<RelaisNamedTickets> ReadAsync(TicketLibraryStore store, string installation, IReadOnlyList<string> ids,
        IReadOnlyList<RelaisTicketView> solutions, bool stateOnly, string question, CancellationToken ct)
    {
        var held = new List<TicketLibraryDocument>();
        var missing = new List<string>();
        var said = new List<string>();
        var shown = new List<RelaisTicketMention>();
        var terms = TicketLibraryResolutionService.RelaisQueryTerms(question).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var id in ids.Take(Listed))
        {
            var solved = solutions.FirstOrDefault(view => view.Document.Seed.Ticket.Id == id && !string.IsNullOrWhiteSpace(view.Excerpt));
            if (solved is not null && !stateOnly) continue;
            var document = solved?.Document ?? await store.GetAsync(ObjectIdentity.Key(installation, "Ticket", id), ct).ConfigureAwait(false);
            if (document is null) { missing.Add(id); continue; }
            held.Add(document);
            said.Add(Told(document.Seed, solved is not null) + Withheld(document));
            if (solved is null) shown.Add(Mention(document, terms));
        }
        if (held.Count + missing.Count > 0)
            RelaisJournal.Note("dossier", () => new { tickets = held.Select(ticket => new { cle = ticket.Key, titre = ticket.Seed.Title, etat = Name(ticket.Seed), releve = Day(ticket.Seed.ObservedAt) }), absents = missing });
        said.AddRange(missing.Select(id => "Le ticket #" + id + " n’est pas dans la bibliothèque de ce poste."));
        if (ids.Count > Listed) said.Add(ids.Count == Listed + 1 ? "1 numéro n’a pas été vérifié." : (ids.Count - Listed) + " numéros n’ont pas été vérifiés.");
        return new(string.Join(' ', said), shown, missing.Count == Math.Min(ids.Count, Listed));
    }

    // What was read is dated: the ticket may have moved since.
    private static string Told(TicketLibrarySeed seed, bool solved)
    {
        var ticket = "le ticket #" + seed.Ticket.Id;
        if (Name(seed) is not { Length: > 0 } state) return "L" + ticket[1..] + " est dans la bibliothèque, sans son état.";
        var dated = "Au relevé du " + Day(seed.ObservedAt) + ", " + ticket;
        if (seed.StatusCode is >= 1 and <= 4 && TicketLibraryResolutionService.RelaisNormalize(state) is not ("resolu" or "clos"))
            return dated + " n’est pas résolu : il est « " + state + " ».";
        return dated + " est « " + state + " »" + (!solved && seed.StatusCode is 5 or 6 ? ", mais la bibliothèque n’en garde pas de solution vérifiée." : ".");
    }
    // A private note is never repeated, but the technician should know that there is more to read.
    private static string Withheld(TicketLibraryDocument ticket) => !TicketLibraryRules.IsContentConfirmed(ticket) ? "" : Events(ticket).Count(TicketLibrarySearch.IsWithheld) switch
    {
        0 => "",
        1 => " Un suivi interne ou de visibilité incertaine n’est pas repris ici : lisez-le dans GLPI.",
        var count => " " + count + " suivis internes ou de visibilité incertaine ne sont pas repris ici : lisez-les dans GLPI."
    };
    private static IEnumerable<string[]> Events(TicketLibraryDocument ticket) => (ticket.Detail?.Sections ?? []).Where(section => section.Kind == "timeline")
        .SelectMany(section => section.Data.Rows).Where(row => row.Length > 3 && row[3].Trim().Length > 0
            && (TicketReadingService.Contains(row[0], "Suivi") || TicketReadingService.Contains(row[0], "Tâche")));
    private static string Name(TicketLibrarySeed seed) => seed.Status.Trim() is { Length: > 0 } status ? status : seed.StatusCode switch
    {
        1 => "Nouveau", 2 => "En cours (attribué)", 3 => "En cours (planifié)", 4 => "En attente", 5 => "Résolu", 6 => "Clos", _ => ""
    };
    internal static string Day(DateTimeOffset date) => date.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    // On an open incident, a hand-off or a request for measurements should not hide the preceding observation.
    private static readonly Regex Observation = new(@"\b(?:confirm\w*|reprodui\w*|constat\w*|observ\w*|persist\w*|toujours|a nouveau|meme resultat)\b",
        RegexOptions.CultureInvariant);

    // Keep the symptom in context when the beginning also contains the complete matching passage.
    private static string DescriptionContext(string description, string match)
    {
        var start = RelaisIncidentDescriptions.Start(description);
        if (!start.Contains(match, StringComparison.Ordinal)) return match;
        if (start.Length < description.Trim().Length)
        {
            var end = start.LastIndexOfAny(['.', '!', '?', '\n']);
            if (end < 0 || !start[..(end + 1)].Contains(match, StringComparison.Ordinal)) return match;
            start = start[..(end + 1)].TrimEnd();
        }
        return start;
    }

    internal static RelaisTicketMention Mention(TicketLibraryDocument ticket, IReadOnlySet<string> terms, RelaisMentionPassage? excerpt = null)
    {
        var mention = new RelaisTicketMention(ticket.Key, ticket.Seed.Ticket, ticket.Seed.Title, ticket.Seed.LastModifiedAt);
        if (excerpt is not null)
        {
            var state = Name(ticket.Seed);
            mention = mention with
            {
                State = state, Observed = state.Length > 0 ? ticket.Seed.ObservedAt : null, Passages = [excerpt], ContentHash = ticket.ContentHash,
                Open = state.Length > 0 && ticket.Seed.StatusCode is not (5 or 6) && LibraryCollectionScopePlanner.ParseStatusCode(state) is not (5 or 6)
            };
            if (!mention.Open) return mention;
        }
        if (!TicketLibraryRules.IsContentConfirmed(ticket)) return mention;
        var passages = mention.Passages.ToList();
        void Add(string section, string text)
        {
            var passage = Said(text) > 0 ? TicketLibraryRelaisAssistant.Passage(text, terms) : RelaisIncidentDescriptions.Start(text);
            if (passage.Length > 0 && passages.All(kept => kept.Texte != passage)) passages.Add(new(section, passage));
        }
        int Said(string text) => TicketLibraryResolutionService.RelaisContentWords(text).Where(terms.Contains).Distinct(StringComparer.Ordinal).Count();

        if (excerpt is null) Add("Description du ticket", RelaisTicketView.Description(ticket));
        else if (excerpt.Section == "Description du ticket")
            passages[0] = excerpt with { Texte = DescriptionContext(RelaisTicketView.Description(ticket), excerpt.Texte) };
        var follows = Events(ticket).Where(row => !TicketLibrarySearch.IsWithheld(row))
            .Select(row => (Kind: row[0].Trim(), Text: row[3].Trim(), Date: TicketReadingService.TryDate(row[1], out var date) ? date : (DateTime?)null)).ToList();
        static string Titled(string kind, DateTime? date) => kind + (date is { } day ? " du " + day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "");
        if (excerpt is null && follows.OrderByDescending(follow => Said(follow.Text)).ThenByDescending(follow => follow.Date).FirstOrDefault() is { Text: not null } near && Said(near.Text) > 0) Add(Titled(near.Kind, near.Date), near.Text);
        var dated = follows.Where(f => f.Date is not null).OrderByDescending(f => f.Date).ToList();
        if (dated.FirstOrDefault() is { Text: not null } last)
        {
            if (excerpt is not null && dated.Skip(1).FirstOrDefault(f => f.Text != last.Text
                && Observation.IsMatch(TicketLibraryResolutionService.RelaisNormalize(f.Text))) is { Text: not null } earlier)
                Add(Titled(earlier.Kind, earlier.Date), earlier.Text);
            Add(Titled(last.Kind, last.Date), last.Text);
        }
        return mention with { Passages = passages };
    }
}
