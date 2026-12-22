using System.IO;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Assistant;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

/// <summary>Which way answers a question: OpenCode, as versions 5.8 and 5.9 do, the resident engine alone, or the assistant of version 6.</summary>
internal enum AnswerWay { OpenCode, Engine, Assistant }

// The door of the assistant of version 6. It gives the assistant what this computer has, and what the person who asks may see.
public sealed partial class PilotApplication
{
    private readonly AsyncLocal<AnswerWay?> _turnWay = new();
    private AnswerWay _way;
    /// <summary>The way of the question in progress, else the one that this application follows.</summary>
    internal AnswerWay Way { get => _turnWay.Value ?? _way; set => _way = value; }

    /// <summary>What a person may write in one message: a whole mail pasted from a requester fits.</summary>
    private const int LongestMessage = 4000;

    private void RegisterAssistant() => Register("assistant.ask", AskAssistantAsync);

    /// <summary>The one question of the page. What solved cases do not answer is given back at once: the page has a way of its own for a ticket
    /// named, a list, a count or a change in GLPI. Nothing was searched then, and no engine was started.</summary>
    private async Task<object?> AskAssistantAsync(JsonElement args, CancellationToken ct)
    {
        if (SessionLocked) throw new InvalidOperationException("Déverrouillez le poste pour utiliser l’assistant.");
        var question = Text(args, "question", LongestMessage).Trim();
        if (question.Length == 0) throw new InvalidDataException("Saisissez une demande.");
        if (!AssistantServes(args, question)) return new { route = "glpi" };
        var asked = JsonSerializer.SerializeToNode(args)!.AsObject();
        if (Text(args, "installation", 3000).Length == 0) asked["installation"] = await AssistantInstallationAsync(ct).ConfigureAwait(false);
        asked["useModel"] = Flag(args, "useModel", true);
        // A technician who asks as a requester reads what a requester would: nothing of what the service keeps for itself.
        if (!RelaisPublic && Text(args, "mode", 16) == Access.RequesterMode) asked["memory"] = false;
        // The enclosing calls read the way too: each question keeps its own, whatever runs beside it.
        _turnWay.Value = AnswerWay.Assistant;
        return await AskWithChatPolicyAsync(JsonSerializer.SerializeToElement(asked), live: false, async (kept, token) => await AskRelaisLibraryAsync(kept, token).ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    /// <summary>The GLPI that is open, else the only one that this computer kept tickets of.</summary>
    private async Task<string> AssistantInstallationAsync(CancellationToken ct) =>
        RelaisOnline ? ObjectIdentity.Installation(Settings.PortalUrl) : (await RelaisInstallationsAsync(ct).ConfigureAwait(false)) is [var only] ? only : "";

    /// <summary>A problem to solve, a way to do something, an error to explain. The rest is read by its form, without any engine.</summary>
    internal static bool AssistantAnswers(string question)
    {
        if (NewTicketRequest.IsMatch(question) || RelaisMessage.NamesTicket(question) || RelaisConversationEvidence.Requested(question)) return false;
        var plain = DashboardService.Normalize(question).Trim(' ', '.', '?', '!');
        if (plain is "suite" or "la suite" or "suivant" or "page suivante" or "continuer" or "reprendre la recherche" or "continuer la recherche" or "modules" or "liste des modules") return false;
        return !RelaisDocumentsOnly(plain) && !AskedOfGlpi.IsMatch(plain) && !RelaisAgentProtocol.NamesStatus(question)
            && SplitRelaisRequest(question).Action.Length == 0 && !Orders(ParseRelaisCommand(question).Kind, plain)
            && RelaisAgentProtocol.CalendarList(question, DateOnly.FromDateTime(DateTime.Today)) is null && RelaisAgentProtocol.StatusList(question) is null;
    }
    // « Supprimer un profil Windows corrompu » asks how; « résous ce ticket » gives an order, that the way of GLPI understands or has made precise.
    private static bool Orders(string command, string plain) => command != "search" && (command != "clarify" || WrittenInGlpi.IsMatch(plain));
    private static readonly Regex WrittenInGlpi = new(@"\b(?:tickets?|incidents?|demandes?|fiches?|suivis?|commentaires?|taches?|statut|priorite|glpi)\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    // Records of GLPI, not a problem: tickets to list or to count, what the inventory holds, what a view shows.
    private const string Records = @"(?:tickets?|incidents?|demandes?|ordinateurs?|imprimantes|moniteurs|telephones|logiciels|equipements|modules|parc|inventaire|tableaux? de bord|planning)\b";
    private static readonly Regex AskedOfGlpi = new(@"^(?:combien\b.{0,60}\b" + Records + "|"
        + @"(?:(?:peux tu|pouvez vous|tu peux|vous pouvez) )?(?:me )?(?:liste\w*|affiche\w*|montre\w*|donne\w*|compte\w*|resume\w*|ouvre\w*|recapitule\w*)(?: (?:moi|nous))? (?:tou[ts]\w* )?(?:les?|la|l|mes|mon|ma|nos|notre|des|du|un|une|ce|cet|cette|ces) (?:\w+ ){0,3}?" + Records
        + @"|quel(?:le)?s? (?:sont |est )?(?:les? |la |mes |nos )?(?:derniers? |dernieres? |anciens? )?(?:tickets?|incidents?|demandes?)\b"
        + @"|mes (?:tickets?|demandes?)(?: (?:ouverte?s?|en cours|en attente|du jour|non resolue?s))?$|ou en (?:est|sont) (?:ma|mes|mon|la|le|les) (?:tickets?|demandes?|incidents?)\b)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // What the person corrects or branches from a former answer belongs to the way that gave it.
    private bool AssistantServes(JsonElement args, string question) =>
        !args.TryGetProperty("branchRefs", out _) && !Flag(args, "correction") && (AssistantAnswers(question) || ConversationOnly && !NewTicketRequest.IsMatch(question));

    /// <summary>The tickets read in GLPI for one question. Each one takes a few seconds, and the person waits.</summary>
    private const int LiveTitles = 3, LiveTickets = 4;

    private async Task<RelaisLocalAnswer> AnswerAssistantAsync(JsonElement args, TicketLibraryStore store, string installation, RelaisTalk talk, string reasoning, Action<string>? progress, CancellationToken ct)
    {
        var message = Text(args, "question", LongestMessage);
        var thread = talk.Thread is { IsOpen: false } ongoing ? ongoing : null;
        var turn = Continuation.Read(message, thread);
        if ((turn.Solved ? "thanks" : RelaisMessage.Alone(message)) is { } courtesy) return new("chat", RelaisMessage.Fixed(courtesy, talk.Where), []) { Talk = RelaisMessage.Greeting };
        var before = turn.Continues ? thread : null;
        // A conversation resumed from the history, or begun by a former version, only knows what was asked and cited.
        var problem = before is null ? null : before.Problem ?? new(before.Root.Length > 0 && before.Root != before.Question ? before.Root + "\n" + before.Question : before.Question, "", before.Cited, []);
        if (before is null && RelaisMessage.Distinctive(message).Length == 0 && TicketLibraryResolutionService.RelaisContentWords(message).Length < 2)
            return new("describe", RelaisPrompts.Vague, []) { Talk = "describe", Thread = RelaisThread.After(null, RelaisPrompts.VagueSubject, message, RelaisPrompts.Vague, []) };
        var access = Access.Of(OperatorView().Active, Text(args, "mode", 16));
        var requestId = Text(args, "requestId", 80);
        void Step(InquiryStep step)
        {
            progress?.Invoke(step.Label);
            if (requestId.Length > 0) Publish("assistant.step", new { requestId, step.Stage, step.Label, step.Count, step.Total, step.Ticket });
        }
        // What was proposed and did not help, with what the memory knows to have failed. An instruction of the service holds all the same.
        IReadOnlyCollection<string> tried = [.. talk.Recall?.Failed ?? (IEnumerable<string>)[], .. problem?.Tried ?? [], .. turn.Everything ? problem!.Offered.Concat(before!.Cited) : []];
        var notes = (talk.Recall?.Kept ?? []).Select(note => (note.Kind, Guide: new Guide("kbza:" + note.Id, "Note du service", note.Text) { Note = true, Date = note.Date }))
            .Where(note => note.Kind == RelaisMemoryItem.Instruction || !tried.Contains(note.Guide.Key)).Select(note => note.Guide).ToList();
        var question = new LibraryQuestion(installation, message, access)
        {
            Before = problem?.Told ?? "", Answered = before?.Answer ?? "", Asked = problem?.Asked ?? "",
            Adds = problem is null ? null : turn.Failed && RelaisMessage.Distinctive(message).Length == 0 ? "" : turn.Brief && problem.Asked.Length > 0 ? problem.Asked + " " + message : null,
            Offered = turn is { Failed: true, Everything: false } ? problem!.Offered : [], Words = talk.Recall?.Meanings ?? [], Notes = notes, Tried = tried, Worked = talk.Recall?.Worked ?? []
        };
        // A technician who asks as a requester is answered in the words that the service wrote for its requesters.
        var asRequester = access.PublishedOnly && !ConversationOnly;
        // What this computer keeps of another GLPI is not completed with what the open one says.
        var reachable = !ConversationOnly && ReferenceEquals(store, TicketLibrary) && RelaisOnline && installation == ObjectIdentity.Installation(Settings.PortalUrl);
        // The articles complete an answer: no browser is started for them.
        var articles = reachable && Browser.HasMatchingBrowserContext(Settings);
        var tools = new AssistantTools
        {
            Vector = talk.Vectors is null ? null : (text, token) => RelaisAnswer.VectorAsync(talk, text, token),
            Rank = talk.Rank is null ? null : (asked, passages, token) => talk.Rank(asked, passages, token),
            Write = talk.Write, Early = talk.Early, Written = talk.Written, Progress = Step, Sheets = talk.Sheets, Meaning = talk.Meaning,
            Drawn = requestId.Length == 0 ? null : view => Publish("assistant.view", new { requestId, view }), Note = RelaisJournal.Note,
            Service = AssistantPrompts.Service(asRequester ? RelaisChatPolicy.Snapshot(RelaisChatPolicy.Load(RelaisChatFile), "user") : RelaisChatPolicy.Current),
            Retained = ids => RelaisTurnFacts.Current?.CandidateTickets(ids, true),
            Elsewhere = access.PublishedOnly || !reachable ? null
                : (asked, held, token) => ReadSolvedInGlpiAsync(asked, held, Step, token),
            Published = ConversationOnly ? SearchPublishedHelpAsync : articles ? SearchKnowledgeBaseAsync : null
        };
        var reply = await AssistantAnswer.AskAsync(store, question, tools, reasoning, ct).ConfigureAwait(false);
        // What was proposed is remembered with every ticket that says the same: « ça ne marche pas » must not bring it back under another number.
        var proposed = reply.Answer.Points.SelectMany(point => point.Also.Prepend(point.SourceKey));
        var refused = reply.Found.Dropped.SelectMany(remedy => remedy.Also.Prepend(remedy.Case)).Select(item => item.Key).Concat(question.Offered.Take(1).Where(key => !RelaisAnswer.IsTicket(key)));
        var added = RelaisVectors.Cut(question.Adds ?? message, RelaisProblem.ToldCharacters / 2);
        var told = problem is null ? added : string.Join('\n', new[] { RelaisVectors.Cut(problem.Told, RelaisProblem.ToldCharacters - added.Length - 1), added }.Where(part => part.Length > 0));
        return reply.Answer with
        {
            Notice = string.Join('\n', new[] { reply.Answer.Notice, !asRequester ? "" : articles ? "Vu comme un demandeur : seules l’aide publiée dans GLPI et les fiches générales ont servi ici." : "Vu comme un demandeur : seules les fiches générales ont servi ici, GLPI n’est pas ouvert." }.Where(text => text.Length > 0)),
            View = reply.View, Thread = RelaisThread.After(before, before is { Subject.Length: > 0 } ? before.Subject : message, message, reply.Answer.Message, proposed)
                with
                {
                    Shown = RelaisThread.ShownKeys(reply.Answer.Similar.Select(item => item.Key)),
                    Problem = new(told, RelaisVectors.Cut(reply.View.Question, RelaisProblem.AskedCharacters), reply.View.Gestures.Select(gesture => gesture.Key).ToList(),
                        [.. tried.Concat(refused).Distinct(StringComparer.Ordinal).TakeLast(RelaisThread.Keys)])
                }
        };
    }

    /// <summary>The solved tickets of GLPI that speak of this problem and that this computer does not hold: a few searches on the titles, then the
    /// closest ones, one after the other. What is read is kept for the next questions. The rights are those of the session, checked again at the end.</summary>
    private async Task<IReadOnlyList<TicketLibraryDocument>> ReadSolvedInGlpiAsync(LibraryQuestion question, IReadOnlySet<string> held, Action<InquiryStep> progress, CancellationToken ct)
    {
        var settings = Settings.Copy();
        var revision = Revision;
        var focus = new RelaisTitleFocus(question.Searched, []);
        var titles = new Dictionary<string, (RelaisLiveHit Hit, int Weight)>(StringComparer.Ordinal);
        string scope = "", stable = "";
        foreach (var term in focus.Terms.Take(LiveTitles))
        {
            var page = await Browser.SearchRelaisCandidatesAsync(settings, new(Text: term, StatusGroup: "closed", PreferRecent: true), ct).ConfigureAwait(false);
            if (scope.Length > 0 && page.Scope != scope) throw new RelaisScopeChangedException("La session GLPI a changé pendant la recherche.");
            (scope, stable) = (page.Scope, page.StableScope);
            foreach (var hit in page.Rows)
            {
                if (held.Contains(TicketLibraryRules.Key(new TicketReference(hit.Id, hit.Url)))) continue;
                var match = focus.Evaluate(hit.Title);
                var weight = 4 * match.Codes + 3 * match.Products + 2 * match.Details + match.Devices + (match.Complete ? 3 : 0);
                if (weight > 0) titles.TryAdd(hit.Id, (hit, weight));
            }
        }
        // Two titles that say the same of the problem: the one changed last tells the present state of things.
        var chosen = titles.Values.OrderByDescending(item => item.Weight).ThenByDescending(item => item.Hit.LastModifiedAt).Take(LiveTickets).Select(item => item.Hit).ToList();
        var read = new List<TicketLibraryDocument>();
        Exception? refused = null;
        // A ticket read for a former question, and not changed since, is not read again. GLPI has just said that it is the same.
        async Task<TicketDetailResult?> Remembered(RelaisLiveHit hit, string seen, CancellationToken token)
        {
            try { return await TicketLibrary.ReadRelaisObservedAsync(question.Installation, seen, hit, token).ConfigureAwait(false); }
            catch (Exception error) when (OptionalIndexFailure(error)) { token.ThrowIfCancellationRequested(); return null; }
        }
        foreach (var (hit, index) in chosen.Select((hit, index) => (hit, index)))
        {
            progress(new(InquiryStep.Live, $"Je lis dans GLPI le ticket {hit.Id} ({index + 1} sur {chosen.Count})") { Count = index + 1, Total = chosen.Count, Ticket = hit.Id });
            try
            {
                var detail = await Browser.ReadRelaisLiveTicketAsync(settings, hit.Id, scope, ct, Remembered, LibrarySettings.SourceTimeZone, LibrarySettings.SourceDateOrder).ConfigureAwait(false);
                if (detail.Document is not { } document || TicketLibraryStore.ObservedTicket(question.Installation, detail.Hit ?? hit, document) is not { } ticket) continue;
                read.Add(ticket);
                if (!detail.Reused && detail.StableScope.Length > 0 && detail.StableScope == stable)
                    try { await TicketLibrary.ObserveRelaisDetailAsync(question.Installation, stable, detail.Hit ?? hit, document, ct).ConfigureAwait(false); }
                    catch (Exception error) when (OptionalIndexFailure(error)) { ct.ThrowIfCancellationRequested(); }
            }
            // One ticket that this session may not open, or that is slow, takes nothing from the others.
            catch (Exception error) when (error is InvalidOperationException and not RelaisScopeChangedException or InvalidDataException or TimeoutException or Microsoft.Playwright.PlaywrightException)
            {
                ct.ThrowIfCancellationRequested();
                refused = error;
            }
        }
        if (scope.Length > 0) await Browser.VerifyRelaisScopeAsync(settings, scope, ct).ConfigureAwait(false);
        if (SessionLocked || revision != Revision) throw new RelaisScopeChangedException("La session a changé pendant la lecture de GLPI.");
        return read.Count == 0 && refused is not null ? throw refused : read;
    }

    /// <summary>The knowledge base of GLPI, with the rights of this technician: procedures that no ticket tells. Whoever asks as a requester reads
    /// what is published, and nothing else.</summary>
    private async Task<IReadOnlyList<Guide>> SearchKnowledgeBaseAsync(LibraryQuestion question, GuideChoice choose, CancellationToken ct)
    {
        var terms = SupportSearchText(TicketLibraryResolutionService.RelaisTerms(question.Searched));
        if (terms.Length == 0) return [];
        static Guide Told(GlpiArticle article) => new(RelaisSheet.Prefix + article.Url, article.Title, article.Text) { Url = article.Url, Internal = !article.Published };
        var revision = Revision;
        var articles = await Browser.SearchKnowledgeBaseAsync(Settings.Copy(), terms, async (listed, token) =>
        {
            var allowed = listed.Where(article => article.Published || !question.PublishedOnly).ToList();
            var chosen = await choose(allowed.Select(Told).ToList(), token).ConfigureAwait(false);
            return chosen.Select(guide => allowed.First(article => article.Url == guide.Url)).ToList();
        }, ct).ConfigureAwait(false);
        return SessionLocked || revision != Revision ? throw new RelaisScopeChangedException("La session a changé pendant la lecture de GLPI.") : articles.Select(Told).ToList();
    }

    /// <summary>The articles that the helpdesk published in GLPI, as this account sees them.</summary>
    private async Task<IReadOnlyList<Guide>> SearchPublishedHelpAsync(LibraryQuestion question, GuideChoice choose, CancellationToken ct)
    {
        var terms = SupportSearchText(TicketLibraryResolutionService.RelaisTerms(question.Searched));
        if (terms.Length == 0) return [];
        return (await Browser.SearchPublicFaqAsync(Settings.Copy(), terms, ct).ConfigureAwait(false)).Select(article => new Guide(RelaisSheet.Prefix + article.Url, article.Title, article.Text) { Url = article.Url }).ToList();
    }
}
