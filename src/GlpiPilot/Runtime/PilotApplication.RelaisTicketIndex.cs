using System.IO;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    /// <summary>Title candidates only. Their texts never enter evidence until GLPI authorizes a live detail read.</summary>
    private async Task<IReadOnlyList<TicketSearchIndexHit>> RelaisIndexedTitlesAsync(RelaisTurn turn, string words, CancellationToken ct)
    {
        if (turn.User || string.IsNullOrWhiteSpace(words)) return [];
        var learned = await FindObservedRelaisAsync(turn, words, ct);
        if (learned.Count > 0) turn.Trace("index", "Pistes trouvées dans les fiches et titres des recherches précédentes.");
        var source = TicketSearchIndexSourceKey();
        var current = await TicketLibrary.ReadSearchIndexStateAsync(source, ct).ConfigureAwait(false);
        if (current.RunId.Length == 0 || current.Installation != turn.Chat.Installation) return learned;
        var scope = await Browser.ReadTicketSearchIndexScopeAsync(Settings.Copy(), ct).ConfigureAwait(false);
        var index = await TicketLibrary.ReadSearchableIndexAsync(source, scope, ct).ConfigureAwait(false);
        if (index.RunId.Length == 0 || index.Indexed == 0 || index.Scope != scope || index.Installation != turn.Chat.Installation)
        {
            turn.Trace("index", "Aucun index de titres utilisable pour cette session. Recherche directe dans GLPI.");
            return learned;
        }
        var lexical = await TicketLibrary.SearchTicketIndexAsync(index.RunId, scope, words, 40, ct: ct).ConfigureAwait(false);
        var semantic = turn.Vector is null ? [] : (await TicketLibrary.SearchTicketIndexMeaningAsync(index.RunId, scope, turn.Vector, 40, ct).ConfigureAwait(false)).Items;
        RelaisTurnFacts.Current?.TitleInventory(index.Indexed, index.Expected, index.Embedded, index.Complete,
            index.Filter.Status, index.RunId != current.RunId);
        var byKey = lexical.Items.Concat(semantic).DistinctBy(hit => hit.Key).ToDictionary(hit => hit.Key, StringComparer.Ordinal);
        var ranking = RelaisSearch.Fuse(lexical.Items.Select(hit => hit.Key).ToArray(), semantic.Select(hit => hit.Key).ToArray(), []);
        if (semantic.Count > 0) turn.Talk.Meaning.Tickets(semantic.Select(hit => hit.Key));
        turn.Trace("index", "Recherche dans " + index.Indexed.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"))
            + " titres indexés" + (index.Complete ? " · collecte complète pour le filtre choisi" : " · index partiel")
            + " : " + byKey.Count + " pistes. Les détails seront vérifiés dans GLPI.");
        return learned.Take(20).Concat(ranking.Where(byKey.ContainsKey).Select(key => byKey[key])).Concat(learned.Skip(20)).DistinctBy(hit => hit.Key).Take(60).ToList();
    }

    private static IReadOnlyList<RelaisAgentMove> RelaisIncidentSearches(RelaisIncidentIntent.Request request)
    {
        if (request.StatusCodes.Count == 0) return [new("search", Text: request.Text, StatusGroup: "closed"), new("search", Text: request.Text)];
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
        var settings = Settings.Copy();
        var found = new List<RelaisTicketMention>();
        var searches = RelaisIncidentSearches(request);
        // A report may exist only in the portal. Filter there first, preserving any explicit
        // status constraint. The table currently displayed is never the candidate pool.
        var terms = TicketLibraryResolutionService.RelaisQueryTerms(request.Text);
        var keys = terms.Select(term => term.Key).ToHashSet(StringComparer.Ordinal);
        var term = terms.OrderByDescending(t => t.Code).ThenByDescending(t => t.Subject)
            .Select(t => t.Text).FirstOrDefault(t => t.Length is >= 3 and <= 64);
        var direct = new Dictionary<string, RelaisLiveHit>(StringComparer.Ordinal);
        if (term is not null)
        {
            foreach (var search in searches)
            {
                if (RelaisTurnFacts.Exhausted) break;
                try
                {
                    var query = new RelaisLiveQuery(term, StatusCode: search.StatusCode, StatusGroup: search.StatusGroup);
                    trace("search", "Recherche d’incidents GLPI · " + DescribeRelaisQuery(query));
                    var page = await Browser.SearchRelaisCandidatesAsync(settings, query, ct);
                    BindRelaisScope(chat, page.Scope);
                    await ObserveRelaisPageAsync(chat, page, ct);
                    foreach (var hit in page.Rows) direct.TryAdd(hit.Id, hit);
                }
                catch (Exception error) when (error is not RelaisScopeChangedException && error is InvalidOperationException or InvalidDataException or TimeoutException)
                {
                    ct.ThrowIfCancellationRequested();
                    if (chat.Scope.Length > 0 && !await RelaisTurnHoldsAsync(chat, ct)) throw;
                    if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
                }
            }
        }
        // Verify reported symptoms from live details. A request for a remedy must go through
        // the normal solution checks, never be satisfied by a title alone.
        if (!request.AsksRemedy)
        {
            var top = direct.Values.OrderByDescending(h => TicketLibraryResolutionService.RelaisContentWords(h.Title).Count(keys.Contains))
                .Take(RelaisTurnFacts.Candidates).ToArray();
            foreach (var hit in await RankRelaisCandidatesAsync(talk, question, top, hit => hit.Title, ct))
            {
                if (found.Count >= (request.OneExample ? 1 : 5) || RelaisTurnFacts.Exhausted) break;
                try
                {
                    var detail = await ReadAndIndexRelaisAsync(chat, hit.Id, ct);
                    BindRelaisScope(chat, detail.Scope);
                    var observed = TicketLibraryResolutionService.RelaisContentWords(hit.Title + " " + detail.Problem);
                    if (keys.Count == 0 || !keys.IsSubsetOf(observed)) continue;
                    var record = new RelaisTicketMention("", new(hit.Id, detail.Url), hit.Title, null) { State = hit.Status };
                    var mention = record.WithPassages(keys, "", detail.Problem, "Description");
                    if (mention.Passages.Count == 0) mention = record.WithPassages(keys, "", hit.Title, "Titre du ticket");
                    if (mention.Passages.Count == 0) continue;
                    var source = CiteRelais(chat, RelaisTitle(hit.Id, hit.Title), mention.Passages[0].Texte, hit.Id, detail.Url);
                    found.Add(mention with { Key = source.Key });
                }
                catch (Exception error) when (error is not RelaisScopeChangedException && error is InvalidOperationException or InvalidDataException or TimeoutException)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!await RelaisTurnHoldsAsync(chat, ct)) throw;
                    if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
                }
            }
        }
        if (found.Count == 0 && !RelaisTurnFacts.Exhausted)
        {
            var local = await RelaisIncidentIntent.FindAsync(TicketLibrary, chat.Installation, request, question, ct, talk.Rank, RelaisAnswer.Meaning(talk), RelaisAnswer.Confirmation(talk), RelaisAnswer.Title(talk, question));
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
                        var detail = await ReadAndIndexRelaisAsync(chat, hit.Id, ct);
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
