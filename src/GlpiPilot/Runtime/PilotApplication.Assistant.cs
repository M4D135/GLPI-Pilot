using System.IO;
using System.Text.Json;
using GlpiPilot.Assistant;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

/// <summary>Which way answers a question: OpenCode, as versions 5.8 and 5.9 do, the resident engine alone, or the assistant of version 6.</summary>
internal enum AnswerWay { OpenCode, Engine, Assistant }

// The door of the assistant of version 6. It gives the assistant what this computer has, and what the person who asks may see.
public sealed partial class PilotApplication
{
    internal AnswerWay Way { get; set; }

    /// <summary>The tickets read in GLPI for one question. Each one takes a few seconds, and the person waits.</summary>
    private const int LiveTitles = 3, LiveTickets = 4;

    private async Task<RelaisLocalAnswer> AnswerAssistantAsync(JsonElement args, TicketLibraryStore store, string installation, RelaisTalk talk, string reasoning, Action<string>? progress, CancellationToken ct)
    {
        var message = Text(args, "question", 600);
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
