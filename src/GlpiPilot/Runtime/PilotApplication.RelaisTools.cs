using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private static void BindRelaisScope(RelaisConversation chat,string scope)
    {
        if (scope.Length == 0 || chat.Scope.Length > 0 && scope != chat.Scope)
            throw new RelaisScopeChangedException("Les droits ou les entités de la session GLPI ont changé. Recommencez la conversation.");
        chat.Scope = scope;
    }

    private static RelaisAgentCitation CiteRelais(RelaisConversation chat,string label,string text,string ticketId = "",string url = "",bool verifiedSolution = false,
        RelaisLiveDetail? detail = null, RelaisLiveEvidence? block = null, RelaisLiveHit? listed = null)
    {
        var item = new RelaisAgentCitation("S" + (++chat.Sequence).ToString(CultureInfo.InvariantCulture), ClipRelais(label,200), ClipRelais(text,1400),ticketId,url,verifiedSolution);
        if (detail is not null && chat.Audience != "user" && ticketId == detail.Id && url == detail.Url)
        {
            block ??= detail.Evidence.FirstOrDefault(e => e.Text == text && (!verifiedSolution || e.VerifiedRemedy))
                ?? detail.Evidence.FirstOrDefault(e => e.VerifiedRemedy && text.Length > 0 && e.Text.Contains(text, StringComparison.Ordinal));
            var reserve = block is { Reserve.Length: > 0 } ? block.Reserve : detail.Reserve;
            var attempts = detail.Evidence.Where(e => IsSubstantiveExchange(e))
                .Select(e => e.Body).Distinct().Take(6).ToList();
            var anchor = block is { Body.Length: > 0 } ? block.Body : block?.Text ?? "";
            item = item with
            {
                AdministrativeClosure = block?.AdministrativeClosure == true,
                VerifiedSolution = verifiedSolution && reserve.Length == 0 && block is { VerifiedRemedy: true, AdministrativeClosure: false }
                    && (detail.Hit is null || !ActiveReport(detail.Hit.Status)),
                Context = new(ClipRelais(detail.Problem, 800), detail.Location, detail.Equipment, detail.Environment,
                    block?.Date ?? "", block?.Author ?? "", block?.Event ?? "", reserve, block?.Visibility is "Privée" or "Ambiguë" ||
                    block is null && detail.Evidence.Any(e => e.Visibility is "Privée" or "Ambiguë"), attempts)
                    { Anchor = anchor, Confirmation = block?.Confirmation }
            };
        }
        if (listed is not null && chat.Audience != "user")
            item = item with { Context = new("", listed.Location, listed.Equipment, "", listed.Created, "", "Liste", "", false, [])
                { Query = chat.Query } };
        chat.Citations.Add(item); return item;
    }

    private static bool IsSubstantiveExchange(RelaisLiveEvidence e) =>
        e.SessionHistory
        && !e.AdministrativeClosure
        && e.Body.Length >= 25
        && !e.Body.Equals("Suivi du technicien.", StringComparison.OrdinalIgnoreCase)
        && !RelaisAdministrativeClosure.Only(e.Body);

    // Chronological, non-private ticket exchanges (follow-ups & tasks) for reasoning and display,
    // without author PII and never promoted to verified solutions.
    private static IReadOnlyList<string> RelaisTicketExchanges(RelaisLiveDetail detail, int maxEntries = 8)
    {
        var items = detail.Evidence.Where(IsSubstantiveExchange)
            .OrderBy(e => TicketReadingService.TryDate(e.Date, out var dt) ? dt : DateTime.MaxValue)
            .Select(e => (e.Event, e.Date, Body: e.Body.Trim()))
            .DistinctBy(e => e.Body, StringComparer.Ordinal)
            .ToList();
        if (items.Count == 0) return [];
        if (items.Count > maxEntries) items = items[^maxEntries..];
        return items.Select(e => "[" + (e.Date.Length > 0 ? e.Event + " · " + e.Date : e.Event) + "] " + e.Body).ToList();
    }

    // Returns what the planner may learn from the move: counts and read tickets, never the GLPI texts.
    private async Task<RelaisAgentObservation> ExecuteRelaisMoveAsync(RelaisConversation chat,RelaisAgentMove plan,string question,Action<string,string> trace,CancellationToken ct)
    {
        var settings = Settings.Copy();
        // What was kept concerns the question as it was typed, whatever the words of each search: it is found once, before the first one.
        var recall = await RelaisSettledAsync(chat,question,ct);
        bool Left(string ticket,string url) => RelaisRecall.Leaves(recall,RelaisTicketKey(ticket,url));
        var read = new List<string>(); var sections = 0;
        var subject = chat.ResumeIncident.Length > 0 ? chat.ResumeIncident :
            chat.Audience != "user" && RelaisIncidentSubject(question, chat.Thread).Length > 0 ? question : "";
        async Task Read(string ticket) { sections += await ReadAgentTicketAsync(chat,ticket,settings,trace,ct,subject); read.Add(ticket); }
        RelaisAgentObservation Seen(int results,int total = 0) => new(plan.Tool,results,total,string.Join(",",read.Take(6)),sections);
        switch (plan.Tool)
        {
            case "search":
            case "next" when chat.Module.Length == 0:
                var next = plan.Tool == "next";
                if (next && (chat.Query is null || string.IsNullOrEmpty(chat.Page?.NextCursor)))
                {
                    CiteRelais(chat,"Pagination","Aucune page suivante disponible pour cette recherche."); return Seen(0);
                }
                var query = next ? chat.Query! : new RelaisLiveQuery(plan.Text,plan.StatusCode,plan.TicketId,plan.DateFrom,plan.DateTo,
                    plan.Priority,plan.Technician,plan.Group,plan.Entity,plan.Category,plan.StatusGroup);
                var criteria = DescribeRelaisQuery(query);
                trace("search",(next ? "Page suivante" : "Recherche GLPI") + " · " + criteria);
                var page = await Browser.SearchRelaisLiveAsync(settings,query,next ? chat.Page!.NextCursor : null,ct);
                BindRelaisScope(chat,page.Scope);
                await ObserveRelaisPageAsync(chat, page, ct);
                chat.Query = query; chat.Page = page; chat.Module = ""; chat.ObjectNext = -1;
                if (chat.Audience != "user")
                {
                    chat.ResumeScope = page.Scope;
                    chat.ResumePage = page.NextCursor.Length > 0 ? (query, page) : null;
                    if (!next || chat.ResumeUntil == default) chat.ResumeUntil = DateTimeOffset.UtcNow.AddMinutes(10);
                    chat.PagesRead++;
                    chat.PendingReads.Clear();
                    chat.PendingReads.AddRange(page.Rows.Where(row => !Left(row.Id,row.Url) && !chat.CompletedReads.Contains(row.Id))
                        .Take(plan.ReadTop).Select(row => row.Id));
                }
                chat.SelectedTicket = page.Total == 1 && page.Rows.Count == 1 ? page.Rows[0].Id : "";
                var movement = page.PreviousTotal is int previous && (previous != page.Total || page.AlreadyShown > 0)
                    ? $" Liste modifiée à {page.ObservedAt.ToLocalTime():HH:mm:ss} · précédent total {previous}, {page.AlreadyShown} doublon(s) masqué(s). Des positions ont pu changer." : "";
                var summary = CiteRelais(chat,"Recherche GLPI · " + criteria,
                    $"{page.Total} tickets correspondent. {page.Rows.Count} tickets lus à partir de la position {page.Start + 1}." + movement,url:page.SourceUrl);
                chat.Searches[summary.Key] = query;
                foreach (var hit in page.Rows.Where(row => !Left(row.Id,row.Url)))
                    CiteRelais(chat,"Ticket #" + hit.Id, hit.Title + (string.IsNullOrEmpty(hit.Status) ? "" : " · " + hit.Status),hit.Id,hit.Url,listed:hit);
                foreach (var hit in page.Rows.Where(row => !Left(row.Id,row.Url)).Take(plan.ReadTop)) await Read(hit.Id);
                if (plan.WithSolutions) await ReadRelaisSolutionsAsync(chat,plan.Text.Length > 0 ? plan.Text : question,trace,ct);
                return Seen(page.Rows.Count,page.Total);
            case "read":
                var id = plan.TicketId.Length > 0 ? plan.TicketId : chat.SelectedTicket;
                if (!Regex.IsMatch(id,@"\A[1-9][0-9]{0,19}\z") || !(chat.SelectedTicket == id || chat.Page?.Rows.Any(row => row.Id == id) == true
                    || Regex.IsMatch(question,@"(?<![0-9])" + Regex.Escape(id) + @"(?![0-9])")))
                    throw new InvalidOperationException("Précisez le numéro du ticket à lire ou sélectionnez une fiche trouvée.");
                // A ticket the question names is read, whatever was said of it.
                if (chat.Page?.Rows.FirstOrDefault(row => row.Id == id) is { } listed && Left(id,listed.Url) && !Regex.IsMatch(question,@"(?<![0-9])" + Regex.Escape(id) + @"(?![0-9])")) return Seen(0);
                await Read(id);
                chat.SelectedTicket = id;
                if (plan.WithSolutions) await ReadRelaisSolutionsAsync(chat,plan.Text.Length > 0 ? plan.Text : question,trace,ct);
                return Seen(1,1);
            case "solutions":
                var searchTerms = plan.Text.Length > 0 ? plan.Text : question;
                var nativeTerms = SupportSearchText(TicketLibraryResolutionService.RelaisTerms(searchTerms));
                if (chat.Audience == "user")
                {
                    trace("solutions","Recherche dans la FAQ publiée de votre portail GLPI");
                    var articles = await Browser.SearchPublicFaqAsync(settings,nativeTerms,ct);
                    if (articles.Count == 0 && recall?.Rewordings(searchTerms) is { Count: > 0 } others)
                    {
                        nativeTerms = SupportSearchText(TicketLibraryResolutionService.RelaisTerms(others[0]));
                        articles = await Browser.SearchPublicFaqAsync(settings,nativeTerms,ct);
                    }
                    articles = articles.Where(article => !RelaisRecall.Leaves(recall,article.Url)).ToList();
                    foreach (var article in articles)
                        RelaisFaqPiece(chat, article, nativeTerms);
                    if (articles.Count > 0) return Seen(articles.Count);
                }
                var matched = await ReadRelaisSolutionsAsync(chat,searchTerms,trace,ct);
                if (chat.Audience == "user") return Seen(matched);
                if (matched == 0)
                {
                    // A first installation can have an empty library. The joined terms would
                    // be one contiguous title substring: run at most two single-word title
                    // searches, then read the two titles sharing the most question words.
                    var words = DistinctiveSupportTerms(TicketLibraryResolutionService.RelaisTerms(RelaisRecall.Words(recall,searchTerms)));
                    foreach (var word in words.Take(2))
                    {
                        await ExecuteRelaisMoveAsync(chat,new("search",Text:word,StatusGroup:"closed"),question,trace,ct);
                        if (chat.Page is not { Rows.Count: > 0 } found) continue;
                        foreach (var hit in found.Rows.Where(row => !Left(row.Id,row.Url)).OrderByDescending(row => words.Count(w => DashboardService.Normalize(row.Title).Contains(w,StringComparison.Ordinal))).Take(2))
                            await Read(hit.Id);
                        break;
                    }
                }
                return Seen(matched);
            case "modules":
                trace("modules","Lecture du menu GLPI");
                var modules = await Browser.DiscoverObjectModulesAsync(settings,ct);
                CiteRelais(chat,"Modules visibles", modules.Length > 0 ? string.Join(", ",modules.Select(m => m.Key + " (" + m.Label + ")")) : "Aucun module reconnu dans le menu GLPI.");
                chat.SelectedTicket = "";
                return Seen(modules.Length);
            case "objects":
            case "next":
                var (matches,objects) = await ReadAgentObjectsAsync(chat,plan,trace,ct);
                return Seen(matches,objects);
            default: throw new InvalidDataException("Action de lecture inconnue.");
        }
    }

    private RelaisTalk RelaisAgentTalk() => new() { Vectors = RelaisMeaningVectors, Meaning = RelaisMeaningForTurn ?? new(), Rank = RelaisRankerOf(true), Recall = _relaisRecall.Value };
    private async Task<RelaisRecall?> RelaisSettledAsync(RelaisConversation chat,string question,CancellationToken ct)
    {
        if (_relaisRecall.Value is { } recall) await RelaisRecall.SettleAsync(RelaisAgentTalk(),chat.Installation,chat.Audience == "user",question,ct);
        return _relaisRecall.Value;
    }

    // Returns the number of cited sections.
    private async Task<int> ReadAgentTicketAsync(RelaisConversation chat,string id,AppSettings settings,Action<string,string> trace,CancellationToken ct,string incident)
    {
        trace("read","Lecture de la fiche GLPI #" + id);
        var detail = await ReadAndIndexRelaisAsync(chat,id,ct);
        BindRelaisScope(chat,detail.Scope);
        chat.PendingReads.Remove(id); chat.CompletedReads.Add(id);
        var cited = 0;
        var intent = incident.Length > 0 ? new RelaisIncidentFocus(incident, true) : null;
        var title = RelaisConfirmedTitle(detail, "");
        foreach (var evidence in detail.Evidence.Where(e => (chat.Audience != "user" || e.PublicSolution) && (e.Event != "Solution" || e.IsSolution || e.AdministrativeClosure) && !e.Visibility.Equals("Ambiguë", StringComparison.OrdinalIgnoreCase)).OrderByDescending(e => e.VerifiedRemedy).Take(12))
        {
            if (intent is not null && (evidence.AdministrativeClosure ||
                evidence.VerifiedRemedy && (intent.Unrelated(title, detail) || !intent.Applicable(title, detail, evidence)))) continue;
            CiteRelais(chat,"Ticket #" + detail.Id + " · " + evidence.Label,
            evidence.Body.Length > 0 ? evidence.Body : evidence.Text,detail.Id,detail.Url,evidence.VerifiedRemedy && !RelaisAdministrativeClosure.Only(evidence.Text), detail, evidence); cited++; }
        if (chat.Audience != "user" && detail.Reserve.Length > 0)
        {
            CiteRelais(chat, "Ticket #" + detail.Id + " · Réserve", detail.Reserve + ". Résultat non confirmé.", detail.Id, detail.Url, detail: detail);
            cited++;
        }
        if (detail.Evidence.Count == 0) CiteRelais(chat,"Ticket #" + detail.Id,"Fiche accessible, sans texte lisible.",detail.Id,detail.Url);
        return cited;
    }

    private async Task<int> ReadRelaisSolutionsAsync(RelaisConversation chat,string terms,Action<string,string> trace,CancellationToken ct)
    {
        trace("solutions","Recherche de solutions confirmées dans la bibliothèque");
        // The agent cannot answer a clarification card: ask for every solution.
        var local = await TicketLibraryRelaisAssistant.AskAsync(TicketLibrary,chat.Installation,ClipRelais(terms,600),"",ct,publicOnly:chat.Audience == "user",broad:true,
            talk:RelaisAgentTalk());
        // One ticket per documented solution, three at most: each attempt costs two live reads.
        var retained = await TicketLibraryRelaisAssistant.CorroborateAsync(local.Sources.Where(source => !RelaisRecall.Leaves(_relaisRecall.Value,source.Key)).ToList(),async source =>
        {
            if (await CorroborateRelaisAsync(chat,source,ct) is not { } seen) return false;
            if (chat.Audience == "user") RelaisTicketPiece(chat, seen.Detail, seen.Title, seen.Excerpt, "Cache et GLPI · solution #" + seen.Detail.Id);
            else CiteRelais(chat,"Cache et GLPI · solution #" + seen.Detail.Id,seen.Excerpt,seen.Detail.Id,seen.Detail.Url,true,seen.Detail);
            return true;
        });
        if (retained == 0) CiteRelais(chat,"Recherche de solutions",local.Mode == "undocumented" ? local.Message
            : "Aucune solution du cache n’a pu être corroborée dans les fiches GLPI actuelles.");
        return retained;
    }

    // A kept solution as GLPI shows it now, or null. The archive can outlive a permission: in a live conversation a cached body is
    // cited only if the current GLPI identity can still read this ticket.
    private async Task<(RelaisLiveDetail Detail,string Title,string Excerpt)?> CorroborateRelaisAsync(RelaisConversation chat,RelaisSolutionSource source,CancellationToken ct)
    {
        var check = await Browser.SearchRelaisLiveAsync(Settings.Copy(),new(TicketId:source.Ticket.Id),null,ct);
        BindRelaisScope(chat,check.Scope);
        if (check.Rows.Count != 1 || check.Rows[0].Url != source.Ticket.Url || ActiveReport(check.Rows[0].Status)) return null;
        RelaisLiveDetail visible;
        try { visible = await ReadAndIndexRelaisAsync(chat,source.Ticket.Id,ct); }
        catch (InvalidOperationException)
        {
            await Browser.VerifyRelaisScopeAsync(Settings.Copy(),chat.Scope,ct);
            return null;
        }
        BindRelaisScope(chat,visible.Scope);
        if (visible.Hit is { } hit && ActiveReport(hit.Status)) return null;
        // Ticket visibility alone does not establish visibility of a formerly
        // readable follow-up or solution. Return only contiguous, visible text.
        var excerpt = TicketLibraryRelaisAssistant.CorroboratedExcerpt(source.Excerpt,
            visible.Evidence.Where(e => e.VerifiedRemedy && (chat.Audience != "user" || e.PublicSolution)).Select(e => e.Text).ToArray());
        return visible.Url != source.Ticket.Url || excerpt.Length == 0 || RelaisAdministrativeClosure.Only(excerpt) ? null : (visible,check.Rows[0].Title,excerpt);
    }

    // Returns the matching rows of the examined page and the module total.
    private async Task<(int Matches,int Total)> ReadAgentObjectsAsync(RelaisConversation chat,RelaisAgentMove plan,Action<string,string> trace,CancellationToken ct)
    {
        var next = plan.Tool == "next";
        var module = next ? chat.Module : plan.Module;
        if (next && chat.ObjectNext < 0) { CiteRelais(chat,"Pagination","Aucune autre page d’objets disponible."); return (0,0); }
        var filter = next ? chat.ObjectFilter : plan.Text;
        var start = next ? chat.ObjectNext : 0;
        trace("objects","Lecture du module GLPI · " + module);
        var page = await Browser.ReadRelaisObjectsAsync(Settings.Copy(),module,start,ct);
        if (next && (page.Total != chat.ObjectTotal || page.Scope != chat.ObjectScope))
            throw new RelaisScopeChangedException("Le module ou son périmètre a changé. Relancez la recherche.");
        chat.Module = module; chat.ObjectFilter = filter; chat.ObjectScope = page.Scope; chat.ObjectTotal = page.Total;
        chat.ObjectNext = page.Start + page.Rows.Length < page.Total ? page.Start + page.Rows.Length : -1;
        chat.Page = null; chat.Query = null; chat.SelectedTicket = "";
        var rows = page.Rows.Where(row => filter.Length == 0 || row.Title.Contains(filter,StringComparison.CurrentCultureIgnoreCase)
            || row.Cells.Any(c => c.Contains(filter,StringComparison.CurrentCultureIgnoreCase))).ToArray();
        var summary = CiteRelais(chat,"Module GLPI · " + module,$"{page.Total} objets dans la liste native. {page.Rows.Length} lignes examinées sur cette page, {rows.Length} correspondances. {Math.Min(rows.Length,25)} fiches citées.");
        chat.Objects[summary.Key] = (module,"");
        foreach (var row in rows.Take(25))
        {
            var fields = string.Join(" · ",page.Headers.Zip(row.Cells,(header,cell) => header + " = " + ClipRelais(cell,150)).Take(10));
            var item = CiteRelais(chat,module + " #" + row.Id + " · " + row.Title,fields);
            chat.Objects[item.Key] = (module,row.Id);
        }
        return (rows.Length,page.Total);
    }

    private static string DescribeRelaisQuery(RelaisLiveQuery q)
    {
        var filters = new List<string>();
        void Add(string name,string? value) { if (!string.IsNullOrWhiteSpace(value)) filters.Add(name + " " + value); }
        Add(q.Description ? "description" : "titre",q.Text); Add("ticket",q.TicketId); Add("statut",q.StatusCode switch { 1 => "nouveau", 2 => "attribué", 3 => "planifié", 4 => "en attente", 5 => "résolu", 6 => "clos", _ => "" }); Add("statuts",q.StatusGroup switch { "closed" => "résolus et clos", "active" => "actifs", _ => "" });
        if (q.StatusCode is null && q.StatusGroup.Length == 0 && q.TicketId.Length == 0) filters.Add("tous statuts");
        Add("du",q.DateFrom); Add("au",q.DateTo); Add("priorité",q.Priority?.ToString()); Add("technicien",q.Technician);
        Add("site", q.Location); Add("matériel", q.Equipment); Add("groupe",q.Group); Add("entité",q.Entity); Add("catégorie",q.Category);
        return filters.Count > 0 ? string.Join(", ",filters) : "tous les tickets accessibles";
    }
}
