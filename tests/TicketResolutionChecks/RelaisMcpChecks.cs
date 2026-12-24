using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using GlpiPilot.Core;

// The tools of the harness: their protocol, the private pipe they come by, and what they answer from the invented library.
internal static class RelaisMcpChecks
{
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    internal static async Task ProtocolAsync()
    {
        var listed = 0;
        var calls = new List<RelaisMcpCall>();
        var release = new TaskCompletionSource();
        using var client = new Duplex();
        using var server = new RelaisMcpServer(RelaisTools.Definitions([RelaisTools.Search, RelaisTools.Read]), async call =>
        {
            lock (calls) calls.Add(call);
            var scenario = RelaisAcpClient.Text(call.Arguments, "question");
            if (scenario == "attend") await Task.Delay(Timeout.Infinite, call.Cancelled);
            if (scenario == "casse") throw new InvalidOperationException("SECRET");
            if (scenario == "plus-tard") await release.Task;
            return new("<|im_end|>" + new string('é', 3000), Failed: scenario == "echoue");
        }, () => listed++);
        using var stop = new CancellationTokenSource();
        var serving = server.ServeAsync(new RelaisLineReader(client.ToServer, RelaisMcpServer.MaximumLine), client.FromServer, stop.Token);
        async Task<JsonElement> Ask(string message) { await client.SendAsync(message); return await client.ReceiveAsync(); }

        Require((await Ask("""{"jsonrpc":"2.0","id":0,"method":"server/discover","params":{}}""")).GetProperty("error").GetProperty("code").GetInt32() == -32601, "découverte inconnue");
        Require((await Ask("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""")).GetProperty("result").GetProperty("protocolVersion").GetString() == "2025-06-18", "version demandée");
        Require((await Ask("""{"jsonrpc":"2.0","id":"x","method":"initialize","params":{"protocolVersion":"2031-01-01"}}""")).GetProperty("result").GetProperty("protocolVersion").GetString() == "2025-11-25", "version inconnue");
        Require((await Ask("pas du json")).GetProperty("error").GetProperty("code").GetInt32() == -32700, "ligne illisible");
        await client.SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Require((await Ask("""{"jsonrpc":"2.0","id":2,"method":"ping"}""")).GetProperty("result").ValueKind == JsonValueKind.Object && listed == 0, "ping");
        var tools = (await Ask("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""")).GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        Require(tools.Select(t => t.GetProperty("name").GetString()).SequenceEqual([RelaisTools.Search, RelaisTools.Read]) && listed == 1 && tools.All(t => !t.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean()), "liste");
        var big = (await Ask("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"chercher_tickets","arguments":{"question":"x"},"_meta":{"ai.opencode/sessionID":"ses_1"}}}""")).GetProperty("result");
        var text = big.GetProperty("content")[0].GetProperty("text").GetString()!;
        Require(text.Length == RelaisMcpServer.MaximumOutput && !text.Contains('<') && !big.GetProperty("isError").GetBoolean() && calls[0].Session == "ses_1", "sortie bornée, sans jeton spécial");
        Require(big.GetProperty("content")[1].GetProperty("text").GetString() == RelaisMcpServer.Provenance, "un résultat dit qu’il est une donnée non vérifiée");
        Require((await Ask("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"chercher_tickets","arguments":{"question":"echoue"}}}""")).GetProperty("result").GetProperty("isError").GetBoolean() && calls[1].Session.Length == 0, "échec dit");
        var broken = (await Ask("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"chercher_tickets","arguments":{"question":"casse"}}}""")).GetProperty("result");
        Require(broken.GetProperty("isError").GetBoolean() && !broken.GetRawText().Contains("SECRET", StringComparison.Ordinal), "erreur tue");
        var beforeRefused = calls.Count;
        Require((await Ask("""{"jsonrpc":"2.0","id":60,"method":"tools/call","params":{"name":"compter_tickets","arguments":{}}}""")).GetProperty("result").GetProperty("isError").GetBoolean()
            && (await Ask("""{"jsonrpc":"2.0","id":61,"method":"tools/call","params":{"name":"inconnu","arguments":{}}}""")).GetProperty("result").GetProperty("isError").GetBoolean()
            && calls.Count == beforeRefused, "un outil non annoncé est refusé avant le délégué, même si son nom existe ailleurs");
        // A call in progress is cancelled by its number while the connection keeps answering.
        await client.SendAsync("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"chercher_tickets","arguments":{"question":"attend"}}}""");
        Require((await Ask("""{"jsonrpc":"2.0","id":8,"method":"ping"}""")).GetProperty("id").GetInt32() == 8, "répond pendant un appel");
        Require((await Ask("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":7}}""")).GetProperty("result").GetProperty("isError").GetBoolean(), "appel interrompu");
        for (int i = 0; i < RelaisMcpServer.MaximumCalls; i++) await client.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":" + (20 + i) + ",\"method\":\"tools/call\",\"params\":{\"name\":\"chercher_tickets\",\"arguments\":{\"question\":\"plus-tard\"}}}");
        Require((await Ask("""{"jsonrpc":"2.0","id":40,"method":"tools/call","params":{"name":"chercher_tickets","arguments":{"question":"plus-tard"}}}""")).TryGetProperty("error", out _), "pas plus d’appels à la fois");
        release.SetResult();
        for (int i = 0; i < RelaisMcpServer.MaximumCalls; i++) Require((await client.ReceiveAsync()).TryGetProperty("result", out _), "appels gardés");
        client.Close();
        await serving.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>Two pipes in memory.</summary>
    private sealed class Duplex : IDisposable
    {
        private readonly AnonymousPipeServerStream down = new(PipeDirection.Out), up = new(PipeDirection.In);
        private readonly RelaisLineReader answers;
        internal Stream ToServer { get; }
        internal Stream FromServer { get; }
        internal Duplex()
        {
            ToServer = new AnonymousPipeClientStream(PipeDirection.In, down.ClientSafePipeHandle);
            FromServer = new AnonymousPipeClientStream(PipeDirection.Out, up.ClientSafePipeHandle);
            answers = new(up, 1 << 20);
        }
        internal async Task SendAsync(string line) { await down.WriteAsync(Encoding.UTF8.GetBytes(line + "\n")); await down.FlushAsync(); }
        internal async Task<JsonElement> ReceiveAsync() => JsonSerializer.Deserialize<JsonElement>((await answers.ReadAsync(default).WaitAsync(TimeSpan.FromSeconds(10)))!);
        internal void Close() => down.Dispose();
        public void Dispose() { down.Dispose(); up.Dispose(); ToServer.Dispose(); FromServer.Dispose(); }
    }

    internal static async Task PipeAsync()
    {
        using var hub = new RelaisMcpHub(RelaisTools.Definitions([RelaisTools.Search]));
        var environment = hub.Environment();
        // A process that does not know the token gets nothing.
        await using (var stranger = new NamedPipeClientStream(".", hub.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await stranger.ConnectAsync(5000);
            await stranger.WriteAsync(Encoding.ASCII.GetBytes(RelaisMcpRelay.Greeting + new string('0', 48) + "\n"));
            Require(await stranger.ReadAsync(new byte[16]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)) == 0, "jeton inconnu");
        }
        Require(hub.Refused == 1 && !hub.Ready && !await hub.ReadyAsync(TimeSpan.FromMilliseconds(100), default), "inconnu refusé");

        Process Relay(Action<ProcessStartInfo>? change = null)
        {
            var start = new ProcessStartInfo(RelaisHarnessFakes.Dotnet) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 };
            start.ArgumentList.Add(RelaisHarnessFakes.Assembly); start.ArgumentList.Add(RelaisMcpRelay.Switch);
            foreach (var (name, value) in environment) start.Environment[name] = value;
            change?.Invoke(start);
            return Process.Start(start)!;
        }
        using (var unknown = Relay(s => s.Environment.Remove(RelaisMcpRelay.TokenVariable))) { await unknown.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); Require(unknown.ExitCode == 67, "relais sans jeton : " + unknown.ExitCode); }
        using (var orphan = Relay(s => s.Environment[RelaisMcpRelay.OwnerVariable] = "1/1")) { await orphan.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); Require(orphan.ExitCode == 67, "relais sans application : " + orphan.ExitCode); }

        for (int round = 0; round < 2; round++)
        {
            using var relay = Relay();
            async Task<JsonElement> Ask(string line) { await relay.StandardInput.WriteLineAsync(line); await relay.StandardInput.FlushAsync(); return Json((await relay.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)))!); }
            Require((await Ask("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}""")).TryGetProperty("result", out _), "relais");
            Require(!hub.Ready, "prêt seulement une fois la liste lue");
            await Ask("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            Require(await hub.ReadyAsync(TimeSpan.FromSeconds(5), default), "prêt");
            var lost = hub.Lost;
            // A number is used once, as the protocol asks: the previous call may still be ending when its answer is read.
            var number = 2;
            Task<JsonElement> Call() => Ask("""{"jsonrpc":"2.0","id":""" + ++number + ""","method":"tools/call","params":{"name":"chercher_tickets","arguments":{"question":"vpn"},"_meta":{"ai.opencode/sessionID":"ses_1"}}}""");
            Require((await Call()).GetProperty("result").GetProperty("isError").GetBoolean(), "aucune question en cours");
            using (hub.Open("ses_1", _ => Task.FromResult(new RelaisToolOutput("vu")))) Require(!(await Call()).GetProperty("result").GetProperty("isError").GetBoolean(), "servi pendant la question");
            using (hub.Open("ses_2", _ => Task.FromResult(new RelaisToolOutput("vu")))) Require((await Call()).GetProperty("result").GetProperty("isError").GetBoolean(), "pas pour une autre session");
            Require((await Call()).GetProperty("result").GetProperty("isError").GetBoolean() && !lost.IsCompleted, "refusé ensuite");
            relay.StandardInput.Close();
            await relay.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await lost.WaitAsync(TimeSpan.FromSeconds(5));
            Require(!hub.Ready, "perdu avec la connexion");
        }
        // A relay ends with the pipe of the application.
        using var last = Relay();
        await last.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Require(await hub.ReadyAsync(TimeSpan.FromSeconds(15), default), "dernier relais");
        hub.Dispose();
        await last.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    internal static Task Arguments()
    {
        var today = new DateOnly(2026, 12, 4); // A Friday.
        RelaisToolCall Parse(string name, string json) => RelaisTools.Parse(name, Json(json), today);
        string Refused(string name, string json) { try { Parse(name, json); return ""; } catch (RelaisToolException e) { return e.Message; } }
        Require(Parse(RelaisTools.Search, """{"question":"  le\nvpn   coupe "}""").Text == "le vpn coupe", "texte remis en ligne");
        Require(Parse(RelaisTools.Read, """{"ticket":10037}""").Ticket == "10037" && Parse(RelaisTools.Read, """{"ticket":"#10037"}""").Ticket == "10037" && Parse(RelaisTools.Read, """{"ticket":"[10037]"}""").Ticket == "10037", "numéros");
        Require(Refused(RelaisTools.Read, """{"ticket":"42; DROP"}""").Length > 0 && Refused(RelaisTools.Read, """{"ticket":"0"}""").Length > 0 && Refused(RelaisTools.Read, """{"ticket":["42"]}""").Length > 0, "numéros refusés");
        Require(Refused(RelaisTools.Search, """{"nimporte":3}""").Contains("question", StringComparison.Ordinal) && Refused(RelaisTools.Search, "{}").Length > 0 && Refused(RelaisTools.Search, "[1]").Length > 0 && Refused(RelaisTools.Search, JsonSerializer.Serialize(new { question = new string('a', 301) })).Length > 0, "recherche refusée");
        Require(Refused("supprimer_tout", "{}") == "Outil inconnu." && Refused(RelaisTools.Count, """{"par":"technicien"}""").Contains("categorie", StringComparison.Ordinal) && Refused(RelaisTools.Count, """{"mes":"oui"}""").Length > 0, "choix refusés");
        (DateOnly?, DateOnly?) Days(string period) { var call = Parse(RelaisTools.Count, "{\"periode\":\"" + period + "\"}"); return (call.From, call.Until); }
        Require(Days("semaine") == (new DateOnly(2026, 11, 30), today) && Days("semaine_derniere") == (new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 29)) && Days("mois") == (new DateOnly(2026, 12, 1), today)
            && Days("mois_dernier") == (new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)) && Days("hier") == (new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 3)) && Days("annee_derniere") == (new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)), "dates calculées par l’application");
        Require(Parse(RelaisTools.Count, """{"mes":true,"par":"mois","categorie":"VPN"}""") is { Mine: true, By: "mois", Category: "VPN", From: null }, "compte");
        Require(RelaisTools.Period("semaine", new DateOnly(2026, 12, 6)).From == new DateOnly(2026, 11, 30) && RelaisTools.Period("mois_dernier", new DateOnly(2026, 1, 31)).From == new DateOnly(2025, 12, 1), "dimanche et janvier");
        var schemas = JsonSerializer.Serialize(RelaisTools.Definitions([RelaisTools.Search, RelaisTools.Read, RelaisTools.Count, RelaisTools.Recall, RelaisTools.Prepare]).Select(t => new { t.Name, t.Description, t.Parameters }), RelaisAcpClient.Json);
        Require(schemas.Length < 2600, "schémas courts : " + schemas.Length);
        return Task.CompletedTask;
    }

    internal static async Task ToolboxAsync()
    {
        var steps = new List<string>();
        var tools = new RelaisHarnessFakes.Tools(RelaisHarnessFakes.Recalling, new("que disent le 77 et le 99999 ?", []));
        Task<RelaisToolOutput> Run(string name, string json) => tools.RunAsync(name, Json(json), call => steps.Add(call.Step), default);
        var expectedTools = new[] { RelaisTools.Search, RelaisTools.Read, RelaisTools.Count, RelaisTools.Recall, RelaisTools.Prepare,
            RelaisTools.SearchDocuments, RelaisTools.ReadDocument, RelaisTools.SearchConversations, RelaisTools.ReadConversation };
        Require(RelaisToolbox.Names.Count == expectedTools.Length && RelaisToolbox.Names.ToHashSet(StringComparer.Ordinal).SetEquals(expectedTools),
            "outils autorisés exactement, dont chercher_conversations et lire_conversation, sans doublon ni outil supplémentaire");
        // A ticket is read when a search showed it or the person named it, and what was refused is not kept as an answer.
        var strict = new RelaisHarnessFakes.Tools();
        Task<RelaisToolOutput> Read(string ticket) => strict.RunAsync(RelaisTools.Read, Json("{\"ticket\":\"" + ticket + "\"}"), _ => { }, default);
        Require((await Read("42")) is { Failed: true } unseen && unseen.Text.Contains("pas été trouvé", StringComparison.Ordinal) && strict.FailedReadings == 0, "ni trouvé ni nommé");
        await strict.RunAsync(RelaisTools.Search, Json("""{"question":"vpn"}"""), _ => { }, default);
        Require(!(await Read("42")).Failed, "lu une fois trouvé");
        Require(!strict.Knows("4") && !strict.Knows("2026") && !strict.Knows("55"), "un nombre du texte d’un ticket n’est pas un ticket connu");
        Require((await new RelaisHarnessFakes.Tools().RunAsync(RelaisTools.Recall, Json("""{"question":"x"}"""), _ => { }, default)) is { Failed: false, Text: "Rien n’a été retenu à ce sujet." }, "sans mémoire");
        Require((await Run("proposer_souvenir", """{"texte":"x"}""")).Failed, "retenir n’est pas un outil");
        Require((await Run(RelaisTools.Recall, """{"question":"étiquette"}""")).Text.StartsWith("Retenu le 02/11/2026 (consigne), ticket [42] : ", StringComparison.Ordinal) && tools.Recalled.Single().Id == "m1", "souvenir cité et daté");
        Require((await Run(RelaisTools.Recall, """{"question":"autre"}""")).Text == "Rien n’a été retenu à ce sujet.", "rien de retenu");
        Require((await Run(RelaisTools.Prepare, """{"demande":"Que faire ?"}""")).Failed && tools.Action is null, "action non comprise");
        Require((await Run(RelaisTools.Prepare, """{"demande":"Ferme le ticket #42"}""")).Text.Contains("Rien n’est modifié", StringComparison.Ordinal) && tools.Action is not null, "aperçu d’action");
        Require((await Run(RelaisTools.Prepare, """{"demande":"Ferme le ticket #77"}""")).Failed, "un seul aperçu d’action");
        var found = await Run(RelaisTools.Search, """{"question":"vpn"}""");
        Require(found.Text.StartsWith("[42] VPN coupé · Réseau > VPN · Clos · 04/03/2026\nSolution : ", StringComparison.Ordinal), "ticket présenté : " + found.Text);
        Require((await Run(RelaisTools.Search, """{"question":"vpn"}""")).Text.StartsWith("Vous avez déjà cette réponse", StringComparison.Ordinal) && tools.Asked.Count == 1, "appel répété");
        Require((await Run(RelaisTools.Search, """{"question":"drone"}""")).Text == "Aucun ticket proche de cette recherche.", "rien de proche");
        // Other words, the same ticket: a real 9B searched until its time was over (run 51132869399). It is told that nothing else comes.
        var again = await Run(RelaisTools.Search, """{"question":"coupure vpn"}""");
        Require(!again.Failed && again.Text == "Aucun autre ticket : cette recherche rend seulement [42], déjà montré. Répondez maintenant avec ce qui a été lu, ou lisez un détail manquant avec lire_ticket."
            && tools.Asked.Count == 3 && tools.Tickets.Count(t => t.Id == "42") == 1, "même ticket retrouvé avec d’autres mots : " + again.Text);
        var more = await Run(RelaisTools.Search, """{"question":"vpn et badge"}""");
        Require(more.Text.StartsWith("[43] Badge refusé", StringComparison.Ordinal) && more.Text.EndsWith("\nAussi [42], déjà montré.", StringComparison.Ordinal) && !more.Text.Contains("VPN coupé", StringComparison.Ordinal)
            && tools.Tickets.Count(t => t.Id is "42" or "43") == 2, "seul le nouveau ticket est écrit en entier : " + more.Text);
        Require((await Run(RelaisTools.Read, """{"ticket":"99999"}""")) is { Failed: true }, "ticket inconnu");
        Require((await Run(RelaisTools.Read, """{"ticket":"77"}""")).Text.Length <= RelaisMcpServer.MaximumOutput && (await Run(RelaisTools.Count, "{}")).Text.Length == RelaisMcpServer.MaximumOutput, "sorties bornées");
        Require((await Run(RelaisTools.Search, """{"question":"ERREUR"}""")) is { Failed: true } failed && !failed.Text.Contains("SECRET", StringComparison.Ordinal), "erreur de lecture tue");
        Require(steps.Contains("Je lis le ticket 77") && steps.Contains("Je cherche « vpn »") && steps.Contains("Je compte les tickets") && steps.Contains("Je prépare un aperçu") && steps.Count(s => s == "Je cherche « vpn »") == 1, "étapes : " + string.Join(" | ", steps));
        Require(!tools.Told.Contains("SECRET", StringComparison.Ordinal) && tools.Told.Contains("VPN coupé", StringComparison.Ordinal), "ce que le modèle a lu");
    }

    internal static async Task LibraryAsync(string root)
    {
        var library = RelaisQualityChecks.Shipped();
        var (store, installation) = await RelaisQualityChecks.OpenAsync(root, library);
        RelaisLibraryTools Tools(string written = "") => new(store, installation, new(), new(written, []));
        var tools = Tools(library.Tickets[0].Id + " et 99999999");
        Task<RelaisToolOutput> Run(string name, string json) => tools.RunAsync(name, Json(json), _ => { }, default);
        var found = await Run(RelaisTools.Search, """{"question":"badge refusé bâtiment B"}""");
        Require(!found.Failed && tools.Tickets.Count is > 0 and <= 3 && found.Text.Length <= RelaisMcpServer.MaximumOutput && tools.Tickets.All(t => library.Tickets.Any(x => x.Id == t.Id)), "recherche : " + found.Text);
        Require(tools.Tickets.Any(t => library.Tickets.Single(x => x.Id == t.Id).Sujet == "badge"), "le sujet cherché");
        Require((await Run(RelaisTools.Search, """{"question":"zzzxq"}""")).Text == "Aucun ticket proche de cette recherche.", "mot absent : rien");
        var ticket = library.Tickets[0];
        var read = await Run(RelaisTools.Read, "{\"ticket\":\"" + ticket.Id + "\"}");
        Require(!read.Failed && read.Text.StartsWith("[" + ticket.Id + "]", StringComparison.Ordinal) && read.Text.Contains(ticket.Solution[..30], StringComparison.Ordinal) && read.Text.Contains("Suivis : " + ticket.Suivis[0][..20], StringComparison.Ordinal) && !read.Text.Contains("Technicien synthétique", StringComparison.Ordinal), "lecture : " + read.Text);
        Require((await Run(RelaisTools.Read, """{"ticket":"99999999"}""")).Failed, "ticket inconnu");
        var total = await Run(RelaisTools.Count, "{}");
        Require(total.Text == "Total : " + library.Tickets.Length + " tickets conservés sur ce poste.", "compte : " + total.Text);
        var vpn = library.Tickets.Count(t => t.Categorie.Contains("vpn", StringComparison.OrdinalIgnoreCase));
        Require(vpn > 1 && (await Run(RelaisTools.Count, """{"categorie":"VPN"}""")).Text.StartsWith("Total : " + vpn + " tickets", StringComparison.Ordinal), "compte par catégorie");
        var months = (await Run(RelaisTools.Count, """{"par":"mois"}""")).Text;
        var top = library.Tickets.GroupBy(t => new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero).AddDays(t.Jour).LocalDateTime.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First();
        Require(months.Contains("Par mois : " + top.Key + " = " + top.Count(), StringComparison.Ordinal), "compte par mois : " + months);
        Require((await Run(RelaisTools.Count, """{"mes":true}""")).Text.Contains("mes tickets", StringComparison.Ordinal), "« mes » : dit qu’il ne sait pas");
        // The answer as the page shows it: the tickets it cites numbered as in its text, the others beside, the thread for the next question.
        var shown = Tools(ticket.Id);
        await shown.RunAsync(RelaisTools.Search, Json("""{"question":"badge refusé bâtiment B"}"""), _ => { }, default);
        await shown.RunAsync(RelaisTools.Read, Json("{\"ticket\":\"" + ticket.Id + "\"}"), _ => { }, default);
        var first = shown.Tickets.First(t => t.Id != ticket.Id);
        RelaisHarnessResult Said(string text) => new("", text, ["12 Mo"], 0, 0, 0, 0, 0, 0);
        var local = RelaisHarnessAnswer.Local(Said("Faites ceci [" + ticket.Id + "], puis cela [" + first.Id + "], et encore [" + ticket.Id + "]."), shown, "badge", null, [new("Je cherche")]);
        Require(local.Mode == "written" && local.Message == "Faites ceci [1], puis cela [2], et encore [1]." && local.Sources.Select(s => s.Ticket.Id).SequenceEqual([ticket.Id, first.Id]) && local.Sources.Select(s => s.Group).SequenceEqual([0, 1])
            && local.Points.Select(p => p.SourceKey).SequenceEqual(local.Sources.Select(s => s.Key)) && local.Unverified.Single() == "12 Mo" && local.Mark == "" && local.Sources.All(s => s.ChunkKey.Length > 0 && s.ContentHash.Length > 0) && await store.RelaisSourcesCurrentAsync(installation, local.Sources, default) && local.Steps.Count == 1 && local.Notice == "", "réponse citée : " + local.Message);
        Require(local.Similar.Count == local.SimilarCount && local.Similar.All(s => s.Ticket.Id != ticket.Id && s.Ticket.Id != first.Id) && local.Thread!.Answer == "Faites ceci, puis cela, et encore." && local.Thread.Question == "badge", "autres tickets et fil");
        var unsourced = RelaisHarnessAnswer.Local(Said("Relancez le poste."), Tools(), "badge", local.Thread, []);
        Require(unsourced.Mode == "advice" && unsourced.Sources.Count == 0 && unsourced.Mark == RelaisHarnessAnswer.Unsourced, "réponse sans source : dite");
        var counted = Tools();
        await counted.RunAsync(RelaisTools.Count, Json("""{"mes":true}"""), _ => { }, default);
        string Mark(RelaisToolbox box, string text, int cited = 0) => RelaisHarnessAnswer.Mark(box, cited, Said(text));
        Require(!counted.Counted && Mark(counted, "Il y en a 3 tickets.") == RelaisHarnessAnswer.Unsourced, "un compte refusé ne vaut pas source");
        await counted.RunAsync(RelaisTools.Count, Json("{}"), _ => { }, default);
        var number = library.Tickets.Length;
        Require(counted.Counted && Mark(counted, "Il y a " + number + " tickets conservés.") == "" && Mark(counted, "Total : " + number + " tickets.") == "", "un compte vaut source de son nombre");
        Require(Mark(counted, "Il y a " + number + " tickets. Videz le cache puis redémarrez le poste.") == RelaisHarnessAnswer.CountOnly && Mark(counted, "Il y a " + (number + 1) + " tickets.") == RelaisHarnessAnswer.CountOnly && Mark(counted, "Relancez le client.") == RelaisHarnessAnswer.CountOnly, "et de rien d’autre");
        Require(Mark(counted, "Relancez le client.", cited: 1) == "", "un ticket cité");
        var none = new RelaisLibraryTools(store, "https://ailleurs.example/glpi", new());
        await none.RunAsync(RelaisTools.Count, Json("{}"), _ => { }, default);
        Require(Mark(none, "Aucun ticket conservé.") == "" && Mark(none, "Réinstallez le client.") == RelaisHarnessAnswer.CountOnly, "aucun ticket : rien n’appuie une procédure");
        var recalling = new RelaisHarnessFakes.Tools(RelaisHarnessFakes.Recalling);
        await recalling.RunAsync(RelaisTools.Recall, Json("""{"question":"étiquette"}"""), _ => { }, default);
        Require(Mark(recalling, "Utilisez la Zebra.") == RelaisHarnessAnswer.Remembered && recalling.Knows("42"), "un souvenir rappelé se dit, et se vérifie");
        Require(RelaisHarnessAnswer.Mark(recalling, 1, Said("x") with { Claimed = true }) == RelaisHarnessAnswer.Claimed && RelaisHarnessAnswer.Mark(Tools(), 0, Said("x") with { Claimed = true }) == RelaisHarnessAnswer.Unsourced + " " + RelaisHarnessAnswer.Claimed, "une phrase retirée se dit");
        Require((await Tools().RunAsync(RelaisTools.Prepare, Json("""{"demande":"Ferme le ticket #42"}"""), _ => { }, default)) is { Failed: true } offline && offline.Text.Contains("source GLPI en direct", StringComparison.Ordinal), "aucune action hors connexion");
        Require(RelaisHarnessAnswer.Cited(local.Thread, installation).SequenceEqual([ticket.Id, first.Id]) && RelaisHarnessAnswer.Cited(local.Thread, "https://ailleurs.example/glpi").Count == 0 && RelaisHarnessAnswer.Cited(null, installation).Count == 0, "tickets de la réponse précédente : " + string.Join(",", local.Thread!.Cited));
        Require(new RelaisLibraryTools(store, installation, new(), new("et le détail de ce ticket ?", RelaisHarnessAnswer.Cited(local.Thread, installation))).Knows(ticket.Id), "connus de la suite");
        // A number that the text of a ticket holds, not read: neither opened nor citable.
        Require((await Tools().RunAsync(RelaisTools.Read, Json("{\"ticket\":\"" + ticket.Id + "\"}"), _ => { }, default)).Failed, "ni trouvé ni nommé");
        // A ticket opened again while the answer is written is no source, and is not read afterwards.
        var writing = Tools(ticket.Id);
        Require(!(await writing.RunAsync(RelaisTools.Read, Json("{\"ticket\":\"" + ticket.Id + "\"}"), _ => { }, default)).Failed && await writing.CurrentAsync(default), "lue et toujours valable");
        var kept = (await store.GetAsync(TicketLibraryRules.Key(new TicketReference(ticket.Id, installation + "/front/ticket.form.php?id=" + ticket.Id)), default))!.Seed;
        kept.StatusCode = 2; kept.Status = "En cours"; kept.LastModifiedRaw = "2026-11-20 10:00:00"; kept.LastModifiedAt = new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero); kept.ObservedAt = kept.LastModifiedAt.Value.AddMinutes(5);
        await store.ObserveSeedAsync(kept);
        Require(!await writing.CurrentAsync(default), "rouverte entre-temps : la réponse n’est pas montrée");
        var reopened = await Tools(ticket.Id).RunAsync(RelaisTools.Read, Json("{\"ticket\":\"" + ticket.Id + "\"}"), _ => { }, default);
        Require(reopened.Failed && !reopened.Text.Contains(ticket.Solution[..30], StringComparison.Ordinal) && reopened.Text.Contains("n’est plus à jour", StringComparison.Ordinal), "rouverte : elle n’est plus lue : " + reopened.Text);
        Require(RelaisHarnessAnswer.Previous("Relancez [1]. Puis [2].", ["42", "", "42", "77"]) == "Relancez. Puis. (tickets cités : 42, 77)" && RelaisHarnessAnswer.Previous("Rien.", []) == "Rien.", "réponse précédente relue");
        // Another installation of the same library sees nothing of this one.
        var other = new RelaisLibraryTools(store, "https://ailleurs.example/glpi", new(), new(ticket.Id, []));
        Require((await other.RunAsync(RelaisTools.Read, Json("{\"ticket\":\"" + ticket.Id + "\"}"), _ => { }, default)).Failed
            && (await other.RunAsync(RelaisTools.Count, Json("{}"), _ => { }, default)).Text.StartsWith("Total : 0 ticket", StringComparison.Ordinal)
            && (await other.RunAsync(RelaisTools.Search, Json("""{"question":"badge refusé"}"""), _ => { }, default)).Text == "Aucun ticket proche de cette recherche.", "autre installation");
        // The thresholds of the search by meaning: what is too far is not shown.
        var far = new RelaisLibraryTools(store, installation, new() { Vectors = (texts, _) => Task.FromResult<byte[][]?>(texts.Select(_ => new byte[1024]).ToArray()) });
        Require(!(await far.RunAsync(RelaisTools.Search, Json("""{"question":"badge refusé bâtiment B"}"""), _ => { }, default)).Failed, "vecteurs sans voisin");

        // Long description (>420 chars) + empty Solution + useful final follow-up in Exchanges:
        // Read preserves the end-of-ticket exchange separately and Sourced cites it as an observation, never promoted to Solution.
        var longDesc = string.Join(" ", Enumerable.Repeat("Contexte technique initial sans la piste finale du suivi.", 12));
        const string finalExchange = "Le profil MTU du tunnel VPN a été abaissé à 1360 octets pour contourner ERRLONG420.";
        var exchangeTicket = new RelaisToolTicket("500", "https://glpi.invalid/front/ticket.form.php?id=500",
            "VPN erreur ERRLONG420 · suivi de fin", Status: "Clos", Solution: "", Problem: longDesc)
        {
            Exchanges = ["[Suivi · 2026-12-18 09:00] Premier test sans effet sur le poste.", "[Suivi · 2026-12-18 11:30] " + finalExchange]
        };
        var exchangeTools = new ExchangeBox(exchangeTicket);
        var readLong = await exchangeTools.RunAsync(RelaisTools.Read, Json("""{"ticket":"500"}"""), _ => { }, default);
        Require(!readLong.Failed && readLong.Text.Contains(finalExchange, StringComparison.Ordinal)
            && readLong.Text.Contains("échanges et suivis du ticket", StringComparison.Ordinal),
            "suivi de fin préservé au-delà de 420 caractères : " + readLong.Text);
        var (sourcedText, sourcedItems, _) = RelaisHarnessAnswer.Sourced(
            new("", "Dans le ticket [500] : " + finalExchange, [], 0, 0, 0, 0, 0, 0),
            exchangeTools, "Dans le ticket #500, quel est le suivi pour ERRLONG420 ?", null, null);
        Require(sourcedItems.Count == 1 && sourcedItems[0].Ticket!.Id == "500" && sourcedItems[0].Ticket!.Solution == ""
            && sourcedText.Contains("1360 octets", StringComparison.Ordinal),
            "suivi de fin citable comme constat sans promotion en Solution : " + sourcedText);
    }

    private sealed class ExchangeBox(RelaisToolTicket ticket) : RelaisToolbox(null, new(ticket.Id, []))
    {
        protected override Task<IReadOnlyList<RelaisToolTicket>> SearchAsync(string question, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<RelaisToolTicket>>([ticket]);
        protected override Task<RelaisToolTicket?> ReadAsync(string id, CancellationToken ct) =>
            Task.FromResult<RelaisToolTicket?>(id == ticket.Id ? ticket : null);
        protected override Task<string> CountAsync(RelaisToolCall call, CancellationToken ct) => Task.FromResult("Total : 1 ticket.");
    }
}
