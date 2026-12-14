using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisFollowUpChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais actions: live follow-ups stay on the one ticket named before, and another subject leaves it", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            using var policy = RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default, "technical"));
            foreach (var (id, title, solution) in new[] { ("101", "Badge du gardien refusé", "Le fournisseur Orion a remplacé le lecteur de badge."),
                ("202", "Badge du gardien refusé", "Le badge du gardien a été recréé par le fournisseur Borée."), ("303", "Scanner du comptoir en panne", "Le câble du scanner du comptoir a été changé.") })
            {
                browser.Tickets.Add(id, (title, solution));
                await f.App.SeedRelaisComposedFixtureAsync(id, title, solution);
            }
            var first = await f.App.AnswerRelaisLiveFixtureAsync("Que dit le ticket #101 sur le badge du gardien ?", "");
            Require(first.Ids.SequenceEqual(["101"]) && first.Asked == 0, "The named ticket must answer alone, without asking whether it continues anything: " + string.Join(",", first.Ids));
            // The words name a new thing: the model says whether it belongs to the ticket. Its reading of a failure changes nothing.
            var vendor = await f.App.AnswerRelaisLiveFixtureAsync("Quel fournisseur a remplacé le lecteur ?", first.Conversation, same: "oui", failed: true);
            Require(vendor.Ids.SequenceEqual(["101"]) && vendor.Asked == 1 && vendor.Reading is { Ticket: "101", Failed: false },
                "A follow-up must not bring in the neighbouring ticket: " + string.Join(",", vendor.Ids));
            // The words are enough here, and the ticket is still known after a follow-up that did not name it.
            var since = await f.App.AnswerRelaisLiveFixtureAsync("Et depuis, tout est réglé ?", first.Conversation);
            Require(since.Asked == 0 && since.Reading.Ticket == "101" && since.Ids.All(id => id == "101"), "A second follow-up must keep the ticket: " + since.Reading);
            var other = await f.App.AnswerRelaisLiveFixtureAsync("Le scanner du comptoir est en panne aussi ?", first.Conversation, same: "non", subject: "scanner du comptoir");
            Require(other.Reading.Ticket is null && other.Ids.Contains("303") && !other.Ids.Contains("101"), "Another subject must leave the ticket: " + string.Join(",", other.Ids));
        })
    ];

    private static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal async Task<(string Conversation, string[] Ids, RelaisReading Reading, int Asked)> AnswerRelaisLiveFixtureAsync(string question, string conversation,
            string same = "", bool failed = false, string subject = "badge du gardien")
        {
            _preferredAudience = "tech";
            var chat = conversation.Length > 0 ? _relaisChats[conversation] : new RelaisConversation
                { Installation = ObjectIdentity.Installation(Settings.PortalUrl), Profile = Settings.ActiveSourceId, Audience = "tech", Revision = Revision };
            _relaisChats[chat.Id] = chat;
            var asked = 0;
            var talk = new RelaisTalk(chat.Thread)
            {
                Where = "live", Quotes = true, Sheets = [],
                Write = (writing, _, _, _) =>
                {
                    if (writing == RelaisPrompts.SameTicket && same.Length > 0) { asked++; return Task.FromResult(same); }
                    if (!RelaisPrompts.IsUnderstanding(writing)) throw new InvalidOperationException("The quoted fixture unexpectedly asked the model for something else.");
                    return Task.FromResult(JsonSerializer.Serialize(new { genre = conversation.Length > 0 ? "suite" : "recherche", objet = subject, echec = failed ? "oui" : "non", recherche = subject }));
                }
            };
            var turn = new RelaisTurn(chat, talk, question, question, false, [], (_, _) => { }, _ => { });
            var response = JsonSerializer.SerializeToElement(await AnswerRelaisAsync(turn, default), Json);
            var ids = response.ValueKind == JsonValueKind.Object && response.TryGetProperty("sources", out var sources)
                ? sources.EnumerateArray().Select(source => source.GetProperty("ticketId").GetString()!).Distinct().ToArray() : [];
            return (chat.Id, ids, turn.Reading, asked);
        }
    }
}
