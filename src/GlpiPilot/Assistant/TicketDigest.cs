using System.Globalization;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>A ticket told in three lines: « Résume le ticket 42 », « Où en est le ticket 42 ? ». Its number, its title, its state and its dates are what GLPI
/// shows. The model only words the problem, what was done, and what settled it or is still awaited. Without a model, the words of the ticket stand there.</summary>
internal sealed record TicketDigest(string Head, string Given, string Extracts, bool Settled)
{
    internal const string Problem = "Problème", Done = "Fait", Remedy = "Solution", Next = "À suivre";
    private const int ProblemCharacters = 900, StepCharacters = 320, RemedyCharacters = 600, GivenCharacters = 2600, Quoted = 260, StepsQuoted = 2;

    /// <summary>What GLPI keeps private in it, and is not told here.</summary>
    internal int Withheld { get; private init; }
    /// <summary>The oldest exchanges, that the engine has no room for.</summary>
    internal int Left { get; private init; }
    /// <summary>It says something beyond its title.</summary>
    internal bool Tells { get; private init; }
    /// <summary>The last exchange, as it was written.</summary>
    internal string Latest { get; private init; } = "";
    /// <summary>« Quel est le dernier message du ticket 42 ? » is answered by that message itself, before the three lines.</summary>
    internal TicketDigest Saying(string question) => Latest.Length > 0 && AsksForLast.IsMatch(DashboardService.Normalize(question)) ? this with { Head = Head + "\n\nDernier échange : " + Latest } : this;
    /// <summary>The last line says how it was settled, or what it waits for.</summary>
    internal string Last => Settled ? Remedy : Next;

    // Never RegexOptions.Compiled: see TextRequest.
    private static readonly Regex AsksForLast = new(@"\bderni(?:er|ere|ers|eres) (?:\w+ )?(?:message|suivi|echange|reponse|commentaire|retour|note|tache|action|evenement|truc|chose)s?\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The whole text: what GLPI says, then these lines.</summary>
    internal string With(string lines) => lines.Length == 0 ? Head : Head + "\n\n" + lines;

    internal static TicketDigest Read(TicketInHand ticket)
    {
        var rows = TicketInHand.Rows(ticket.Document);
        // An old copy has no column that says who may read a follow-up: nothing is known of it.
        static bool Hidden(string[] row) => TicketLibrarySearch.IsWithheld(row) || row[0] != "Solution" && row.Length < 6;
        var steps = rows.Where(row => Spoken(row) && !Hidden(row)).OrderBy(TicketInHand.At)
            .Select(row => (Row: row, Text: RelaisVectors.Flat(Safeguards.Calm(row[3]).Text))).Where(step => step.Text.Length > 0).ToList();
        // What settled it comes first into the room there is, then what was said last.
        var room = GivenCharacters;
        var kept = new HashSet<int>();
        foreach (var index in Enumerable.Range(0, steps.Count).OrderByDescending(index => steps[index].Row[0] == "Solution").ThenByDescending(index => index))
        {
            room -= Line(steps[index]).Length;
            if (room < 0 && kept.Count > 0) break;
            kept.Add(index);
        }
        var read = steps.Where((_, index) => kept.Contains(index)).ToList();
        var problem = RelaisVectors.Flat(ticket.Problem);
        var state = ticket.Document.Seed.Status.Trim();
        var given = new List<string> { "Titre : " + ticket.Title };
        if (state.Length > 0) given.Add("État : " + state);
        if (problem.Length > 0) given.Add("Demande : " + Short(problem, ProblemCharacters));
        given.AddRange(read.Select(Line));
        var (settling, others) = (read.Where(step => step.Row[0] == "Solution" && !Refused(step.Row)).TakeLast(1).ToList(), read.Where(step => step.Row[0] != "Solution" || Refused(step.Row)).TakeLast(StepsQuoted).ToList());
        string[] extracts = [problem.Length == 0 ? "" : $"{Problem} : {Short(problem, Quoted)}", .. others.Select(step => Line((step.Row, Short(step.Text, Quoted)))), .. settling.Select(step => $"{Remedy} : {Short(step.Text, Quoted)}")];
        var dates = rows.Select(TicketInHand.At).Where(date => date > DateTime.MinValue).ToList();
        var opened = rows.Where(row => row[0].StartsWith("Description", StringComparison.OrdinalIgnoreCase)).Select(TicketInHand.At).FirstOrDefault(date => date > DateTime.MinValue);
        var facts = new[] { state.Length == 0 ? "" : "État : " + state, opened == default ? "" : "ouvert le " + Day(opened), dates.Count == 0 || dates.Max().Date == opened.Date ? "" : "dernier échange le " + Day(dates.Max()) };
        var head = $"Ticket {ticket.Id}" + (ticket.Title.Length == 0 ? "" : " : " + ticket.Title) + (string.Join(", ", facts.Where(fact => fact.Length > 0)) is { Length: > 0 } said ? "\n" + char.ToUpper(said[0], CultureInfo.InvariantCulture) + said[1..] : "");
        return new(head, string.Join('\n', given), string.Join('\n', extracts.Where(line => line.Length > 0)), ticket.Solved)
        {
            Withheld = ticket.Withheld + rows.Count(row => Spoken(row) && Hidden(row)), Left = steps.Count - read.Count, Tells = problem.Length > 0 || read.Count > 0,
            // Without dates, nothing says which one is the last.
            Latest = steps.Count == 0 || steps.Count > 1 && TicketInHand.At(steps[^1].Row) == DateTime.MinValue ? "" : Dated(steps[^1], RemedyCharacters)
        };
    }

    /// <summary>How many exchanges of a ticket just read in GLPI are private.</summary>
    internal static int Private(TicketDetailResult read) => read.Sections.Where(section => section.Kind == "timeline").SelectMany(section => section.Data.Rows).Count(row => row.Length > 3 && Spoken(row) && TicketLibrarySearch.IsWithheld(row));
    private static bool Spoken(string[] row) => row[0] is "Suivi" or "Tâche" or "Solution";
    private static bool Refused(string[] row) => row.Length > 4 && BrowserService.Dispute("Solution", "", row[4]).Length > 0;
    private static string Day(DateTime date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    // « 04/03/2026, solution refusée : … ». A task says whether it is done.
    private static string Line((string[] Row, string Text) step) => Dated(step, step.Row[0] == "Solution" ? RemedyCharacters : StepCharacters);
    private static string Dated((string[] Row, string Text) step, int length)
    {
        var (row, text) = step;
        var kind = row[0] == "Solution" ? Refused(row) ? "solution refusée" : "solution" : row[0] == "Suivi" ? "suivi"
            : row.Length > 4 && row[4].Split('\n').Select(DashboardService.Normalize).Any(mark => mark is "a faire" or "to do") ? "tâche à faire" : "tâche";
        var date = TicketInHand.At(row);
        return (date > DateTime.MinValue ? Day(date) + ", " : "") + kind + " : " + Short(text, length);
    }
    private static string Short(string text, int length) => text.Length <= length ? text : RelaisVectors.Cut(text, length - 1).TrimEnd() + "…";
}
