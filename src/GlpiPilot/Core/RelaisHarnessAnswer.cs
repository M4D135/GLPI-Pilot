using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>What the application says around an answer of the component, and its answer as the page shows those of the kept tickets.</summary>
internal static class RelaisHarnessAnswer
{
    internal const string Unsourced = "Réponse de l’assistant approfondi, sans ticket cité : à vérifier avant de l’appliquer.";
    private const int OthersShown = 3;

    internal static string Failed(string stop) => "L’assistant approfondi n’a pas abouti (" + RelaisHarnessStop.Told(stop) + "). Le parcours habituel a répondu.";

    /// <summary>A source, a number or a souvenir backs the answer. What nothing backs says so.</summary>
    internal static string Mark(RelaisToolbox tools, int cited) => cited > 0 || tools.Counted || tools.Recalled.Count > 0 ? "" : Unsourced;

    /// <summary>The previous answer as the model reads it again: the numbers of its sources mean nothing without their cards.</summary>
    internal static string Previous(string answer, IEnumerable<string> tickets)
    {
        var text = Regex.Replace(answer, @"\s*\[\d{1,2}\]", "", RegexOptions.CultureInvariant).Trim();
        var cited = string.Join(", ", tickets.Where(id => id.Length > 0).Distinct().Take(6));
        return cited.Length > 0 ? text + " (tickets cités : " + cited + ")" : text;
    }

    /// <summary>The tickets shown that the answer cites, in the order of its text, then the others.</summary>
    internal static (string Text, List<RelaisToolTicket> Cited, List<RelaisToolTicket> Others) Sourced(RelaisHarnessResult result, RelaisToolbox tools)
    {
        var (text, ids) = RelaisHarnessText.Numbered(result.Text, tools.Tickets.Select(t => t.Id).ToList());
        return (text, ids.Select(id => tools.Tickets.Single(t => t.Id == id)).ToList(), tools.Tickets.Where(t => !ids.Contains(t.Id)).Take(OthersShown).ToList());
    }

    internal static RelaisLocalAnswer Local(RelaisHarnessResult result, RelaisToolbox tools, string question, RelaisThread? thread, IReadOnlyList<RelaisLocalStep> steps)
    {
        static TicketReference Of(RelaisToolTicket ticket) => new(ticket.Id, ticket.Url);
        var (text, cited, others) = Sourced(result, tools);
        var sources = cited.Select((t, group) => new RelaisSolutionSource(TicketLibraryRules.Key(Of(t)), Of(t), t.Title, t.Solution.Length > 0 ? "Solution" : "Description", t.Date, "", "",
            RelaisTools.Short(t.Solution.Length > 0 ? t.Solution : t.Problem.Length > 0 ? t.Problem : "Aucun texte écrit.", 800)) { SolvedAt = t.Date, Group = group }).ToList();
        return new(cited.Count > 0 ? "written" : "advice", text, sources)
        {
            Points = sources.Select(source => new RelaisLocalPoint(source.Key, "", [])).ToList(), Unverified = result.Unverified, Mark = Mark(tools, cited.Count), Steps = steps,
            Similar = others.Select(t => new RelaisTicketMention(TicketLibraryRules.Key(Of(t)), Of(t), t.Title, t.Date)).ToList(), SimilarCount = others.Count,
            Thread = RelaisThread.After(thread, question, question, text, sources.Select(s => s.Key))
        };
    }
}
