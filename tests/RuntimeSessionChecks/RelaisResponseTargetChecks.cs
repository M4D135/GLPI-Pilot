using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisResponseTargetChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais actions: C7 a newly requested and cited ticket replaces the previous action target", async () =>
        {
            await using var f = new SessionFixture();
            Require(f.App.KeepRelaisResponseTargetFixture("Quelle solution est notée dans le ticket #202 ?", ["202"]) == "202",
                "A reply about ticket 202 left the previous ticket selected for a subsequent action.");
        }),
        ("Relais actions: C7 an explicit read and its verified continuation keep the same target", async () =>
        {
            await using var f = new SessionFixture();
            Require(f.App.KeepRelaisResponseTargetFixture("Lis le ticket #101", ["101"]) == "101",
                "An explicit read lost its unique verified target.");
            Require(f.App.KeepRelaisResponseTargetFixture("Quelle est la prochaine étape ?", ["101"], continuation: true) == "101",
                "A verified continuation of the selected ticket lost its target.");
        }),
        ("Relais actions: C7 ambiguous or unverified replies cannot reuse an old action target", async () =>
        {
            await using var f = new SessionFixture();
            Require(f.App.KeepRelaisResponseTargetFixture("Compare les tickets #101 et #202", ["101", "202"]) == "",
                "Several cited tickets left one selected for an implicit action.");
            Require(f.App.KeepRelaisResponseTargetFixture("Comment réparer cette erreur d’impression ?", ["202"]) == "",
                "An unrelated answer silently selected a ticket that the request did not name.");
            Require(f.App.KeepRelaisResponseTargetFixture("Lis le ticket #202", []) == "",
                "A reply without a verified ticket retained the old action target.");
            Require(PilotApplication.ParseRelaisCommand("Ferme ce ticket").FromConversation,
                "The action must obtain its target from the verified conversation selection.");
        })
    ];

    private static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal string KeepRelaisResponseTargetFixture(string question, string[] ids, bool continuation = false)
        {
            var installation = ObjectIdentity.Installation(Settings.PortalUrl);
            RelaisPiece Ticket(string id)
            {
                var source = new RelaisAgentCitation("S" + id, "Ticket #" + id + " · Impression", "Le câble a été remplacé.",
                    id, installation + "/front/ticket.form.php?id=" + id, true);
                return new(source.Text, source) { Title = "Impression", Problem = "L’imprimante ne répond plus." };
            }
            var chat = new RelaisConversation { Installation = installation, Profile = Settings.ActiveSourceId,
                Audience = "tech", Revision = Revision, SelectedTicket = "101" };
            _relaisChats[chat.Id] = chat;
            KeepRelaisTurn(chat, "Lis le ticket #101", "Passage du ticket 101.", [Ticket("101")]);
            KeepRelaisTurn(chat, question, "Passages vérifiés.", ids.Select(Ticket), continued: continuation ? chat.Thread : null);
            return RelaisSingleTicket(chat.Id);
        }

    }
}
