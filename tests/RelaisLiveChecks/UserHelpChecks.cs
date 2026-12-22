using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class UserHelpChecks
{
    internal const string PublicSolution = "Le câble USB a été rebranché. L’imprimante fonctionne de nouveau.";
    internal const string PrivateTitle = "Référence privée poste 42 · Imprimante USB";
    private static string H(string value) => System.Net.WebUtility.HtmlEncode(value);
    internal static string TicketList(Uri uri)
    {
        var query = TicketReferenceResolver.ParseQuery(uri).ToDictionary(pair => pair.Key, pair => pair.Value);
        string Q(int index, string part) => query.GetValueOrDefault("criteria[" + index + "][" + part + "]") ?? "";
        static string Select(string name, string selected, params (string Key, string Text)[] options) => "<select name='" + H(name) + "'>"
            + string.Concat(options.Select(option => "<option value='" + H(option.Key) + "' " + (selected == option.Key ? "selected" : "") + ">" + H(option.Text) + "</option>")) + "</select>";
        var controls = ""; var id = "";
        for (var index = 0; index < Math.Max(1, query.Keys.Count(key => key.EndsWith("[field]", StringComparison.Ordinal))); index++)
        {
            var prefix = "criteria[" + index + "]"; var field = Q(index, "field"); var value = Q(index, "value");
            if (field.Length == 0) { field = "12"; value = "notold"; }
            controls += Select(prefix + "[field]", field, ("1", "Titre"), ("2", "ID"), ("12", "Statut"));
            if (index > 0) controls += Select(prefix + "[link]", Q(index, "link"), ("AND", "Et"));
            controls += Select(prefix + "[searchtype]", Q(index, "searchtype") is { Length: > 0 } operation ? operation : "equals",
                field == "2" ? [("contains", "est")] : [("equals", "est")]);
            controls += field == "12" ? Select(prefix + "[value]", value, ("all", "Tous"), ("notold", "Actifs"), ("old", "Résolus et clos"), ("5", "Résolu"), ("6", "Clos"))
                : "<input name='" + prefix + "[value]' value='" + H(value) + "'>";
            if (field == "2") id = value;
        }
        var found = id.Length == 0 || id == "42";
        return "<form name=searchformticket method=get action='ticket.php'>" + controls + "<input name=is_deleted type=hidden value=0><a class=search-reset href='ticket.php?reset=reset'>Recommencer</a></form>"
            + "<form data-search-itemtype=Ticket data-start=0 data-limit=30 data-count=" + (found ? 1 : 0) + "><table class=search-results><thead><tr><th data-searchopt-id=1>Titre</th><th data-searchopt-id=12>Statut</th></tr></thead><tbody>"
            + (found ? "<tr><td><a href='ticket.form.php?id=42'>" + H(PrivateTitle) + "</a></td><td>Clos</td></tr>" : "") + "</tbody></table></form>";
    }
    internal static string TicketDetail(bool published) => "<div id=itil-form role=tabpanel><form name=form action='ticket.form.php?id=42'><input type=hidden name=id value=42>"
        + "<label for=name>Titre</label><input id=name name=name value='" + H(PrivateTitle) + "'></form><div class='timeline_history'>"
        + "<div class=h_item><div class='h_content ITILContent'><div class=rich_text_container>Diagnostic technique privé 42.</div></div></div>"
        + "<div class=h_item><span class='h_date'>2026-12-01 08:40:00</span><div class='h_content ITILFollowup'><div class=rich_text_container>SUIVI_NON_MARQUE_INTERNE : le pilote USB a été réinstallé. L’imprimante fonctionne de nouveau.</div></div></div>"
        + "<div class=h_item data-visibility='unrecognized'><span class='h_date'>2026-12-01 08:45:00</span><div class='h_content ITILFollowup'><div class=rich_text_container>SUIVI_AMBIGU_INTERNE : le port USB a été réinitialisé. L’imprimante fonctionne de nouveau.</div></div></div>"
        + "<div class=h_item data-visibility='" + (published ? "public" : "private") + "'><div class='h_content ITILSolution'><div class=rich_text_container>"
        + H(PublicSolution) + "</div></div></div></div></div>";
    /// <summary>What was wrong, said as it goes: the caller fails at the end of the journey.</summary>
    internal static readonly List<string> Missed = [];
    internal static async Task RunAsync(PilotApplication app, Func<string, object, Task<JsonElement>> call, Action<string> mode, Action<string> who,
        string scratch, Func<int> requests, Func<int> ticketPages, bool withHarness)
    {
        string seen = "";
        var asking = call;
        call = async (name, input) => { var told = await asking(name, input); if (name == "relais.agent.ask") seen = told.GetRawText(); return told; };
        void Require(bool value, string message)
        {
            if (value) { Console.WriteLine("PASS User help · " + message); return; }
            Missed.Add(message); Console.WriteLine("FAIL User help · " + message + " · dernière réponse " + seen);
        }
        Task<JsonElement> Ask(string question = "Mon imprimante USB ne fonctionne plus", bool useModel = true) => call("relais.agent.ask", new { question, useModel, sheets = false, requestId = "user-help" });
        var reply = await Ask(useModel: false);
        var chat = reply.GetProperty("conversationId").GetString()!;
        var ordinary = app.UserHelpCurrentCaptureFixture(chat).EnumerateArray().ToArray();
        Require(ordinary.Length == reply.GetProperty("sources").GetArrayLength() && ordinary.Length == 2
            && ordinary.All(source => source.GetProperty("ticket").GetString() == "" && source.GetProperty("document").GetString() == ""
                && RelaisHelpReceipt.Read(source.GetProperty("help").GetString()) is { Kind: "faq", Query.Length: > 0, Passage: "Rebranchez le câble USB." })
            && await app.UserHelpVisibleFixture(ordinary[0]), "sans modèle ni OpenCode : les FAQ affichées portent leurs vrais reçus et restent rappelables");
        mode("unpublished");
        Require(!await app.UserHelpVisibleFixture(ordinary[0]) && !await app.UserHelpVisibleFixture(ordinary[1]),
            "sans modèle : les anciens passages sont masqués dès que la publication est retirée");
        Require(!await app.UserHelpVisibleFixture(JsonSerializer.SerializeToElement(new { key = "S1", ticket = "", document = "", conversation = "" })),
            "ancien reçu utilisateur S1 sans provenance : masqué, sans effacement du message");
        var prompts = new List<(string Kind, string Text)>();
        try
        {
            app.ScriptRelaisModelFixture((kind, text, _) =>
            {
                prompts.Add((kind, text));
                return Task.FromResult(kind == "understand" ? """{"objet":"imprimante USB","genre":"suite","recherche":"imprimante USB"}""" : "Utiles : aucun");
            });
            var expiredReply = await call("relais.agent.ask", new { question = "Expliquez simplement", conversationId = chat,
                useModel = true, sheets = false, memory = false, requestId = "ordinary-expired-context" });
            Require(prompts.Any(prompt => prompt.Kind == "understand") && prompts.All(prompt => !prompt.Text.Contains("Rebranchez le câble USB.", StringComparison.Ordinal))
                && expiredReply.GetProperty("sources").GetArrayLength() == 0
                && !expiredReply.GetProperty("answer").GetString()!.Contains("Rebranchez", StringComparison.Ordinal),
                "modèle ordinaire : la FAQ déjà retirée est effacée avant le prompt de compréhension et ne peut pas être racontée à nouveau");
            mode("");
            var fresh = await Ask(useModel: false); prompts.Clear();
            app.ScriptRelaisModelFixture((kind, text, _) =>
            {
                prompts.Add((kind, text));
                if (kind == "understand") mode("unpublished");
                return Task.FromResult(kind == "understand" ? """{"objet":"imprimante USB","genre":"suite","recherche":"imprimante USB"}""" : "Utiles : 1");
            });
            var retold = await call("relais.agent.ask", new { question = "Expliquez simplement", conversationId = fresh.GetProperty("conversationId").GetString(),
                useModel = true, sheets = false, memory = false, requestId = "ordinary-retell-revoked" });
            Require(prompts.Any(prompt => prompt.Kind == "understand" && prompt.Text.Contains("Rebranchez le câble USB.", StringComparison.Ordinal))
                && retold.GetProperty("mode").GetString() == "changed" && retold.GetProperty("sources").GetArrayLength() == 0
                && !retold.GetProperty("answer").GetString()!.Contains("Rebranchez", StringComparison.Ordinal),
                "FAQ retirée pendant la compréhension : même le raccourci de reprise des étapes refuse l’ancien passage");
            mode("");
            fresh = await Ask(useModel: false); prompts.Clear();
            app.ScriptRelaisModelFixture((kind, text, _) =>
            {
                prompts.Add((kind, text));
                if (kind == "write") mode("unpublished");
                return Task.FromResult(kind == "understand" ? """{"objet":"imprimante USB","genre":"suite","recherche":"imprimante USB contrôle"}""" : "Utiles : 1\nRebranchez le câble USB [1].");
            });
            var changed = await call("relais.agent.ask", new { question = "Je veux vérifier mon imprimante USB après cette intervention.", conversationId = fresh.GetProperty("conversationId").GetString(),
                useModel = true, sheets = false, memory = false, requestId = "ordinary-writing-revoked" });
            Require(prompts.Any(prompt => prompt.Kind == "write") && changed.GetProperty("mode").GetString() == "changed"
                && changed.GetProperty("sources").GetArrayLength() == 0 && !changed.GetProperty("answer").GetString()!.Contains("Rebranchez", StringComparison.Ordinal),
                "FAQ retirée pendant la rédaction ordinaire : dépendances précédentes et sources écrites sont refusées avant affichage");
        }
        finally { app.ScriptRelaisModelFixture(null); mode(""); }
        mode("long");
        var longReply = await Ask(useModel: false);
        var longSources = longReply.GetProperty("sources").EnumerateArray().ToArray();
        var longReceipts = app.UserHelpCurrentCaptureFixture(longReply.GetProperty("conversationId").GetString()!).EnumerateArray()
            .Select(source => RelaisHelpReceipt.Read(source.GetProperty("help").GetString())!).ToArray();
        Require(longSources.Length == 2 && longReceipts.Length == 2 && longReceipts.All(receipt => receipt is { Title.Length: > 300, Passage.Length: 1000 })
            && longSources.All(source => longReceipts.Any(receipt => receipt.Passage == source.GetProperty("text").GetString()))
            && !longReply.GetRawText().Contains("QUEUE-HORS-PASSAGE", StringComparison.Ordinal),
            "FAQ longue : la carte affichée et le reçu portent le même extrait complet, titre public de plus de 300 caractères admis");
        mode("");
        var tools = app.UserHelpToolsFixture(chat);
        Task<RelaisToolOutput> Run(RelaisToolbox box, string name, object arguments) => box.RunAsync(name, JsonSerializer.SerializeToElement(arguments), _ => { }, default);
        Require((await Run(tools, RelaisTools.ReadHelp, new { source = "A1" })).Failed, "la lecture ne peut pas précéder la recherche");
        var found = await Run(tools, RelaisTools.SearchHelp, new { question = "imprimante USB" });
        Require(!found.Failed && found.Text.Contains("[A1]", StringComparison.Ordinal) && !found.Text.Contains("Rebranchez", StringComparison.Ordinal)
            && tools.SourceIds.Count == 0 && !tools.Knows("A1"), "recherche FAQ native : titres publics, encore aucune preuve");
        var read = await Run(tools, RelaisTools.ReadHelp, new { source = "A1" });
        Require(!read.Failed && read.Text.Contains("Rebranchez le câble USB.", StringComparison.Ordinal) && await tools.CurrentAsync(default), "A1 relu et publication revérifiée après lecture");
        var captured = app.UserHelpCaptureFixture(chat, tools).EnumerateArray().Single();
        var receipt = RelaisHelpReceipt.Read(captured.GetProperty("help").GetString())!;
        Require(receipt is { Kind: "faq", Title: "Imprimante 1", Passage: "Rebranchez le câble USB." }
            && captured.GetProperty("ticket").GetString() == "" && captured.GetProperty("document").GetString() == ""
            && await app.UserHelpVisibleFixture(captured), "le vrai chemin de capture conserve un reçu FAQ typé, réadmis par lecture native");
        JsonElement Changed(Func<JsonObject, JsonObject> change)
        {
            var source = JsonNode.Parse(captured.GetRawText())!.AsObject();
            return JsonSerializer.SerializeToElement(change(source));
        }
        var count = requests();
        Require(!await app.UserHelpVisibleFixture(Changed(source => { source.Remove("help"); return source; }))
            && !await app.UserHelpVisibleFixture(Changed(source => { source["help"] = 12; return source; }))
            && !await app.UserHelpVisibleFixture(Changed(source => { source["help"] = (receipt with { Schema = "unknown" }).Encode(); return source; }))
            && !await app.UserHelpVisibleFixture(Changed(source => { source["help"] = (receipt with { Owner = new string('0', 64) }).Encode(); return source; }))
            && !await app.UserHelpVisibleFixture(Changed(source => { source["help"] = (receipt with { Installation = "https://elsewhere.invalid" }).Encode(); return source; }))
            && !await app.UserHelpVisibleFixture(Changed(source => { source["help"] = (receipt with { Passage = "Texte falsifié" }).Encode(); return source; }))
            && requests() == count, "reçu absent, type inconnu, autre identité/installation ou empreinte falsifiée : refus avant lecture");
        mode("unpublished");
        Require(!await tools.CurrentAsync(default) && !await app.UserHelpVisibleFixture(captured), "retrait de publication : ni réponse en cours ni historique réadmis");
        app.KeepUserHelpContextFixture(chat, tools);
        var expired = await app.PrepareUserHelpContextFixture(chat);
        Require(expired.Previous.Length == 0 && expired.Dependencies == 0, "ancien A1 révoqué : contexte effacé avant le prochain prompt");
        mode("");
        app.KeepUserHelpContextFixture(chat, tools);
        app.ChangeUserHelpSubjectFixture(chat);
        var newSubject = await app.PrepareUserHelpContextFixture(chat);
        Require(newSubject.Previous.Length == 0 && newSubject.Dependencies == 0,
            "nouveau sujet explicite : l’ancien texte sans fil ni citations ne devient pas un contexte orphelin");
        app.KeepUserHelpContextFixture(chat, tools);
        var continued = await app.PrepareUserHelpContextFixture(chat);
        Require(continued.Previous.Contains("Rebranchez", StringComparison.Ordinal) && continued.Dependencies == 1, "contexte A1 encore publié : reçu conservé comme dépendance du prochain tour");
        mode("unpublished");
        Require(!await continued.Tools.CurrentAsync(default) && app.UserHelpPreviousFixture(chat).Length == 0,
            "ancien A1 retiré pendant la génération suivante : réponse et contexte refusés");
        mode("");
        var sheet = RelaisSheets.All.First();
        var sheetPassage = RelaisHelpReceipt.Excerpt(sheet.Answer);
        var sheetReceipt = receipt with { Kind = "sheet", Source = sheet.Key, Title = sheet.Title, Query = "", Passage = sheetPassage, Sha256 = RelaisMemoryRules.Fingerprint(sheetPassage) };
        Require(await app.UserHelpVisibleFixture(Changed(source => { source["help"] = sheetReceipt.Encode(); return source; }))
            && !await app.UserHelpVisibleFixture(Changed(source => { source["help"] = (sheetReceipt with { Passage = "Texte absent de la fiche.", Sha256 = RelaisMemoryRules.Fingerprint("Texte absent de la fiche.") }).Encode(); return source; })),
            "fiche intégrée : identité, clé et passage exact requis pour le rappel");
        // A solution belongs to its ticket, and the ticket to its requester. Marked as public, and even readable by this session, it is
        // no help for somebody else; nor may a step, a page opened or a wording tell that such a case exists.
        mode("solution");
        var unknown = await Ask(useModel: false);
        await app.KeepUserHelpTicketFixture(PrivateTitle, PublicSolution);
        var opened = ticketPages();
        var known = await Ask(useModel: false);
        Require(new[] { "answer", "steps", "sources", "ticketDraft" }.All(part => known.GetProperty(part).GetRawText() == unknown.GetProperty(part).GetRawText())
            && !known.GetRawText().Contains("rebranch", StringComparison.OrdinalIgnoreCase) && ticketPages() == opened,
            "cas d’autrui conservé sur ce poste : même réponse, mêmes étapes et aucune fiche ouverte, qu’il existe ou non");
        var solutions = app.UserHelpToolsFixture(chat);
        await Run(solutions, RelaisTools.SearchHelp, new { question = "imprimante USB" });
        Require(solutions.Help.All(help => help.Source.Kind is "faq" or "sheet") && !solutions.Help.Any(help => help.Source.Text.Contains("rebranché", StringComparison.Ordinal))
            && ticketPages() == opened, "recherche d’aide : la solution du ticket d’autrui n’est ni proposée ni relue");
        var solutionSource = Changed(source =>
        {
            source["help"] = (receipt with { Kind = "solution", Source = "https://faq.invalid/glpi/front/ticket.form.php?id=42", Title = "", Query = "",
                Passage = PublicSolution, Sha256 = RelaisMemoryRules.Fingerprint(PublicSolution) }).Encode();
            return source;
        });
        Require(!await app.UserHelpVisibleFixture(solutionSource) && ticketPages() == opened, "ancien reçu d’une solution de ticket : masqué, sans rouvrir la fiche");
        mode("solution-private");
        var privateUserReply = await Ask("Mon imprimante USB ne fonctionne plus", useModel: false);
        Require(privateUserReply.GetProperty("sources").GetArrayLength() == 0
            && !privateUserReply.GetRawText().Contains("SUIVI_NON_MARQUE_INTERNE", StringComparison.Ordinal)
            && !privateUserReply.GetRawText().Contains("SUIVI_AMBIGU_INTERNE", StringComparison.Ordinal),
            "profil Utilisateur : ni suivi sans marqueur ni suivi à visibilité ambiguë ne sont exposés");
        mode("");
        var historyCurrent = true; var reads = 0; var publications = new List<bool>();
        var old = new RelaisConversationSource("conversation:old-user", "own-chat", "Imprimante", "user", DateTimeOffset.Parse("2026-12-01T09:00:00Z"),
            "J’avais décrit une panne.", "1", new string('b', 64)) { CorrectionNotice = "Une correction ultérieure précise le câble.", RevisionGraph = "2" };
        var archive = new RelaisConversationArchive((_, _) => Task.FromResult<IReadOnlyList<RelaisConversationSource>>([old]),
            (anchor, _) => { if (anchor != old.Key) throw new InvalidDataException("Unexpected anchor"); reads++; return Task.FromResult<IReadOnlyList<RelaisConversationSource>>([old]); },
            (sources, _) => Task.FromResult(historyCurrent && sources.All(source => source == old)));
        var remembered = app.UserHelpToolsFixture(chat, archive, published =>
        {
            publications.Add(published);
            return [new("own-note", "observation", "L’imprimante est USB.", DateTimeOffset.UnixEpoch)];
        });
        Require((await Run(remembered, RelaisTools.ReadConversation, new { source = "C1" })).Failed && reads == 0, "historique : aucun accès par un repère non trouvé");
        var search = await Run(remembered, RelaisTools.SearchConversations, new { question = "imprimante" });
        var reopened = await Run(remembered, RelaisTools.ReadConversation, new { source = "C1" });
        Require(!search.Failed && !reopened.Failed && reads == 1 && reopened.Text.Contains("2026-12-01", StringComparison.Ordinal)
            && reopened.Text.Contains("déclaration de l’utilisateur", StringComparison.Ordinal) && reopened.Text.Contains(old.CorrectionNotice, StringComparison.Ordinal)
            && await remembered.CurrentAsync(default), "historique propre : lecture, date, rôle et correction conservés");
        Require(!(await Run(remembered, RelaisTools.Recall, new { question = "imprimante" })).Failed && publications.Count > 0 && publications.All(value => value),
            "le vrai délégué de rappel appelle exclusivement publicOnly:true");
        historyCurrent = false;
        Require(!await remembered.CurrentAsync(default), "correction ou oubli de l’historique pendant la réponse : admission refusée");

        if (withHarness)
        {
            app.ScriptRelaisModelFixture((kind, _, _) => Task.FromResult(kind == "understand" ? """{"objet":"imprimante","genre":"recherche","recherche":"imprimante USB"}""" : "Utiles : aucun"));
            app.DecideRelaisFixture(_ => new("", 0, "Indisponible"));
            var engineLog = Path.Combine(scratch, "user-engine.log");
            app.ScriptRelaisHarnessFixture(() => new(RelaisHarnessFakes.Dotnet, [RelaisHarnessFakes.Assembly, RelaisHarnessFakes.AcpSwitch, "journey"],
                RelaisHarnessFakes.Dotnet, [RelaisHarnessFakes.Assembly, RelaisHarnessFakes.EngineSwitch, "ok", engineLog], "poids", Path.Combine(scratch, "user-harness"))
                { Relay = [RelaisHarnessFakes.Dotnet, RelaisHarnessFakes.Assembly, RelaisMcpRelay.Switch] });
            reply = await Ask("Mon imprimante USB ne fonctionne plus [[aide]]");
            var source = reply.GetProperty("sources").EnumerateArray().Single();
            Require(reply.GetProperty("components").GetProperty("opencode").GetProperty("state").GetString() == "used"
                && reply.GetProperty("answer").GetString()!.Contains("Rebranchez le câble USB.", StringComparison.Ordinal)
                && source.GetProperty("help").GetProperty("kind").GetString() == "faq"
                && source.GetProperty("ticketId").GetString() == "" && source.GetProperty("url").GetString() == ""
                && !reply.GetRawText().Contains("glpi-help-receipt", StringComparison.Ordinal), "chat Utilisateur : OpenCode recherche et lit réellement A1, reçu privé absent des cartes");
            var pending = Ask("Mon imprimante USB ne fonctionne plus [[aide-attente]]");
            string? marker = null;
            for (var watch = System.Diagnostics.Stopwatch.StartNew(); marker is null && !pending.IsCompleted; await Task.Delay(25))
            {
                marker = Directory.GetFiles(Path.Combine(scratch, "user-harness"), "aide-lue", SearchOption.AllDirectories).SingleOrDefault();
                if (watch.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("Le faux composant n’a pas confirmé sa lecture.");
            }
            Require(marker is not null, "la révocation attend la lecture A1 effectivement terminée");
            mode("unpublished"); File.WriteAllText(Path.Combine(Path.GetDirectoryName(marker!)!, "aide-continuer"), "continue");
            reply = await pending;
            Require(reply.GetProperty("components").GetProperty("opencode").GetProperty("state").GetString() == "fallback"
                && reply.GetProperty("sources").EnumerateArray().All(item => !item.GetProperty("label").GetString()!.StartsWith("FAQ GLPI · ", StringComparison.Ordinal))
                && !reply.GetProperty("answer").GetString()!.Contains("Rebranchez", StringComparison.Ordinal),
                "publication retirée pendant la génération : réponse non admise et repli explicite sans ancienne source");

            // User-profile optional final-pass fallback: keeps ONLY re-verified published FAQ articles, zero tickets/docs/leads.
            mode("");
            app.ScriptRelaisModelFixture(null);
            app.RelaisFinalPassFixture = true;
            try
            {
                RelaisDraftRequest.FinalPassBudgetOverride = TimeSpan.FromMilliseconds(700);
                var fallbackFaq = await Ask("Mon imprimante USB ne fonctionne plus [[passe-refus]]");
                var fallbackSources = fallbackFaq.GetProperty("sources").EnumerateArray().ToArray();
                Require(fallbackFaq.GetProperty("answer").GetString() == ""
                    && fallbackFaq.GetProperty("draftIssue").GetString()!.Length > 0
                    && fallbackFaq.TryGetProperty("readingsVerified", out var rv) && rv.GetBoolean()
                    && fallbackSources.Length > 0
                    && fallbackSources.All(s => s.GetProperty("verifiedSolution").GetBoolean()
                        && s.GetProperty("label").GetString()!.StartsWith("FAQ GLPI · ", StringComparison.Ordinal)
                        && s.GetProperty("ticketId").GetString() == "" && s.GetProperty("url").GetString() == "")
                    && fallbackFaq.GetProperty("similar").GetArrayLength() == 0
                    && !fallbackFaq.GetRawText().Contains(PrivateTitle, StringComparison.Ordinal),
                    "repli Utilisateur en passe finale : seuls les articles FAQ publiés revérifiés restent exposés, zéro ticket ni piste");
                mode("unpublished");
                var revokedFallback = await Ask("Mon imprimante USB ne fonctionne plus [[passe-refus]]");
                Require(revokedFallback.GetProperty("sources").GetArrayLength() == 0
                    && (!revokedFallback.TryGetProperty("readingsVerified", out var rv2) || !rv2.GetBoolean()),
                    "repli Utilisateur avec FAQ dépubliée : aucun article ni readingsVerified exposé");
            }
            finally
            {
                RelaisDraftRequest.FinalPassBudgetOverride = null;
                app.RelaisFinalPassFixture = false;
                mode("");
            }
            await app.StopHarnessFixtureAsync(); app.ScriptRelaisHarnessFixture(null); app.ScriptRelaisModelFixture(null);
            mode("");
        }
        var sheetSource = Changed(source => { source["help"] = sheetReceipt.Encode(); return source; });
        foreach (var source in new[] { captured, sheetSource })
        {
            who("Aurore"); await call("relais.agent.connect", new { });
            who("Autre compte");
            Require(!await app.UserHelpVisibleFixture(source), "changement serveur sans navigation du portail conservé : " + RelaisHelpReceipt.Read(source.GetProperty("help").GetString())!.Kind + " masqué");
        }
        who("Aurore"); await call("relais.agent.connect", new { });
        await call("profile.select", new { audience = "tech" });
        Require(!await app.UserHelpVisibleFixture(captured, publicScope: false), "un reçu utilisateur ne devient pas un droit du profil technique");
        try { await Run(remembered, RelaisTools.SearchConversations, new { question = "autre sujet" }); }
        catch (RelaisScopeChangedException) { Require(true, "changement de profil : anciennes capacités utilisateur inutilisables"); return; }
        throw new InvalidDataException("Le changement de profil a laissé une ancienne boîte utilisateur active.");
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal RelaisToolbox UserHelpToolsFixture(string conversation, RelaisConversationArchive? archive = null, Func<bool, IReadOnlyList<RelaisMemoryNote>>? episodes = null)
        {
            var chat = FindRelaisConversation(conversation) ?? throw new InvalidOperationException("Missing user conversation");
            var recall = episodes is null ? null : new RelaisRecall(new RelaisMemoryStore(DataPath("user-help-fixture-memory.json")))
            { Owner = RelaisMemoryOwner(), Episodes = (_, published, _, _) => Task.FromResult(episodes(published)) };
            return new RelaisUserTools(this, new(chat, new() { Where = "user", Conversations = archive, Recall = recall }, "imprimante USB", "imprimante USB", false, [], (_, _) => { }, _ => { }));
        }
        internal JsonElement UserHelpCaptureFixture(string conversation, RelaisToolbox box)
        {
            var chat = FindRelaisConversation(conversation)!;
            var previous = chat.Cited;
            try
            {
                chat.Cited = box.Help.Where(help => help.Read).Select(help => ((RelaisUserTools)box).Piece(help.Source)).ToList();
                return UserHelpCurrentCaptureFixture(conversation);
            }
            finally { chat.Cited = previous; }
        }
        internal JsonElement UserHelpCurrentCaptureFixture(string conversation) =>
            JsonSerializer.SerializeToElement(KbzaSources(null, new JsonObject(), live: true, conversation,
                ticketTurn: null, eventHash: RelaisMemoryRules.Fingerprint(conversation + "\nhelp-fixture")), Json);
        internal Task<bool> UserHelpVisibleFixture(JsonElement source, bool publicScope = true) => KbzaSourceVisibleAsync(
            RelaisKbzaScope.Of(ObjectIdentity.Installation(Settings.PortalUrl), publicScope, publicScope ? RelaisMemoryOwner() : ""), source, true, new("", ""), default);
        internal void KeepUserHelpContextFixture(string conversation, RelaisToolbox box)
        {
            var chat = FindRelaisConversation(conversation)!;
            var pieces = box.Help.Where(help => help.Read).Select(help => ((RelaisUserTools)box).Piece(help.Source)).ToList();
            KeepRelaisTurn(chat, "Question précédente", pieces.Single().Source.Help!.Text, pieces);
        }
        internal string UserHelpPreviousFixture(string conversation) => FindRelaisConversation(conversation)?.PreviousAnswer ?? "";
        internal void ChangeUserHelpSubjectFixture(string conversation)
        {
            var chat = FindRelaisConversation(conversation)!;
            // State produced by the existing explicit-new-subject route before either model path is entered.
            chat.Thread = null; chat.Cited = [];
        }
        internal async Task<(string Previous, int Dependencies, RelaisToolbox Tools)> PrepareUserHelpContextFixture(string conversation)
        {
            var chat = FindRelaisConversation(conversation)!;
            var turn = new RelaisTurn(chat, new() { Where = "user" }, "Et ensuite ?", "Et ensuite ?", false, [], (_, _) => { }, _ => { });
            var before = _kbzaObserved.Value;
            _kbzaObserved.Value = [];
            try
            {
                var prior = await RelaisUserContextAsync(turn, default);
                return (chat.PreviousAnswer, _kbzaObserved.Value.Count, new RelaisUserTools(this, turn, prior));
            }
            finally { _kbzaObserved.Value = before; }
        }
        internal async Task KeepUserHelpTicketFixture(string title, string solution)
        {
            var date = DateTimeOffset.Parse("2026-12-01T09:00:00Z");
            var seed = new TicketLibrarySeed { Ticket = new("42", "https://faq.invalid/glpi/front/ticket.form.php?id=42"), Title = title, StatusCode = 6, Status = "Clos",
                LastModifiedRaw = "2026-12-01 09:00:00", LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddDays(1) };
            var result = await TicketLibrary.SaveDetailAsync(seed, new TicketDetailResult
            {
                Ticket = seed.Ticket, Title = title, ReadAt = date.AddDays(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
                { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = [["Solution", "", "Auteur privé", solution, "", "Publique"]], Complete = true } }]
            }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
            if (result.ConflictCreated || result.Document.Conflicts > 0)
                throw new InvalidDataException("Public solution fixture seeded conflicting versions: " + result.Outcome);
        }
    }
}
