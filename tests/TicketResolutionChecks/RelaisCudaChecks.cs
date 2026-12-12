using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GlpiPilot.Core;

internal static class RelaisCudaChecks
{
    // Explicit online diagnostic: use the same HTTP client, redirects and digests as Réglages › Assistant.
    internal static async Task DownloadAsync(string? cpuModel)
    {
        string profile = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Simulation-" + Guid.NewGuid().ToString("N"));
        using var scope = AppPaths.EnterSimulation(profile);
        try
        {
            await RelaisCudaRuntime.InstallAsync(CancellationToken.None);
            Require(RelaisCudaRuntime.Installed && !RelaisCudaRuntime.Enabled, "réception HTTPS des deux archives officielles et installation vérifiée");
            var model = new RelaisLocalModel(Path.Combine(profile, "pack-vide"), RelaisModelCatalog.DistilledId);
            try
            {
                await model.WriteAsync(new RelaisWriting("Écris un mot.", null, 2), "Paris", CancellationToken.None);
                throw new Exception("Le profil vide a annoncé une génération.");
            }
            catch (InvalidOperationException e) when (e.Message == "Le modèle ou le moteur Relais local est absent.") { }
            Require(!model.Installed, "modèle de chat absent après installation du composant");
            if (cpuModel is not null)
            {
                if (!RelaisCudaRuntime.Available) throw new InvalidOperationException("Ce contrôle exige Windows x64.");
                await RefuseMissingDeviceAsync(CancellationToken.None);
                var cpu = new RelaisLocalModel(RelaisModelCatalog.PackDirectory, cpuModel);
                Require(cpu.Installed, "poids sélectionnés et moteur CPU présents");
                var measures = new List<RelaisGenerationMeasure>();
                using var observing = RelaisLocalModel.Observe(measures.Add);
                using var defaults = RelaisGenerationSettings.Use(RelaisGenerationSettings.Create(), "fast");
                var answer = await cpu.WriteAsync(new RelaisWriting("Écris le seul mot demandé.", "root ::= \"Paris\"", 24), "Écris Paris.", CancellationToken.None);
                Require(answer.Trim() == "Paris" && measures.Count > 0 && measures.All(m => m.BackendLabel() == "CPU"),
                    "réponse Paris produite sur CPU après refus de CUDA0");
                foreach (var measure in measures) Console.WriteLine("CPU_MEASURE " + JsonSerializer.Serialize(measure));
            }
            await RelaisCudaRuntime.RemoveAsync(CancellationToken.None);
            Require(!RelaisCudaRuntime.Removable, "retrait du téléchargement réel");
        }
        finally { if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true); }
    }

    internal static async Task RunAsync(string archives, bool expectNoDevice, string? modelId)
    {
        if ((expectNoDevice || modelId != null) && !RelaisCudaRuntime.Available) throw new InvalidOperationException("Ce contrôle exige Windows x64.");
        string profile = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Simulation-" + Guid.NewGuid().ToString("N"));
        using var scope = AppPaths.EnterSimulation(profile);
        using var http = new HttpClient(new ArchiveHandler(archives));
        var ct = CancellationToken.None;
        try
        {
            Require(!RelaisCudaRuntime.Enabled && !RelaisCudaRuntime.Installed, "profil neuf sur CPU");
            var evidence = new RelaisCudaRuntime.OffloadEvidence();
            evidence.Read("load_tensors: offloaded 0/33 layers to GPU");
            evidence.Read("question: load_tensors: offloaded 33/33 layers to GPU");
            evidence.Read("load_tensors: offloaded 34/33 layers to GPU");
            evidence.Read("load_tensors:        CUDA0 model buffer size =  1234.56 MiB");
            Require(!evidence.Confirmed, "allocation seule ou sortie hors contrat refusée");
            evidence.Read("0.00.012.345 I load_tensors: offloaded 1/33 layers to GPU");
            Require(evidence.Confirmed, "couches positives et mémoire CUDA0 requises");
            await RelaisCudaRuntime.InstallAsync(ct, http);
            string Generation() => Path.Combine(RelaisCudaRuntime.Root, File.ReadAllText(Path.Combine(RelaisCudaRuntime.Root, "installation")));
            string first = Generation();
            Require(RelaisCudaRuntime.Installed && !RelaisCudaRuntime.Enabled, "installation volontaire des deux ZIP officiels, CPU conservé");
            await RelaisCudaRuntime.VerifyAsync(first, ct);
            await File.WriteAllBytesAsync(Path.Combine(first, "bin", "inattendu.dll"), [1], ct);
            await RefusedAsync(() => RelaisCudaRuntime.VerifyAsync(first, ct));
            File.Delete(Path.Combine(first, "bin", "inattendu.dll"));
            var dll = Path.Combine(first, "bin", "ggml.dll");
            var before = File.GetLastWriteTimeUtc(dll);
            var bytes = await File.ReadAllBytesAsync(dll, ct);
            bytes[0] ^= 0xff;
            await File.WriteAllBytesAsync(dll, bytes, ct);
            File.SetLastWriteTimeUtc(dll, before);
            await RefusedAsync(() => RelaisCudaRuntime.VerifyAsync(first, ct));
            using (var failed = new HttpClient(new ArchiveHandler(archives, failLibraries: true)))
            {
                try { await RelaisCudaRuntime.InstallAsync(ct, failed); throw new Exception("Échec du second téléchargement ignoré."); }
                catch (HttpRequestException) { }
                Require(Generation() == first && File.Exists(Path.Combine(RelaisCudaRuntime.Root, RelaisCudaRuntime.Engine.FileName + ".partial")),
                    "panne du second ZIP, pointeur intact et premier téléchargement réutilisable");
            }
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try { await RelaisCudaRuntime.InstallAsync(cancelled.Token, http); throw new Exception("Annulation ignorée."); }
            catch (OperationCanceledException) { }
            Require(Generation() == first, "annulation sans publication partielle");

            await RelaisCudaRuntime.InstallAsync(ct, http);
            Require(Generation() != first && !Directory.Exists(first), "réparation par nouvelle génération vérifiée");
            await RelaisCudaRuntime.VerifyAsync(Generation(), ct);
            if (expectNoDevice) await RefuseMissingDeviceAsync(ct);
            if (modelId is not null) await QualifyGenerationAsync(modelId, ct);
            await File.WriteAllBytesAsync(Path.Combine(RelaisCudaRuntime.Root, RelaisCudaRuntime.Libraries.FileName + ".partial"), [1], ct);
            await RelaisCudaRuntime.RemoveAsync(ct);
            Require(Directory.EnumerateFileSystemEntries(RelaisCudaRuntime.Root).All(p => Path.GetFileName(p) == ".install.lock"),
                "aucune archive, génération ni réception partielle après le retrait");
            Require(!RelaisCudaRuntime.Removable && !RelaisCudaRuntime.Enabled && !RelaisCudaRuntime.Installed, "désinstallation limitée au moteur CUDA");
        }
        finally { if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true); }
    }

    private static async Task RefuseMissingDeviceAsync(CancellationToken ct)
    {
        try { await RelaisCudaRuntime.SelectAsync(true, ct); throw new Exception("CUDA0 inattendu sur ce poste."); }
        catch (InvalidOperationException e) when (e.Message.StartsWith("Aucun périphérique CUDA0", StringComparison.Ordinal)) { }
        Require(!RelaisCudaRuntime.Enabled && await RelaisCudaRuntime.SelectedAsync(RelaisModelCatalog.PackDirectory, ct) == null,
            "détection par le vrai llama-completion Windows : CUDA0 indisponible, sélection CPU conservée");
    }

    // Place this test host beside the isolated wad/relais folder and the explicitly installed model in its models folder.
    // A result from the CPU path fails every CUDA assertion, including after interruption and recovery.
    private static async Task QualifyGenerationAsync(string modelId, CancellationToken ct)
    {
        string pack = RelaisModelCatalog.PackDirectory;
        var model = new RelaisLocalModel(pack, modelId);
        using var defaults = RelaisGenerationSettings.Use(RelaisGenerationSettings.Create(), "fast");
        Require(model.Installed, "poids du catalogue et moteur CPU disponibles sur le profil de qualification");
        var weights = RelaisModelCatalog.WeightsPath(pack, RelaisModelCatalog.Language(modelId))!;
        var writing = new RelaisWriting("Écris le seul mot demandé.", "root ::= \"Paris\"", 24);
        async Task GenerateAsync(bool shortProcess, string expected)
        {
            var measures = new List<RelaisGenerationMeasure>();
            using var observe = RelaisLocalModel.Observe(measures.Add);
            using var mode = RelaisLocalModel.UseShortProcess(shortProcess);
            var answer = await model.WriteAsync(writing, "Écris Paris.", ct);
            Require(answer.Trim() == "Paris" && measures.Count > 0 && measures.All(m => m.Resident != shortProcess && m.BackendLabel() == expected),
                $"réponse du {(shortProcess ? "processus court" : "résident")} sur {expected}");
            foreach (var measure in measures) Console.WriteLine("CUDA_MEASURE " + JsonSerializer.Serialize(measure));
        }
        try
        {
            await RelaisCudaRuntime.SelectAsync(true, ct);
            await GenerateAsync(false, RelaisCudaRuntime.Device);
            using (var interrupt = new CancellationTokenSource())
            {
                try
                {
                    await model.WriteAsync(new RelaisWriting("Écris une longue liste de villes.", null, 128), "Donne les villes.", interrupt.Token,
                        text => { if (text.Length != 0) interrupt.Cancel(); });
                    throw new Exception("Le résident CUDA n’a pas interrompu la rédaction.");
                }
                catch (OperationCanceledException) when (interrupt.IsCancellationRequested) { }
            }
            await GenerateAsync(false, RelaisCudaRuntime.Device);
            await GenerateAsync(true, RelaisCudaRuntime.Device);
            using (var server = await RelaisHarnessServer.StartAsync(RelaisHarnessServer.ExecutablePath(pack), [], weights, TimeSpan.FromMinutes(3), ct))
            {
                Require(RelaisHarnessServer.CudaActive, "serveur du harnais sur CUDA0");
                using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", server.Key);
                var clock = Stopwatch.StartNew();
                using var response = await http.PostAsJsonAsync($"http://127.0.0.1:{server.Port}/v1/chat/completions",
                    new { model = RelaisHarnessConfig.Model, messages = new[] { new { role = "user", content = "Écris Paris." } }, max_tokens = 32 }, ct);
                response.EnsureSuccessStatusCode();
                using var answer = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                Require(answer.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() is { Length: > 0 },
                    $"génération par le serveur CUDA0 en {clock.ElapsedMilliseconds} ms");
            }
            await RelaisCudaRuntime.SelectAsync(false, ct);
            await GenerateAsync(false, "CPU");
        }
        finally { await RelaisLocalModel.UnloadAsync(); }
    }

    private static async Task RefusedAsync(Func<Task> verify)
    {
        try { await verify(); throw new Exception("Composant altéré accepté."); }
        catch (InvalidDataException) { }
    }
    private static void Require(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
        Console.WriteLine("PASS " + description);
    }
    // Supply the unmodified public archives to the production downloader. All hashes and files are checked by application code.
    private sealed class ArchiveHandler(string directory, bool failLibraries = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var archive = new[] { RelaisCudaRuntime.Engine, RelaisCudaRuntime.Libraries }.Single(x => x.DownloadUrl == request.RequestUri?.AbsoluteUri);
            if (failLibraries && archive == RelaisCudaRuntime.Libraries) throw new HttpRequestException("Connexion de test interrompue.");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = new StreamContent(File.OpenRead(Path.Combine(directory, archive.FileName))) });
        }
    }
}
