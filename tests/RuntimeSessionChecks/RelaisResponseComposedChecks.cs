using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisResponseComposedChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais actions: C7 a composed request cannot prepare an action on the previous answer's ticket", async () =>
        {
            const string solution = "Le pilote du lecteur USB a été réinstallé.";
            var browser = new RelaisResponseBrowser();
            browser.Tickets.Add("101", ("Imprimante bloquée", "Le câble de l’imprimante a été remplacé."));
            browser.Tickets.Add("202", ("Lecteur USB indisponible", solution));
            await using var f = new SessionFixture(browser.Service);
            using var policy = RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default, "technical"));
            await f.App.SeedRelaisComposedFixtureAsync("202", "Lecteur USB indisponible", solution);

            var first = await f.App.AskRelaisComposedFixtureAsync("Lis le ticket #101");
            Require(first.GetProperty("sources").EnumerateArray().Any(source => source.GetProperty("ticketId").GetString() == "101")
                && first.GetProperty("action").ValueKind == JsonValueKind.Null,
                "A plain explicit read must still return its verified ticket without preparing an action.");
            var conversation = first.GetProperty("conversationId").GetString()!;
            browser.Events.Clear();
            // An obsolete target must be rejected before another native identity lookup.
            browser.Tickets.Remove("101");
            var answer = await f.App.AskRelaisComposedFixtureAsync(
                "Le lecteur USB ne répond plus dans le ticket #202 puis ferme ce ticket", conversation, useModel: true);
            Require(answer.GetProperty("sources").EnumerateArray().Select(source => source.GetProperty("ticketId").GetString())
                .Distinct().SequenceEqual(new[] { "202" }) && answer.GetProperty("answer").GetString()!.Contains(solution, StringComparison.Ordinal),
                "The composed request must answer from the newly requested ticket's verified solution.");
            Require(answer.GetProperty("action").GetProperty("state").GetString() == "clarify"
                && !answer.GetProperty("action").TryGetProperty("preview", out _)
                && !browser.Events.Contains("search:101", StringComparer.Ordinal),
                "The composed action reused the previous answer's ticket instead of asking for a unique target.");
        })
    ];

    private static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        /// <summary>A ticket that this computer keeps: solved by these words, or still open with these words as its last follow-up.</summary>
        internal Task SeedRelaisComposedFixtureAsync(string id, string title, string solution, bool settled = true)
        {
            var date = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
            var seed = new TicketLibrarySeed { Ticket = new(id, RelaisResponseBrowser.TicketUrl(id)), Title = title,
                Status = settled ? "Résolu" : "En cours (attribué)", StatusCode = settled ? 5 : 2, LastModifiedRaw = "2026-03-01 09:00:00", LastModifiedAt = date,
                LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddHours(1) };
            return TicketLibrary.SaveDetailAsync(seed, new TicketDetailResult
            {
                Ticket = seed.Ticket, Title = title, ReadAt = seed.ObservedAt,
                Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
                { Headers = RelaisResponseBrowser.Headers.ToList(), Rows = [settled ? RelaisResponseBrowser.Row(solution) : ["Suivi", .. RelaisResponseBrowser.Row(solution)[1..]]], Complete = true } }]
            }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
        }

        internal async Task<JsonElement> AskRelaisComposedFixtureAsync(string question, string conversation = "", bool useModel = false)
        {
            _preferredAudience = "tech";
            RelaisTestDecision = _ => new("solutions", 1, "fixture");
            RelaisTestModel = useModel ? (stage, input, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (stage != "answer") throw new InvalidOperationException("The composed request should use the deterministic solutions tool before synthesis.");
                using var document = JsonDocument.Parse(input);
                var source = document.RootElement.GetProperty("sources").EnumerateArray().Single();
                return Task.FromResult(JsonSerializer.Serialize(new
                {
                    answer = "Voici la solution documentée du ticket demandé.",
                    source = source.GetProperty("source").GetString(), quote = source.GetProperty("text").GetString()
                }));
            } : null;
            var response = await AskRelaisAgentAsync(JsonSerializer.SerializeToElement(new
                { question, conversationId = conversation, audience = "tech", useModel, reasoning = "balanced" }, Json), default);
            return JsonSerializer.SerializeToElement(response, Json);
        }
    }
}
