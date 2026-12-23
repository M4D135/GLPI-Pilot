using System.IO;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    /// <summary>Title candidates only. Their texts never enter evidence until GLPI authorizes a live detail read.</summary>
    private async Task<IReadOnlyList<TicketSearchIndexHit>> RelaisIndexedTitlesAsync(RelaisTurn turn, string words, CancellationToken ct,
        (string Titles, string History)? checkedScopes = null, HashSet<string>? literalLeads = null)
    {
        if (turn.User || string.IsNullOrWhiteSpace(words)) return [];
        var learned = await FindObservedRelaisAsync(turn, words, ct);
        // The observed index includes follow-ups whose title need not mention
        // the search term. Preserve those IDs for ranking, never their contents.
        if (literalLeads is not null && TicketLibrarySearch.MatchTokens(words).Length == 1)
            literalLeads.UnionWith(learned.Select(h => h.Seed.Ticket.Id));
        if (learned.Count > 0) turn.Trace("index", "Pistes trouvées dans les fiches et titres des recherches précédentes.");
        // The observed index has its own confirmed live account/profile/entity
        // scope. A missing collection scope does not invalidate these ID leads.
        if (checkedScopes is { } known && known.Titles.Length == 0 && known.History.Length == 0) return learned;
        var source = TicketSearchIndexSourceKey();
        var current = await TicketLibrary.ReadSearchIndexStateAsync(source, ct).ConfigureAwait(false);
        var scopes = checkedScopes ?? await RelaisIndexScopesAsync(turn.Chat, Settings.Copy(), ct).ConfigureAwait(false);
        var scope = scopes.History;
        var index = scope.Length == 0 ? new TicketSearchIndexState()
            : await TicketLibrary.ReadSearchableIndexAsync(HistorySync.IndexKey(source, scope), scope, ct).ConfigureAwait(false);
        var automatic = index.Indexed > 0;
        if (!automatic)
        {
            if (scopes.Titles.Length == 0 || current.RunId.Length == 0 || current.Installation != turn.Chat.Installation) return learned;
            scope = scopes.Titles;
            index = await TicketLibrary.ReadSearchableIndexAsync(source, scope, ct).ConfigureAwait(false);
        }
        if (index.RunId.Length == 0 || index.Indexed == 0 || index.Scope != scope || index.Installation != turn.Chat.Installation)
        {
            turn.Trace("index", "Aucun index de titres utilisable pour cette session. Recherche directe dans GLPI.");
            return learned;
        }
        var lexical = await TicketLibrary.SearchTicketIndexAsync(index.RunId, scope, words, 40, ct: ct).ConfigureAwait(false);
        var semantic = turn.Vector is null || index.Embedded == 0 ? [] : (await TicketLibrary.SearchTicketIndexMeaningAsync(index.RunId, scope, turn.Vector, 40, ct).ConfigureAwait(false)).Items;
        RelaisTurnFacts.Current?.TitleInventory(index.Indexed, index.Expected, index.Embedded, index.Complete,
            index.Filter.Status, !automatic && index.RunId != current.RunId);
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

    // Keep every native criterion on each branch, including direct ID checks. GLPI has
    // no "in progress" group: assigned and planned must be queried independently.
    private static RelaisLiveQuery[] RelaisIncidentFilters(string original, RelaisIncidentIntent.Request? request = null)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        var head = Regex.Split(original, @"\s+(?:dont le (?:titre|sujet)|avec le titre|concernant|sur)\s+", options)[0];
        var progress = Regex.Match(head, @"\b(?:tickets?|incidents?|dossiers?)\s+(?:sont\s+)?en cours(?:\s+\(?(?<kind>attribu[ée]s?|planifi[ée]s?)\)?)?", options);
        var calendar = progress.Success ? head[..progress.Index] + "tickets actifs" + head[(progress.Index + progress.Length)..] : head;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var move = RelaisAgentProtocol.CalendarList(calendar, today) ?? RelaisAgentProtocol.StatusList(calendar)
            ?? RelaisAgentProtocol.RespectExplicitCriteria(new("search"), original);
        // A subject can stand between the status and the native group/date clause.
        // Reuse the calendar parser for that clause without imposing a status.
        if (move.Tool == "search" && move.Group.Length == 0 && move.DateFrom.Length == 0 &&
            Regex.Match(head, @"\b(?:tickets?|incidents?|dossiers?)\b.*?\s(?<scope>(?:du groupe|pour le groupe|hier|aujourd['’ ]hui|cette semaine|(?:la )?semaine derni[èe]re|ce mois|(?:le )?mois dernier|(?:les )?\d{1,3} derniers jours|(?:depuis le|le|du) \d{4}-\d{2}-\d{2})\b.*)$", options) is { Success: true } clauses
            && RelaisAgentProtocol.CalendarList("tickets actifs " + clauses.Groups["scope"].Value, today) is { } scoped)
        {
            if (scoped.Tool == "clarify") throw new InvalidDataException(scoped.Text);
            move = move with { DateFrom = scoped.DateFrom, DateTo = scoped.DateTo, Group = scoped.Group };
        }
        if (move.Tool == "clarify") throw new InvalidDataException(move.Text);
        var filter = new RelaisLiveQuery(StatusCode: move.StatusCode, StatusGroup: move.StatusGroup, DateFrom: move.DateFrom,
            DateTo: move.DateTo, Priority: move.Priority, Technician: move.Technician, Group: move.Group, Entity: move.Entity, Category: move.Category);
        if (progress.Success)
        {
            var kind = progress.Groups["kind"].Value;
            int[] codes = kind.Length == 0 ? [2, 3] : [kind.StartsWith("attribu", StringComparison.OrdinalIgnoreCase) ? 2 : 3];
            return codes.Select(code => filter with { StatusCode = code, StatusGroup = "" }).ToArray();
        }
        request ??= RelaisIncidentIntent.Query(original);
        if (move.StatusCode is not null || move.StatusGroup.Length > 0 || request is not { StatusCodes.Count: > 0 }) return [filter];
        return RelaisIncidentSearches(request).Select(part => filter with { StatusCode = part.StatusCode, StatusGroup = part.StatusGroup }).ToArray();
    }

    private static bool ActiveReport(string status) => LibraryCollectionScopePlanner.ParseStatusCode(status) is >= 1 and <= 4
        || DashboardService.Normalize(status) is "en cours" or "attribue" or "planifie" or "ouvert" or "actif";

    private static bool MatchesIncidentStatus(IEnumerable<RelaisLiveQuery> filters, string status)
    {
        var code = LibraryCollectionScopePlanner.ParseStatusCode(status);
        return filters.Any(filter => filter.StatusCode is { } exact ? code == exact : filter.StatusGroup switch
        {
            "active" => ActiveReport(status),
            "closed" => code is 5 or 6,
            "" => true,
            _ => false
        });
    }

    private static void RememberIncidentStatus(RelaisLiveHit hit, RelaisLiveQuery query, HashSet<string> active, HashSet<string> historical)
    {
        if (ActiveReport(hit.Status) || query.StatusGroup == "active" || query.StatusCode is >= 1 and <= 4)
        { active.Add(hit.Id); historical.Remove(hit.Id); }
        else if (LibraryCollectionScopePlanner.ParseStatusCode(hit.Status) is 5 or 6 || query.StatusGroup == "closed" || query.StatusCode is 5 or 6)
        { historical.Add(hit.Id); active.Remove(hit.Id); }
    }

    // An ID from a local index must satisfy every live criterion on one
    // complete filter branch. Nothing from the index supplies a native status.
    private async Task<(RelaisLiveHit Hit, RelaisLiveQuery Filter)?> CheckIncidentIdAsync(
        RelaisConversation chat, AppSettings settings, RelaisLiveQuery[] filters, string id, string? expectedUrl, CancellationToken ct)
    {
        foreach (var filter in filters)
        {
            if (RelaisTurnFacts.Exhausted) break;
            var page = await Browser.SearchRelaisLiveAsync(settings, filter with { TicketId = id }, null, ct);
            BindRelaisScope(chat, page.Scope);
            if (page.Total == 1 && page.Rows is [var exact] && exact.Id == id && (expectedUrl is null || exact.Url == expectedUrl))
                return (exact, filter);
        }
        return null;
    }

    // A cached symptom is a lead. The live result uses the current status, title and description of a ticket the session can still read.
    private async Task<object?> FindRelaisIncidentsAsync(RelaisConversation chat, RelaisTalk talk, RelaisIncidentIntent.Request request, string question,
        List<RelaisAgentStep> steps, Action<string, string> trace, CancellationToken ct)
    {
        if (chat.Audience == "user") return null;
        RelaisJournal.Settled(RelaisIncidentIntent.Incident, request.Text);
        var settings = Settings.Copy();
        var found = new List<RelaisTicketMention>();
        var searches = RelaisIncidentFilters(question, request);
        var both = searches is [{ StatusCode: null, StatusGroup: "" }];
        // A report may exist only in the portal. Filter there first, preserving any explicit
        // status constraint. The table currently displayed is never the candidate pool.
        var terms = TicketLibraryResolutionService.RelaisQueryTerms(request.Text);
        var keys = terms.Select(term => term.Key).ToHashSet(StringComparer.Ordinal);
        // The extracted topic may omit the word introducing an error. Read
        // its qualifier from the original question, as for a solution search.
        var focus = new RelaisTitleFocus(request.Text, [], new RelaisRemedyFit(question));
        var subject = terms.OrderByDescending(t => t.Code).ThenByDescending(t => t.Subject)
            .Select(t => t.Text).FirstOrDefault(t => t.Length is >= 3 and <= 64);
        var term = focus.Diagnostic.Length > 0 ? focus.Diagnostic : subject;
        var direct = new Dictionary<string, RelaisLiveHit>(StringComparer.Ordinal);
        var described = new HashSet<string>(StringComparer.Ordinal);
        var historical = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        var content = new List<string>();
        var consultHistory = Observation is not null && !RelaisDocumentsOnly(DashboardService.Normalize(question));
        if (consultHistory && request.AsksRemedy)
        {
            // A request for a fix belongs to the solution pipeline, with the
            // same incident, source, status and evidence checks as a chat turn.
            var turn = new RelaisTurn(chat, talk with { Quotes = true, Sheets = [] }, question, question, false, steps, trace, label => trace("stage", label))
            {
                Reading = new(RelaisReading.Question, request.Text, question),
                Vector = await RelaisAnswer.VectorAsync(talk, question, ct)
            };
            var pieces = await SearchRelaisPiecesAsync(turn, ct, liveFirst: true);
            if (pieces.Any(p => p.Source.VerifiedSolution) &&
                await WriteRelaisAsync(turn, pieces, advise: false, ct, searched: true) is { } remedy) return remedy;
        }
        bool Useful(RelaisLiveHit hit) => keys.Count > 0 && keys.IsSubsetOf(TicketLibraryResolutionService.RelaisContentWords(hit.Title));
        async Task<bool> ReadPageAsync(RelaisLiveQuery query)
        {
            if (RelaisTurnFacts.Exhausted) return false;
            try
            {
                trace("search", "Recherche d’incidents GLPI · " + DescribeRelaisQuery(query));
                var page = await RelaisCandidatePageAsync(chat, settings, query, null, ct);
                foreach (var hit in page.Rows)
                {
                    direct[hit.Id] = hit;
                    if (query.Description) described.Add(hit.Id);
                    RememberIncidentStatus(hit, query, active, historical);
                }
                return page.NextCursor.Length > 0 || page.Total > page.Rows.Count;
            }
            catch (Exception error) when (error is not RelaisScopeChangedException && error is InvalidOperationException or InvalidDataException or TimeoutException)
            {
                ct.ThrowIfCancellationRequested();
                if (chat.Scope.Length > 0 && !await RelaisTurnHoldsAsync(chat, ct)) throw;
                if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
                return false;
            }
        }
        if (term is not null && !request.AsksRemedy)
        {
            foreach (var search in searches)
            {
                var query = search with { Text = term };
                if (await ReadPageAsync(query) && both)
                {
                    if (!historical.Any(id => Useful(direct[id]))) await ReadPageAsync(query with { StatusGroup = "closed" });
                    if (!active.Any(id => Useful(direct[id]))) await ReadPageAsync(query with { StatusGroup = "active" });
                }
            }
            if (focus.Diagnostic.Length > 0 || !direct.Values.Any(Useful))
                foreach (var search in searches)
                {
                    var query = search with { Text = term, Description = true };
                    if (!await ReadPageAsync(query) || !both) continue;
                    if (!historical.Overlaps(described)) await ReadPageAsync(query with { StatusGroup = "closed" });
                    if (!active.Overlaps(described)) await ReadPageAsync(query with { StatusGroup = "active" });
                }
            // A symptom in a follow-up is not searchable by GLPI's description
            // criterion. Keep a product fallback when neither field matched.
            if (direct.Count == 0 && subject is not null && subject != term)
                foreach (var search in searches) await ReadPageAsync(search with { Text = subject });
        }
        // Verify reported symptoms from live details. A request for a remedy must go through
        // the normal solution checks, never be satisfied by a title alone.
        if (!request.AsksRemedy)
        {
            // Ask GLPI first. A missing passage index or an unavailable BGE
            // engine must not delay the first native results.
            if (consultHistory && !RelaisTurnFacts.Exhausted && Observation is { StorageFailed: false })
            {
                var scopes = await RelaisIndexScopesAsync(chat, settings, ct);
                var ids = await RelaisContentIdsAsync(chat, talk, scopes.History, question, null,
                    focus.HistoryTerms, focus.Diagnostic, HistoryStatusMask(searches), talk.Vectors is not null && talk.Meaning.View.State != "fallback", ct);
                content.AddRange(ids.Where(id => !chat.CompletedReads.Contains(id)));
            }
            // Keep space for a hit whose only match is in a description or
            // follow-up, even if its generic title ranked outside the first page.
            foreach (var id in content.Where(id => !direct.ContainsKey(id)).Take(RelaisThresholds.Tickets))
            {
                try
                {
                    if (await CheckIncidentIdAsync(chat, settings, searches, id,
                        chat.Installation + "/front/ticket.form.php?id=" + id, ct) is not { } exact) continue;
                    direct[id] = exact.Hit;
                    RememberIncidentStatus(exact.Hit, exact.Filter, active, historical);
                }
                catch (Exception error) when (error is not RelaisScopeChangedException && error is InvalidOperationException or InvalidDataException or TimeoutException)
                {
                    ct.ThrowIfCancellationRequested();
                    if (chat.Scope.Length > 0 && !await RelaisTurnHoldsAsync(chat, ct)) throw;
                    if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
                }
            }
            bool Targeted(RelaisLiveHit hit) => focus.Diagnostic.Length > 0 &&
                (focus.NamesDiagnostic(hit.Title) || described.Contains(hit.Id));
            var top = direct.Values.OrderByDescending(Useful).ThenByDescending(Targeted).ThenByDescending(h => described.Contains(h.Id))
                .ThenByDescending(h => TicketLibraryResolutionService.RelaisContentWords(h.Title).Count(keys.Contains)).ToArray();
            var candidates = top.Take(1).Concat(top.Where(h => historical.Contains(h.Id)).Take(1)).Concat(top.Where(h => active.Contains(h.Id)).Take(1))
                .Concat(content.Where(direct.ContainsKey).Take(2).Select(id => direct[id]))
                .Concat(top.Where(h => described.Contains(h.Id)).Take(1)).Concat(top).DistinctBy(h => h.Id).Take(RelaisTurnFacts.Candidates).ToArray();
            var ranked = await RankRelaisCandidatesAsync(talk, question, candidates, hit => hit.Title, ct);
            var ordered = both && !request.OneExample ? ranked.Where(h => historical.Contains(h.Id)).Take(1)
                .Concat(ranked.Where(h => active.Contains(h.Id)).Take(1)).Concat(ranked).DistinctBy(h => h.Id) : ranked;
            if (focus.Diagnostic.Length > 0)
                ordered = ordered.OrderByDescending(Useful).ThenByDescending(Targeted);
            foreach (var hit in ordered)
            {
                if (found.Count >= (request.OneExample ? 1 : 5) || RelaisTurnFacts.Exhausted) break;
                try
                {
                    var detail = await ReadAndIndexRelaisAsync(chat, hit.Id, ct);
                    BindRelaisScope(chat, detail.Scope);
                    if (detail.Id != hit.Id || detail.Url != hit.Url) continue;
                    if (detail.Hit is { } current && (current.Id != hit.Id || current.Url != hit.Url ||
                        !MatchesIncidentStatus(searches, current.Status))) continue;
                    if (content.Contains(hit.Id) && detail.Hit is null) continue;
                    if (keys.Count == 0) continue;
                    var title = RelaisConfirmedTitle(detail, hit.Title);
                    var observed = TicketLibraryResolutionService.RelaisContentWords(title + " " + detail.Problem);
                    var record = new RelaisTicketMention("", new(hit.Id, detail.Url), title, null) { State = detail.Hit?.Status ?? hit.Status };
                    RelaisTicketMention mention;
                    if (keys.IsSubsetOf(observed))
                    {
                        mention = record.WithPassages(keys, "", detail.Problem, "Description");
                        if (mention.Passages.Count == 0) mention = record.WithPassages(keys, "", title, "Titre du ticket");
                    }
                    else
                    {
                        // The product can be in the title and the error in one
                        // public follow-up. Never piece together several events.
                        var missing = keys.Except(observed).ToHashSet(StringComparer.Ordinal);
                        var block = detail.Evidence.FirstOrDefault(e => e.Event is "Suivi" or "Tâche" && e.Visibility is not ("Privée" or "Ambiguë") &&
                            !e.AdministrativeClosure && (e.PublicHistory ? missing : keys)
                                .IsSubsetOf(TicketLibraryResolutionService.RelaisContentWords(e.Body)));
                        if (block is null) continue;
                        mention = record.WithPassages(missing, "", block.Body, block.Event);
                    }
                    if (mention.Passages.Count == 0) continue;
                    var source = CiteRelais(chat, RelaisTitle(hit.Id, title), mention.Passages[0].Texte, hit.Id, detail.Url);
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
            var intent = new RelaisIncidentFocus(question, request.AsksRemedy);
            var local = await RelaisIncidentIntent.FindAsync(TicketLibrary, chat.Installation, request, question, ct, talk.Rank, RelaisAnswer.Meaning(talk), RelaisAnswer.Confirmation(talk), RelaisAnswer.Title(talk, question));
            foreach (var candidate in local.Similar)
            {
                try
                {
                    foreach (var search in searches)
                    {
                        var page = await Browser.SearchRelaisLiveAsync(settings, search with { TicketId = candidate.Ticket.Id }, null, ct);
                        BindRelaisScope(chat, page.Scope);
                        var hit = page.Rows.FirstOrDefault(row => row.Id == candidate.Ticket.Id);
                        if (hit is null || hit.Url != candidate.Ticket.Url) continue;
                        var detail = await ReadAndIndexRelaisAsync(chat, hit.Id, ct);
                        BindRelaisScope(chat, detail.Scope);
                        if (detail.Id != hit.Id || detail.Url != hit.Url || intent.Unrelated(hit.Title, detail)) continue;
                        var unresolved = ActiveReport(hit.Status) || search.StatusGroup == "active" || search.StatusCode is >= 1 and <= 4
                            || detail.Hit is { } current && ActiveReport(current.Status);
                        string? Held(RelaisMentionPassage part)
                        {
                            if (part.Section is not (RelaisIncidentIntent.SolutionSection or "Suivi" or "Tâche"))
                                return TicketLibraryRelaisAssistant.ResolveQuote(part.Section == "Titre du ticket" ? hit.Title : detail.Problem, part.Texte);
                            if (unresolved) return null;
                            // Never validate a passage by joining two distinct events or by changing its origin.
                            return detail.Evidence.Where(e => e.VerifiedRemedy && e.Reserve.Length == 0 && intent.Applicable(hit.Title, detail, e) &&
                                    (part.Section == RelaisIncidentIntent.SolutionSection ? e.IsSolution && (chat.Audience != "user" || e.PublicSolution)
                                        : chat.Audience != "user" && e.HistoryResolution && e.Event == part.Section))
                                .Select(e => TicketLibraryRelaisAssistant.ResolveQuote(e.Text, part.Texte)).FirstOrDefault(text => text is not null);
                        }
                        var passages = candidate.Passages.Select(part => part with
                        {
                            Texte = Held(part) ?? ""
                        }).Where(part => part.Texte.Length > 0).ToList();
                        if (passages.Count > 0)
                        {
                            var source = CiteRelais(chat, RelaisTitle(hit.Id, hit.Title), passages[0].Texte, hit.Id, detail.Url);
                            found.Add(new(source.Key, new(hit.Id, detail.Url), hit.Title, null) { State = hit.Status, Passages = passages });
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
