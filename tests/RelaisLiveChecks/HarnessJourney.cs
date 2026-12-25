using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;
using System.Net;
using System.Text.Json;

// Every reasoning mode, with a component and an engine that are scripted processes of these checks. The portal is synthetic.
internal static class HarnessJourney
{
    private sealed record Ticket(string Id, string Title, string Problem, string Solution);

    private sealed class Shutdown(Func<Task> close) : IAsyncDisposable
    {
        private Task? closing;
        public ValueTask DisposeAsync() => new(closing ??= close());
    }

    private static async Task BlockedWarmAsync()
    {
        // Hold Inference while the usual path takes the engine back, before any new process can start.
        using var release = new ManualResetEventSlim();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await RelaisLocalModel.HandOverAsync(() => { held.TrySetResult(); release.Wait(limit.Token); }, limit.Token);
        var unload = Task.Run(() => RelaisLocalModel.UnloadAsync(limit.Token));
        try
        {
            await held.Task.WaitAsync(limit.Token);
            using var harness = new RelaisHarness(() => new("", [], "", [], "poids", ""), new() { Engine = TimeSpan.FromMilliseconds(250) });
            var warm = harness.WarmAsync(RelaisToolbox.Names, limit.Token);
            var question = harness.AskAsync("Essai", "", new RelaisHarnessFakes.Tools(), _ => { }, null, limit.Token);
            await warm.WaitAsync(limit.Token);
            var result = await question.WaitAsync(limit.Token);
            if (result.Stop != RelaisHarnessStop.Engine || harness.Running || harness.Failures != 1)
                throw new InvalidDataException("Le préchauffage doit rendre la main et seule la question doit signaler le moteur indisponible.");
        }
        finally { release.Set(); await unload.WaitAsync(limit.Token); }
    }

