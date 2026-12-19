using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisRevisionChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais actions: un tableau actualisé et un réglage enregistré gardent la conversation", async () =>
        {
            await using var f = new SessionFixture(new RelaisResponseBrowser().Service);
            var chat = f.App.KeepRelaisConversationFixture(TimeSpan.Zero);
            var (revision, access) = (f.App.Revision, f.App.AccessRevision);
            Require(f.App.HoldsRelaisConversationFixture(chat), "La conversation de départ doit être ouverte.");
            f.App.LoadSessionFixture(SessionFixture.Data());
            Require(f.App.Revision == revision + 1 && f.App.AccessRevision == access,
                "Un tableau collecté de nouveau change la révision des vues, pas celle de l’accès.");
            Require(f.App.HoldsRelaisConversationFixture(chat), "La conversation continue après une actualisation du tableau.");
            var next = f.App.Settings.Copy(); next.MaxRows++;
            await f.Call("settings.save", new { settings = next, revision = f.App.Revision });
            Require(f.App.Revision == revision + 2 && f.App.AccessRevision == access && f.App.HoldsRelaisConversationFixture(chat),
                "La conversation continue après un réglage qui ne change pas la source.");
            var told = JsonSerializer.SerializeToElement(f.Events.Last(item => item.Name == "session.changed").Data, PilotApplication.Json);
            Require(told.GetProperty("revision").GetInt64() == f.App.Revision && told.GetProperty("accessRevision").GetInt64() == access,
                "La page reçoit les deux révisions.");
        }),
        ("Relais actions: une autre source, un relevé archivé ou la démonstration ferment la conversation", async () =>
        {
            await using var f = new SessionFixture(new RelaisResponseBrowser().Service);
            var chat = f.App.KeepRelaisConversationFixture(TimeSpan.Zero);
            await f.SelectB();
            Require(f.App.AccessRevision == f.App.Revision && !f.App.HoldsRelaisConversationFixture(chat), "Une autre source ferme la conversation.");
            await f.Call("sources.select", new { id = SessionFixture.ProfileA, revision = f.App.Revision });
            Require(!f.App.HoldsRelaisConversationFixture(chat), "Revenir à la première source ne rouvre pas la conversation.");
            chat = f.App.KeepRelaisConversationFixture(TimeSpan.Zero);
            Require(f.App.HoldsRelaisConversationFixture(chat), "Une nouvelle conversation s’ouvre sur la source revenue.");
            var data = SessionFixture.Data();
            f.App.LoadSessionFixture(data, new() { Data = data, Dashboard = SessionFixture.MappingA() });
            var archived = f.App.AccessRevision;
            f.App.LoadSessionFixture(data, new() { Data = data, Dashboard = SessionFixture.MappingA() });
            Require(f.App.AccessRevision > archived, "Un deuxième relevé archivé n’est pas le premier.");
            f.App.LoadSessionFixture(SessionFixture.Data());
            Require(!f.App.HoldsRelaisConversationFixture(chat), "Un relevé archivé ouvert entre-temps ferme la conversation.");
            chat = f.App.KeepRelaisConversationFixture(TimeSpan.Zero);
            var access = f.App.AccessRevision;
            await f.Call("app.demo");
            Require(f.App.AccessRevision > access, "La démonstration est un autre espace.");
            await f.Call("records.test.exit");
            Require(f.App.AccessRevision == f.App.Revision && !f.App.HoldsRelaisConversationFixture(chat), "La démonstration ferme la conversation réelle.");
        }),
        ("Relais actions: une intervention de quelques heures garde la conversation du technicien", async () =>
        {
            await using var f = new SessionFixture(new RelaisResponseBrowser().Service);
            Require(f.App.HoldsRelaisConversationFixture(f.App.KeepRelaisConversationFixture(TimeSpan.FromHours(7))),
                "« Ça n’a pas suffi » doit être compris au retour d’une intervention.");
            Require(!f.App.HoldsRelaisConversationFixture(f.App.KeepRelaisConversationFixture(TimeSpan.FromHours(9))),
                "Une conversation abandonnée finit par se fermer.");
            Require(PilotApplication.RelaisConversationLifeFixture("user") == TimeSpan.FromMinutes(20),
                "Le poste d’un utilisateur peut être partagé : sa conversation se ferme après 20 minutes.");
        }),
        ("Relais actions: un rappel que le journal KBZA refuse pendant une écriture est demandé de nouveau", async () =>
        {
            var asked = 0; var told = new List<string>();
            Task<JsonObject> Ask(string action, int refusals, Func<Exception> error, CancellationToken ct = default)
            {
                asked = 0; told.Clear();
                return RelaisKbza.AgainAsync(action, () => ++asked <= refusals ? Task.FromException<JsonObject>(error()) : Task.FromResult(new JsonObject { ["lecture"] = asked }),
                    told.Add, ct, TimeSpan.Zero);
            }
            static Func<Exception> Refusal(string code) => () => new RelaisKbzaRefusal(code, "Un texte de la conversation.");
            async Task<bool> DeclinedAsync(string action, int refusals, Func<Exception> error)
            {
                try { await Ask(action, refusals, error); return false; }
                catch (Exception failure) when (failure is RelaisKbzaRefusal or TimeoutException) { return true; }
            }
            foreach (var code in new[] { "journal_busy", "journal_storage_unavailable", "conversation_revision_graph_changed", "learning_state_changed_during_context" })
                Require((await Ask("glpi-recall", 2, Refusal(code)))["lecture"]!.GetValue<int>() == 3 && told.SequenceEqual([code, code]), "Le rappel refusé par « " + code + " » doit être relu.");
            Require((await Ask("glpi-conversation-window", 1, () => new EndOfStreamException("Un texte de la conversation.")))["lecture"]!.GetValue<int>() == 2,
                "Un processus arrêté sans réponse n’a rien dit : la lecture est refaite.");
            Require(await DeclinedAsync("glpi-recall", 3, Refusal("journal_busy")) && asked == 3, "Trois lectures au plus : le refus est ensuite rendu tel quel.");
            Require(await DeclinedAsync("glpi-recall", 1, Refusal("host_callback_unconfirmed")) && asked == 1, "Un droit ou une source que l’application n’a pas confirmés ne sont pas redemandés.");
            Require(await DeclinedAsync("glpi-recall", 1, () => new TimeoutException()) && asked == 1, "Un délai dépassé n’en ouvre pas un deuxième.");
            Require((await Ask("glpi-capture", 1, Refusal("journal_busy")))["lecture"]!.GetValue<int>() == 2, "Un échange garde son identité : le conserver de nouveau ne le double pas.");
            Require(await DeclinedAsync("glpi-capture", 1, Refusal("conversation_capture_source_changed")) && asked == 1, "Un échange dont la source a changé n’est pas conservé.");
            Require(await DeclinedAsync("forget-apply", 1, Refusal("journal_busy")) && asked == 1, "Un effacement n’est jamais rejoué.");
            using var stopped = new CancellationTokenSource(); stopped.Cancel();
            try { await Ask("glpi-recall", 1, Refusal("journal_busy"), stopped.Token); throw new InvalidOperationException("« Arrêter » doit arrêter la nouvelle lecture."); }
            catch (OperationCanceledException) { Require(asked == 1 && told.Count == 0, "« Arrêter » arrête aussi la nouvelle lecture."); }
            Require(RelaisKbza.Reason(new InvalidDataException("Un texte de la conversation.")) == nameof(InvalidDataException), "Le journal de l’application ne garde aucun texte de la conversation.");
        })
    ];

    private static void Require(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal string KeepRelaisConversationFixture(TimeSpan unused)
        {
            _preferredAudience = "tech";
            var chat = new RelaisConversation { Installation = ObjectIdentity.Installation(Settings.PortalUrl), Profile = Settings.ActiveSourceId,
                Audience = "tech", Revision = Revision, LastUse = DateTimeOffset.UtcNow - unused };
            _relaisChats[chat.Id] = chat;
            return chat.Id;
        }
        internal bool HoldsRelaisConversationFixture(string conversation) => FindRelaisConversation(conversation) is not null;
        internal static TimeSpan RelaisConversationLifeFixture(string audience) => RelaisConversationLife(audience);
    }
}
