using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisFollowUpChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("OpenCode : distinguer une description interrogée d’une description qui contient le symptôme", () =>
        {
            const string symptom = "ERR-742", scope = "service-fictif";
            var title = new RelaisLiveQuery(Text: symptom, StatusGroup: "closed", PreferRecent: true);
            var direct = title with { Description = true };
            var wide = title with { Anywhere = true };
            var hit = new RelaisLiveHit("7", "Incident", "Clos", "https://glpi.invalid/front/ticket.form.php?id=7");
            var page = new RelaisLivePage(1, 0, [hit], "", scope, "https://glpi.invalid/front/ticket.php", DateTimeOffset.UnixEpoch);
            var description = page with { SearchedDescription = true };
            var history = page with { SearchedHistory = true };
            var both = history with { SearchedDescription = true };
            bool Checked(RelaisLiveQuery query, RelaisLivePage result) => PilotApplication.CheckedRelaisSymptom(symptom, scope,
                new Dictionary<RelaisLiveQuery, RelaisLivePage> { [title] = page, [query] = result });
            Require(Checked(direct, description) && Checked(wide, both) && Checked(wide, description),
                "Les deux recherches du même symptôme ont interrogé le titre puis la description.");
            Require(!Checked(wide, page) && !Checked(wide, history) && !Checked(direct, page),
                "Un repli sur le titre ou une recherche de suivis ne confirme pas le champ Description.");
            Require(!Checked(wide with { Text = "ERR-743" }, both) && !Checked(wide with { StatusGroup = "active" }, both)
                && !Checked(wide, both with { Scope = "autre" }) && !Checked(wide, both with { Narrowed = true })
                && !PilotApplication.CheckedRelaisSymptom(symptom, scope, new Dictionary<RelaisLiveQuery, RelaisLivePage> { [wide] = both }),
                "Ne pas associer deux périmètres, filtres ou symptômes distincts, ni compter deux fois une recherche élargie.");
            var mentioned = hit with { Told = "Le client signale err-742 au démarrage." };
            Require(PilotApplication.RelaisDescriptionLead(direct, description, hit) &&
                PilotApplication.RelaisDescriptionLead(wide, both, mentioned), "La description est une piste pour le classement.");
            Require(!PilotApplication.RelaisDescriptionLead(wide, both, hit with { Settled = symptom }) &&
                !PilotApplication.RelaisDescriptionLead(wide, both, hit with { Told = "Autre erreur" }) &&
                !PilotApplication.RelaisDescriptionLead(wide, history, mentioned),
                "La solution seule, un suivi ou un champ absent ne doivent pas être attribués à la description.");
            return Task.CompletedTask;
        }),
        ("Relais actions: une connexion impossible et des coupures gardent des recherches et des précédents distincts", () =>
        {
            const string blocked = "problemes de vpn, connexion impossible";
            const string drops = "La connexion VPN se coupe";
            var search = PilotApplication.ConnectionFixture(blocked, "Impossible de se connecter au VPN");
            Require(search.Terms.SequenceEqual(["vpn"]) && search.History.SequenceEqual(["vpn", "connexion"]),
                "Un seul filtre de titre produit dans GLPI, et les deux termes dans le cache.");
            Require(search.Useful && !search.Unrelated &&
                !PilotApplication.ConnectionFixture(blocked, "Problème VPN").Useful,
                "Un titre générique ne doit pas suffire pour identifier la panne.");
            Require(PilotApplication.ConnectionFixture(blocked, "Déconnexions VPN régulières").Unrelated &&
                PilotApplication.ConnectionFixture(drops, "Connexion VPN impossible").Unrelated &&
                PilotApplication.ConnectionFixture(drops, "Déconnexions VPN régulières").Useful,
                "Une coupure après connexion ne prouve pas une impossibilité de connexion, ni l’inverse.");
            Require(!PilotApplication.ConnectionFixture(blocked, "Déconnexion VPN puis impossible de se reconnecter").Unrelated &&
                PilotApplication.ConnectionFixture(blocked + ", erreur de conformité", "Connexion VPN impossible").Terms[0] == "conformité",
                "Préserver les incidents mixtes et la priorité du diagnostic explicite.");
            foreach (var refused in new[] { "Le VPN ne se connecte pas, mais le réseau fonctionne", "Impossible de se connecter au VPN, mais le réseau local fonctionne",
                "Je n’arrive pas à me connecter au VPN mais le réseau marche", "Le VPN refuse de se connecter mais le réseau fonctionne" })
                Require(!PilotApplication.ConnectionFixture(refused, "Connexion VPN impossible").Unrelated &&
                    PilotApplication.ConnectionFixture(refused, "VPN connecté mais sans accès aux ressources").Unrelated,
                    "Un refus de connexion n’est pas une connexion sans accès : " + refused);
            foreach (var connected in new[] { "Le VPN se connecte mais aucun accès aux ressources", "Le tunnel VPN est monté mais sans accès réseau" })
                Require(!PilotApplication.ConnectionFixture(connected, "VPN connecté mais sans accès aux ressources").Unrelated &&
                    PilotApplication.ConnectionFixture(connected, "Connexion VPN impossible").Unrelated,
                    "Une connexion sans accès n’est pas un refus : " + connected);
            return Task.CompletedTask;
        }),
        ("Relais actions: le fil restauré conserve les tickets montrés et la recherche connectée utilise le titre", async () =>
        {
            var browser = new RelaisResponseBrowser { SupportsDescription = true };
            await using var f = new SessionFixture(browser.Service);
            var key = TicketLibraryRules.Key(new("405", RelaisResponseBrowser.TicketUrl("405")));
            var thread = RelaisThread.After(null, "badge", "Quel ticket ?", "Voici le ticket.", []) with { Shown = [key] };
            Require(f.App.RestoreRelaisThreadFixture(thread)?.Shown.SequenceEqual([key]) == true,
                "Un ticket montré reste disponible après restauration du fil.");
            await f.App.SeedRelaisComposedFixtureAsync("405", "Badge refusé", "Le badge a été remplacé.");
            Require((await f.App.IncidentQueriesFixtureAsync(key)).SequenceEqual(["badge", "Lecteur de badges bloqué"]),
                "Après un refus, la recherche connectée essaie le titre du modèle.");
            Require(browser.TextSearches.Contains(("1", "badge")) && browser.TextSearches.Contains(("21", "badge")) &&
                !browser.Events.Any(item => item.StartsWith("read:", StringComparison.Ordinal)),
                "La recherche doit vérifier le titre et la description dans le portail simulé sans ouvrir de fiche après le refus.");
        }),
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
        internal static (string[] Terms, string[] History, bool Useful, bool Unrelated) ConnectionFixture(string question, string title)
        {
            var focus = new RelaisTitleFocus(question, [question]);
            var intent = new RelaisIncidentFocus(question, true);
            return (focus.Terms, focus.HistoryTerms, intent.UsefulTitle(focus.Evaluate(title), title), intent.Unrelated(title, ""));
        }

        internal RelaisThread? RestoreRelaisThreadFixture(RelaisThread thread) =>
            RelaisThreadOf(JsonSerializer.SerializeToElement(new { thread }, Json));

        internal async Task<List<string>> IncidentQueriesFixtureAsync(string key)
        {
            var ticket = (await TicketLibrary.GetAsync(key))!;
            await TicketLibrary.RelaisSaveDescriptionsAsync(RelaisVectors.Model, [new(key, false, ticket.ContentHash, [127, 1])], default);
            var chat = new RelaisConversation { Installation = ticket.Installation, Profile = Settings.ActiveSourceId, Audience = "tech" };
            var queries = new List<string>();
            var talk = new RelaisTalk
            {
                Rank = (_, texts, _) => Task.FromResult<float[]?>(new float[texts.Count]),
                Vectors = (texts, _) => { queries.AddRange(texts); return Task.FromResult<byte[][]?>([[127, 1]]); },
                Write = (prompt, _, _, _) => Task.FromResult(prompt == RelaisPrompts.Understand
                    ? "recherche | badge | Lecteur de badges bloqué" : "non")
            };
            // Refuse every local candidate so no live ticket is opened.
            await FindRelaisIncidentsAsync(chat, talk, new("badge", []), "Quels tickets parlent du badge ?", [], (_, _) => { }, default);
            return queries;
        }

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
                    return Task.FromResult((failed ? "échec" : conversation.Length > 0 ? "suite" : "recherche") + " | " + subject + " | " + subject);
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
