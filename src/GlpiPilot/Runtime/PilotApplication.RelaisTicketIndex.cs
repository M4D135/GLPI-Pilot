using System.IO;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    /// <summary>Title candidates only. Their texts never enter evidence until GLPI authorizes a live detail read.</summary>
    private async Task<IReadOnlyList<TicketSearchIndexHit>> RelaisIndexedTitlesAsync(RelaisTurn turn, string words, CancellationToken ct)
    {
        if (turn.User || string.IsNullOrWhiteSpace(words)) return [];
        var index = await TicketLibrary.ReadSearchIndexStateAsync(TicketSearchIndexSourceKey(), ct).ConfigureAwait(false);
        if (index.RunId.Length == 0 || index.Indexed == 0 || index.Installation != turn.Chat.Installation) return [];
        var scope = await Browser.ReadTicketSearchIndexScopeAsync(Settings.Copy(), ct).ConfigureAwait(false);
        if (index.Scope != scope)
        {
            turn.Trace("index", "L’index local appartient à un autre périmètre GLPI. Recherche dans la session actuelle.");
            return [];
        }
        var lexical = await TicketLibrary.SearchTicketIndexAsync(index.RunId, scope, words, 40, ct: ct).ConfigureAwait(false);
        var semantic = turn.Vector is null ? [] : (await TicketLibrary.SearchTicketIndexMeaningAsync(index.RunId, scope, turn.Vector, 40, ct).ConfigureAwait(false)).Items;
        var byKey = lexical.Items.Concat(semantic).DistinctBy(hit => hit.Key).ToDictionary(hit => hit.Key, StringComparer.Ordinal);
        var ranking = RelaisSearch.Fuse(lexical.Items.Select(hit => hit.Key).ToArray(), semantic.Select(hit => hit.Key).ToArray(), []);
        if (semantic.Count > 0) turn.Talk.Meaning.Tickets(semantic.Select(hit => hit.Key));
        turn.Trace("index", "Recherche dans " + index.Indexed.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"))
            + " titres indexés" + (index.Complete ? " · collecte complète pour le filtre choisi" : " · index partiel")
            + " : " + byKey.Count + " pistes. Les détails seront vérifiés dans GLPI.");
        return ranking.Where(byKey.ContainsKey).Select(key => byKey[key]).Take(40).ToList();
    }

    private static IReadOnlyList<RelaisAgentMove> RelaisIncidentSearches(RelaisIncidentIntent.Request request)
    {
        if (request.StatusCodes.Count == 0) return [new("search", Text: request.Text)];
        if (request.StatusCodes.SequenceEqual(new[] { 1, 2, 3, 4 })) return [new("search", Text: request.Text, StatusGroup: "active")];
        if (request.StatusCodes.SequenceEqual(new[] { 5, 6 })) return [new("search", Text: request.Text, StatusGroup: "closed")];
        return request.StatusCodes.Select(status => new RelaisAgentMove("search", Text: request.Text, StatusCode: status)).ToList();
    }

    // A cached symptom is a lead. The live result uses the current status, title and description of a ticket the session can still read.
    private async Task<object?> FindRelaisIncidentsAsync(RelaisConversation chat, RelaisTalk talk, RelaisIncidentIntent.Request request, string question,
        List<RelaisAgentStep> steps, Action<string, string> trace, CancellationToken ct)
    {
        if (chat.Audience == "user") return null;
        RelaisJournal.Settled(RelaisIncidentIntent.Incident, request.Text);
        var local = await RelaisIncidentIntent.FindAsync(TicketLibrary, chat.Installation, request, question, ct, talk.Rank, RelaisAnswer.Meaning(talk), RelaisAnswer.Confirmation(talk), RelaisAnswer.Title(talk, question));
        if (local.Similar.Count == 0) return null;
        var settings = Settings.Copy();
        var found = new List<RelaisTicketMention>();
        var searches = RelaisIncidentSearches(request);
        foreach (var candidate in local.Similar)
        {
            try
            {
                foreach (var search in searches)
                {
                    var page = await Browser.SearchRelaisLiveAsync(settings, new(TicketId: candidate.Ticket.Id, StatusCode: search.StatusCode, StatusGroup: search.StatusGroup), null, ct);
                    BindRelaisScope(chat, page.Scope);
                    var hit = page.Rows.FirstOrDefault(row => row.Id == candidate.Ticket.Id);
                    if (hit is null) continue;
                    var detail = await Browser.ReadRelaisLiveTicketAsync(settings, hit.Id, chat.Scope, ct);
                    BindRelaisScope(chat, detail.Scope);
                    string Held(string section) => section == "Titre du ticket" ? hit.Title : section == RelaisIncidentIntent.SolutionSection
                        ? string.Join('\n', detail.Evidence.Where(e => e.IsSolution).Select(e => e.Text)) : detail.Problem;
                    var passages = candidate.Passages.Select(part => part with
                    {
                        Texte = TicketLibraryRelaisAssistant.ResolveQuote(Held(part.Section), part.Texte) ?? ""
                    }).Where(part => part.Texte.Length > 0).ToList();
                    if (passages.Count > 0)
                    {
                        var source = CiteRelais(chat, RelaisTitle(hit.Id, hit.Title), passages[0].Texte, hit.Id, detail.Url);
                        found.Add(new(source.Key, new(hit.Id, detail.Url), hit.Title, null) { Passages = passages });
                    }
                    break;
                }
            }
            catch (Exception error) when (error is not RelaisScopeChangedException && error is InvalidOperationException or InvalidDataException or TimeoutException)
            {
                if (!await RelaisTurnHoldsAsync(chat, ct)) throw;
            }
        }
        if (found.Count == 0) return null;
        await Browser.VerifyRelaisScopeAsync(settings, chat.Scope, ct);
        trace("search", "Incidents retrouvés et passages relus dans GLPI");
        const string answer = "Voici les incidents retrouvés. Chaque passage reprend ce qui a été signalé dans le ticket.";
        KeepRelaisTurn(chat, question, answer, [], request.Text);
        return new { conversationId = chat.Id, mode = "incidents", answer, similar = found, steps, sources = Array.Empty<RelaisAgentCitation>(), hasMore = false };
    }

    private async Task<object?> AnswerRelaisTicketQuotesAsync(RelaisTurn turn, CancellationToken ct)
    {
        turn = turn with { Talk = turn.Talk with { Quotes = true }, Reading = new(RelaisReading.Question, "", turn.Question) };
        turn.Vector = await RelaisRecall.VectorAsync(turn.Talk, turn.Chat.Installation, turn.User, turn.Question, turn.Question, ct).ConfigureAwait(false);
        var found = await SearchRelaisPiecesAsync(turn, ct).ConfigureAwait(false);
        return await WriteRelaisAsync(turn, found, advise: false, ct, searched: true).ConfigureAwait(false);
    }
}
