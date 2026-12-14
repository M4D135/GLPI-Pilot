using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisResponseDraftChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais actions: C7 an exhausted FAQ follow-up keeps the initial problem in the draft and thread", () => DraftAsync(newSubject: false)),
        ("Relais actions: C7 a restored thread supplies the original problem when SupportIssue is empty", () => DraftAsync(newSubject: false, restored: true)),
        ("Relais actions: C7 a new problem replaces the previous draft subject", () => DraftAsync(newSubject: true))
    ];

    private static async Task DraftAsync(bool newSubject, bool restored = false)
    {
        const string issue = "Mon imprimante n’imprime plus";
        const string follow = "Une autre solution ?";
        const string other = "Mon clavier ne répond plus";
        var browser = new RelaisResponseBrowser();
        var article = new RelaisPublicFaqHit("Imprimante bloquée", "Rebranchez le câble de l’imprimante.",
            ObjectIdentity.Installation(SessionFixture.SourceA) + "/front/helpdesk.faq.php?id=1");
        browser.Faq.Add(article);
        browser.FaqMatches = (query, _) => query.Contains("imprimante", StringComparison.OrdinalIgnoreCase);
        await using var f = new SessionFixture(browser.Service, loadResult: false);
        await browser.ConnectAsync(f.App.Settings);
        using var policy = RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default, "user"));

        var first = await f.App.AnswerRelaisResponseUserFixtureAsync(issue, "recherche", "imprimante");
        Require(first.Response.GetProperty("sources").GetArrayLength() == 1 && first.SupportIssue == issue
            && first.Thread is { Root: issue } && first.Thread.Said.Contains(article.Url),
            "The initial user turn did not receive and retain the published FAQ solution.");
        var conversation = first.Response.GetProperty("conversationId").GetString()!;
        if (restored) f.App.ClearRelaisResponseSupportIssueFixture(conversation);
        var next = await f.App.AnswerRelaisResponseUserFixtureAsync(newSubject ? other : follow,
            newSubject ? "recherche" : "conversation", newSubject ? "clavier" : "rien", conversation);
        var expected = newSubject ? other : issue;
        var draft = next.Response.GetProperty("ticketDraft");
        Require(next.SupportIssue == expected && draft.GetProperty("title").GetString() == expected
            && draft.GetProperty("description").GetString()!.Contains(expected, StringComparison.Ordinal),
            "The draft or SupportIssue lost the problem that the user is still reporting.");
        Require(next.Response.GetProperty("sources").GetArrayLength() == 0, "An exhausted search repeated the FAQ as a new solution.");
        if (newSubject)
        {
            Require(next.Reading == RelaisReading.Question && next.Thread is { } thread && thread.Root == other
                && !thread.Said.Contains(article.Url) && !draft.GetProperty("description").GetString()!.Contains(issue, StringComparison.Ordinal),
                "A new problem inherited the earlier problem or its attempted solution.");
        }
        else
        {
            Require(next.Reading == RelaisReading.FollowUp && next.Failed && next.Thread is { } thread
                && thread.Root == issue && thread.Said.Contains(article.Url)
                && draft.GetProperty("description").GetString()!.Contains(follow, StringComparison.Ordinal),
                "The follow-up lost its attempted solution, original thread or feedback in the draft.");
            var later = await f.App.CreateRelaisResponseDraftFixtureAsync(conversation);
            Require(later.GetProperty("ticketDraft").GetProperty("title").GetString() == issue,
                "A later request to create a ticket used the follow-up as its subject.");
        }
    }

    private static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void ClearRelaisResponseSupportIssueFixture(string conversation) => _relaisChats[conversation].SupportIssue = "";

        internal async Task<(JsonElement Response, string SupportIssue, RelaisThread? Thread, string Reading, bool Failed)>
            AnswerRelaisResponseUserFixtureAsync(string question, string kind, string subject, string conversation = "")
        {
            _preferredAudience = "user";
            var chat = conversation.Length > 0 ? _relaisChats[conversation] : new RelaisConversation
            {
                Installation = ObjectIdentity.Installation(Settings.PortalUrl), Profile = Settings.ActiveSourceId,
                Audience = "user", Revision = Revision, SupportIdentity = Browser.RequireRelaisSupportIdentity(Settings)
            };
            _relaisChats[chat.Id] = chat;
            var talk = new RelaisTalk(chat.Thread)
            {
                Where = "user", Quotes = true, Sheets = [],
                Write = (writing, _, ct, _) =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (!RelaisPrompts.IsUnderstanding(writing)) throw new InvalidOperationException("The quoted fixture unexpectedly requested generated prose.");
                    return Task.FromResult(JsonSerializer.Serialize(new { genre = kind, objet = subject, recherche = subject }));
                }
            };
            var steps = new List<RelaisAgentStep>();
            var turn = new RelaisTurn(chat, talk, question, question, false, steps,
                (tool, label) => steps.Add(new(tool, label)), _ => { });
            var response = await AnswerRelaisAsync(turn, default);
            return (JsonSerializer.SerializeToElement(response, Json), chat.SupportIssue, chat.Thread, turn.Reading.Kind, turn.Reading.Failed);
        }

        internal async Task<JsonElement> CreateRelaisResponseDraftFixtureAsync(string conversation)
        {
            var response = await AskRelaisAgentAsync(JsonSerializer.SerializeToElement(new
                { question = "Créer une demande", conversationId = conversation, audience = "user", useModel = false }, Json), default);
            return JsonSerializer.SerializeToElement(response, Json);
        }
    }
}