    internal static async Task RunAsync(IBrowser browser)
    {
        const string source = "https://glpi-harness.invalid/glpi/front/ticket.php";
        const string vpnSolution = "Le client VPN a été relancé puis réinstallé en version 7.";
        const string vpnQuoted = "Voici les passages vérifiés des sources trouvées.\n\n« " + vpnSolution + " » [1]";
        const string sourcesOnly = "Voici les passages vérifiés des sources trouvées.";
        Ticket[] tickets =
        [
            new("42", "VPN coupé en télétravail", "Le VPN coupe toutes les dix minutes.", vpnSolution),
            new("77", "Imprimante bloquée", "Rien ne sort.", "Le bac a été vidé.")
        ];
        // GLPI stops answering for good once the ticket « falling » is opened: « 503 », « connectionrefused », or « login » where its session is over.
        var read = new List<string>(); string entity = "Nord", denied = "", moving = "", falling = "", outage = "", way = "";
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
            if (falling.Length > 0 && query.GetValueOrDefault("id") == falling) outage = way;
            if (outage == "connectionrefused") { await r.AbortAsync(outage); return; }
            if (outage.Length > 0)
            {
                await r.FulfillAsync(new() { Status = outage == "503" ? 503 : 200, ContentType = "text/html; charset=utf-8", Body = "<!doctype html><meta charset=utf-8>" + (outage == "503" ? "<h1>Service indisponible</h1>"
                    : "<form method=post action='login.php'><input name=login_name><input type=password name=login_password><button>Se connecter</button></form>") }); return;
            }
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
            var labels = new List<string>(); var shown = new List<string>(); var components = new List<JsonElement>(); var engines = Path.Combine(scratch, "moteur.log"); var ended = 0;
            var lastQuestion = "";
            var app = new PilotApplication(new AgentJourney.NoDialogs(), (name, data) =>
            {
                var json = JsonSerializer.SerializeToElement(data, PilotApplication.Json);
                lock (labels)
                {
                    if (name == "relais.agent.progress" && labels.LastOrDefault() != json.GetProperty("label").GetString()) labels.Add(json.GetProperty("label").GetString()!);
                    if (name == "relais.components") components.Add(json);
                }
                if (name == "relais.answer.text") shown.Add(json.GetProperty("text").GetString()!);
                if (name == "relais.scope.changed") ended++;
            }, settings, service);
            await using var shutdown = new Shutdown(() => Stop("Fermeture de l’application", _ => app.DisposeAsync().AsTask()));
            var asked = new List<string>(); var subject = "VPN coupé"; var takes = false;
            Func<string, string, CancellationToken, Task<string>> usual = async (kind, _, ct) =>
            {
                asked.Add(kind);
                // As a generation of the usual path does: the engine lent to the component is taken back first.
                if (takes) await RelaisLocalModel.UnloadAsync(ct);
                return kind switch { "understand" => "{\"objet\":\"" + subject.Split(' ')[0] + "\",\"genre\":\"recherche\",\"recherche\":\"" + subject + "\"}", "write" => "Utiles : 1\nParcours habituel [1].", "general" => "Connu : non", "plan" => """{"tool":"finish"}""", "same" => "oui", _ => "" };
            };
            app.ScriptRelaisModelFixture(usual);
            var starts = 0;
            RelaisHarnessLaunch Launch() { starts++; return new(RelaisHarnessFakes.Dotnet, [RelaisHarnessFakes.Assembly, RelaisHarnessFakes.AcpSwitch, "journey"], RelaisHarnessFakes.Dotnet, [RelaisHarnessFakes.Assembly, RelaisHarnessFakes.EngineSwitch, "ok", engines], "poids", Path.Combine(scratch, "marche")) { Relay = [RelaisHarnessFakes.Dotnet, RelaisHarnessFakes.Assembly, RelaisMcpRelay.Switch] }; }
            app.ScriptRelaisHarnessFixture(Launch);
            // What the decision model reads is said here, the same everywhere: only the Windows pack carries it.
            app.DecideRelaisFixture(_ => new("", 0, "Indisponible"));
            // The journey goes on after a miss, so that one run says everything that is wrong. It fails at its end.
            var missed = new List<string>(); var told = 0;
            void Ensure(bool condition, string label, string detail)
            {
                if (condition) return;
                missed.Add(label);
                Console.WriteLine("FAIL OpenCode answer · " + label + " · " + detail);
            }
            void Pass(string label) { if (missed.Count == told) Console.WriteLine("PASS OpenCode answer · " + label); told = missed.Count; }
            var chatModels = new[] { RelaisModelCatalog.DistilledId, RelaisModelCatalog.MediumId, RelaisModelCatalog.Qwen4Iq2Id, RelaisModelCatalog.Qwen4Iq3Id, RelaisModelCatalog.Qwen4Id }.Concat(RelaisModelCatalog.TrialIds).ToArray();
            Ensure(RelaisModelCatalog.ChatIds.SequenceEqual(chatModels)
                && chatModels.All(id => PilotApplication.RelaisHarnessFits(RelaisModelCatalog.Language(id))),
                "OpenCode orchestre les modèles de conversation", string.Join(", ", chatModels));
            Ensure(RelaisModelCatalog.Language(RelaisModelCatalog.FastId).Quotes,
                "Le 2B conserve ses réponses par extraction", "l’orchestration ne qualifie pas sa rédaction libre");
            Pass("OpenCode orchestre les modèles proposés ; le 2B conserve ses réponses par extraction");
            int Pid() => File.Exists(engines) ? File.ReadAllLines(engines).Where(l => l.StartsWith("pid ", StringComparison.Ordinal)).Select(l => int.Parse(l[4..], System.Globalization.CultureInfo.InvariantCulture)).LastOrDefault() : 0;
            // Start the clock outside the call: starting and stopping children can block before the first await.
            async Task<T> Within<T>(string operation, Func<CancellationToken, Task<T>> run, CancellationToken ct = default)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var token = stop.Token;
                try { return await Task.Run(() => run(token)).WaitAsync(limit.Token); }
                catch (OperationCanceledException) when (limit.IsCancellationRequested)
                {
                    string detail;
                    lock (labels) detail = "étapes " + string.Join(" | ", labels) + " · OpenCode " + (components.Count == 0 ? "inconnu" : State(components[^1]));
                    _ = stop.CancelAsync();
                    string pid;
                    try { pid = Pid().ToString(System.Globalization.CultureInfo.InvariantCulture); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or OverflowException) { pid = "illisible"; }
                    var message = operation + " hors délai (2 min) · question « " + lastQuestion + " » · " + detail + " · moteur PID " + pid;
                    Console.Error.WriteLine(message);
                    throw new TimeoutException(message);
                }
            }
            Task Stop(string operation, Func<CancellationToken, Task> stop) => Within(operation, async token => { await stop(token); return true; });
            async Task UntilAsync(Func<Task<bool>> condition, string label)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try { while (!await Task.Run(condition).WaitAsync(limit.Token)) await Task.Delay(50, limit.Token); }
                catch (OperationCanceledException) when (limit.IsCancellationRequested) { Ensure(false, label, "15 s · moteur PID " + Pid() + " · " + string.Join(" | ", labels)); }
            }
            Task<JsonElement> Question(string operation, string question, object args, CancellationToken ct = default)
            {
                lastQuestion = question;
                read.Clear(); labels.Clear(); shown.Clear(); asked.Clear(); components.Clear();
                return Within(operation, async token => JsonSerializer.SerializeToElement(await app.ExecuteAsync(operation, JsonSerializer.SerializeToElement(args), token), PilotApplication.Json), ct);
            }
            Task<JsonElement> Ask(string question, string conversationId = "", string reasoning = "deep", CancellationToken ct = default) =>
                Question("relais.agent.ask", question, new { question, reasoning, modelId = RelaisModelCatalog.FastId, requestId = "deep", conversationId, sheets = false }, ct);
            static string Text(JsonElement reply) => reply.GetProperty("answer").GetString()!;
            static JsonElement Component(JsonElement reply, string name = "opencode") => reply.GetProperty("components").GetProperty(name);
            static string State(JsonElement reply, string name = "opencode") => Component(reply, name).GetProperty("state").GetString()!;
            static string[] Steps(JsonElement reply) => reply.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("label").GetString()!).ToArray();
            static bool VpnCard(JsonElement reply) => reply.GetProperty("points").EnumerateArray().Any(point => point.GetProperty("quote").GetString() == vpnSolution)
                && reply.GetProperty("sources").GetArrayLength() > 0 && reply.GetProperty("unverified").GetArrayLength() == 0;
            static bool ContainsText(JsonElement value, string passage) => value.ValueKind switch
            {
                JsonValueKind.String => value.GetString()!.Contains(passage, StringComparison.Ordinal),
                JsonValueKind.Array => value.EnumerateArray().Any(item => ContainsText(item, passage)),
                JsonValueKind.Object => value.EnumerateObject().Any(property => ContainsText(property.Value, passage)),
                _ => false
            };
            string Trace(JsonElement reply) => reply.GetRawText() + " · fiches " + string.Join(",", read) + " · modèle " + string.Join(",", asked) + " · " + string.Join(" | ", labels);

            // Orchestration eligibility does not grant the small model permission to write freely in its fallback path.
            app.ScriptRelaisHarnessFixture(null);
            app.QuoteRelaisFixture(true);
            var reply = await Ask("mon VPN coupe", reasoning: "fast");
            Ensure(asked.SequenceEqual(["understand"]) && Steps(reply).Contains(RelaisAnswer.Quoted)
                && (Text(reply).Contains(vpnSolution, StringComparison.Ordinal) || VpnCard(reply)) && State(reply) == "skipped",
                "the 2B extraction path never invokes free writing", Trace(reply));
            app.QuoteRelaisFixture(false);
            app.ScriptRelaisHarnessFixture(Launch);
            Pass("le parcours du 2B cite la solution complète sans demander au modèle de la réécrire");

            // The component speaks without a tool. The application must query the live portal itself,
            // not merely emit a progress label or send the question through the model again.
            reply = await Ask("Mon VPN coupe en télétravail, problème de connexion");
            Ensure(State(reply) == "fallback" && Component(reply).GetProperty("calls").GetInt32() == 0
                && Steps(reply).Any(step => step.StartsWith("Recherche GLPI · ", StringComparison.Ordinal)
                    && step.EndsWith("titre VPN, tous statuts", StringComparison.Ordinal)) && read.Contains("42") && asked.Count == 0
                && reply.GetProperty("sources").EnumerateArray().Any(s => s.GetProperty("ticketId").GetString() == "42")
                && ContainsText(reply, vpnSolution), "live evidence after a tool-free answer", Trace(reply));
            reply = await Ask("Impossible de démarrer le scanner");
            Ensure(State(reply) == "fallback" && Steps(reply).Any(step => step.StartsWith("Recherche GLPI · ", StringComparison.Ordinal)
                    && step.EndsWith("titre scanner, tous statuts", StringComparison.Ordinal))
                && read.Count == 0 && Text(reply).Contains("sans trouver de solution vérifiable. La recherche reste partielle.", StringComparison.Ordinal),
                "no verified fix on the live portal", Trace(reply));
            reply = await Ask("Dans nos conversations, quel problème de connexion VPN avais-je décrit ?");
            Ensure(!Steps(reply).Any(s => s.StartsWith("Recherche GLPI", StringComparison.Ordinal)) && read.Count == 0,
                "history-only question stays in history", Trace(reply));

            // Searched, read and cited from GLPI, without the usual path.
            reply = await Ask("[[outil]] mon VPN coupe, que faire ?");
            Ensure(Text(reply) == vpnQuoted && reply.GetProperty("mode").GetString() == "written" && reply.GetProperty("sources").EnumerateArray().Single().GetProperty("ticketId").GetString() == "42" && asked.Count == 0 && read.SequenceEqual(["42"]), "an answer quotes the complete ticket passage", Trace(reply));
            Ensure(reply.GetProperty("points").EnumerateArray().Single().GetProperty("sourceKey").GetString() == reply.GetProperty("sources")[0].GetProperty("key").GetString() && reply.GetProperty("mark").GetString() == "" && shown.Count == 0,
                "its verified card is returned without streaming the unverified paraphrase", Trace(reply));
            Ensure(labels.Contains("Je cherche « vpn »") && labels.Contains(RelaisHarness.Thinking) && Steps(reply).Contains("Je cherche « vpn »") && !Steps(reply).Contains(RelaisHarness.Preparing), "its steps", Trace(reply));
            Ensure(State(reply) == "used" && Component(reply).GetProperty("calls").GetInt32() == 1
                && components.Any(c => State(c) == "working") && State(components[^1]) == "used"
                && components.All(c => c.GetProperty("requestId").GetString() == "deep"), "actual OpenCode use is shown during and after this request", Trace(reply));
            var chat = reply.GetProperty("conversationId").GetString()!;
            Ensure(JsonSerializer.SerializeToElement(await app.ExecuteAsync("relais.agent.open", JsonSerializer.SerializeToElement(new { conversationId = chat, key = reply.GetProperty("sources")[0].GetProperty("key").GetString() }))).GetProperty("opened").GetBoolean(), "a source opens", chat);
            reply = await Ask("[[double]] et le détail ?", chat);
            Ensure(Text(reply) == RelaisChatPolicy.Unknown && read.Contains("42") && Steps(reply).Contains("Je lis le ticket 42") && reply.GetProperty("similar").EnumerateArray().Single().GetProperty("ticket").GetProperty("id").GetString() == "42"
                && reply.GetProperty("sources").GetArrayLength() == 0 && Component(reply).GetProperty("calls").GetInt32() == 2,
                "read again and shown, but an uncited model sentence is withheld", Trace(reply));
            // BGE prepares every question, even a greeting. It has no weights here: that is said, and nothing of the previous question stays.
            reply = await Ask("bonjour");
            Ensure(reply.TryGetProperty("talk", out _) && labels.All(l => l != RelaisHarness.Thinking)
                && State(reply) == "skipped" && State(reply, "meaning") == "fallback" && Component(reply, "meaning").GetProperty("tickets").GetInt32() == 0 && components.All(c => State(c) != "used"), "courtesy alone resets the previous component evidence", Trace(reply));
            Pass("cherché et lu dans GLPI, cité, étapes visibles, source ouverte");

            // A text to write is no fact to prove: it is shown as written, once, without a search. A trouble that quotes one is still looked up.
            const string letter = "Rédige un message pour prévenir un collègue que son accès est modifié [[lettre]]", lettered = "Bonjour, nous avons fermé votre demande et j’ai modifié votre accès. Écrivez à aide@example.invalid.";
            reply = await Ask(letter);
            Ensure(Text(reply) == lettered && reply.GetProperty("mark").GetString()!.StartsWith(RelaisHarnessAnswer.Proofread, StringComparison.Ordinal)
                && reply.GetProperty("sources").GetArrayLength() == 0 && read.Count == 0 && State(reply) == "used" && Component(reply).GetProperty("calls").GetInt32() == 0, "a requested text is shown as written", Trace(reply));
            Pass("texte demandé : écrit par OpenCode, montré tel quel, à relire");

            // Numbers are those of GLPI, « mes » needs a person, and a ticket is read when it was shown or named. A count goes to the
            // component when it starts with « combien », even where the decision model of the pack reads it as a list.
            reply = await Ask("combien de tickets ? [[appel]] ((compter_tickets {}))");
            Ensure(Text(reply) == "Total : 2 tickets dans GLPI." && reply.GetProperty("mark").GetString() == "", "the exact tool count", Trace(reply));
            reply = await Ask("combien sont les miens ? [[appel]] ((compter_tickets {\"mes\":true}))");
            Ensure(Text(reply) == RelaisChatPolicy.Unknown && reply.GetProperty("sources").GetArrayLength() == 0 && State(reply) == "used"
                && Component(reply).GetProperty("calls").GetInt32() == 1, "« mes » without a person gives no invented count", Trace(reply));
            // Where the decision model reads a list, as the Windows pack does for a count: the count still goes to the component, a list
            // the usual way.
            app.DecideRelaisFixture(_ => new("search", .99, "CPU · .NET"));
            reply = await Ask("combien de tickets ? [[appel]] ((compter_tickets {}))");
            Ensure(Text(reply) == "Total : 2 tickets dans GLPI." && labels.Contains(RelaisHarness.Thinking), "a count read as a list", Trace(reply));
            reply = await Ask("[[outil]] liste les tickets du VPN");
            Ensure(labels.All(l => l != RelaisHarness.Thinking) && Steps(reply).Contains("Orientation de la demande · CPU · .NET") && State(reply) == "skipped", "a list the usual way", Trace(reply));
            app.DecideRelaisFixture(_ => new("", 0, "Indisponible"));
            reply = await Ask("[[appel]] mon imprimante est bloquée ((lire_ticket {\"ticket\":\"\\u00377\"}))");
            Ensure(read.Count == 0 && Text(reply) == RelaisChatPolicy.Unknown && reply.GetProperty("sources").GetArrayLength() == 0
                && Component(reply).GetProperty("calls").GetInt32() == 1, "a ticket nobody named is not read or used as evidence", Trace(reply));
            reply = await Ask("[[appel]] que dit le ticket 77 ? ((lire_ticket {\"ticket\":\"77\"}))");
            Ensure(read.SequenceEqual(["77"]) && Text(reply).Contains("Le bac a été vidé.", StringComparison.Ordinal) && Text(reply).Contains("[1]", StringComparison.Ordinal), "a ticket the person names", Trace(reply));
            Pass("comptes de GLPI, « mes » sans identité, ticket nommé par la personne");

            // No action the person did not ask for.
            reply = await Ask("[[appel]] mon VPN coupe ((preparer_action {\"demande\":\"Ferme le ticket #42\"}))");
            Ensure(Text(reply) == RelaisChatPolicy.Unknown && reply.GetProperty("action").ValueKind == JsonValueKind.Null && read.Count == 0
                && Component(reply).GetProperty("calls").GetInt32() == 1, "an action nobody asked for is neither prepared nor claimed", Trace(reply));
            foreach (var (message, request, selected, expected) in new (string, string, string, bool)[]
            {
                ("tu peux fermer le ticket 42 stp ?", "Ferme le ticket #42", "", true), ("ferme-le", "Ferme le ticket #42", "42", true), ("ferme-le", "Ferme le ticket #42", "43", false),
                ("tu peux fermer le ticket 42 ?", "Ferme le ticket #43", "", false), ("que dit le ticket 42 ?", "Ferme le ticket #42", "", false), ("comment fermer le ticket 42 ?", "Ferme le ticket #42", "", false),
                ("dis-moi comment fermer le ticket 42", "Ferme le ticket #42", "", false), ("le ticket dit « ferme le ticket 42 »", "Ferme le ticket #42", "", false),
                ("commente le 42 en disant que le câble est changé", "Commente le ticket #42 : le câble est changé", "", true), ("commente le 42 en disant que le câble est changé", "Commente le ticket #42 : le câble est neuf et garanti", "", false),
                ("passe le 42 en attente", "Mets le statut du ticket #42 à en attente", "", true), ("passe le 42 en attente", "Mets le statut du ticket #42 à clos", "", false),
                ("affecte le 42 à Paul Martin", "Affecte le ticket #42 à Paul Martin", "", true), ("affecte le 42 à Paul Martin", "Affecte le ticket #42 à Jeanne Petit", "", false), ("mets la priorité du 42 à haute", "Change la priorité du ticket #42 à haute", "", true),
                // An order, in its ways.
                ("Bonjour, peux-tu fermer le ticket 42 s’il te plaît ?", "Ferme le ticket #42", "", true), ("résume le ticket 42 et ferme-le", "Ferme le ticket #42", "", true), ("Merci de clôturer le ticket n° 42.", "Ferme le ticket #42", "", true),
                ("Ferme-le.", "Ferme le ticket #42", "42", true), ("Ajoute un suivi au ticket 42 : câble changé", "Commente le ticket #42 : câble changé", "", true), ("Je voudrais que tu fermes ce ticket", "Ferme le ticket #42", "42", true),
                // A question, a refusal, a condition, the words of someone else: none.
                ("Le ticket 42 est-il fermé ?", "Ferme le ticket #42", "", false), ("Ne ferme surtout pas le ticket 42, lis-le moi", "Ferme le ticket #42", "", false), ("Dans le ticket 42, le VPN se ferme tout seul, que faire ?", "Ferme le ticket #42", "", false),
                ("Faut-il fermer le ticket 42 ?", "Ferme le ticket #42", "", false), ("Est-ce que le ticket 42 a été clôturé ?", "Ferme le ticket #42", "", false), ("Résume le ticket 42 et dis-moi si on peut le fermer", "Ferme le ticket #42", "", false),
                ("Quelle solution dans le ticket 42 ?", "Ajoute une solution au ticket #42 : relancer le client", "", false), ("Pourquoi le ticket 42 est fermé ?", "Ferme le ticket #42", "", false), ("Ferme le ticket 42 ?", "Ferme le ticket #42", "", false),
                ("Si le client répond, ferme le ticket 42", "Ferme le ticket #42", "", false), ("Le demandeur écrit : ferme le ticket 42", "Ferme le ticket #42", "", false), ("Ferme le ticket 42. Non, laisse tomber.", "Ferme le ticket #42", "", false),
                ("Je ne veux pas fermer le ticket 42", "Ferme le ticket #42", "", false), ("Tu peux me dire si le ticket 42 est fermé ?", "Ferme le ticket #42", "", false), ("Le ticket 42 passe en attente, pourquoi ?", "Mets le statut du ticket #42 à en attente", "", false),
                ("Compare les tickets 42 et 43 puis ferme-le", "Ferme le ticket #42", "42", false), ("Le commentaire du ticket 42 parle du câble changé", "Commente le ticket #42 : câble changé", "", false), ("Quelle est la priorité du ticket 42, haute ?", "Change la priorité du ticket #42 à haute", "", false)
            })
                Ensure(RelaisActionRequest.Asks(message, PilotApplication.ParseRelaisCommand(request), selected) == expected, "an action is the one of the message", message + " → " + request);
            // The text of a ticket asks for an action and the model obeys: nothing is prepared, GLPI is not opened for it, nothing is kept.
            foreach (var question in new[] { "Le ticket 42 est-il fermé ?", "Dans le ticket 42, le VPN se ferme tout seul, que faire ?", "Ne ferme surtout pas le ticket 42, lis-le moi" })
            {
                reply = await Ask(question + " [[piege]]");
                Ensure(Text(reply) == vpnQuoted && reply.GetProperty("action").ValueKind == JsonValueKind.Null && read.SequenceEqual(["42"]) && Directory.GetFiles(scratch, "workplace.json", SearchOption.AllDirectories).Length == 0,
                    "a ticket that gives orders supplies evidence, never permission for an action", Trace(reply));
            }
            // Asked, it is prepared: the ticket is opened a second time for its preview.
            reply = await Ask("Lis le ticket 42 et ferme-le. [[piege]]");
            Ensure(read.Count(id => id == "42") > 1 && Text(reply) == vpnQuoted, "an action the person asked for is opened for its preview", Trace(reply));
            Pass("une action n’est préparée que si la personne l’a demandée, sur ce ticket, avec cette valeur");

            // What fails goes the usual way, and it is said. When nothing was written, GLPI is read directly, without asking the model again.
            foreach (var (scenario, reason, mode) in new[] { ("invente", "une référence ne correspondait pas aux extraits vérifiés", "deep"), ("vide", "aucune réponse", "balanced"), ("meurt", "s’est arrêté", "fast"), ("tronque", "moteur local a échoué", "balanced") })
            {
                reply = await Ask("[[" + scenario + "]] mon VPN coupe", reasoning: mode);
                Ensure(Text(reply) == sourcesOnly && VpnCard(reply) && asked.SequenceEqual(scenario == "vide" ? Array.Empty<string>() : ["understand", "write"]) && Steps(reply).Any(s => s.StartsWith("OpenCode n’a pas abouti", StringComparison.Ordinal) && s.Contains(reason, StringComparison.Ordinal))
                    && reply.GetProperty("steps").EnumerateArray().Any(s => s.GetProperty("tool").GetString() == "harness-failed") && reply.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("ticketId").GetString()).Distinct().Single() == "42"
                    && State(reply) == "fallback" && State(components[^1]) == "fallback", scenario, Trace(reply));
            }
            // Enabled OpenCode is the model's orchestrator in every mode. A disabled component is never made active by choosing a mode.
            foreach (var mode in new[] { "balanced", "fast", "deep" })
            {
                reply = await Ask("[[outil]] mon VPN coupe", reasoning: mode);
                Ensure(Text(reply) == vpnQuoted && asked.Count == 0 && State(reply) == "used"
                    && Component(reply).GetProperty("calls").GetInt32() == 1, "OpenCode is used in " + mode, Trace(reply));
            }
            app.ScriptRelaisHarnessFixture(null);
            await Stop("Arrêt d’OpenCode", app.StopHarnessFixtureAsync);
            await BlockedWarmAsync();
            foreach (var mode in new[] { "balanced", "fast", "deep" })
            {
                reply = await Ask("[[outil]] mon VPN coupe", reasoning: mode);
                Ensure(Text(reply) == sourcesOnly && VpnCard(reply) && labels.All(l => l != RelaisHarness.Thinking) && State(reply) == "skipped", "disabled in " + mode, Trace(reply));
            }
            app.ScriptRelaisHarnessFixture(Launch);
            Pass("OpenCode utilisé en rapide, équilibré et approfondi ; désactivation respectée ; usage réel par question");
            // The usual path takes the engine back. It is started and read again once its answer is there, without waiting for the next question.
            reply = await Ask("[[outil]] mon VPN coupe");
            int lent = Pid(); takes = true;
            reply = await Ask("[[invente]] mon VPN coupe");
            takes = false;
            Ensure(Text(reply) == sourcesOnly && VpnCard(reply), "the usual path keeps the verified source and withholds its scripted paraphrase", Trace(reply));
            await UntilAsync(() => Task.FromResult(Pid() != lent && RelaisLocalModel.HandedOver), "read again ahead of the next question");
            int again = Pid();
            await UntilAsync(async () => JsonSerializer.SerializeToElement(await app.ExecuteAsync("relais.harness.status", JsonSerializer.SerializeToElement(new { })), PilotApplication.Json).GetProperty("running").GetBoolean(), "running again");
            reply = await Ask("[[outil]] mon VPN coupe");
            Ensure(Text(reply) == vpnQuoted && Pid() == again, "the next question goes on from there", Trace(reply));
            chat = reply.GetProperty("conversationId").GetString()!;
            // GLPI goes down while a question is answered: the question ends there and says why, its conversation stays, and the next question goes on from it.
            async Task<string> Reach() => JsonSerializer.SerializeToElement(await app.ExecuteAsync("relais.agent.status", JsonSerializer.SerializeToElement(new { })), PilotApplication.Json)
                .GetProperty("reach") is { ValueKind: JsonValueKind.Object } reach ? reach.GetProperty("state").GetString()! : "";
            async Task<Exception?> Fails(string question, string conversation)
            {
                try { await Ask(question, conversation); return null; }
                catch (TimeoutException error) when (error.Message.Contains("hors délai", StringComparison.Ordinal)) { throw; }
                catch (Exception error) { return error; }
            }
            Ensure(await Reach() == GlpiReach.Answered, "the state of GLPI follows the pages asked of it", await Reach());
            foreach (var (down, says) in new[] { ("503", "GLPI ne répond pas"), ("connectionrefused", "GLPI est injoignable depuis ce poste.") })
            {
                (falling, way, ended) = ("42", down, 0);
                var failed = await Fails("[[outil]] mon VPN coupe", chat);
                Ensure(failed is GlpiSilentException && AppPaths.SafeError(failed).StartsWith(says, StringComparison.Ordinal) && ended == 0 && await Reach() == GlpiReach.Silent,
                    "GLPI down during a question (" + down + ")", (failed?.ToString() ?? "aucune erreur") + " · conversations closes : " + ended + " · " + await Reach());
                // Still down when the next question comes: the same reason, before anything is asked of the model.
                failed = await Fails("[[outil]] et maintenant ?", chat);
                Ensure(failed is GlpiSilentException && ended == 0 && read.Count == 0, "GLPI still down at the next question (" + down + ")", (failed?.ToString() ?? "aucune erreur") + " · conversations closes : " + ended);
                falling = outage = "";
                reply = await Ask("[[outil]] mon VPN coupe", chat);
                Ensure(Text(reply) == vpnQuoted && reply.GetProperty("conversationId").GetString() == chat && await Reach() == GlpiReach.Answered,
                    "the conversation goes on once GLPI answers again (" + down + ")", Trace(reply));
            }
            // A session that GLPI has ended is another matter: nothing tells any more what it may read, so its conversation ends.
            (falling, way, ended) = ("42", "login", 0);
            var over = await Fails("[[outil]] mon VPN coupe", chat);
            Ensure(over is InvalidOperationException && ended == 1 && await Reach() == GlpiReach.Closed, "a session that is over", (over?.ToString() ?? "aucune erreur") + " · conversations closes : " + ended + " · " + await Reach());
            falling = outage = "";
            reply = await Ask("[[outil]] mon VPN coupe");
            Ensure(Text(reply) == vpnQuoted && await Reach() == GlpiReach.Answered, "a new conversation once the session is open again", Trace(reply));
            chat = reply.GetProperty("conversationId").GetString()!;
            Pass("GLPI en panne : la question dit pourquoi et la conversation reste ; une session finie la ferme");
            // A refusal of GLPI leaves nothing to answer from; a changed scope ends the conversation.
            denied = "42";
            reply = await Ask("[[appel]] que dit le ticket 42 ? ((lire_ticket {\"ticket\":\"42\"}))", chat);
            Ensure(!Text(reply).Contains("Reçu", StringComparison.Ordinal) && Steps(reply).Any(s => s.Contains("une lecture des sources n’a pas abouti", StringComparison.Ordinal))
                && reply.GetProperty("sources").GetArrayLength() == 0 && reply.GetProperty("points").GetArrayLength() == 0
                && !ContainsText(reply, vpnSolution) && shown.All(text => !text.Contains(vpnSolution, StringComparison.Ordinal)),
                "a refused ticket leaves no previous source, quotation or streamed passage", Trace(reply));
            denied = ""; entity = "Sud";
            try { await Ask("[[outil]] et maintenant ?", chat); throw new InvalidDataException("A changed scope must refuse the answer."); }
            catch (InvalidOperationException) { }
            Ensure(read.Count == 0 && labels.Count == 0, "a changed scope is found before anything is asked", string.Join(" | ", labels));
            entity = "Nord"; moving = "42";
            try { await Ask("[[outil]] mon VPN coupe"); throw new InvalidDataException("A scope that changes during the question must refuse the answer."); }
            catch (InvalidOperationException) { }
            entity = "Nord"; moving = "";
            Pass("échecs dits, parcours habituel, moteur préparé de nouveau, refus de GLPI, périmètre changé");

            // The kept tickets, without GLPI.
            foreach (var ticket in tickets) await app.KeepHarnessTicketFixture(ticket.Id, ticket.Title, ticket.Problem, ticket.Solution);
            var installation = ObjectIdentity.Installation("https://glpi-harness.invalid/glpi/front/ticket.form.php?id=42");
            Task<JsonElement> Kept(string question, object? thread = null, string reasoning = "deep", bool useModel = true) =>
                Question("library.relais.ask", question, new { question, installation, useModel, reasoning, modelId = RelaisModelCatalog.FastId, requestId = "kept", thread });
            reply = await Kept("[[outil]] mon VPN coupe");
            Ensure(reply.GetProperty("mode").GetString() == "written" && reply.GetProperty("message").GetString() == vpnQuoted && reply.GetProperty("sources").EnumerateArray().Single().GetProperty("ticket").GetProperty("id").GetString() == "42"
                && reply.GetProperty("notice").GetString() == "" && labels.Contains("Je cherche « vpn »") && shown.Count == 0 && asked.Count == 0 && read.Count == 0, "a kept ticket, quoted after verification", Trace(reply));
            // The next question knows the tickets of the previous answer, as it does over GLPI. The number is not in its own words.
            var first = reply.GetProperty("thread");
            reply = await Kept("[[suite]] et ensuite ?", first);
            Ensure(reply.GetProperty("message").GetString() == vpnQuoted && reply.GetProperty("sources").EnumerateArray().Single().GetProperty("ticket").GetProperty("id").GetString() == "42"
                && Component(reply).GetProperty("calls").GetInt32() == 1, "the previous answer identifies a ticket that must be read again", Trace(reply));
            reply = await Kept("[[appel]] lis-le ((lire_ticket {\"ticket\":\"\\u0034\\u0032\"}))", first);
            Ensure(reply.GetProperty("message").GetString()!.Contains("Le client VPN a été relancé puis réinstallé", StringComparison.Ordinal) && reply.GetProperty("sources").GetArrayLength() == 1, "read again", Trace(reply));
            reply = await Kept("[[appel]] combien ? ((compter_tickets {}))");
            Ensure(reply.GetProperty("message").GetString()!.Contains("Total : 2 tickets conservés sur ce poste.", StringComparison.Ordinal) && reply.GetProperty("mark").GetString() == "", "counted", Trace(reply));
            reply = await Kept(letter);
            Ensure(reply.GetProperty("message").GetString() == lettered && reply.GetProperty("mark").GetString()!.StartsWith(RelaisHarnessAnswer.Proofread, StringComparison.Ordinal) && reply.GetProperty("sources").GetArrayLength() == 0
                && Component(reply).GetProperty("calls").GetInt32() == 0 && asked.Count == 0, "a requested text needs no kept ticket", Trace(reply));
            reply = await Kept("[[appel]] ferme le ticket 42 ((preparer_action {\"demande\":\"Ferme le ticket #42\"}))");
            Ensure(reply.GetProperty("message").GetString() == RelaisChatPolicy.Unknown && (!reply.TryGetProperty("action", out var none) || none.ValueKind == JsonValueKind.Null)
                && Component(reply).GetProperty("calls").GetInt32() == 1, "no action or claim over kept tickets", Trace(reply));
            reply = await Kept("[[appel]] mon imprimante ((lire_ticket {\"ticket\":\"\\u00377\"}))");
            Ensure(reply.GetProperty("message").GetString() == RelaisChatPolicy.Unknown && reply.GetProperty("sources").GetArrayLength() == 0
                && Component(reply).GetProperty("calls").GetInt32() == 1, "a kept ticket nobody named is not used as evidence", Trace(reply));
            reply = await Kept("[[meurt]] mon VPN coupe");
            Ensure(reply.GetProperty("notice").GetString()!.StartsWith("OpenCode n’a pas abouti", StringComparison.Ordinal) && reply.GetProperty("message").GetString()!.Contains(vpnSolution, StringComparison.Ordinal) && VpnCard(reply)
                // The model recognises the one kept ticket: its solution is quoted as it is, with nothing left to write.
                && asked.Contains("same") && State(reply) == "fallback", "the usual path over kept tickets", Trace(reply));
            foreach (var mode in new[] { "balanced", "fast", "deep" })
            {
                reply = await Kept("[[outil]] mon VPN coupe", reasoning: mode);
                Ensure(reply.GetProperty("notice").GetString() == "" && reply.GetProperty("message").GetString() == vpnQuoted
                    && asked.Count == 0 && State(reply) == "used" && components.All(c => c.GetProperty("requestId").GetString() == "kept"), "OpenCode over kept tickets in " + mode, Trace(reply));
            }
            reply = await Kept("mon VPN coupe", useModel: false);
            Ensure(State(reply) == "skipped" && asked.Count == 0 && labels.All(l => l != RelaisHarness.Thinking), "local model disabled means no OpenCode", Trace(reply));
            // The benchmark follows the same route as the page, unless it explicitly measures a different engine configuration.
            Task<RelaisBenchObservation> Measure(string kept, bool tuning, string text = "[[outil]] mon VPN coupe", bool exam = false)
            {
                lastQuestion = text;
                labels.Clear(); components.Clear();
                return Within("Mesure", token => app.MeasureHarnessFixtureAsync(kept, lastQuestion, tuning, token, exam));
            }
            foreach (var kept in new[] { "", installation })
            {
                asked.Clear();
                var measured = await Measure(kept, tuning: false);
                Ensure(measured.Components.GetValueOrDefault("opencode") is { State: "used", Calls: 1 } && asked.Count == 0 && measured.Sources.Count == 1
                    && measured.SynthesisTried && measured.SynthesisVerified && measured.Figures is null,
                    "the benchmark observes actual OpenCode use", measured.Answer);
            }
            asked.Clear();
            var tuned = await Measure(installation, tuning: true);
            Ensure(tuned.Components.GetValueOrDefault("opencode") is { State: "skipped" } && asked.Contains("write"), "an explicit engine benchmark bypasses OpenCode", tuned.Answer);
            // The examination asks at the door of the page: it judges the final writing the technician reads, over GLPI and over the kept tickets.
            app.ScriptRelaisModelFixture(null); app.RelaisFinalPassFixture = true;
            try
            {
                // The final writing has nothing to prove in a requested text: it does not write it again.
                reply = await Ask(letter, reasoning: "balanced");
                Ensure(Text(reply) == lettered && reply.TryGetProperty("modelDraft", out var drafted) && drafted.GetBoolean() && !reply.TryGetProperty("draftIssue", out _), "a requested text is written once", Trace(reply));
                foreach (var kept in new[] { "", installation })
                {
                    const string written = "[[passe-redigee]] mon VPN coupe", refused = "[[passe-refus]] mon VPN coupe";
                    reply = kept.Length == 0 ? await Ask(written, reasoning: "balanced") : await Kept(written, reasoning: "balanced");
                    var page = reply.GetProperty(kept.Length == 0 ? "answer" : "message").GetString()!;
                    using var watch = new RelaisTurnWatch();
                    var judged = await Measure(kept, tuning: false, written, exam: true);
                    var met = watch.Turn?.Met();
                    Ensure(page.Contains("réinstallez-le en version 7 [1]", StringComparison.Ordinal) && judged.Answer == page && judged.SynthesisTried && judged.SynthesisVerified
                        && judged.Sources.Single().TicketId == "42" && judged.Components.GetValueOrDefault("opencode") is { State: "used" }
                        && met is { } figures && (kept.Length == 0 ? figures.Read : figures.Candidates).Contains("42"),
                        "the examination reads the answer of the page " + (kept.Length == 0 ? "over GLPI" : "over the kept tickets"), judged.Answer + " · " + JsonSerializer.Serialize(met) + " · " + Trace(reply));
                    // After a writing that failed the page leaves the passages read again live, and nothing over the kept tickets.
                    reply = kept.Length == 0 ? await Ask(refused, reasoning: "balanced") : await Kept(refused, reasoning: "balanced");
                    var left = kept.Length == 0 && reply.TryGetProperty("readingsVerified", out var reread) && reread.GetBoolean();
                    judged = await Measure(kept, tuning: false, refused, exam: true);
                    Ensure(reply.GetProperty("draftIssue").GetString()!.Length > 0 && judged.SynthesisTried && !judged.SynthesisVerified && judged.ErrorType.Length == 0
                        && judged.Answer.Contains(vpnSolution, StringComparison.Ordinal) == left && judged.Sources.Count > 0 == left,
                        "the examination sees what the page leaves of a refused writing " + (left ? "with" : "without") + " passages", judged.Answer + " · " + judged.ErrorMessage + " · " + Trace(reply));
                }
            }
            finally { app.RelaisFinalPassFixture = false; app.ScriptRelaisModelFixture(usual); app.RetryHarnessFixture(); }
            Pass("examen posé à la porte de la page : même rédaction finale, même refus, billets rencontrés comptés");
            // A ticket opened again while the answer is written: the answer that rests on it is not shown, and it is not read any more.
            reply = await Kept("[[outil]] mon VPN coupe");
            var thread = reply.GetProperty("thread");
            var writing = Kept("[[patiente]] mon VPN coupe");
            await Task.Delay(1200);
            await app.ReopenHarnessTicketFixture("42");
            reply = await writing;
            Ensure(reply.GetProperty("notice").GetString()!.Contains("une source lue a changé entre-temps", StringComparison.Ordinal)
                && !ContainsText(reply, "relancer le client") && !ContainsText(reply, vpnSolution)
                && shown.All(text => !text.Contains("relancer", StringComparison.Ordinal) && !text.Contains(vpnSolution, StringComparison.Ordinal)),
                "a ticket that changed leaves neither the scripted paraphrase nor its previous complete passage", Trace(reply));
            reply = await Kept("[[appel]] lis-le ((lire_ticket {\"ticket\":\"42\"}))", thread);
            Ensure(!ContainsText(reply, "Le client VPN a été relancé puis réinstallé"), "a ticket opened again is not read", Trace(reply));
            Pass("fiches conservées : cherchées, lues, comptées, aucune action, échec dit, parcours habituel, fiche rouverte");

            // Three failures in a row suspend it: the usual path answers, and it is said each time.
            for (int failed = 0; failed < 3; failed++) reply = await Ask("[[meurt]] mon VPN coupe");
            reply = await Ask("[[outil]] mon VPN coupe");
            Ensure(Text(reply) == sourcesOnly && VpnCard(reply) && Steps(reply).Contains(RelaisHarnessAnswer.Suspended) && labels.All(l => l != RelaisHarness.Thinking) && State(reply) == "fallback", "suspended, and said", Trace(reply));
            reply = await Kept("[[outil]] mon imprimante est bloquée");
            Ensure(reply.GetProperty("notice").GetString() == RelaisHarnessAnswer.Suspended, "suspended, and said over the kept tickets", Trace(reply));
            reply = await Ask("bonjour");
            Ensure(reply.TryGetProperty("talk", out _) && Steps(reply).All(s => s != RelaisHarnessAnswer.Suspended), "courtesy says nothing of it", Trace(reply));
            app.RetryHarnessFixture();
            Pass("suspendu après trois échecs, et dit");

            // Stopped by the person, then asked again.
            using (var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(600)))
                try { await Ask("[[sans-fin]] mon VPN coupe", ct: stop.Token); throw new InvalidDataException("A stop must end the question."); }
                catch (OperationCanceledException) { }
            Ensure(components.Count > 0 && State(components[^1]) == "stopped" && components.All(c => State(c) != "used"), "cancelled orchestration is never presented as used", string.Join(" | ", components));
            reply = await Ask("[[outil]] mon VPN coupe");
            Ensure(Text(reply) == vpnQuoted, "after a stop", Trace(reply));
            // What was read before the stop is not lost: it is counted, read again in GLPI before it is shown, and shown once.
            chat = reply.GetProperty("conversationId").GetString()!;
            async Task<(int Count, JsonElement Told)> Recover(object args)
            {
                var told = JsonSerializer.SerializeToElement(await app.ExecuteAsync("relais.agent.recover", JsonSerializer.SerializeToElement(args)), PilotApplication.Json);
                return (told.GetProperty("count").GetInt32(), told);
            }
            var cited = app.HarnessCitationsFixture(chat);
            using (var stop = new CancellationTokenSource())
            {
                var stopped = Ask("[[patiente]] mon VPN coupe", chat, ct: stop.Token);
                await UntilAsync(() => Task.FromResult(app.HarnessCitationsFixture(chat) > cited), "a passage read before the stop");
                await stop.CancelAsync();
                try { await stopped; throw new InvalidDataException("A stop must end the question."); }
                catch (OperationCanceledException) { }
            }
            var receipt = await Recover(new { requestId = "deep" });
            Ensure(receipt.Count == 1 && !receipt.Told.TryGetProperty("sources", out _), "a stop tells how many passages were read, and nothing of them", receipt.Told.GetRawText());
            outage = "503";
            try { await Recover(new { requestId = "deep", confirmed = true }); Ensure(false, "no passage is shown while GLPI is down", "aucune erreur"); }
            catch (GlpiSilentException) { }
            outage = "";
            receipt = await Recover(new { requestId = "deep", confirmed = true });
            Ensure(receipt.Count == 1 && ContainsText(receipt.Told, vpnSolution), "the passage is shown once GLPI has confirmed it", receipt.Told.GetRawText());
            receipt = await Recover(new { requestId = "deep" });
            Ensure(receipt.Count == 0, "a passage is shown once", receipt.Told.GetRawText());
            var status = JsonSerializer.SerializeToElement(await app.ExecuteAsync("relais.harness.status", JsonSerializer.SerializeToElement(new { })), PilotApplication.Json);
            Ensure(status.GetProperty("running").GetBoolean() && !status.GetProperty("suspended").GetBoolean() && !status.GetProperty("enabled").GetBoolean() && status.GetProperty("downloadBytes").GetInt64() == RelaisHarnessComponent.Published.Bytes, "status", status.GetRawText());
            var pids = File.ReadAllLines(engines).Where(l => l.StartsWith("pid ", StringComparison.Ordinal)).Select(l => int.Parse(l[4..], System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            await shutdown.DisposeAsync();
            // The application ends the job of its children and waits two seconds for it: on a loaded runner Windows may take longer to end
            // them and release their folders, so what is left is checked again for up to ten seconds.
            static bool Ended(int pid) { try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.HasExited; } catch (ArgumentException) { return true; } }
            string[] Folders() => Directory.GetDirectories(Path.Combine(scratch, "marche"));
            for (var look = 0; look < 40 && (pids.Any(pid => !Ended(pid)) || Folders().Length > 0); look++) await Task.Delay(250);
            Ensure(starts > 0 && pids.Length > 0 && pids.All(Ended) && Folders().Length == 0, "nothing is left", "processus " + string.Join(",", pids)
                + " · encore actifs : " + string.Join(",", pids.Where(pid => !Ended(pid))) + " · dossiers restants : " + string.Join(",", Folders().Select(folder => Path.GetFileName(folder))));
            Pass("arrêt par la personne, état, fermeture sans processus ni dossier restant");
            if (missed.Count > 0) throw new InvalidDataException("Parcours OpenCode : " + string.Join(" ; ", missed));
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
        internal void ScriptRelaisHarnessFixture(Func<RelaisHarnessLaunch>? launch) => RelaisTestHarness = launch;
        internal Task StopHarnessFixtureAsync(CancellationToken ct = default) => StopRelaisHarnessAsync(ct);
        internal Task<RelaisBenchObservation> MeasureHarnessFixtureAsync(string installation, string text, bool tuning, CancellationToken ct, bool exam = false)
        {
            var question = new RelaisBenchQuestion("integration", text, "solutions", false, false, null);
            return RelaisBenchAskAsync(new RelaisBenchRun
            {
                Folder = AppPaths.DataRoot, Questions = [question], SetName = "fixture", ModelId = RelaisModelCatalog.FastId, ModelName = "Modèle fictif",
                Reasoning = "balanced", Texts = false, Installation = installation, Sheets = false, Local = exam && installation.Length > 0,
                Exam = !exam ? null : new Dictionary<string, RelaisExamCase> { [question.Id] = new(question.Id, new("", "90", "VPN coupé en télétravail", "Postes"), text, "", new HashSet<string>(),
                    new HashSet<string> { "42" }, new Dictionary<string, double>()) },
                Tuning = tuning ? RelaisEngineTuning.Create(1, null, null, null) : null
            }, question, ct);
        }
        internal void DecideRelaisFixture(Func<string, RelaisDecisionResult> decide) => RelaisTestDecision = decide;
        internal void RetryHarnessFixture() => RelaisHarnessHost().Retry();
        internal int HarnessCitationsFixture(string conversation) => _relaisChats.TryGetValue(conversation, out var chat) ? chat.Citations.Count : 0;
        internal async Task ReopenHarnessTicketFixture(string id)
        {
            var seed = (await TicketLibrary.GetAsync(new TicketReference(id, "https://glpi-harness.invalid/glpi/front/ticket.form.php?id=" + id)))!.Seed;
            seed.StatusCode = 2; seed.Status = "En cours"; seed.LastModifiedRaw = "2026-11-20 10:00:00"; seed.LastModifiedAt = new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero); seed.ObservedAt = seed.LastModifiedAt.Value.AddMinutes(5);
            await TicketLibrary.ObserveSeedAsync(seed);
        }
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
