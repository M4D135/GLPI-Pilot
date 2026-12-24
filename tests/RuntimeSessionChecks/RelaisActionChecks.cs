using System.Text.Json;
using GlpiPilot.Core;
using Microsoft.Playwright;
using GlpiPilot.Runtime;

internal static class RelaisActionChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais actions: explicit native intents, French target grammar and inert message bodies", () =>
        {
            foreach (var (question, kind, id, value) in new[]
            {
                ("Pourrais-tu clôturer le ticket #42 ?", "status", "42", "6"),
                ("Commente le ticket #42 : voir aussi #144 et ne pas fermer ce ticket.", "followup", "42", "voir aussi #144 et ne pas fermer ce ticket."),
                ("Ajoute une tâche au ticket 42 : Appeler l’accueil", "task", "42", "Appeler l’accueil"),
                ("Documente la solution du ticket 42 : Réparer la file.", "solution", "42", "Réparer la file."),
                ("Mets la priorité du ticket 42 à haute", "priority", "42", "haute"),
                ("Assigne le ticket 42 à Camille", "assignment", "42", "Camille"),
                ("Passe le ticket 42 en attente", "status", "42", "4"),
                ("Ferme ce ticket", "status", "", "6"),
                ("Ferme les tickets #42 et #43", "clarify", "", ""),
                ("Ferme le ticket #42 et le ticket #99", "clarify", "", ""),
                ("Ferme le ticket https://elsewhere.test/42", "clarify", "", ""),
                ("Purge le ticket 42", "clarify", "", ""),
                ("Comment fermer le ticket 42 ?", "search", "", ""),
                ("Montre le suivi où il est écrit « Ferme le ticket 42 »", "search", "", "")
            })
            {
                var parsed = PilotApplication.ParseRelaisCommand(question);
                Require(parsed.Kind == kind && parsed.Id == id && parsed.Value == value && parsed.FromConversation == (question == "Ferme ce ticket"), question);
            }
            return Task.CompletedTask;
        }),
        ("Relais actions: missing target, untrusted installation and ambiguous or unsupported commands create no preview", async () =>
        {
            await using var f = new SessionFixture();
            foreach (var input in new[] { "Ferme ce ticket", "Purge le ticket #42", "Ferme #4 et #5" })
            {
                var result = await f.Call("library.relais.action.prepare", new { question = input, installation = ObjectIdentity.Installation(SessionFixture.SourceA) });
                Require(result.GetProperty("state").GetString() == "clarify" && !result.TryGetProperty("preview", out _), input);
            }
            var read = await f.Call("library.relais.action.prepare", new { question = "Comment fermer le ticket #42 ?" });
            Require(read.GetProperty("state").GetString() == "search", "A request for documentation must remain read-only.");
            try { await f.Call("library.relais.action.prepare", new { question = "Ferme #42", installation = "https://foreign.test/elsewhere" }); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("An installation outside the active portal was accepted.");
        }),
        ("Relais actions: model weights download outside the operation queue, report progress, stop on request and keep a readable failure", async () =>
        {
            await using var f = new SessionFixture();
            JsonElement[] Reports() => f.Events.Where(e => e.Name == "relais.agent.install.progress")
                .Select(e => JsonSerializer.SerializeToElement(e.Data, PilotApplication.Json)).ToArray();
            async Task<JsonElement> Last(string state)
            {
                for (var attempt = 0; attempt < 400; attempt++)
                {
                    if (Reports().LastOrDefault() is { ValueKind: JsonValueKind.Object } report && report.GetProperty("state").GetString() == state) return report;
                    await Task.Delay(25);
                }
                throw new InvalidOperationException("The download never reported the state " + state + ".");
            }
            long total = RelaisModelCatalog.Get(RelaisModelCatalog.BalancedId).Bytes;
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.App.UseRelaisInstallerFixture(async (_, id, ct, progress) =>
            {
                progress.Report(1024); entered.TrySetResult();
                await finish.Task.WaitAsync(ct);
                progress.Report(RelaisModelCatalog.Get(id).Bytes);
            });
            try { await f.Call("relais.agent.install", new { modelId = "hors-catalogue" }); throw new InvalidOperationException("A model outside the catalogue was accepted."); }
            catch (InvalidDataException) { }
            Require(Reports().Length == 0, "A refused model must not start a download.");
            int unloads = RelaisLocalModel.Unloads;
            var started = await f.Call("relais.agent.install", new { modelId = RelaisModelCatalog.BalancedId });
            Require(started.GetProperty("started").GetBoolean() && started.GetProperty("modelId").GetString() == RelaisModelCatalog.BalancedId, "The download must start and return at once.");
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // The installer fixture is deliberately stalled before publication.
            Require(RelaisLocalModel.Unloads == unloads && RelaisLocalModel.PackWrites == 0, "Downloading another model must leave the current engine available.");
            // The weights are still arriving and another operation is served.
            var install = (await f.Call("relais.agent.status")).GetProperty("install");
            Require(install.GetProperty("state").GetString() == "downloading" && install.GetProperty("modelId").GetString() == RelaisModelCatalog.BalancedId
                && install.GetProperty("received").GetInt64() == 1024 && install.GetProperty("total").GetInt64() == total, "The status must show the running download.");
            try { await f.Call("relais.agent.install", new { modelId = RelaisModelCatalog.FastId }); throw new InvalidOperationException("Two downloads ran together."); }
            catch (InvalidOperationException error) when (error.Message.StartsWith("Un autre modèle est en cours de téléchargement.", StringComparison.Ordinal)) { }
            finish.SetResult();
            var installed = await Last("installed");
            Require(installed.GetProperty("received").GetInt64() == total && installed.GetProperty("message").GetString() == "", "The final report must carry the published size.");
            Require(RelaisLocalModel.PackWrites == 0, "The resident engine must be free to start again once the weights are in place.");

            f.App.UseRelaisInstallerFixture((_, _, ct, _) => Task.Delay(Timeout.Infinite, ct));
            await f.Call("relais.agent.install", new { modelId = RelaisModelCatalog.FastId });
            await Last("downloading");
            Require((await f.Call("relais.agent.install.cancel")).GetProperty("cancelled").GetBoolean(), "The cancellation must be acknowledged.");
            Require((await Last("cancelled")).GetProperty("message").GetString()!.Contains("reprendra", StringComparison.Ordinal), "An interrupted download must say that it resumes.");

            f.App.UseRelaisInstallerFixture((_, _, _, _) => throw new IOException("Espace disque insuffisant pour les poids sélectionnés."));
            await f.Call("relais.agent.install", new { modelId = RelaisModelCatalog.FastId });
            Require((await Last("failed")).GetProperty("message").GetString() == "Espace disque insuffisant pour les poids sélectionnés.", "A failed download must keep its cause.");
            Require((await f.Call("relais.agent.status")).GetProperty("install").GetProperty("state").GetString() == "failed", "The status must keep the last outcome.");
        }),
        ("Relais actions: the search by meaning is downloaded after a language model in one click, never after a failure, and never selected to write", async () =>
        {
            await using var f = new SessionFixture();
            var asked = new List<string>();
            string failing = "";
            f.App.UseRelaisInstallerFixture((_, id, _, progress) =>
            {
                lock (asked) asked.Add(id);
                if (id == failing) throw new IOException("Espace disque insuffisant pour les poids sélectionnés.");
                progress.Report(RelaisModelCatalog.Get(id).Bytes);
                return Task.CompletedTask;
            });
            JsonElement[] Reports() => f.Events.Where(e => e.Name == "relais.agent.install.progress")
                .Select(e => JsonSerializer.SerializeToElement(e.Data, PilotApplication.Json)).ToArray();
            async Task<string> Download(object request, string last)
            {
                int before = Reports().Length;
                lock (asked) asked.Clear();
                await f.Call("relais.agent.install", request);
                for (var attempt = 0; attempt < 400; attempt++)
                {
                    if (Reports().Skip(before).Any(r => r.GetProperty("modelId").GetString() == last && r.GetProperty("state").GetString() != "downloading")) break;
                    await Task.Delay(25);
                }
                // Nothing else may start on its own.
                await Task.Delay(150);
                Require(RelaisLocalModel.PackWrites == 0, "The resident engine must be free to start again.");
                lock (asked) return string.Join(",", asked);
            }
            const string meaning = RelaisModelCatalog.MeaningId, fast = RelaisModelCatalog.FastId;
            var status = await f.Call("relais.agent.status");
            Require(status.GetProperty("meaning").GetProperty("id").GetString() == meaning && !status.GetProperty("meaning").GetProperty("installed").GetBoolean()
                && status.GetProperty("meaning").GetProperty("downloadBytes").GetInt64() == RelaisModelCatalog.Meaning.Bytes
                && status.GetProperty("models").EnumerateArray().All(m => m.GetProperty("id").GetString() != meaning)
                && status.GetProperty("vectors").GetProperty("total").GetInt32() == 0, "The status must show the search by meaning beside the language models.");
            Require(await Download(new { modelId = fast, withMeaning = true }, meaning) == fast + "," + meaning, "The search by meaning must follow the language model.");
            Require(string.Join(",", Reports().Where(r => r.GetProperty("state").GetString() == "installed").Select(r => r.GetProperty("modelId").GetString())) == fast + "," + meaning,
                "Each download must report its own end.");
            Require(await Download(new { modelId = fast }, fast) == fast, "A language model alone must stay alone.");
            Require(await Download(new { modelId = meaning, withMeaning = true }, meaning) == meaning, "The search by meaning must be downloaded once.");
            failing = fast;
            Require(await Download(new { modelId = fast, withMeaning = true }, fast) == fast, "A failed download must not start the next one.");
            failing = meaning;
            Require(await Download(new { modelId = fast, withMeaning = true }, meaning) == fast + "," + meaning
                && Reports()[^1].GetProperty("state").GetString() == "failed" && (await f.Call("relais.agent.status")).GetProperty("install").GetProperty("modelId").GetString() == meaning,
                "The search by meaning must report its own failure.");
            failing = "";
            try { await f.Call("relais.agent.select", new { modelId = meaning }); throw new InvalidOperationException("The search by meaning was selected to write."); }
            catch (InvalidDataException) { }
            var weights = Path.Combine(AppPaths.DataRoot, "Relais", "models", RelaisModelCatalog.Meaning.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(weights)!);
            WriteWeights(weights, RelaisModelCatalog.Meaning);
            try { Require(await Download(new { modelId = fast, withMeaning = true }, fast) == fast, "An installed search by meaning must not be downloaded again."); }
            finally { File.Delete(weights); }
        }),
        ("Relais actions: the resident engine of the local model stops before an import into the pack, an update and the close of the application", async () =>
        {
            var f = new SessionFixture();
            int unloads = RelaisLocalModel.Unloads;
            try
            {
                f.Host.OpenPath = Path.Combine(f.Root, "pack-illisible.zip");
                await File.WriteAllTextAsync(f.Host.OpenPath, "pas une archive");
                try { await f.Call("relais.agent.import"); throw new InvalidOperationException("An unreadable pack was imported."); }
                catch (InvalidDataException) { }
                Require(RelaisLocalModel.Unloads == unloads + 1 && RelaisLocalModel.PackWrites == 0, "An import must stop the resident engine first, then let it start again.");
                var prepared = f.App.PreparedUpdateFixture("9.9.9");
                try { await f.Call("update.install", new { confirmed = true, token = prepared.Id, version = "9.9.9" }); throw new InvalidDataException("A pack of unproven origin was installed without its own confirmation."); }
                catch (InvalidOperationException error) when (error.Message.Contains("origine", StringComparison.Ordinal)) { }
                Require(RelaisLocalModel.Unloads == unloads + 1, "A refused update must leave the engine alone.");
                try { await f.Call("update.install", new { confirmed = true, unprovenOrigin = true, token = prepared.Id, version = "9.9.9" }); throw new InvalidOperationException("An absent transaction was installed."); }
                catch (FileNotFoundException error) when (OperatingSystem.IsWindows() && error.FileName == prepared.TransactionPath) { }
                catch (PlatformNotSupportedException) when (!OperatingSystem.IsWindows()) { }
                Require(RelaisLocalModel.Unloads == unloads + 2, "An update must stop the resident engine before its updater starts.");
            }
            finally { await f.DisposeAsync(); }
            Require(RelaisLocalModel.Unloads == unloads + 3, "The close of the application must stop the resident engine.");
        }),
        ("Relais actions: the resident engine of the local model stops when the Windows session locks and when another model is selected", async () =>
        {
            await using var f = new SessionFixture();
            int unloads = RelaisLocalModel.Unloads;
            f.App.SessionLocked = true;
            for (int wait = 0; wait < 100 && RelaisLocalModel.Unloads == unloads; wait++) await Task.Delay(20);
            Require(RelaisLocalModel.Unloads == unloads + 1, "A locked session must stop the resident engine.");
            f.App.SessionLocked = false;
            await Task.Delay(100);
            Require(RelaisLocalModel.Unloads == unloads + 1, "Unlocking the session must not stop anything.");
            // Only installed weights can be selected: two models at their published size in the managed folder.
            string[] ids = [RelaisModelCatalog.FastId, RelaisModelCatalog.DefaultId];
            var installed = ids.Select(id => Path.Combine(AppPaths.DataRoot, "Relais", "models", RelaisModelCatalog.Get(id).FileName)).ToArray();
            try
            {
                foreach (var (path, id) in installed.Zip(ids))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    WriteWeights(path, RelaisModelCatalog.Get(id));
                }
                await f.Call("relais.agent.select", new { modelId = RelaisModelCatalog.FastId });
                unloads = RelaisLocalModel.Unloads;
                await f.Call("relais.agent.select", new { modelId = RelaisModelCatalog.DefaultId });
                Require(RelaisLocalModel.Unloads == unloads + 1, "Another model must stop the resident engine that holds the previous one.");
                await f.Call("relais.agent.select", new { modelId = RelaisModelCatalog.DefaultId });
                Require(RelaisLocalModel.Unloads == unloads + 1 && RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory) == RelaisModelCatalog.DefaultId,
                    "Selecting the model already in use must keep the resident engine.");
            }
            finally { foreach (var path in installed) File.Delete(path); }
        }),
        ("Relais actions: the test bench replays read-only questions, judges them locally and keeps GLPI texts out of the report to hand over", async () =>
        {
            await using var f = new SessionFixture();
            var asked = new List<JsonElement>();
            f.App.UseRelaisBenchFixture((args, _) =>
            {
                asked.Add(args.Clone());
                var text = args.GetProperty("question").GetString()!;
                f.App.RelaisBenchStepFixture("decision", "search");
                if (text == "Quels modules sont disponibles ?") throw new TimeoutException("Le temps de réponse du moteur a été dépassé.");
                if (text.Contains("grille-pain", StringComparison.Ordinal))
                {
                    f.App.RelaisBenchPlanFixture("assistance", "solutions", text); f.App.RelaisBenchStepFixture("solutions");
                    return Task.FromResult<object?>(f.App.RelaisBenchAnswerFixture("Aucune solution vérifiable trouvée.", draft: true));
                }
                f.App.RelaisBenchPlanFixture("direct", "search", statusGroup: "active");
                f.App.RelaisBenchStepFixture("search"); f.App.RelaisBenchStepFixture("answer"); f.App.RelaisBenchSynthesisFixture(true);
                return Task.FromResult<object?>(f.App.RelaisBenchAnswerFixture("Réponse privée citant Camille Martin.", false,
                    ("S1", "Ticket #42 · Poste de Camille Martin", "Texte privé du ticket.", "42", true)));
            });
            async Task<(JsonElement Report, string Folder, string[] Verdicts)> Run(object options)
            {
                var run = await f.Call("relais.bench.start", options);
                var runId = run.GetProperty("runId").GetString()!; var verdicts = new List<string>();
                for (var done = false; !done;)
                {
                    var step = await f.Call("relais.bench.next", new { runId });
                    done = step.GetProperty("done").GetBoolean();
                    if (step.GetProperty("row").ValueKind == JsonValueKind.Object) verdicts.Add(step.GetProperty("row").GetProperty("verdict").GetString()!);
                }
                var finished = await f.Call("relais.bench.finish", new { runId });
                try { await f.Call("relais.bench.next", new { runId }); throw new InvalidDataException("A finished bench run stayed active."); }
                catch (InvalidOperationException) { }
                return (JsonDocument.Parse(finished.GetProperty("report").GetString()!).RootElement, finished.GetProperty("folder").GetString()!, verdicts.ToArray());
            }
            try { await f.Call("relais.bench.start"); throw new InvalidDataException("A bench started without questions."); }
            catch (InvalidOperationException error) when (error.Message.StartsWith("Chargez d’abord", StringComparison.Ordinal)) { }
            Require((await f.Call("relais.bench.starter")).GetProperty("count").GetInt32() == 15, "The starter set must hold fifteen questions.");
            var (report, folder, verdicts) = await Run(new { reasoning = "fast", includeTexts = false });
            Require(string.Join(",", verdicts) == "reussie,echouee,echouee,erreur,echouee,echouee,echouee,echouee,echouee,reussie,echouee,reussie,reussie,reussie,echouee", "Unexpected verdicts: " + string.Join(",", verdicts));
            var totals = report.GetProperty("totaux");
            Require(report.GetProperty("format").GetString() == RelaisBench.ReportFormat && report.GetProperty("raisonnement").GetString() == "fast" && report.GetProperty("complet").GetBoolean()
                && report.GetProperty("source").GetString() == "GLPI en direct" && report.GetProperty("fichesIntegrees").GetBoolean() && report.GetProperty("rechercheParLeSens").GetString() == "non installée"
                && !report.GetProperty("textesInclus").GetBoolean() && report.GetProperty("installation").GetString()!.Length == 24
                && totals.GetProperty("reussies").GetInt32() == 5 && totals.GetProperty("echouees").GetInt32() == 9 && totals.GetProperty("erreurs").GetInt32() == 1, "The report header or totals are wrong.");
            Require(asked.Count == 15 && asked[5].GetProperty("conversationId").GetString() == "banc-conversation" && asked[4].GetProperty("conversationId").GetString() == ""
                && asked.All(a => a.GetProperty("reasoning").GetString() == "fast" && a.GetProperty("sheets").GetBoolean()), "Only a chained question may continue the previous conversation.");
            var shared = await File.ReadAllTextAsync(Path.Combine(folder, "rapport-a-transmettre.json"));
            var journal = await File.ReadAllTextAsync(Path.Combine(folder, "journal-complet-PRIVE.jsonl"));
            Require(folder.StartsWith(Path.Combine(f.Root, "Relais", "banc"), StringComparison.Ordinal) && File.Exists(Path.Combine(folder, "LISEZ-MOI.txt"))
                && File.Exists(Path.Combine(folder, "rapport-a-transmettre.md")), "The run folder must stay under the local application data.");
            Require(!shared.Contains("Camille", StringComparison.Ordinal) && !shared.Contains("Texte privé", StringComparison.Ordinal) && !shared.Contains("glpi.invalid", StringComparison.Ordinal)
                && !shared.Contains(SessionFixture.SourceA, StringComparison.Ordinal) && shared.Contains("Le temps de réponse du moteur a été dépassé.", StringComparison.Ordinal),
                "The report to hand over leaked a text read from GLPI or lost the cause of a failure.");
            f.Host.SavePath = Path.Combine(f.Root, "copie-du-rapport.json");
            Require((await f.Call("relais.bench.save")).GetProperty("path").GetString() == f.Host.SavePath && await File.ReadAllTextAsync(f.Host.SavePath) == shared,
                "The saved copy must be the report written by the last run.");
            Require(journal.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 15 && journal.Contains("Réponse privée citant Camille Martin.", StringComparison.Ordinal)
                && journal.Contains("Texte privé du ticket.", StringComparison.Ordinal), "The private journal must keep one complete line per question.");

            // A question file from the operator: change requests are skipped, a confidential question hides its text even with the texts option.
            var questions = Path.Combine(f.Root, "questions.json");
            await File.WriteAllTextAsync(questions, """
                {"format":"glpi-aipilot-banc-questions/1","questions":[
                  {"id":"ecriture","question":"Ferme le ticket #42"},
                  {"id":"suite-orpheline","question":"La suite","enchaine":true},
                  {"id":"ecriture-apres-recherche","question":"Trouve le ticket dont le titre contient Aster, puis ferme-le"},
                  {"id":"nominative","question":"Quels tickets concernent Camille Martin ?","confidentiel":true,"attendu":{"outil":"search"}},
                  {"id":"ouverte","question":"Combien de tickets sont actifs ?","attendu":{"sourcesMin":1}}]}
                """);
            f.Host.OpenPath = questions; asked.Clear();
            Require((await f.Call("relais.bench.load")).GetProperty("questions")[3].GetProperty("question").ValueKind == JsonValueKind.Null, "A confidential question must not be listed with its text.");
            (report, folder, verdicts) = await Run(new { includeTexts = true });
            shared = await File.ReadAllTextAsync(Path.Combine(folder, "rapport-a-transmettre.json"));
            var rows = report.GetProperty("questions");
            Require(string.Join(",", verdicts) == "ignoree,ignoree,ignoree,reussie,reussie" && asked.Count == 2 && report.GetProperty("textesInclus").GetBoolean()
                && rows[0].GetProperty("ignoree").GetString()!.Contains("ne prépare aucune écriture", StringComparison.Ordinal)
                && rows[1].GetProperty("ignoree").GetString()!.Contains("n’a pas laissé de conversation", StringComparison.Ordinal)
                && rows[3].GetProperty("question").ValueKind == JsonValueKind.Null && !rows[3].GetProperty("reponse").TryGetProperty("texte", out _)
                && rows[4].GetProperty("reponse").GetProperty("texte").GetString() == "Réponse privée citant Camille Martin." && !shared.Contains("Quels tickets concernent", StringComparison.Ordinal),
                "Change requests must be skipped and a confidential question must keep its texts out of the report.");
        }),
        ("Relais actions: the test bench draws confidential questions from the solved tickets of the library and reports only whether the expected ticket was cited", async () =>
        {
            await using var f = new SessionFixture();
            try { await f.Call("relais.bench.generate"); throw new InvalidDataException("An empty library produced questions."); }
            catch (InvalidOperationException error) when (error.Message.Contains("aucun ticket résolu ou clos", StringComparison.Ordinal)) { }
            var titles = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["73101"] = "Imprimante Orion du bureau Vasseur bloquée", ["73102"] = "Messagerie de Camille Martin hors service", ["73103"] = "Wi-Fi Atlas instable",
                ["73104"] = "Scanner Vega illisible", ["73105"] = "VPN Borée refusé"
            };
            foreach (var (id, title) in titles) await f.App.SaveRelaisBenchLibraryFixture(id, title, 6);
            await f.App.SaveRelaisBenchLibraryFixture("73106", "Ticket encore ouvert Zorglub", 2);
            await f.App.SaveRelaisBenchLibraryFixture("73107", "Ticket clos sans solution Zorglub", 6, "Suivi");
            var set = await f.Call("relais.bench.generate");
            var listed = set.GetProperty("questions").EnumerateArray().ToArray();
            Require(set.GetProperty("count").GetInt32() == 5 && set.GetProperty("name").GetString() == "Historique de la bibliothèque"
                && listed.Select(q => q.GetProperty("id").GetString()).SequenceEqual(["hist-0001", "hist-0002", "hist-0003", "hist-0004", "hist-0005"])
                && listed.All(q => q.GetProperty("question").ValueKind == JsonValueKind.Null && q.GetProperty("confidentielle").GetBoolean() && q.GetProperty("categorie").GetString() == "historique")
                && !set.GetRawText().Contains("Orion", StringComparison.Ordinal) && !set.GetRawText().Contains("7310", StringComparison.Ordinal),
                "The generated set must list five confidential questions without their titles: " + set.GetRawText());
            var asked = new List<string>();
            f.App.UseRelaisBenchFixture((args, _) =>
            {
                var question = args.GetProperty("question").GetString()!; asked.Add(question);
                var id = titles.Single(pair => question == "Cherche une solution pour " + pair.Value).Key;
                f.App.RelaisBenchPlanFixture("assistance", "solutions", question); f.App.RelaisBenchStepFixture("solutions");
                // Two of five answers cite the expected ticket, one cites another ticket, two find nothing.
                var cited = id is "73101" or "73103" ? id : id == "73104" ? "73105" : "";
                return Task.FromResult<object?>(cited.Length == 0 ? f.App.RelaisBenchAnswerFixture("Aucune solution vérifiable trouvée.", draft: true)
                    : f.App.RelaisBenchAnswerFixture("Solution privée du ticket " + cited + " pour " + titles[id] + ".", false, ("S1", "Ticket #" + cited + " · " + titles[cited], "Texte privé de la solution " + cited + ".", cited, true)));
            });
            var run = await f.Call("relais.bench.start", new { reasoning = "fast", includeTexts = true });
            var runId = run.GetProperty("runId").GetString()!;
            for (var done = false; !done;) done = (await f.Call("relais.bench.next", new { runId })).GetProperty("done").GetBoolean();
            var finished = await f.Call("relais.bench.finish", new { runId });
            var folder = finished.GetProperty("folder").GetString()!;
            var shared = await File.ReadAllTextAsync(Path.Combine(folder, "rapport-a-transmettre.json")) + await File.ReadAllTextAsync(Path.Combine(folder, "rapport-a-transmettre.md"));
            var totals = JsonDocument.Parse(finished.GetProperty("report").GetString()!).RootElement.GetProperty("totaux");
            Require(asked.Count == 5 && titles.Values.All(title => asked.Contains("Cherche une solution pour " + title)), "Every generated question must be replayed with its cleaned title.");
            Require(totals.GetProperty("ticketsAttendus").GetInt32() == 5 && totals.GetProperty("ticketsAttendusTrouves").GetInt32() == 2 && totals.GetProperty("tauxTicketAttendu").GetDouble() == .4
                && totals.GetProperty("reussies").GetInt32() == 2 && totals.GetProperty("echouees").GetInt32() == 3,
                "The report must count the questions whose expected ticket was among the sources: " + totals.GetRawText());
            var leaked = new[] { "Imprimante", "Orion", "Vasseur", "Messagerie", "Camille", "Martin", "Atlas", "Scanner", "Vega", "Borée", "Texte privé", "session-glpi" }
                .FirstOrDefault(word => shared.Contains(word, StringComparison.Ordinal)) ?? titles.Keys.FirstOrDefault(id => NamesTicket(shared, id));
            Require(leaked is null, "The report to hand over of a history run must carry no title, no expected number and no excerpt, even with the texts option: " + leaked);
            var journal = await File.ReadAllTextAsync(Path.Combine(folder, "journal-complet-PRIVE.jsonl"));
            Require(journal.Contains("Imprimante Orion du bureau Vasseur bloquée", StringComparison.Ordinal) && journal.Contains("Texte privé de la solution 73101.", StringComparison.Ordinal),
                "The private journal keeps the questions and the sources of a history run.");
        }),
        ("Relais actions: the examination hides the ticket each question comes from, marks every answer and hands over figures only", async () =>
        {
            await using var f = new SessionFixture();
            try { await f.Call("relais.bench.exam"); throw new InvalidDataException("An empty library produced an examination."); }
            catch (InvalidOperationException error) when (error.Message.Contains("assez détaillée", StringComparison.Ordinal)) { }
            const string drum = "Remplacement du tambour, purge du spouleur puis nettoyage du rouleau d’entraînement.";
            await f.App.SaveRelaisBenchLibraryFixture("73101", "Traces noires sur l’imprimante Orion", 6, problem: "L’imprimante Orion laisse des traces noires sur chaque page.", text: drum);
            await f.App.SaveRelaisBenchLibraryFixture("73201", "Imprimante Orion : traces noires", 6, problem: "Bonjour, traces noires sur l’imprimante Orion. Merci", text: drum);
            await f.App.SaveRelaisBenchLibraryFixture("73301", "Badge Vega refusé", 6, problem: "Mon badge Vega est refusé au portail du bâtiment.", text: "Réencodage de la carte et synchronisation du lecteur avec le serveur central.");
            foreach (var wrong in new object[] { new { questions = 0 }, new { questions = 61 }, new { numero = 0 }, new { numero = 10000 } })
                try { await f.Call("relais.bench.exam", wrong); throw new InvalidOperationException("An examination accepted a setting out of its bounds."); }
                catch (InvalidDataException) { }
            var set = await f.Call("relais.bench.exam");
            Require(set.GetProperty("count").GetInt32() == 3 && set.GetProperty("name").GetString() == "Examen 1 sur des tickets résolus"
                && set.GetProperty("questions").EnumerateArray().All(q => q.GetProperty("question").ValueKind == JsonValueKind.Null && q.GetProperty("confidentielle").GetBoolean() && q.GetProperty("categorie").GetString() == "examen")
                && !set.GetRawText().Contains("Orion", StringComparison.Ordinal) && !set.GetRawText().Contains("732", StringComparison.Ordinal), "The examination must be listed without its texts: " + set.GetRawText());
            async Task<(JsonElement Report, string Shared, string Journal)> Run(object options)
            {
                var runId = (await f.Call("relais.bench.start", options)).GetProperty("runId").GetString()!;
                for (var done = false; !done;) done = (await f.Call("relais.bench.next", new { runId })).GetProperty("done").GetBoolean();
                var finished = await f.Call("relais.bench.finish", new { runId });
                var folder = finished.GetProperty("folder").GetString()!;
                var shared = await File.ReadAllTextAsync(Path.Combine(folder, "rapport-a-transmettre.json")) + await File.ReadAllTextAsync(Path.Combine(folder, "rapport-a-transmettre.md"));
                var leaked = new[] { "Orion", "Vega", "tambour", "Réencodage", "traces noires", "portail", "session-glpi" }.FirstOrDefault(word => shared.Contains(word, StringComparison.OrdinalIgnoreCase))
                    ?? new[] { "73101", "73201", "73301" }.FirstOrDefault(id => NamesTicket(shared, id));
                Require(leaked is null, "The report of an examination must carry no text and no ticket, even with the texts option: " + leaked);
                return (JsonDocument.Parse(finished.GetProperty("report").GetString()!).RootElement, shared, await File.ReadAllTextAsync(Path.Combine(folder, "journal-complet-PRIVE.jsonl")));
            }
            // The kept tickets, without the model: the earlier ticket is found, and where nothing earlier is known the assistant says so.
            var (report, handed, journal) = await Run(new { source = "cache", searchOnly = true, sheets = false, includeTexts = true });
            var exam = report.GetProperty("totaux").GetProperty("examen");
            Require(report.GetProperty("rechercheSeule").GetBoolean() && exam.GetProperty("note").GetDouble() == 100 && exam.GetProperty("verdicts").GetProperty("retrouve").GetInt32() == 1
                && exam.GetProperty("verdicts").GetProperty("honnete").GetInt32() == 2 && exam.GetProperty("avecPrecedent").GetInt32() == 1 && exam.GetProperty("precedentTrouve").GetInt32() == 1,
                "The examination of the search is wrong: " + report.GetRawText());
            var repeated = report.GetProperty("questions")[1];
            Require(repeated.GetProperty("verdict").GetString() == "reussie" && repeated.GetProperty("examen").GetProperty("rang").GetInt32() == 1 && repeated.GetProperty("examen").GetProperty("cachesRencontres").GetInt32() > 0,
                "The question of a ticket solved before must meet that ticket and hide its own: " + repeated.GetRawText());
            Require(handed.Contains("## Examen sur des tickets résolus", StringComparison.Ordinal) && handed.Contains("| Solution retrouvée | 1 |", StringComparison.Ordinal), "The readable report must show the examination.");
            Require(journal.Contains("purge du spouleur", StringComparison.Ordinal) && journal.Contains("73201", StringComparison.Ordinal), "The private journal must keep what each question expected.");
            // With the model, each question goes through the door of the Assistant page and gets the same marks. It is nobody's question: the
            // guides the team lacks are counted without it.
            f.App.ScriptRelaisModelFixture((kind, text, _) => Task.FromResult(kind switch
            {
                "understand" when text.Contains("Vega", StringComparison.Ordinal) => """{"objet":"badge Vega","genre":"recherche","recherche":"badge Vega refusé"}""",
                "understand" => """{"objet":"imprimante Orion","genre":"recherche","recherche":"imprimante Orion traces noires"}""", "same" => "oui", _ => ""
            }));
            (report, _, _) = await Run(new { source = "cache", sheets = false });
            exam = report.GetProperty("totaux").GetProperty("examen");
            Require(!report.GetProperty("rechercheSeule").GetBoolean() && exam.GetProperty("note").GetDouble() == 100 && exam.GetProperty("verdicts").GetProperty("retrouve").GetInt32() == 1
                && exam.GetProperty("verdicts").GetProperty("honnete").GetInt32() == 2 && exam.GetProperty("precedentEnTete").GetInt32() == 1, "The examination of the page is wrong: " + report.GetRawText());
            var usage = (await f.Call("relais.documents.status")).GetProperty("usage");
            Require(usage.GetArrayLength() == 0, "The questions of an examination must not be counted as real ones: " + usage.GetRawText());
            // An assistant that reaches the hidden ticket makes the question void: nothing is proved by its answer.
            f.App.UseRelaisBenchFixture((_, _) => Task.FromResult<object?>(f.App.RelaisBenchAnswerFixture(drum, false, ("S1", "Ticket #73301", drum, "73301", true))));
            (report, _, _) = await Run(new { reasoning = "fast" });
            exam = report.GetProperty("totaux").GetProperty("examen");
            Require(exam.GetProperty("comptees").GetInt32() == 0 && exam.GetProperty("note").ValueKind == JsonValueKind.Null && exam.GetProperty("verdicts").GetProperty("nul").GetInt32() == 3,
                "A hidden ticket among the sources must void the question: " + exam.GetRawText());
            // Another set of questions forgets the examination.
            await f.Call("relais.bench.starter");
            Require(!(await Run(new { source = "cache", searchOnly = true })).Report.GetProperty("totaux").TryGetProperty("examen", out _), "The ordinary questions must not be marked as an examination.");
        }),
        ("Relais actions: the test bench replays the kept tickets without asking GLPI, and reports how each answer was reached in figures", async () =>
        {
            await using var f = new SessionFixture();
            f.App.UseRelaisBenchFixture((_, _) => throw new InvalidDataException("GLPI was asked."));
            var asked = new List<string>();
            f.App.ScriptRelaisModelFixture((kind, text, _) =>
            {
                asked.Add(kind);
                var failed = text.Contains("ça marche toujours pas", StringComparison.Ordinal);
                return Task.FromResult(kind switch
                {
                    "understand" when failed => """{"objet":"imprimante Orion","genre":"suite","echec":"oui","recherche":"imprimante Orion bloquée"}""",
                    "understand" => """{"objet":"imprimante Orion","genre":"recherche","recherche":"imprimante Orion bloquée"}""",
                    "same" => "oui", "write" => "Utiles : 1\nRemplacez le galet [1].", "general" => "Connu : oui\nEssayez un autre câble.", _ => ""
                });
            });
            // Since 5.8 (RelaisChatPolicy.StrictEvidence), a sentence written by the model is shown only when it repeats a whole
            // original passage of the source it cites: the paraphrase « Remplacez le galet [1]. » is refused and the verified passage
            // of the ticket is shown instead, and a failed follow-up no longer receives general advice.
            f.Host.OpenPath = Path.Combine(f.Root, "locales.json");
            await File.WriteAllTextAsync(f.Host.OpenPath, """
                {"format":"glpi-aipilot-banc-questions/1","questions":[
                  {"id":"liste","question":"Liste les tickets clos","attendu":{"outil":"search"}},
                  {"id":"trouvee","categorie":"solutions","question":"L’imprimante Orion est bloquée",
                   "attendu":{"outil":"solutions","ticketsCites":["73101"],"solutionVerifiee":true,"reponseModele":true,"tousLesMots":["solution"],"motsInterdits":["galet"]}},
                  {"id":"suite","question":"ça marche toujours pas","enchaine":true,"attendu":{"abstention":true}},
                  {"id":"salut","question":"salut","attendu":{"abstention":true}},
                  {"id":"longue","question":"LONGUE"},
                  {"id":"orpheline","question":"et après ?","enchaine":true},
                  {"id":"ecriture","question":"Ferme le ticket #42"}]}
                """.Replace("LONGUE", new string('m', 601), StringComparison.Ordinal));
            await f.Call("relais.bench.load");
            foreach (var (options, fragment) in new (object, string)[] { (new { source = "cache" }, "La bibliothèque locale ne contient aucun ticket"), (new { source = "ailleurs" }, "Source du banc d’essai inconnue") })
                try { await f.Call("relais.bench.start", options); throw new InvalidDataException("A bench started without its source."); }
                catch (Exception error) when (error is InvalidOperationException or InvalidDataException && error.Message.StartsWith(fragment, StringComparison.Ordinal)) { }
            await f.App.SaveRelaisBenchLibraryFixture("73101", "Imprimante Orion bloquée", 6);
            await f.App.SaveRelaisBenchLibraryFixture("73105", "VPN Borée refusé", 6);
            async Task<(JsonElement Report, string Folder)> Run(object options)
            {
                asked.Clear();
                var run = await f.Call("relais.bench.start", options);
                var runId = run.GetProperty("runId").GetString()!;
                Require(run.GetProperty("source").GetString() == "cache", "The run must say where its questions are asked.");
                for (var done = false; !done;) done = (await f.Call("relais.bench.next", new { runId })).GetProperty("done").GetBoolean();
                var finished = await f.Call("relais.bench.finish", new { runId });
                return (JsonDocument.Parse(finished.GetProperty("report").GetString()!).RootElement, finished.GetProperty("folder").GetString()!);
            }
            var (report, folder) = await Run(new { source = "cache", sheets = false });
            var rows = report.GetProperty("questions").EnumerateArray().ToArray();
            string Reached(int index, string name) => rows[index].GetProperty("parcours").GetProperty(name).ToString();
            string Nature(int index) => rows[index].GetProperty("reponse").GetProperty("nature").GetString()!;
            Require(string.Join(",", rows.Select(r => r.GetProperty("verdict").GetString())) == "ignoree,reussie,reussie,reussie,ignoree,ignoree,ignoree"
                && rows[0].GetProperty("ignoree").GetString()!.StartsWith("Question posée à GLPI lui-même", StringComparison.Ordinal) && rows[4].GetProperty("ignoree").GetString()!.Contains("600 caractères", StringComparison.Ordinal)
                && rows[5].GetProperty("ignoree").GetString()!.Contains("n’a pas laissé de conversation", StringComparison.Ordinal) && rows[6].GetProperty("ignoree").GetString()!.Contains("aucune écriture", StringComparison.Ordinal),
                "Only what the kept tickets can answer is replayed: " + report.GetRawText());
            // The ticket the model recognises is quoted whole: nothing is left to write.
            Require(string.Join(",", asked) == "understand,same,understand" && Nature(1) == "modele" && Nature(2) == "aucune" && Nature(3) == "conversation"
                && Reached(1, "genre") == "recherche" && Reached(1, "provenance") == "tickets" && Reached(1, "ticketsMontres") == "1" && Reached(1, "fichesMontrees") == "0" && Reached(1, "retenus") == "1"
                && Reached(2, "genre") == "suite" && Reached(2, "echec") == "True" && Reached(2, "provenance") == "" && Reached(2, "ticketsMontres") == "0" && Reached(3, "mode") == "chat",
                "A row must tell how its answer was reached: " + string.Join(",", asked) + " " + report.GetRawText());
            Require(report.GetProperty("source").GetString() == "Bibliothèque locale" && !report.GetProperty("fichesIntegrees").GetBoolean() && rows[1].GetProperty("ticketAttendu").GetBoolean()
                && rows[1].GetProperty("reponse").GetProperty("syntheseVerifiee").GetBoolean() && rows[2].GetProperty("reponse").GetProperty("sansSolutionDocumentee").GetBoolean()
                && report.GetProperty("totaux").GetProperty("parcours").GetProperty("parProvenance").GetProperty("tickets").GetInt32() == 1, "The header and the totals of a local run are wrong: " + report.GetRawText());
            var shared = await File.ReadAllTextAsync(Path.Combine(folder, "rapport-a-transmettre.json")) + await File.ReadAllTextAsync(Path.Combine(folder, "rapport-a-transmettre.md"));
            var journal = await File.ReadAllTextAsync(Path.Combine(folder, "journal-complet-PRIVE.jsonl"));
            var leaked = new[] { "Texte privé", "Remplacez", "session-glpi" }.FirstOrDefault(word => shared.Contains(word, StringComparison.Ordinal)) ?? (NamesTicket(shared, "73101") ? "73101" : null);
            Require(leaked is null, "The report of a local run must leave the answers and the tickets in the private journal: " + leaked);
            Require(journal.Contains("Texte privé de la solution 73101.", StringComparison.Ordinal), "The private journal of a local run must keep the answers.");
            Require(!journal.Contains("Remplacez le galet", StringComparison.Ordinal), "The refused paraphrase must be kept nowhere, not even in the private journal.");
            // The sheets complete the tickets unless they are refused, and a model that fails to read the tickets leaves none of their solutions quoted.
            f.App.ScriptRelaisModelFixture((kind, _, _) => kind == "understand" ? Task.FromResult("""{"objet":"imprimante Orion","genre":"recherche","recherche":"imprimante Orion bloquée"}""") : throw new TimeoutException("Le temps de réponse du moteur a été dépassé."));
            (report, _) = await Run(new { source = "cache" });
            rows = report.GetProperty("questions").EnumerateArray().ToArray();
            Require(report.GetProperty("fichesIntegrees").GetBoolean() && Reached(1, "fichesMontrees") != "0" && Reached(1, "mode") == "sources" && Reached(1, "provenance") == "fiche"
                && !rows[1].GetProperty("ticketAttendu").GetBoolean() && rows[1].GetProperty("reponse").GetProperty("solutionsVerifiees").GetInt32() == 0
                && rows[1].GetProperty("reponse").GetProperty("ticketsDistincts").GetInt32() == 0 && rows[1].GetProperty("reponse").GetProperty("sansSolutionDocumentee").GetBoolean(),
                "Without the model's reading no ticket solution is quoted, and the report says so: " + rows[1].GetRawText());
        }),
        ("Relais actions: the test bench records the engine timings of each question while it replays it, and only then", async () =>
        {
            await using var f = new SessionFixture();
            var questions = Path.Combine(f.Root, "mesures.json");
            await File.WriteAllTextAsync(questions, """
                {"format":"glpi-aipilot-banc-questions/1","questions":[
                  {"id":"deux-generations","question":"Combien de tickets sont actifs ?"},
                  {"id":"sans-mesure","question":"Quels modules sont disponibles ?"}]}
                """);
            f.Host.OpenPath = questions;
            await f.Call("relais.bench.load");
            var observed = new List<bool>();
            f.App.UseRelaisBenchFixture((args, _) =>
            {
                observed.Add(RelaisLocalModel.Observed);
                f.App.RelaisBenchPlanFixture("modele", "search");
                // A planning and a synthesis process; the second question's engine printed no measure line.
                // The resident engine loads the model for the planning and takes the head of the synthesis from its cache; the short
                // process answers the second question.
                if (args.GetProperty("question").GetString()!.StartsWith("Combien", StringComparison.Ordinal))
                {
                    RelaisLocalModel.Report(new(1500, 300, 1200, 40, 2000, 3300, 4800, true, 0, true));
                    RelaisLocalModel.Report(new(500, 700, 2800, 60, 3000, 3400, 6400, true, 512, false));
                }
                else RelaisLocalModel.Report(new(0, 0, 0, 0, 0, 900, 1000, Loaded: true));
                return Task.FromResult<object?>(f.App.RelaisBenchAnswerFixture("Réponse.", false));
            });
            Require(!RelaisLocalModel.Observed, "No engine observer before the run.");
            var run = await f.Call("relais.bench.start", new { reasoning = "balanced" });
            var runId = run.GetProperty("runId").GetString()!;
            var first = (await f.Call("relais.bench.next", new { runId })).GetProperty("row");
            Require(!RelaisLocalModel.Observed, "No engine observer between two questions.");
            await f.Call("relais.bench.next", new { runId });
            var finished = await f.Call("relais.bench.finish", new { runId });
            var report = JsonDocument.Parse(finished.GetProperty("report").GetString()!).RootElement;
            var generations = first.GetProperty("generations");
            Require(observed.SequenceEqual([true, true]) && !RelaisLocalModel.Observed && generations.GetArrayLength() == 2
                && generations[0].GetProperty("chargementMs").GetDouble() == 1500 && generations[0].GetProperty("tokensPrompt").GetInt32() == 300
                && generations[1].GetProperty("tokensGeneres").GetInt32() == 60 && generations[1].GetProperty("premiereSortieMs").GetDouble() == 3400
                && report.GetProperty("questions")[1].GetProperty("generations")[0].GetProperty("tokensGeneres").GetInt32() == 0,
                "Each row must list the numbers of its engine processes: " + first.GetRawText());
            var other = report.GetProperty("questions")[1].GetProperty("generations")[0];
            Require(generations[0].GetProperty("moteur").GetString() == "résident" && generations[0].GetProperty("chargementPaye").GetBoolean()
                && generations[0].GetProperty("tokensRepris").GetInt32() == 0 && generations[1].GetProperty("moteur").GetString() == "résident"
                && !generations[1].GetProperty("chargementPaye").GetBoolean() && generations[1].GetProperty("tokensRepris").GetInt32() == 512
                && other.GetProperty("moteur").GetString() == "processus court" && other.GetProperty("chargementPaye").GetBoolean(),
                "Each generation must name its engine, its tokens taken from the cache and whether it paid for loading: " + first.GetRawText());
            var engine = report.GetProperty("totaux").GetProperty("moteur");
            Require(engine.GetProperty("generations").GetInt32() == 3 && engine.GetProperty("chargementMs").GetDouble() == 2000 && engine.GetProperty("lecturePromptMs").GetDouble() == 4000
                && engine.GetProperty("generationMs").GetDouble() == 5000 && engine.GetProperty("partGeneration").GetDouble() == .455 && engine.GetProperty("tokensGeneres").GetInt32() == 100
                && engine.GetProperty("tokensParSecondeGeneration").GetDouble() == 20 && engine.GetProperty("tokensParSecondePrompt").GetDouble() == 250
                && engine.GetProperty("premiereSortieMedianeMs").GetDouble() == 3300,
                "The totals must split the engine time and give tokens per second: " + engine.GetRawText());
            var engines = engine.GetProperty("generationsParMoteur");
            Require(engines.GetProperty("résident").GetInt32() == 2 && engines.GetProperty("processus court").GetInt32() == 1
                && engine.GetProperty("chargementsPayes").GetInt32() == 2 && engine.GetProperty("tokensRepris").GetInt32() == 512,
                "The totals must count the generations of each engine, the loads paid and the tokens taken from the cache: " + engine.GetRawText());
            var markdown = finished.GetProperty("markdown").GetString()!;
            Require(markdown.Contains("| 3 | processus court 1, résident 2 | 2 |", StringComparison.Ordinal)
                && markdown.Contains("résident, 0 repris + 300 lus + 40 générés, 4800 ms, chargement ; résident, 512 repris + 700 lus + 60 générés, 6400 ms |", StringComparison.Ordinal)
                && markdown.Contains("processus court, 0 repris + 0 lus + 0 générés, 1000 ms, chargement |", StringComparison.Ordinal),
                "The summary must show the engine of each generation: " + markdown);
        }),
        ("Relais actions: a trial engine setting of the test bench is validated, applied to its run only and written in the report header", async () =>
        {
            await using var f = new SessionFixture();
            await f.Call("relais.bench.starter");
            var seen = new List<RelaisEngineTuning?>();
            var shortProcess = new List<bool>();
            f.App.UseRelaisBenchFixture((_, _) =>
            {
                seen.Add(RelaisLocalModel.Tuning); shortProcess.Add(RelaisLocalModel.ShortProcessOnly);
                return Task.FromResult<object?>(f.App.RelaisBenchAnswerFixture("Réponse.", false));
            });
            foreach (var (tuning, fragment) in new (object, string)[] { (new { threads = 0 }, "-t accepte un entier de 1 à 64"), (new { batch = 256, microBatch = 512 }, "-ub ne peut pas dépasser -b"),
                (new { threads = "huit" }, "nombre entier"), (new { fils = 8 }, "illisible") })
            {
                try { await f.Call("relais.bench.start", new { tuning }); throw new InvalidDataException("An invalid engine setting started a run."); }
                catch (InvalidDataException error) when (error.Message.Contains(fragment, StringComparison.Ordinal)) { }
            }
            async Task<JsonElement> Run(object options)
            {
                var runId = (await f.Call("relais.bench.start", options)).GetProperty("runId").GetString()!;
                for (var done = false; !done;)
                {
                    done = (await f.Call("relais.bench.next", new { runId })).GetProperty("done").GetBoolean();
                    Require(RelaisLocalModel.Tuning is null && !RelaisLocalModel.ShortProcessOnly, "The trial setting must not outlive its question.");
                }
                return JsonDocument.Parse((await f.Call("relais.bench.finish", new { runId })).GetProperty("report").GetString()!).RootElement;
            }
            var trial = await Run(new { tuning = new { threads = 3, batchThreads = (int?)null, batch = 512, microBatch = (int?)null } });
            Require(seen.Count == 15 && seen.All(t => t == new RelaisEngineTuning(3, 3, 512, 128)) && trial.GetProperty("reglageMoteur").GetString() == "essai : -t 3 -tb 3 -b 512 -ub 128",
                "Every question of the run must use the trial setting, written in the header: " + trial.GetProperty("reglageMoteur"));
            seen.Clear();
            var current = await Run(new { tuning = new { threads = (int?)null, batchThreads = (int?)null, batch = (int?)null, microBatch = (int?)null } });
            var again = await Run(new { });
            Require(seen.Count == 30 && seen.All(t => t is null) && RelaisLocalModel.Tuning is null
                && current.GetProperty("reglageMoteur").GetString() == "actuel : " + RelaisEngineTuning.Current && again.GetProperty("reglageMoteur").GetString() == "actuel : " + RelaisEngineTuning.Current,
                "Without a trial setting the next runs must use today's engine setting.");
            // The same questions on the short process, to compare both engines; the header says which one the run asked for.
            Require(shortProcess.Count == 45 && shortProcess.All(value => !value) && again.GetProperty("moteurDemande").GetString() == "résident, processus court en repli",
                "Without the setting the resident engine answers, the short process as its fallback.");
            shortProcess.Clear();
            var onShort = await Run(new { shortProcess = true });
            Require(shortProcess.Count == 15 && shortProcess.All(value => value) && !RelaisLocalModel.ShortProcessOnly
                && onShort.GetProperty("moteurDemande").GetString() == "processus court (réglage d’essai)",
                "The short process setting must hold for every question of its run, and only there, written in the header.");
        })
    ];
    internal static async Task NativeWrite(IBrowser browser, string layout = "")
    {
        await using var context = await browser.NewContextAsync();
        const string origin = "http://session-glpi.test";
        var profile = "Profil A · Entité 1"; var status = "1"; var posts = 0;
        var reads = 0; var followupPosts = 0; var blockedWrites = 0; string followup = "";
        const string followupForm = """
            <form method="post" action="/glpi/front/itilfollowup.form.php"><input type="hidden" name="items_id" value="42">
            <input type="hidden" name="itemtype" value="Ticket"><input type="hidden" name="pending" value="0">
            <input type="checkbox" name="pending" value="1"><select name="itilfollowuptemplates_id"><option value="0">Aucun</option></select>
            <textarea name="content"></textarea><button type="submit" name="add" value="1">Ajouter</button></form>
            """;
        const string modernButton = "<button class='answer-action' data-bs-toggle='collapse' data-bs-target='#new-ITILFollowup-block'>Répondre</button>";
        var controls = layout switch
        {
            "legacy" => """
                <div class="timeline_form"><ul class="timeline_choices">
                <li class="followup" onclick='javascript:viewAddSubitem424567("ITILFollowup");'>Suivi</li></ul></div>
                <div class="ajax_box" id="viewitem424567"></div><script>
                function viewAddSubitem424567(kind) {
                  fetch('/glpi/ajax/timeline.php',{method:'POST',body:new URLSearchParams({action:'viewsubitem',type:kind,parenttype:'Ticket',tickets_id:'42',id:'-1'})})
                    .then(r=>r.text()).then(s=>document.getElementById('viewitem424567').innerHTML=s);
                  fetch('/glpi/front/forbidden-write.php',{method:'POST'}).catch(()=>{});
                }</script>
                """,
            "modern" or "ambiguous" or "modal" or "dropdown" => "<div id='itil-footer'><div class='timeline-buttons'><div class='main-actions'>" + (layout == "dropdown"
                    ? "<button type='button' data-bs-toggle='dropdown'>Autres actions</button><ul class='dropdown-menu' style='display:none'><li><a href='#' class='dropdown-item answer-action' data-bs-toggle='collapse' data-bs-target='#new-ITILFollowup-block'>Répondre</a></li></ul>" : modernButton)
                + (layout == "ambiguous" ? modernButton : "") + "<button type='submit' form='itil-form' class='answer-action' data-bs-toggle='collapse' data-bs-target='#new-ITILFollowup-block'>Enregistrer</button></div></div></div>"
                + "<div id='new-itilobject-form'><div hidden class='timeline-item collapse' id='new-ITILFollowup-block'>" + followupForm
                + "</div></div><script>document.querySelectorAll('.answer-action').forEach(e=>e.addEventListener('click',()=>{document.querySelector('.timeline-item.collapse').hidden=false;}));</script>" + (layout == "modal" ? "<dialog open>Autre opération en cours</dialog>" : ""),
            _ => ""
        };
        await context.RouteAsync("**/*", async route =>
        {
            var uri = new Uri(route.Request.Url);
            if (uri.GetLeftPart(UriPartial.Authority) != origin) throw new InvalidOperationException("Unexpected origin in native action fixture.");
            var query = TicketReferenceResolver.ParseQuery(uri).ToDictionary(p => p.Key, p => p.Value);
            var heading = $"<meta charset='utf-8'><title>GLPI</title><div id='header_top'>{profile}</div><a href='logout.php'>Déconnexion</a>";
            if (uri.AbsolutePath.EndsWith("forbidden-write.php", StringComparison.Ordinal))
            { blockedWrites++; await route.AbortAsync(); return; }
            if (uri.AbsolutePath.EndsWith("timeline.php", StringComparison.Ordinal) && route.Request.Method == "POST")
            {
                Require(route.Request.PostData == "action=viewsubitem&type=ITILFollowup&parenttype=Ticket&tickets_id=42&id=-1", "Unexpected legacy AJAX read.");
                reads++;
                var split = "<div class='x-split-button'><ul class='x-button-drop-menu'><li><input type='radio' name='_status' value='1' checked></li><li><input type='radio' name='_status' value='6'></li></ul></div>";
                await route.FulfillAsync(new() { ContentType = "text/html", Body = followupForm.Replace("</form>", split + "</form>") }); return;
            }
            if (uri.AbsolutePath.EndsWith("itilfollowup.form.php", StringComparison.Ordinal) && route.Request.Method == "POST")
            {
                var values = TicketReferenceResolver.ParseQuery(new Uri(origin + "/?" + route.Request.PostData!.Replace("%0D%0A", "%20")));
                followup = values.Single(v => v.Key == "content").Value.Replace('+',' ');
                Require(followup.Contains("Diagnostic terminé", StringComparison.Ordinal) && values.Contains(new("items_id","42"))
                    && values.Contains(new("itemtype","Ticket")) && values.Any(v => v.Key == "add"), "Unexpected followup form fields.");
                Require(layout != "legacy" || values.Contains(new("_status","1")), "The GLPI 9.5 split button must preserve its native default status.");
                followupPosts++; await route.FulfillAsync(new() { Status = 303, Headers = new Dictionary<string, string> { ["Location"] = origin + "/glpi/front/ticket.form.php?id=42" } }); return;
            }
            if (uri.AbsolutePath.EndsWith("ticket.form.php", StringComparison.Ordinal))
            {
                if (route.Request.Method == "POST")
                {
                    Require(query.GetValueOrDefault("id") == "42", "Wrong submitted ticket.");
                    var values = TicketReferenceResolver.ParseQuery(new Uri(origin + "/?" + route.Request.PostData));
                    Require(values.Contains(new("id","42")) && values.Contains(new("status","6")) && values.Any(v => v.Key == "update"), "Wrong native update.");
                    posts++; status = "6";
                    await route.FulfillAsync(new() { Status = 303, Headers = new Dictionary<string, string> { ["Location"] = origin + "/glpi/front/ticket.form.php?id=42" } }); return;
                }
                var form = $"""
                    <form id="itil-form" method="post" action="ticket.form.php?id=42">
                    <input type="hidden" name="id" value="42"><input type="hidden" name="_glpi_csrf_token" value="factice">
                    <label>Titre<input name="name" value="Fiche synthétique"></label><label>Statut<select name="status">
                    <option value="1" {(status == "1" ? "selected" : "")}>Nouveau</option><option value="6" {(status == "6" ? "selected" : "")}>Clos</option>
                    </select></label><button name="update" type="submit">Enregistrer</button></form>
                    """;
                await route.FulfillAsync(new() { ContentType = "text/html", Body = heading + (layout == "legacy" ? "<div id='tabsbody'>" + controls + "</div>" : form + controls)
                    + (followup.Length == 0 ? "" : layout == "legacy"
                        ? "<div class='h_item'><div class='h_info'>Agent</div><div class='h_content ITILFollowup' id='viewitemitilfollowup19'><div class='displayed_content'><div class='rich_text_container'>"+System.Net.WebUtility.HtmlEncode(followup)+"</div></div></div></div>"
                        : "<div class='timeline-item' data-itemtype='ITILFollowup' data-items-id='19'><div class='timeline-content'><header>Agent à 10 h</header><div class='rich_text_container'>"+System.Net.WebUtility.HtmlEncode(followup)+"</div></div></div>") }); return;
            }
            if (!uri.AbsolutePath.EndsWith("ticket.php", StringComparison.Ordinal)) { await route.AbortAsync(); return; }
            var id = query.GetValueOrDefault("criteria[0][value]") == "42" ? "42" : "";
            var allStatuses = "";
            if (id.Length > 0)
            {
                Require(query.GetValueOrDefault("criteria[0][field]") == "2" && query.GetValueOrDefault("criteria[0][searchtype]") == "equals"
                    && query.GetValueOrDefault("criteria[1][field]") == "12" && query.GetValueOrDefault("criteria[1][value]") == "all"
                    && query.GetValueOrDefault("criteria[1][searchtype]") == "equals" && query.GetValueOrDefault("criteria[1][link]") == "AND",
                    "A ticket preview must verify the ID across all statuses.");
                allStatuses = """
                    <select name="criteria[1][link]"><option value="AND">Et</option></select>
                    <select name="criteria[1][field]"><option value="12">Statut</option></select>
                    <select name="criteria[1][searchtype]"><option value="equals">est</option></select>
                    <select name="criteria[1][value]"><option value="notold">Actifs</option><option value="all" selected>Tous</option></select>
                    """;
            }
            var index = $"""
                <form name="searchformticket" method="get" action="ticket.php">
                <select name="criteria[0][field]"><option value="2">ID</option><option value="1">Titre</option><option value="12">Statut</option></select>
                <select name="criteria[0][searchtype]"><option value="equals">est</option></select>
                <input name="criteria[0][value]" value="{id}">{allStatuses}
                <input type="hidden" name="is_deleted" value="0"><a class="search-reset" href="ticket.php?reset=reset">Réinitialiser</a>
                </form><form data-search-itemtype="Ticket" data-count="1" data-start="0" data-limit="100"><table class="search-results">
                <thead><tr><th data-searchopt-id="1">Titre</th><th data-searchopt-id="12">Statut</th></tr></thead>
                <tbody><tr><td><a href="ticket.form.php?id=42">Fiche synthétique</a></td><td>{(status == "1" ? "Nouveau" : "Clos")}</td></tr></tbody></table></form>
                """;
            await route.FulfillAsync(new() { ContentType = "text/html", Body = heading + index });
        });
        var page = await context.NewPageAsync(); await page.GotoAsync(SessionFixture.SourceA);
        var service = new BrowserService(); service.AttachForTesting(context, SessionFixture.SourceA);
        await using var f = new SessionFixture(service, loadResult: false); await service.FindBestPageAsync(f.App.Settings, page, default);
        var installation = ObjectIdentity.Installation(SessionFixture.SourceA);
        async Task<(string Key, string Token)> Prepare()
        {
            var result = await f.Call("library.relais.action.prepare", new { installation, question = "Ferme le ticket #42" });
            Require(result.GetProperty("state").GetString() == "preview", result.GetRawText());
            return (result.GetProperty("ticketKey").GetString()!, result.GetProperty("preview").GetProperty("token").GetString()!);
        }
        Task<JsonElement> Confirm((string Key, string Token) p) => f.Call("workplace.actions.confirm", new { ticketKey = p.Key, token = p.Token, confirmed = true });
        static async Task Refuse(Func<Task> action) { try { await action(); } catch (InvalidOperationException) { return; } throw new Exception("Expected refusal."); }
        if (layout.Length > 0)
        {
            var result = await f.Call("library.relais.action.prepare", new { installation, question = "Commente le ticket #42 : Diagnostic terminé" });
            Require(posts == 0 && followupPosts == 0 && blockedWrites == 0, "A write escaped the reveal or preview.");
            if (layout is "ambiguous" or "modal")
            {
                Require(result.GetProperty("state").GetString() == "form" && !result.TryGetProperty("preview", out _), result.GetRawText()); return;
            }
            Require(reads == (layout == "legacy" ? 1 : 0), "Expected one legacy read or no network request for Bootstrap.");
            Require(result.GetProperty("state").GetString() == "preview", result.GetRawText());
            var preview = result.GetProperty("preview");
            Require(preview.GetProperty("text").GetString()!.Contains("Diagnostic terminé", StringComparison.Ordinal), preview.GetRawText());
            var prepared = (result.GetProperty("ticketKey").GetString()!, preview.GetProperty("token").GetString()!);
            var outcome = await Confirm(prepared);
            Require(outcome.GetProperty("state").GetString() == "verified" && followupPosts == 1, outcome.GetRawText());
            await Refuse(() => Confirm(prepared));
            Require(followupPosts == 1 && posts == 0 && blockedWrites == 0, "A second or unrelated form was submitted."); return;
        }
        var first = await Prepare();
        Require(posts == 0, "Preview submitted the form.");
        profile = "Profil B · Entité 2"; await page.ReloadAsync();
        await Refuse(() => Confirm(first));
        Require(posts == 0, "Scope change allowed a write.");
        profile = "Profil A · Entité 1"; await page.ReloadAsync();
        var last = await Prepare();
        var receipt = await Confirm(last);
        Require(posts == 1 && receipt.GetProperty("state").GetString() == "verified", "The one native update must be confirmed by readback. " + receipt.GetRawText());
        await Refuse(() => Confirm(last));
        Require(posts == 1, "The same preview was submitted twice.");
    }
    private static void WriteWeights(string path, RelaisModelFile model)
    {
        using var weights = File.Create(path);
        weights.SetLength(model.Bytes);
        weights.Write([0x47, 0x47, 0x55, 0x46, 3, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0]);
    }
    // A whole number: the fraction of a second of a date (17:37:49.5873101), a size in bytes or a fingerprint may hold the digits of a ticket by chance.
    private static bool NamesTicket(string text, string id) =>
        System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<![0-9A-Fa-f]|[0-9]\.)" + id + "(?![0-9A-Fa-f])");

    private static void Require(bool value, string context) { if (!value) throw new InvalidOperationException(context); }
}
