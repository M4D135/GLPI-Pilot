using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>The ticket in hand: its problem is the one to settle. What it says is what somebody asks for, and proves no remedy.</summary>
internal sealed record TicketInHand(TicketLibraryDocument Document, string Title, string Problem)
{
    private const int Told = 3, ToldCharacters = 240, ProblemCharacters = 1200;

    internal string Key => Document.Key;
    internal string Id => Document.Seed.Ticket.Id;
    internal string Url => Document.Seed.Ticket.Url;
    /// <summary>What its follow-ups and tasks add, the latest last. What GLPI keeps private is left out.</summary>
    internal string Since { get; init; } = "";
    /// <summary>The solutions that its requester refused: they are not proposed again.</summary>
    internal IReadOnlyList<string> Refused { get; init; } = [];
    /// <summary>Settled already, and by what it says itself.</summary>
    internal bool Solved { get; init; }
    /// <summary>It held sentences that spoke to the assistant. They were taken out.</summary>
    internal bool Ordered { get; init; }

    /// <summary>What is searched: the problem as its requester told it.</summary>
    internal string Searched => string.Join('\n', new[] { Title, Problem }.Where(part => part.Length > 0));
    /// <summary>What the model reads of it.</summary>
    internal string Text => Searched + (Since.Length == 0 ? "" : "\nDepuis : " + Since);

    internal static TicketInHand Read(TicketLibraryDocument document)
    {
        var ordered = false;
        string Calm(string text)
        {
            var (kept, had) = Safeguards.Calm(text);
            ordered |= had;
            return kept.Trim();
        }
        var rows = (document.Detail?.Sections.Where(section => section.Kind == "timeline").SelectMany(section => section.Data.Rows) ?? []).Where(row => row.Length > 3 && !TicketLibrarySearch.IsWithheld(row)).ToList();
        static DateTime At(string[] row) => TicketReadingService.TryDate(row[1], out var date) ? date : DateTime.MinValue;
        var since = rows.Where(row => row[0] is "Suivi" or "Tâche").OrderBy(At).TakeLast(Told).Select(row => RelaisVectors.Cut(RelaisVectors.Flat(Calm(row[3])), ToldCharacters)).Where(text => text.Length > 0);
        var refused = rows.Where(row => row[0] == "Solution" && row.Length > 4 && BrowserService.Dispute("Solution", "", row[4]).Length > 0).Select(row => row[3].Trim()).Where(text => text.Length > 0).ToList();
        var seed = document.Seed;
        return new(document, RelaisVectors.Flat(Calm(seed.Title)), RelaisVectors.Cut(Calm(RelaisExam.Told(RelaisTicketView.Description(document))), ProblemCharacters))
        {
            Since = string.Join(" / ", since), Refused = refused, Solved = (seed.StatusCode ?? DashboardService.Status(seed.Status)) is 5 or 6, Ordered = ordered
        };
    }

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    // Read on a text without accents nor signs. What was written in a ticket, its state or its history, is asked of GLPI and not here.
    private static readonly Regex Help = new(
        @"\bcomment (?:\w+ ){0,4}?(?:resou\w+|regl\w+|trait\w+|depann\w+|repar\w+|corrig\w+|debloqu\w+|solutionn\w+|avanc\w+|m y prendre|s y prendre|faire)\b"
        + @"|\b(?:aide|aider|aidez|besoin d aide|coup de main)\b|\b(?:que|quoi|je|on) (?:\w+ ){0,3}?faire\b|\bque (?:me )?(?:proposes?|conseill\w+|suggere\w*|proposez)\b|\bpar ou commencer\b"
        + @"|\b(?:quelle?s?|une?|des|d autres?) (?:\w+ )?(?:solutions?|pistes?|idees?|remedes?) (?:\w+ ){0,3}?(?:pour|a|au|aux)\b|\b(?:une|des|d autres?) (?:piste|idee)s?\b"
        + @"|\b(?:cas|tickets?|incidents?|problemes?|pannes?) (?:deja (?:regles?|resolus?) )?(?:semblables?|similaires?|proches?|identiques?|comparables?)\b"
        + @"|\bdeja (?:vu|eu|rencontre|regle|resolu)\b.{0,40}\b(?:cas|probleme|panne|comme)\b|\b(?:enquete\w*|investigu\w*|diagnosti\w*)\b", Options);
    private static readonly Regex Reference = new(@"(?:\b(?:le|la|du|de|au|ce|cet|cette|sur|pour|comme|notre|mon)\s+)*\b(?:tickets?|dossiers?|incidents?|demandes?|fiches?)\s*(?:n\s*[°o]\s*)?#?\s*[0-9]*\b|#\s*[0-9]+", Options | RegexOptions.IgnoreCase);
    // Beyond asking for help, these words say nothing of the problem.
    private static readonly HashSet<string> Asking = TicketLibraryResolutionService.RelaisContentWords(
        "résoudre résolution régler réglé traiter traité dépanner dépannage réparer corriger débloquer solutionner avancer prendre faire aide aider aidez besoin coup main proposer proposes proposez conseiller conseilles conseillez suggérer commencer"
        + " quelle quelles solution solutions piste pistes idée idées remède cas ticket tickets incident incidents problème problèmes panne pannes semblable semblables similaire similaires proche proches identique identiques comparable déjà vu eu rencontré résolu"
        + " enquête enquêter enquête investiguer diagnostiquer diagnostic autre autres dossier demande fiche peux pouvez puis dois devons faut merci bonjour svp plaît").ToHashSet(StringComparer.Ordinal);

    /// <summary>The message asks for help with a ticket, whichever it is.</summary>
    internal static bool AsksForHelp(string question) => Help.IsMatch(DashboardService.Normalize(question));

    /// <summary>What the message tells of the problem beside the ticket that it names. Empty when it only asks for help with it.</summary>
    internal static string Beside(string question)
    {
        var said = RelaisVectors.Flat(Reference.Replace(question, " "));
        return TicketLibraryResolutionService.RelaisContentWords(said).Any(word => !Asking.Contains(word)) ? said : "";
    }
}
