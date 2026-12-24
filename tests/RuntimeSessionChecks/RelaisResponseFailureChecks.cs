using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisResponseFailureChecks
{
    internal static IReadOnlyList<(string Name, Func<Task> Run)> Create() =>
    [
        ("Relais actions: C7 a timed out candidate leaves the next solution reachable after a scope check", () => Search("timeout")),
        ("Relais actions: C7 successful candidate reads keep both solutions without an incomplete search", () => Search("ok")),
        ("Relais actions: C7 a changed scope stops candidate reads after a timeout", () => Search("scope")),
        ("Relais actions: C7 cancellation stops candidate reads after a timeout", () => Search("cancel")),
        ("Relais actions: C7 a requester never opens nor receives the solution of a kept ticket, and is not told that one exists", Requester)
    ];

    private static RelaisResponseBrowser Browser()
    {
        var browser = new RelaisResponseBrowser { SupportsDescription = true };
        browser.Tickets.Add("901", ("Lecteur USB code E42", "Le pilote du lecteur USB a été réinstallé."));
        browser.Tickets.Add("902", ("Lecteur USB code E42", "Le câble USB du lecteur a été remplacé."));
        return browser;
    }

    // Both solutions are marked public: they still belong to the requesters of their tickets.
    private static async Task Requester()
    {
        var browser = Browser();
        await using var fixture = new SessionFixture(browser.Service);
        await browser.ConnectAsync(fixture.App.Settings);
        var result = await fixture.App.SearchRelaisResponseFixtureAsync(browser.Tickets, "user", default);
        Require(result.Ids.Length == 0 && !result.Refused && !result.Incomplete, "A requester receives a ticket, or learns that something was left out.");
        Require(!browser.Events.Any(item => item.StartsWith("read:", StringComparison.Ordinal) || item.StartsWith("search:", StringComparison.Ordinal)), "A ticket is searched or opened for a requester.");
    }

    private static async Task Search(string scenario)
    {
        var browser = Browser();
        await using var fixture = new SessionFixture(browser.Service);
        await browser.ConnectAsync(fixture.App.Settings);
        using var cancellation = new CancellationTokenSource();
        string failed = "";
        browser.ReadFailure = id =>
        {
            if (scenario == "ok" || failed.Length > 0 && id != failed) return null;
            failed = id;
            if (scenario == "scope") browser.Scope = "scope-changed";
            if (scenario == "cancel") cancellation.Cancel();
            return new TimeoutException("Lecture de fiche interrompue par le délai.");
        };
        try
        {
            var result = await fixture.App.SearchRelaisResponseFixtureAsync(browser.Tickets, "tech", cancellation.Token);
            Require(scenario is "ok" or "timeout", "A changed scope or cancellation must stop the search.");
            var read = browser.Events.Where(item => item.StartsWith("read:", StringComparison.Ordinal)).ToArray();
            Require(read.Distinct().Count() == 2, "Both candidates must be considered.");
            Require(!result.Refused, "A verified scope must remain independent of an incomplete search.");
            if (scenario == "ok")
                Require(result.Ids.Order(StringComparer.Ordinal).SequenceEqual(new[] { "901", "902" }) && !result.Incomplete, "Successful reads must retain both solutions.");
            else
            {
                Require(result.Ids.Length == 1 && result.Ids[0] != failed && result.Incomplete, "Only the accessible solution is retained and the search remains incomplete.");
                var first = browser.Events.IndexOf("read:" + failed); var next = browser.Events.IndexOf(read[1]);
                Require(browser.Events.Skip(first + 1).Take(next - first - 1).Contains("scope-check:scope-initial", StringComparer.Ordinal), "The scope must be reverified before trying the next candidate.");
            }
        }
        catch (TimeoutException) when (scenario == "scope")
        {
            Require(browser.Events.Count(item => item.StartsWith("read:", StringComparison.Ordinal)) == 1
                && browser.Events.Contains("scope-check:scope-changed", StringComparer.Ordinal), "Changed scope must be checked and prevent the second read.");
        }
        catch (OperationCanceledException) when (scenario == "cancel" && cancellation.IsCancellationRequested)
        {
            Require(browser.Events.Count(item => item.StartsWith("read:", StringComparison.Ordinal)) == 1, "Cancellation must prevent the second read.");
        }
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal async Task<(string[] Ids, bool Refused, bool Incomplete)> SearchRelaisResponseFixtureAsync(
            IReadOnlyDictionary<string, (string Title, string Solution)> tickets, string audience, CancellationToken ct)
        {
            _preferredAudience = audience;
            foreach (var (id, ticket) in tickets)
            {
                var date = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
                var seed = new TicketLibrarySeed { Ticket = new(id, RelaisResponseBrowser.TicketUrl(id)), Title = ticket.Title,
                    Status = "Résolu", StatusCode = 5, LastModifiedRaw = "2026-03-01 09:00:00", LastModifiedAt = date,
                    LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddHours(1) };
                await TicketLibrary.SaveDetailAsync(seed, new TicketDetailResult
                {
                    Ticket = seed.Ticket, Title = ticket.Title, ReadAt = seed.ObservedAt,
                    Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                    Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
                    { Headers = RelaisResponseBrowser.Headers.ToList(), Rows = [RelaisResponseBrowser.Row(ticket.Solution)], Complete = true } }]
                }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1", ct: ct);
            }
            var chat = new RelaisConversation { Installation = ObjectIdentity.Installation(Settings.PortalUrl), Profile = Settings.ActiveSourceId,
                Audience = audience, SupportIdentity = Browser.RequireRelaisSupportIdentity(Settings), Revision = Revision };
            _relaisChats.Add(chat.Id, chat);
            const string question = "Le lecteur USB affiche le code E42";
            var turn = new RelaisTurn(chat, new RelaisTalk { Where = audience, Quotes = true, Sheets = [] }, question, question, false, [], (_, _) => { }, _ => { })
            { Reading = new(RelaisReading.Question, "lecteur USB code E42", "lecteur USB code E42") };
            var pieces = await SearchRelaisPiecesAsync(turn, ct);
            // Reflection lets the same regression check compile against the unchanged base.
            var incomplete = typeof(RelaisTurn).GetProperty("SearchIncomplete")?.GetValue(turn) is true;
            return (pieces.Select(piece => piece.Source.TicketId).ToArray(), turn.Refused, incomplete);
        }
    }
}
