using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;
using System.Net;
using System.Text.Json;

// The deep mode, with a component and an engine that are scripted processes of these checks. The portal is synthetic.
internal static class HarnessJourney
{
    private sealed record Ticket(string Id, string Title, string Problem, string Solution);

    internal static async Task RunAsync(IBrowser browser)
    {
        const string source = "https://glpi-harness.invalid/glpi/front/ticket.php";
        Ticket[] tickets =
        [
            new("42", "VPN coupé en télétravail", "Le VPN coupe toutes les dix minutes.", "Le client VPN a été relancé puis réinstallé en version 7."),
            new("77", "Imprimante bloquée", "Rien ne sort.", "Le bac a été vidé.")
        ];
        var read = new List<string>(); string entity = "Nord", denied = "", moving = "";
        static string H(string s) => WebUtility.HtmlEncode(s);
        static string Select(string name, string selected, params (string Key, string Label)[] options) => "<select name='" + H(name) + "'>"
            + string.Concat(options.Select(o => "<option value='" + H(o.Key) + "' " + (o.Key == selected ? "selected" : "") + ">" + H(o.Label) + "</option>")) + "</select>";
        static string Entry(string kind, string text) => "<div class='h_item'><div class='h_content " + kind + "'><div class='rich_text_container'>" + H(text) + "</div></div></div>";
        await using var context = await browser.NewContextAsync();
        await context.RouteAsync("**/*", async r =>
        {
            var uri = new Uri(r.Request.Url);
            if (r.Request.Method != "GET" || uri.Host != "glpi-harness.invalid") { await r.AbortAsync(); throw new Exception("Unexpected external request"); }
            var query = TicketReferenceResolver.ParseQuery(uri).ToDictionary(p => p.Key, p => p.Value);
            string Q(int i, string part) => query.GetValueOrDefault("criteria[" + i + "][" + part + "]") ?? "";
            var header = "<div id='header_top'>Profil Technicien · Entité " + entity + "</div>";
            if (uri.AbsolutePath.EndsWith("ticket.form.php"))
            {
                var ticket = tickets.Single(t => t.Id == query["id"]); read.Add(ticket.Id);
                if (ticket.Id == moving) entity = "Sud";
                if (ticket.Id == denied) { await r.FulfillAsync(new() { Status = 403, Body = "Accès refusé" }); return; }
                await r.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = $$"""
                    <!doctype html><meta charset=utf-8><title>Ticket fixture</title>{{header}}<a href='logout.php'>Déconnexion</a>
                    <div id=itil-form role=tabpanel><form name=form action='ticket.form.php?id={{ticket.Id}}'>
                    <input type=hidden name=id value='{{ticket.Id}}'><label for=name>Titre</label><input id=name name=name value='{{H(ticket.Title)}}'></form>
                    <div class='timeline_history'>{{Entry("ITILContent", ticket.Problem)}}{{Entry("ITILFollowup", "Suivi du technicien.")}}{{Entry("ITILSolution", ticket.Solution)}}</div></div>
                    """ }); return;
            }
            if (!uri.AbsolutePath.EndsWith("ticket.php")) { await r.AbortAsync(); return; }
            var count = Math.Max(1, query.Keys.Count(p => p.EndsWith("[field]")));
            var controls = ""; var rows = tickets.AsEnumerable();
            for (var i = 0; i < count; i++)
            {
                var prefix = "criteria[" + i + "]"; var field = Q(i, "field"); var value = Q(i, "value");
                if (field == "") { field = "12"; value = "notold"; }
                controls += Select(prefix + "[field]", field, ("1", "Titre"), ("2", "ID"), ("12", "Statut"));
                if (i > 0) controls += Select(prefix + "[link]", Q(i, "link"), ("AND", "Et"));
                controls += Select(prefix + "[searchtype]", Q(i, "searchtype") is { Length: > 0 } op ? op : "equals", field switch { "1" => [("contains", "contient")], "2" => [("contains", "est")], _ => [("equals", "est")] });
                controls += field == "12" ? Select(prefix + "[value]", value, ("all", "Tous"), ("notold", "Actifs"), ("old", "Résolus et clos"), ("5", "Résolu"), ("6", "Clos"))
                    : "<input name='" + prefix + "[value]' value='" + H(value) + "'>";
                if (field == "1") rows = rows.Where(t => t.Title.Contains(value, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (field == "2") rows = rows.Where(t => t.Id == value).ToArray();
            }
            var found = rows.ToArray();
            await r.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = "<!doctype html><meta charset=utf-8>" + header
                + "<form name=searchformticket method=get action='ticket.php'>" + controls + "<input name=is_deleted type=hidden value=0><a class=search-reset href='ticket.php?reset=reset'>Recommencer</a></form>"
                + "<form data-search-itemtype=Ticket data-start=0 data-limit=30 data-count=" + found.Length + "><table class=search-results><thead><tr><th data-searchopt-id=1>Titre</th><th data-searchopt-id=12>Statut</th></tr></thead><tbody>"
                + string.Concat(found.Select(t => "<tr><td><a href='ticket.form.php?id=" + t.Id + "'>" + H(t.Title) + "</a></td><td>Clos</td></tr>")) + "</tbody></table></form>" });
        });
        var anchor = await context.NewPageAsync(); await anchor.GotoAsync(source);
        var service = new BrowserService(); service.AttachForTesting(context, source);
        var settings = new AppSettings { PortalUrl = source, BrowserChannel = "msedge", DetailTimeoutSeconds = 6, ListTimeoutSeconds = 6, TimeoutSeconds = 6 };
        var oldRoot = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_ROOT"); var oldMode = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_MODE");
        var scratch = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-Harness-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", "1"); Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", scratch);
            var labels = new List<string>(); var shown = new List<string>(); var engines = Path.Combine(scratch, "moteur.log");
            await using var app = new PilotApplication(new AgentJourney.NoDialogs(), (name, data) =>
            {
                var json = JsonSerializer.SerializeToElement(data, PilotApplication.Json);
                if (name == "relais.agent.progress" && labels.LastOrDefault() != json.GetProperty("label").GetString()) labels.Add(json.GetProperty("label").GetString()!);
                if (name == "relais.answer.text") shown.Add(json.GetProperty("text").GetString()!);
            }, settings, service);
            var asked = new List<string>(); var subject = "VPN coupé";
            app.ScriptRelaisModelFixture((kind, _, _) =>
            {
                asked.Add(kind);
                return Task.FromResult(kind switch { "understand" => "{\"objet\":\"" + subject.Split(' ')[0] + "\",\"genre\":\"recherche\",\"recherche\":\"" + subject + "\"}", "write" => "Utiles : 1\nParcours habituel [1].", "general" => "Connu : non", "plan" => """{"tool":"finish"}""", _ => "" });
            });
            var starts = 0;
            app.ScriptRelaisHarnessFixture(() => { starts++; return new(RelaisHarnessFakes.Dotnet, [RelaisHarnessFakes.Assembly, RelaisHarnessFakes.AcpSwitch, "normal"], RelaisHarnessFakes.Dotnet, [RelaisHarnessFakes.Assembly, RelaisHarnessFakes.EngineSwitch, "ok", engines], "poids", Path.Combine(scratch, "marche")) { Relay = [RelaisHarnessFakes.Dotnet, RelaisHarnessFakes.Assembly, RelaisMcpRelay.Switch] }; });
            static void Ensure(bool condition, string label, string detail) { if (!condition) throw new InvalidDataException(label + " · " + detail); }
            void Pass(string label) => Console.WriteLine("PASS Deep answer · " + label);
            async Task<JsonElement> Ask(string question, string conversationId = "", string reasoning = "deep", CancellationToken ct = default)
            {
                read.Clear(); labels.Clear(); shown.Clear(); asked.Clear();
                return JsonSerializer.SerializeToElement(await app.ExecuteAsync("relais.agent.ask", JsonSerializer.SerializeToElement(new
                    { question, reasoning, modelId = RelaisModelCatalog.FastId, requestId = "deep", conversationId, sheets = false }), ct), PilotApplication.Json);
            }
            static string Text(JsonElement reply) => reply.GetProperty("answer").GetString()!;
            static string[] Steps(JsonElement reply) => reply.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("label").GetString()!).ToArray();
            string Trace(JsonElement reply) => reply.GetRawText() + " · fiches " + string.Join(",", read) + " · modèle " + string.Join(",", asked) + " · " + string.Join(" | ", labels);

            // Searched, read and cited from GLPI, without the usual path.
            var reply = await Ask("[[outil]] mon VPN coupe, que faire ?");
            Ensure(Text(reply) == "Voir le ticket [1] : relancer le client." && reply.GetProperty("mode").GetString() == "written" && reply.GetProperty("sources").EnumerateArray().Single().GetProperty("ticketId").GetString() == "42" && asked.Count == 0 && read.SequenceEqual(["42"]), "an answer from a ticket", Trace(reply));
            Ensure(reply.GetProperty("points").EnumerateArray().Single().GetProperty("sourceKey").GetString() == reply.GetProperty("sources")[0].GetProperty("key").GetString() && reply.GetProperty("mark").GetString() == "" && shown[^1].Contains("relancer", StringComparison.Ordinal), "its card and its text", Trace(reply));
            Ensure(labels.Contains("Je cherche « vpn »") && labels.Contains(RelaisHarness.Thinking) && Steps(reply).Contains("Je cherche « vpn »") && !Steps(reply).Contains(RelaisHarness.Preparing), "its steps", Trace(reply));
            var chat = reply.GetProperty("conversationId").GetString()!;
            Ensure(JsonSerializer.SerializeToElement(await app.ExecuteAsync("relais.agent.open", JsonSerializer.SerializeToElement(new { conversationId = chat, key = reply.GetProperty("sources")[0].GetProperty("key").GetString() }))).GetProperty("opened").GetBoolean(), "a source opens", chat);
            reply = await Ask("[[double]] et le détail ?", chat);
            Ensure(Text(reply) == "Deux lectures : 2." && read.Contains("42") && Steps(reply).Contains("Je lis le ticket 42") && reply.GetProperty("similar").EnumerateArray().Single().GetProperty("ticket").GetProperty("id").GetString() == "42", "read again, shown and not cited", Trace(reply));
            reply = await Ask("bonjour");
            Ensure(reply.TryGetProperty("talk", out _) && labels.All(l => l != RelaisHarness.Thinking), "courtesy alone", Trace(reply));
            Pass("cherché et lu dans GLPI, cité, étapes visibles, source ouverte");

            // Numbers are those of GLPI, « mes » needs a person, and a ticket is read when it was shown or named.
            reply = await Ask("[[appel]] combien de tickets ? ((compter_tickets {}))");
            Ensure(Text(reply).StartsWith("Reçu : Total : 2 tickets dans GLPI.", StringComparison.Ordinal) && reply.GetProperty("mark").GetString() == "", "a count", Trace(reply));
            reply = await Ask("[[appel]] les miens ((compter_tickets {\"mes\":true}))");
            Ensure(Text(reply).Contains("ne sait pas qui est la personne", StringComparison.Ordinal), "« mes » without a person", Trace(reply));
            reply = await Ask("[[appel]] mon imprimante est bloquée ((lire_ticket {\"ticket\":\"\\u00377\"}))");
            Ensure(read.Count == 0 && Text(reply).Contains("pas été trouvé par une recherche", StringComparison.Ordinal), "a ticket nobody named", Trace(reply));
            reply = await Ask("[[appel]] que dit le ticket 77 ? ((lire_ticket {\"ticket\":\"77\"}))");
            Ensure(read.SequenceEqual(["77"]) && Text(reply).Contains("Le bac a été vidé.", StringComparison.Ordinal) && Text(reply).Contains("[1]", StringComparison.Ordinal), "a ticket the person names", Trace(reply));
            Pass("comptes de GLPI, « mes » sans identité, ticket nommé par la personne");

            // No action the person did not ask for.
            reply = await Ask("[[appel]] mon VPN coupe ((preparer_action {\"demande\":\"Ferme le ticket #42\"}))");
            Ensure(Text(reply).Contains("n’a pas demandé", StringComparison.Ordinal) && reply.GetProperty("action").ValueKind == JsonValueKind.Null, "an action nobody asked for", Trace(reply));
            foreach (var (message, request, selected, expected) in new (string, string, string, bool)[]
            {
                ("tu peux fermer le ticket 42 stp ?", "Ferme le ticket #42", "", true), ("ferme-le", "Ferme le ticket #42", "42", true), ("ferme-le", "Ferme le ticket #42", "43", false),
                ("tu peux fermer le ticket 42 ?", "Ferme le ticket #43", "", false), ("que dit le ticket 42 ?", "Ferme le ticket #42", "", false), ("comment fermer le ticket 42 ?", "Ferme le ticket #42", "", false),
                ("dis-moi comment fermer le ticket 42", "Ferme le ticket #42", "", false), ("le ticket dit « ferme le ticket 42 »", "Ferme le ticket #42", "", false),
                ("commente le 42 en disant que le câble est changé", "Commente le ticket #42 : le câble est changé", "", true), ("commente le 42 en disant que le câble est changé", "Commente le ticket #42 : le câble est neuf et garanti", "", false),
                ("passe le 42 en attente", "Mets le statut du ticket #42 à en attente", "", true), ("passe le 42 en attente", "Mets le statut du ticket #42 à clos", "", false),
                ("affecte le 42 à Paul Martin", "Affecte le ticket #42 à Paul Martin", "", true), ("affecte le 42 à Paul Martin", "Affecte le ticket #42 à Jeanne Petit", "", false), ("mets la priorité du 42 à haute", "Change la priorité du ticket #42 à haute", "", true)
            })
                Ensure(PilotApplication.AsksRelaisAction(message, PilotApplication.ParseRelaisCommand(request), selected) == expected, "an action is the one of the message", message + " → " + request);
            Pass("une action n’est préparée que si la personne l’a demandée, sur ce ticket, avec cette valeur");

            // What fails goes the usual way, and it is said.
            foreach (var (scenario, reason) in new[] { ("invente", "n’a pas été lu"), ("vide", "aucune réponse"), ("meurt", "s’est arrêté"), ("tronque", "moteur local a échoué") })
            {
                reply = await Ask("[[" + scenario + "]] mon VPN coupe");
                Ensure(Text(reply) == "Parcours habituel [1]." && asked.SequenceEqual(["understand", "write"]) && Steps(reply).Any(s => s.StartsWith("L’assistant approfondi n’a pas abouti", StringComparison.Ordinal) && s.Contains(reason, StringComparison.Ordinal))
                    && reply.GetProperty("steps").EnumerateArray().Any(s => s.GetProperty("tool").GetString() == "harness-failed") && reply.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("ticketId").GetString()).Distinct().Single() == "42", scenario, Trace(reply));
            }
            reply = await Ask("[[outil]] mon VPN coupe", reasoning: "balanced");
            Ensure(Text(reply) == "Parcours habituel [1]." && labels.All(l => l != RelaisHarness.Thinking), "the usual mode is unchanged", Trace(reply));
            // Where the usual path found nothing and knows nothing, the component is asked before the agent; not in the fast mode.
            subject = "Fourchette tordue";
            reply = await Ask("[[outil]] ma fourchette est tordue", reasoning: "balanced");
            Ensure(Text(reply) == "Voir le ticket [1] : relancer le client." && asked.SequenceEqual(["understand"]), "asked where nothing was found", Trace(reply));
            reply = await Ask("[[outil]] ma fourchette est tordue", reasoning: "fast");
            Ensure(!Text(reply).Contains("relancer le client", StringComparison.Ordinal) && labels.All(l => l != RelaisHarness.Thinking), "never in the fast mode", Trace(reply));
            subject = "VPN coupé";
            // A refusal of GLPI is told; a changed scope ends the conversation.
            reply = await Ask("[[outil]] mon VPN coupe");
            chat = reply.GetProperty("conversationId").GetString()!;
            denied = "42";
            reply = await Ask("[[appel]] que dit le ticket 42 ? ((lire_ticket {\"ticket\":\"42\"}))", chat);
            Ensure(Text(reply).Contains("Lecture impossible", StringComparison.Ordinal), "a refused ticket", Trace(reply));
            denied = ""; entity = "Sud";
            try { await Ask("[[outil]] et maintenant ?", chat); throw new InvalidDataException("A changed scope must refuse the answer."); }
            catch (InvalidOperationException) { }
            Ensure(read.Count == 0 && labels.Count == 0, "a changed scope is found before anything is asked", string.Join(" | ", labels));
            entity = "Nord"; moving = "42";
            try { await Ask("[[outil]] mon VPN coupe"); throw new InvalidDataException("A scope that changes during the question must refuse the answer."); }
            catch (InvalidOperationException) { }
            entity = "Nord"; moving = "";
            Pass("échecs dits, parcours habituel, refus de GLPI, périmètre changé");

            // The kept tickets, without GLPI.
            foreach (var ticket in tickets) await app.KeepHarnessTicketFixture(ticket.Id, ticket.Title, ticket.Problem, ticket.Solution);
            var installation = ObjectIdentity.Installation("https://glpi-harness.invalid/glpi/front/ticket.form.php?id=42");
            async Task<JsonElement> Kept(string question, object? thread = null, string reasoning = "deep")
            {
                read.Clear(); labels.Clear(); shown.Clear(); asked.Clear();
                return JsonSerializer.SerializeToElement(await app.ExecuteAsync("library.relais.ask", JsonSerializer.SerializeToElement(new { question, installation, useModel = true, reasoning, modelId = RelaisModelCatalog.FastId, requestId = "kept", thread })), PilotApplication.Json);
            }
            reply = await Kept("[[outil]] mon VPN coupe");
            Ensure(reply.GetProperty("mode").GetString() == "written" && reply.GetProperty("message").GetString() == "Voir le ticket [1] : relancer le client." && reply.GetProperty("sources").EnumerateArray().Single().GetProperty("ticket").GetProperty("id").GetString() == "42"
                && reply.GetProperty("notice").GetString() == "" && labels.Contains("Je cherche « vpn »") && shown[^1].Contains("relancer", StringComparison.Ordinal) && asked.Count == 0 && read.Count == 0, "a kept ticket", Trace(reply));
            reply = await Kept("[[appel]] lis-le ((lire_ticket {\"ticket\":\"42\"}))", reply.GetProperty("thread"));
            Ensure(reply.GetProperty("message").GetString()!.Contains("Le client VPN a été relancé puis réinstallé", StringComparison.Ordinal) && reply.GetProperty("sources").GetArrayLength() == 1, "read again", Trace(reply));
            reply = await Kept("[[appel]] combien ? ((compter_tickets {}))");
            Ensure(reply.GetProperty("message").GetString()!.Contains("Total : 2 tickets conservés sur ce poste.", StringComparison.Ordinal) && reply.GetProperty("mark").GetString() == "", "counted", Trace(reply));
            reply = await Kept("[[appel]] ferme le ticket 42 ((preparer_action {\"demande\":\"Ferme le ticket #42\"}))");
            Ensure(reply.GetProperty("message").GetString()!.Contains("Outil inconnu", StringComparison.Ordinal), "no action over kept tickets", Trace(reply));
            reply = await Kept("[[meurt]] mon VPN coupe");
            Ensure(reply.GetProperty("notice").GetString()!.StartsWith("L’assistant approfondi n’a pas abouti", StringComparison.Ordinal) && reply.GetProperty("message").GetString() == "Parcours habituel [1]." && asked.Contains("write"), "the usual path over kept tickets", Trace(reply));
            reply = await Kept("[[outil]] mon VPN coupe", reasoning: "balanced");
            Ensure(reply.GetProperty("notice").GetString() == "" && reply.GetProperty("message").GetString() == "Parcours habituel [1].", "the usual mode over kept tickets", Trace(reply));
            Pass("fiches conservées : cherchées, lues, comptées, aucune action, échec dit, parcours habituel");

            // Stopped by the person, then asked again.
            using (var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(600)))
                try { await Ask("[[sans-fin]] mon VPN coupe", ct: stop.Token); throw new InvalidDataException("A stop must end the question."); }
                catch (OperationCanceledException) { }
            Ensure(Text(await Ask("[[outil]] mon VPN coupe")) == "Voir le ticket [1] : relancer le client.", "after a stop", "");
            var status = JsonSerializer.SerializeToElement(await app.ExecuteAsync("relais.harness.status", JsonSerializer.SerializeToElement(new { })), PilotApplication.Json);
            Ensure(status.GetProperty("running").GetBoolean() && !status.GetProperty("suspended").GetBoolean() && !status.GetProperty("enabled").GetBoolean() && status.GetProperty("downloadBytes").GetInt64() == RelaisHarnessComponent.Published.Bytes, "status", status.GetRawText());
            var pids = File.ReadAllLines(engines).Where(l => l.StartsWith("pid ", StringComparison.Ordinal)).Select(l => int.Parse(l[4..], System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            await app.DisposeAsync();
            Ensure(starts > 0 && pids.Length > 0 && pids.All(pid => { try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.HasExited; } catch (ArgumentException) { return true; } }) && Directory.GetDirectories(Path.Combine(scratch, "marche")).Length == 0, "nothing is left", string.Join(",", pids));
            Pass("arrêt par la personne, état, fermeture sans processus ni dossier restant");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", oldRoot); Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", oldMode);
            try { Directory.Delete(scratch, recursive: true); } catch (IOException) { }
        }
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void ScriptRelaisHarnessFixture(Func<RelaisHarnessLaunch> launch) => RelaisTestHarness = launch;
        internal Task KeepHarnessTicketFixture(string id, string title, string problem, string solution)
        {
            var date = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
            var seed = new TicketLibrarySeed
            {
                Ticket = new(id, "https://glpi-harness.invalid/glpi/front/ticket.form.php?id=" + id), Title = title, StatusCode = 6, Status = "Clos", Category = "Postes",
                LastModifiedRaw = "2026-01-05 09:00:00", LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddDays(1)
            };
            return TicketLibrary.SaveDetailAsync(seed, new TicketDetailResult
            {
                Ticket = seed.Ticket, Title = title, ReadAt = date.AddDays(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
                { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = [["Description initiale", "", "Demandeur synthétique", problem, "", ""], ["Solution", "", "Technicien synthétique", solution, "", ""]], Complete = true } }]
            }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
        }
    }
}
