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
        if (RelaisMessage.Alone(message) is { } courtesy) return new("chat", RelaisMessage.Fixed(courtesy, talk.Where), []) { Talk = RelaisMessage.Greeting };
        var thread = talk.Thread is { IsOpen: false } ongoing ? ongoing : null;
        var failed = thread is not null && LiveRetryFeedback(message);
        // What the message before said is only useful to one that says little itself.
        var before = thread is not null && (failed || RelaisMessage.Read(message, thread.Text).Kind == RelaisMessage.FollowUp) ? thread : null;
        if (before is null && RelaisMessage.Distinctive(message).Length == 0 && TicketLibraryResolutionService.RelaisContentWords(message).Length < 2)
            return new("describe", RelaisPrompts.Vague, []) { Talk = "describe" };
        var access = Access.Of(OperatorView().Active, Text(args, "mode", 16));
        var question = new LibraryQuestion(installation, message, access)
        {
            Before = before is null ? "" : before.Root.Length > 0 && before.Root != before.Question ? before.Root + "\n" + before.Question : before.Question,
            Answered = before?.Answer ?? "", Meant = talk.Recall?.Widened ?? [], Worked = talk.Recall?.Worked ?? [],
            Tried = [.. talk.Recall?.Failed ?? (IEnumerable<string>)[], .. failed ? thread!.Cited.Concat(thread.Said) : []]
        };
        var tools = new AssistantTools
        {
            Vector = talk.Vectors is null ? null : (text, token) => RelaisAnswer.VectorAsync(talk, text, token),
            Rank = talk.Rank is null ? null : (asked, passages, token) => talk.Rank(asked, passages, token),
            Write = talk.Write, Early = talk.Early, Written = talk.Written, Progress = progress, Sheets = talk.Sheets, Meaning = talk.Meaning,
            Service = AssistantPrompts.Service(RelaisChatPolicy.Current), Note = RelaisJournal.Note,
            Retained = ids => RelaisTurnFacts.Current?.CandidateTickets(ids, true),
            Elsewhere = access.PublishedOnly || ConversationOnly || !ReferenceEquals(store, TicketLibrary) || !RelaisOnline || installation != ObjectIdentity.Installation(Settings.PortalUrl) ? null
                : (asked, held, token) => ReadSolvedInGlpiAsync(asked, held, progress, token),
            Published = ConversationOnly && RelaisOnline ? SearchPublishedHelpAsync : null
        };
        return (await AssistantAnswer.AskAsync(store, question, tools, reasoning, ct).ConfigureAwait(false)).Answer;
    }

    /// <summary>The solved tickets of GLPI that speak of this problem and that this computer does not hold: a few searches on the titles, then the
    /// closest ones, one after the other. What is read is kept for the next questions. The rights are those of the session, checked again at the end.</summary>
    private async Task<IReadOnlyList<TicketLibraryDocument>> ReadSolvedInGlpiAsync(LibraryQuestion question, IReadOnlySet<string> held, Action<string>? progress, CancellationToken ct)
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
        foreach (var (hit, index) in chosen.Select((hit, index) => (hit, index)))
        {
            progress?.Invoke($"Je lis dans GLPI le ticket {hit.Id} ({index + 1} sur {chosen.Count})");
            try
            {
                var detail = await Browser.ReadRelaisLiveTicketAsync(settings, hit.Id, scope, ct, null, LibrarySettings.SourceTimeZone, LibrarySettings.SourceDateOrder).ConfigureAwait(false);
                if (detail.Document is not { } document || TicketLibraryStore.ObservedTicket(question.Installation, detail.Hit ?? hit, document) is not { } ticket) continue;
                read.Add(ticket);
                if (detail.StableScope.Length > 0 && detail.StableScope == stable)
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

    /// <summary>The articles that the helpdesk published in GLPI, as this account sees them.</summary>
    private async Task<IReadOnlyList<Guide>> SearchPublishedHelpAsync(LibraryQuestion question, CancellationToken ct)
    {
        var terms = SupportSearchText(TicketLibraryResolutionService.RelaisTerms(question.Searched));
        if (terms.Length == 0) return [];
        return (await Browser.SearchPublicFaqAsync(Settings.Copy(), terms, ct).ConfigureAwait(false)).Select(article => new Guide(article.Url, article.Title, article.Text) { Url = article.Url }).ToList();
    }
}
