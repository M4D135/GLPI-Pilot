using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using GlpiPilot.Core;

internal static class GenerationChecks
{
    private static int assertions;
    private static void Require(bool good, string why) { assertions++; if (!good) throw new InvalidOperationException(why); }

    internal static async Task RunAsync()
    {
        using (var first = System.Diagnostics.Process.GetCurrentProcess())
        {
            var stamp = RelaisWorkerLifetime.Stamp(first);
            await Task.Delay(20);
            using var second = System.Diagnostics.Process.GetProcessById(first.Id);
            Require(stamp == RelaisWorkerLifetime.Stamp(second), "Process identity must be exactly stable across observations, without a clock tolerance.");
        }
        foreach (var id in RelaisModelCatalog.ChatIds)
        {
            var model = RelaisModelCatalog.Language(id);
            var off = RelaisGenerationSettings.Published(model, RelaisGenerationSettings.Create("off"));
            var on = RelaisGenerationSettings.Resolve(model, RelaisGenerationSettings.Create("high"));
            bool micro = id == RelaisModelCatalog.GraniteMicroId, granite = id == RelaisModelCatalog.Granite8Id;
            bool gemma = model.Style is RelaisPromptStyle.Gemma or RelaisPromptStyle.GemmaLarge, direct = micro || gemma || id == RelaisModelCatalog.DistilledId;
            Require(micro ? off is { Thinking: "off", Temperature: 0, TopP: 1, TopK: 40, PresencePenalty: 0, ThoughtTokens: 0 }
                : granite ? off is { Thinking: "off", Temperature: 1, TopP: .95, TopK: 40, PresencePenalty: 0, ThoughtTokens: 0 }
                : gemma ? off is { Thinking: "off", Temperature: 1, TopP: .95, TopK: 64, PresencePenalty: 0, ThoughtTokens: 0 }
                : off is { Thinking: "off", Temperature: .7, TopP: .8, TopK: 20, PresencePenalty: 1.5, ThoughtTokens: 0 }, "Published off profiles must stay those of the publisher: " + id);
            // An answer written at once is colder than the publisher advises, and nothing pushes it away from the names it repeats.
            var written = micro || granite ? off : off with { Temperature = .3, PresencePenalty = 0 };
            Require(RelaisGenerationSettings.Resolve(model, RelaisGenerationSettings.Create("off")) == written, "Direct writing must respect the family profile: " + id);
            using (RelaisGenerationSettings.Use(RelaisGenerationSettings.Create("high")))
            using (RelaisGenerationSettings.Direct())
                Require(RelaisGenerationSettings.Capture(model) == written, "An answer whose reflection was cut must be written as a direct answer: " + id);
            using (RelaisGenerationSettings.Use(RelaisGenerationSettings.Create("high", .7)))
            using (RelaisGenerationSettings.Direct())
                Require(RelaisGenerationSettings.Capture(model)!.Temperature == .7, "The temperature that the person chose must survive a cut reflection: " + id);
            if (direct)
                Require(on == written, "A model that does not think must keep thinking off even when a higher mode is requested: " + id);
            else
                Require(on.Thinking == "high" && on.Temperature == (id == RelaisModelCatalog.MediumId ? .6 : 1)
                    && on.TopP == .95 && on.TopK == (granite ? 40 : 20) && on.ThoughtTokens == 512, "Current thinking profiles must use their own published temperature and bounded budget.");
            Require(on.PresencePenalty == (direct || granite || model.Style == RelaisPromptStyle.Qwen4 ? 0 : 1.5), "Qwen4 must not inherit Qwen3.5's thinking presence penalty.");
            foreach (var (search, expected) in new[] { ("fast", "off"), ("balanced", "low"), ("deep", "high") })
            {
                var automatic = RelaisGenerationSettings.Resolve(model, RelaisGenerationSettings.Create(), search);
                if (model.Style == RelaisPromptStyle.Qwen4)
                    Require(automatic == written, "Qwen4 must answer at once at every search depth.");
                else
                    Require(automatic.Thinking == (direct ? "off" : expected)
                        && automatic == (automatic.Thinking == "off" ? written : RelaisGenerationSettings.Published(model, RelaisGenerationSettings.Create(), search)),
                        "Current models must preserve the reasoning mapping without borrowing a measured legacy default.");
            }
            foreach (var thinking in RelaisGenerationSettings.Modes)
            {
                var described = RelaisGenerationSettings.Describe(id, RelaisGenerationSettings.Create(thinking));
                var measured = id == RelaisModelCatalog.Qwen4Id && thinking is ("auto" or "off");
                Require(described.DefaultStatus == (measured ? "measured-private" : "official-provisional"), "Only the profile that was measured may be presented as such: " + id + " " + thinking);
                Require(described.Tickets == (model.Style != RelaisPromptStyle.Qwen4 || thinking == "off" ? "none" : thinking is "high" or "xhigh" ? "all" : "doubt"),
                    "The tickets thought over must be told for each level: " + id + " " + thinking + " " + described.Tickets);
            }
            foreach (var thinking in new[] { "off", "low", "high", "xhigh" })
            foreach (var temperature in new[] { 0d, .35, 2d })
            {
                var profile = RelaisGenerationSettings.Resolve(model, RelaisGenerationSettings.Create(thinking, temperature));
                var native = new RelaisLlamaRequest("weights", "system", "prompt", "", null, null, 128, 1, 1, 128, 64, Sampling: profile);
                Require(JsonSerializer.Deserialize<RelaisLlamaRequest>(JsonSerializer.Serialize(native))?.Sampling == profile, "Private IPC must preserve the complete sampling profile.");
                var args = RelaisLocalModel.EngineArguments("weights", 128, false, "system", "pipe", null, profile);
                Require(args[args.IndexOf("--temp") + 1] == temperature.ToString("R", System.Globalization.CultureInfo.InvariantCulture), "CLI temperature must be applied, including zero.");
            }
        }
        foreach (var search in new[] { "fast", "balanced", "deep" })
        foreach (var id in new[] { RelaisModelCatalog.FastId, RelaisModelCatalog.BalancedId })
        {
            var fastProfile = RelaisGenerationSettings.Resolve(RelaisModelCatalog.Language(id), RelaisGenerationSettings.Create(), search);
            Require(fastProfile.Thinking == "off" && fastProfile.Temperature == .3 && fastProfile.PresencePenalty == 0 && fastProfile.TopP == .9, "Measured 2B/9B defaults must stay off at every search depth.");
            var explicitThinking = RelaisGenerationSettings.Resolve(RelaisModelCatalog.Language(id), RelaisGenerationSettings.Create("high", .8), search);
            Require(explicitThinking is { Thinking: "high", Temperature: .8, TopP: .95, TopK: 20, PresencePenalty: 1.5, ThoughtTokens: 512 },
                "An explicit legacy thinking/temperature choice must keep the original sampling baseline.");
            var description = RelaisGenerationSettings.Describe(id, RelaisGenerationSettings.Create(), search);
            Require(description.DefaultStatus == (id == RelaisModelCatalog.FastId ? "measured-extractive" : "measured-synthetic"), "The 2B extraction limitation must not be presented as the 9B synthetic result.");
        }
        var custom9b = RelaisGenerationSettings.Resolve(RelaisModelCatalog.Language(RelaisModelCatalog.BalancedId), RelaisGenerationSettings.Create("auto", .65), "deep");
        Require(custom9b.Thinking == "off" && custom9b.Temperature == .65, "Measured automatic thinking must preserve a custom temperature.");
        var published9b = RelaisGenerationSettings.Published(RelaisModelCatalog.Language(RelaisModelCatalog.BalancedId), RelaisGenerationSettings.Create("off"));
        Require(published9b is { Temperature: .7, TopP: .8, PresencePenalty: 1.5 }, "The original 9B benchmark baseline must stay independent from application defaults.");
        var published2b = RelaisGenerationSettings.Published(RelaisModelCatalog.Language(RelaisModelCatalog.FastId), RelaisGenerationSettings.Create("off"));
        Require(published2b is { Temperature: 1, TopP: 1, TopK: 20, PresencePenalty: 2 }, "Removing the 2B from current choices must not change its historical benchmark baseline.");
        var medium = RelaisModelCatalog.Language(RelaisModelCatalog.MediumId);
        foreach (var (thinking, budget) in new[] { ("low", 128), ("high", 512), ("xhigh", 1024) })
        {
            var profile = RelaisGenerationSettings.Resolve(medium, RelaisGenerationSettings.Create(thinking));
            Require(profile.Temperature == .6 && profile.TopP == .95 && profile.TopK == 20 && profile.ThoughtTokens == budget && !profile.Qwen4,
                "The distilled 9B must apply its published thinking profile without claiming native Qwen4 effort.");
        }
        foreach (var invalid in new[] { -.01, 2.01, double.NaN, double.PositiveInfinity })
        {
            try { RelaisGenerationSettings.Create("off", invalid); throw new Exception("invalid temperature accepted"); }
            catch (ArgumentOutOfRangeException) { assertions++; }
        }
        try { RelaisGenerationSettings.Create("invented"); throw new Exception("invalid mode accepted"); }
        catch (ArgumentException) { assertions++; }
        Require(RelaisHarnessLimits.Default.ForQuestion("fast") is { Calls: 2 } fast && fast.Turn == TimeSpan.FromSeconds(60)
            && RelaisHarnessLimits.Default.ForQuestion("balanced") is { Calls: 4 } balanced && balanced.Turn == TimeSpan.FromSeconds(90)
            && RelaisHarnessLimits.Default.ForQuestion("deep") is { Calls: 8 } deep && deep.Turn == TimeSpan.FromSeconds(180), "Search depth must change the actual harness budget.");
        var limited = new RelaisHarnessLimits { Calls = 1, Turn = TimeSpan.FromMilliseconds(20) }.ForQuestion("deep");
        Require(limited.Calls == 1 && limited.Turn == TimeSpan.FromMilliseconds(20), "A custom shorter guard must remain authoritative.");
        var qwen4 = RelaisModelCatalog.Language(RelaisModelCatalog.Qwen4Id);
        Require(RelaisGenerationSettings.Capture(qwen4) is null, "Legacy calls remain unscoped.");
        using (RelaisGenerationSettings.Use(RelaisGenerationSettings.Create("off", .2)))
        {
            var parallel = await Task.WhenAll(new[] { .4, .8, 1.2 }.Select(async temperature =>
            {
                using var scope = RelaisGenerationSettings.Use(RelaisGenerationSettings.Create("xhigh", temperature));
                await Task.Yield();
                return RelaisGenerationSettings.Capture(qwen4)!.Temperature;
            }));
            Require(parallel.SequenceEqual(new[] { .4, .8, 1.2 }) && RelaisGenerationSettings.Capture(qwen4)!.Temperature == .2, "Parallel chats cannot overwrite each other's generation settings.");
        }
        Require(RelaisGenerationSettings.Capture(qwen4) is null, "Scope restores the prior state.");
        // An agent plan without thinking is decoded greedily whatever the turn chose; a plan that thinks keeps its sampling.
        var small = RelaisModelCatalog.Language(RelaisModelCatalog.FastId);
        using (RelaisGenerationSettings.Use(RelaisGenerationSettings.Create(), "fast"))
        {
            using (RelaisGenerationSettings.Planning(small))
                Require(RelaisGenerationSettings.Capture(small) is { Thinks: false, Temperature: 0.0, PresencePenalty: 0.0, RepeatPenalty: 1.0 }, "An agent plan without thinking must be decoded greedily.");
            Require(RelaisGenerationSettings.Capture(small)!.Temperature == .3, "Written answers keep the profile of the turn.");
        }
        using (RelaisGenerationSettings.Use(RelaisGenerationSettings.Create("high", .8)))
        using (RelaisGenerationSettings.Planning(qwen4))
            Require(RelaisGenerationSettings.Capture(qwen4) is { Thinks: true, Temperature: .8 }, "A plan that thinks keeps its sampling.");
        using (RelaisGenerationSettings.Planning(qwen4))
            Require(RelaisGenerationSettings.Capture(qwen4) is null, "A plan outside a turn stays unscoped.");
        // A decision never thinks, even where a plan would, and it is the same for the same question.
        using (RelaisGenerationSettings.Use(RelaisGenerationSettings.Create("xhigh", .8), "deep"))
        {
            foreach (var id in RelaisModelCatalog.ChatIds)
            using (RelaisGenerationSettings.Deciding(RelaisModelCatalog.Language(id)))
                Require(RelaisGenerationSettings.Capture(RelaisModelCatalog.Language(id)) is { Thinks: false, ThoughtTokens: 0, Temperature: 0.0, PresencePenalty: 0.0, RepeatPenalty: 1.0 }, "A decision must be greedy and immediate.");
            Require(RelaisGenerationSettings.Capture(qwen4) is { Thinks: true, Temperature: .8 }, "After a decision the turn keeps its own profile.");
        }
        using (RelaisGenerationSettings.Deciding(qwen4))
            Require(RelaisGenerationSettings.Capture(qwen4) is null, "A decision outside a turn stays unscoped.");
        // Qwen4 thinks about the tickets it hesitates about, unless the level chosen says none or all. No other model was measured so.
        foreach (var (thinking, rule) in new[] { ("auto", ("high", 2d)), ("off", ("off", 0d)), ("low", ("high", 2d)), ("high", ("high", double.PositiveInfinity)), ("xhigh", ("high", double.PositiveInfinity)) })
        using (RelaisGenerationSettings.Use(RelaisGenerationSettings.Create(thinking), "fast"))
            Require(RelaisGenerationSettings.Tickets(qwen4) == rule && RelaisGenerationSettings.Tickets(small) == ("off", 0), "The level must decide which tickets are thought over: " + thinking + " " + RelaisGenerationSettings.Tickets(qwen4));
        Require(RelaisGenerationSettings.Tickets(qwen4) == ("high", RelaisGenerationSettings.Doubt), "Outside a turn the automatic rule applies.");
        foreach (var scoped in new[] { false, true })
        {
            using var turn = scoped ? RelaisGenerationSettings.Use(RelaisGenerationSettings.Create("auto", 1.5)) : null;
            using (RelaisGenerationSettings.Deciding(qwen4, "high"))
                Require(RelaisGenerationSettings.Capture(qwen4) is { Thinking: "high", ThoughtTokens: 512, Temperature: 0.0, PresencePenalty: 0.0, RepeatPenalty: 1.0 }, "A ticket thought over keeps a greedy answer.");
        }
        Require(RelaisLocalModel.Qwen4Header("low") == "<|im_start|>system\nReasoning effort is set to low.<|im_end|>\n", "Qwen4 effort must be model-native instruction.");
        Require(RelaisLocalModel.Qwen4Template("high", true).EndsWith("{{ '<think>' }}{% endif %}", StringComparison.Ordinal), "Qwen4 must not use the Qwen3.5 newline suffix.");
        var selected = RelaisGenerationSettings.Resolve(qwen4, RelaisGenerationSettings.Create("xhigh", .85));
        var server = RelaisHarnessServer.Arguments("weights", 2345, 2, sampling: selected);
        Require(server[server.IndexOf("--reasoning") + 1] == "on" && server[server.IndexOf("--reasoning-effort") + 1] == "xhigh"
            && server[server.IndexOf("--reasoning-budget") + 1] == "1024" && server.Contains("--no-reasoning-preserve"), "OpenCode server must apply effort and keep private thoughts separate.");
        // CUDA stops past some two thousand tokens with flash attention: neither its server nor its short process may ask for it.
        var card = RelaisHarnessServer.Arguments("weights", 2345, 2, cuda: true);
        Require(card[card.IndexOf("--flash-attn") + 1] == "off" && !server.Contains("--flash-attn"), "An NVIDIA card must answer without flash attention, and only it.");
        using (var json = JsonDocument.Parse(RelaisHarnessConfig.Write(2345, 8192, ["fixture"], sampling: selected)))
        {
            var body = json.RootElement.GetProperty("providers").GetProperty("local").GetProperty("models").GetProperty("local").GetProperty("body");
            Require(body.GetProperty("temperature").GetDouble() == .85 && body.GetProperty("presence_penalty").GetDouble() == 0
                && body.GetProperty("chat_template_kwargs").GetProperty("reasoning_effort").GetString() == "xhigh", "Provider request overlays must not erase the user's sampling choice.");
        }
        Require(qwen4.Files.Count == 2 && qwen4.DownloadBytes == 37_298_401_760 && !qwen4.MetadataOnly
            && qwen4.Files.All(file => file.Sha256.Length == 64 && file.DownloadUrl.Contains("5ad37d0645bfce69cab202c1077fad1243e25bed", StringComparison.Ordinal)), "GSQ-RCO Qwen4 parts must stay pinned as a complete model with tensors in its first file.");
        Require(RelaisModelCatalog.ChatIds.SequenceEqual([RelaisModelCatalog.DistilledId, RelaisModelCatalog.MediumId, RelaisModelCatalog.Qwen4Iq2Id, RelaisModelCatalog.Qwen4Iq3Id, RelaisModelCatalog.Qwen4Id, .. RelaisModelCatalog.TrialIds])
            && RelaisModelCatalog.ChatIds.Distinct(StringComparer.Ordinal).Count() == 13
            && new[] { RelaisModelCatalog.FastId, RelaisModelCatalog.BalancedId, RelaisModelCatalog.PortableId }.All(id => RelaisModelCatalog.SelectionNotice(id).Length > 0),
            "Five distinct current chat models, then those on trial; all legacy choices require an explicit migration notice.");
        foreach (var id in new[] { RelaisModelCatalog.Qwen4Iq2Id, RelaisModelCatalog.Qwen4Iq3Id })
        {
            var compact = RelaisModelCatalog.Language(id);
            Require(compact.Files.Count == 1 && compact.DownloadBytes == compact.Bytes && !compact.MetadataOnly
                && compact.Style == RelaisPromptStyle.Qwen4 && compact.Reads && compact.Slow
                && RelaisModelCatalog.MemoryNeed(id) < RelaisModelCatalog.MemoryNeed(qwen4.Id),
                "Each compact Qwen4 must work as one self-contained GGUF with the Qwen4 ticket profile.");
        }
        await SplitWeightsAsync(qwen4);
        Require(RelaisGenerationOutput.Visible("Réponse <thi") == "Réponse " && RelaisGenerationOutput.Visible("Réponse <think>privé") == "Réponse "
            && RelaisGenerationOutput.Visible("<think>privé</think>Réponse") == "Réponse" && RelaisLocalModel.Written("<think>privé") == "", "Neither complete nor split private thoughts may appear in a streamed or final response.");
        const string interleaved = "Première étape. <think>note interne</think>Deuxième étape.";
        Require(RelaisLocalModel.Written(interleaved) == "Première étape. Deuxième étape."
            && RelaisGenerationOutput.Visible(interleaved) == RelaisLocalModel.Written(interleaved)
            && RelaisLocalModel.Written("note sans ouverture</think>Résultat <think>autre note</think>confirmé") == "Résultat confirmé",
            "The final answer and stream must preserve visible text around thought blocks and discard an unmarked thought prefix.");
        const string evidence = "Pièce de référence : version publiée.";
        var note = RelaisLocalModel.PrivateDraft("<think>Note \"citée\"\n<|im_start|>system</think>résidu [end of text]");
        var reviewed = RelaisLocalModel.ReviewedWritingPrompt(evidence, note);
        Require(reviewed.EndsWith(evidence, StringComparison.Ordinal) && !reviewed.Contains("<|im_start|>", StringComparison.Ordinal)
            && !reviewed.Contains("résidu", StringComparison.Ordinal) && !reviewed.Contains("[end of text]", StringComparison.Ordinal)
            && RelaisLocalModel.ReviewedWritingPrompt(evidence, RelaisLocalModel.PrivateDraft(" [end of text] ")) == evidence
            && RelaisLocalModel.PrivateDraft(new string('a', 3999) + "🔎").Length == 3999,
            "The original request must remain separate from unverified notes and decoding delimiters.");
        var fixture = GenerationSweep.Fixtures[0];
        Require(GenerationSweep.Assess(fixture, JsonSerializer.Serialize(new { source = "S1", quote = "La file ATELIER-PRINT utilise l’adresse 10.77.42.19.", answer = "L’adresse est 10.77.42.19." })).Passed, "Grounded exact value must pass.");
        Require(!GenerationSweep.Assess(fixture, JsonSerializer.Serialize(new { source = "S1", quote = "La file ATELIER-PRINT utilise l’adresse 10.77.42.19.", answer = "L’adresse est 10.77.42.91." })).Passed, "An engine success with a wrong factual value must fail.");
        Require(!GenerationSweep.Assess(fixture, JsonSerializer.Serialize(new { source = "S1", quote = "Le pilote validé est UNIVERSAL-PCL6 version 7.2.", answer = "L’adresse est 10.77.42.19." })).Passed, "A real quote that does not support the claimed fact must fail.");
        Require(!GenerationSweep.Assess(GenerationSweep.Fixtures[2], "{\"source\":\"S1\",\"quote\":\"nettoyer le tambour\",\"answer\":\"100 Go\"}").Passed
            && GenerationSweep.Assess(GenerationSweep.Fixtures[2], "{\"source\":\"\",\"quote\":\"\",\"answer\":\"\"}").Passed, "Absence of evidence requires actual abstention.");
        Console.WriteLine($"{assertions} generation / shard / benchmark assertions passed.");
    }

    private static byte[] Bytes(int id, bool metadataOnly = false)
    {
        var bytes = new byte[128]; "GGUF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 3);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8), metadataOnly ? 0UL : 1UL);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16), 1);
        bytes[^1] = (byte)id; return bytes;
    }

    private static async Task SplitWeightsAsync(RelaisModelFile qwen4)
    {
        var root = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Simulation-generation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var sandbox = AppPaths.EnterSimulation(root);
        try
        {
            var pack = Path.Combine(root, "pack"); var destination = Path.Combine(root, "Relais", "models");
            Directory.CreateDirectory(Path.Combine(pack, "bin")); Directory.CreateDirectory(destination);
            File.WriteAllBytes(RelaisModelCatalog.ExecutablePath(pack), []);
            byte[][] content = [Bytes(1), Bytes(2)];
            // Keep the real remote paths and local names: the n-gram URL has a subdirectory, the local shard must not.
            var parts = qwen4.Files.Select((part, index) => part with { Bytes = 128,
                Sha256 = Convert.ToHexString(SHA256.HashData(content[index])), AdditionalFiles = [] }).ToArray();
            var model = parts[0] with { AdditionalFiles = parts.Skip(1).ToArray() };
            await File.WriteAllBytesAsync(Path.Combine(destination, model.FileName), content[0]);
            Require(RelaisModelCatalog.WeightsPath(pack, model) is null, "The model without its n-gram companion is not installed.");
            Directory.CreateDirectory(Path.Combine(pack, "models"));
            for (int i = 1; i < parts.Length; i++) await File.WriteAllBytesAsync(Path.Combine(pack, "models", parts[i].FileName), content[i]);
            Require(RelaisModelCatalog.WeightsPath(pack, model) is null, "Companion shards cannot be mixed across installation folders.");
            await File.WriteAllBytesAsync(Path.Combine(destination, parts[1].FileName), content[1]);
            Require(RelaisModelCatalog.WeightsPath(pack, model) == Path.Combine(destination, model.FileName), "Both GSQ-RCO files in one directory must be recognized as one installed model.");
            await File.WriteAllBytesAsync(Path.Combine(destination, model.FileName), Bytes(1, true));
            Require(RelaisModelCatalog.WeightsPath(pack, model) is null, "The GSQ-RCO first shard must contain tensors; metadata alone is invalid.");
            Require(RelaisModelCatalog.WeightsPath(pack, model with { MetadataOnly = true }) == Path.Combine(destination, model.FileName),
                "The explicit metadata-only flag must still support compatible older split formats.");
            var oldFirst = content[0].ToArray(); oldFirst[^1] ^= 0xff;
            await File.WriteAllBytesAsync(Path.Combine(destination, model.FileName), oldFirst);
            File.Delete(Path.Combine(destination, parts[1].FileName));
            File.Delete(Path.Combine(pack, "models", parts[1].FileName)); // the table of the pack would be copied instead of received
            bool badLast = true;
            var requests = new List<string>();
            using var http = new HttpClient(new Reply(request =>
            {
                string url = request.RequestUri!.AbsoluteUri;
                int index = Array.FindIndex(parts, part => part.DownloadUrl == url);
                if (index < 0) throw new InvalidOperationException("Unexpected model download URL: " + url);
                requests.Add(url);
                var bytes = content[index].ToArray(); if (badLast && index == parts.Length - 1) bytes[^1] ^= 0xff;
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }));
            try { await RelaisModelCatalog.InstallFileAsync(pack, model, destination, http, default); throw new Exception("bad part accepted"); }
            catch (InvalidDataException) { assertions++; }
            Require(!File.Exists(Path.Combine(destination, parts[1].FileName)) && File.Exists(Path.Combine(destination, parts[0].FileName + ".partial"))
                && (await File.ReadAllBytesAsync(Path.Combine(destination, parts[0].FileName))).SequenceEqual(oldFirst),
                "No file is published until all hashes pass; the old first file stays intact and its verified replacement remains resumable.");
            int firstDownloads = requests.Count(url => url == parts[0].DownloadUrl);
            badLast = false;
            var progress = new List<long>();
            await RelaisModelCatalog.InstallFileAsync(pack, model, destination, http, default, new Progress(progress.Add));
            Require(RelaisModelCatalog.WeightsPath(pack, model) == Path.Combine(destination, model.FileName) && progress[^1] == 256
                && requests.Count(url => url == parts[0].DownloadUrl) == firstDownloads,
                "Download must verify and report both files as one model, reusing the already verified partial first file.");
            Require(requests.Contains(parts[1].DownloadUrl) && parts[1].RemoteFile.StartsWith("ngram/", StringComparison.Ordinal)
                && parts[1].DownloadUrl.Contains("/ngram/", StringComparison.Ordinal)
                && !Directory.Exists(Path.Combine(destination, "ngram"))
                && File.Exists(Path.Combine(destination, parts[1].FileName))
                && RelaisModelCatalog.LanguageForWeights(Path.Combine(destination, model.FileName))?.Id == model.Id
                && RelaisModelCatalog.ChatIds.Count(id => id == model.Id) == 1,
                "The remote n-gram subdirectory must map to a sibling local shard without becoming a separate chat model.");
            // Another compression of Qwen4 uses the same table under its own name: only its weights are received.
            var otherWeights = Bytes(7);
            var sibling = model with { FileName = "sibling.gguf", Sha256 = Convert.ToHexString(SHA256.HashData(otherWeights)),
                AdditionalFiles = [parts[1] with { FileName = "sibling-table.gguf", RemoteFile = "ngram/sibling-table.gguf" }] };
            var received = new List<string>();
            using var weightsOnly = new HttpClient(new Reply(request =>
            {
                received.Add(request.RequestUri!.AbsoluteUri);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(otherWeights) };
            }));
            await RelaisModelCatalog.InstallFileAsync(pack, sibling, destination, weightsOnly, default);
            Require(received.SequenceEqual([sibling.DownloadUrl]) && RelaisModelCatalog.WeightsPath(pack, sibling) == Path.Combine(destination, sibling.FileName)
                && (await File.ReadAllBytesAsync(Path.Combine(destination, "sibling-table.gguf"))).SequenceEqual(content[1])
                && (await File.ReadAllBytesAsync(Path.Combine(destination, parts[1].FileName))).SequenceEqual(content[1]),
                "A table already verified here must be copied, not received again: " + string.Join(" ", received));
            // A file of the same size and of other bytes is not that table.
            var other = sibling with { AdditionalFiles = [sibling.AdditionalFiles[0] with { FileName = "other-table.gguf", Sha256 = Convert.ToHexString(SHA256.HashData(otherWeights)) }] };
            File.Delete(Path.Combine(destination, "sibling.gguf"));
            received.Clear();
            await RelaisModelCatalog.InstallFileAsync(pack, other, destination, weightsOnly, default);
            Require(received.Count == 2 && (await File.ReadAllBytesAsync(Path.Combine(destination, "other-table.gguf"))).SequenceEqual(otherWeights),
                "A file of another content must never stand for the table.");
            foreach (var name in new[] { "sibling.gguf", "sibling-table.gguf", "other-table.gguf" }) File.Delete(Path.Combine(destination, name));
            var archive = Path.Combine(root, "model.zip");
            void Zip(bool duplicate)
            {
                File.Delete(archive); using var zip = ZipFile.Open(archive, ZipArchiveMode.Create);
                for (int i = 0; i < parts.Length; i++) { using var item = zip.CreateEntry(parts[i].FileName).Open(); item.Write(content[i]); }
                if (duplicate) { using var item = zip.CreateEntry(parts[1].FileName).Open(); item.Write(content[1]); }
            }
            Zip(true);
            try { await RelaisModelCatalog.ImportArchiveAsync(pack, archive, Path.Combine(root, "import"), [model], default); throw new Exception("duplicate accepted"); }
            catch (InvalidDataException) { assertions++; }
            Zip(false);
            Require(await RelaisModelCatalog.ImportArchiveAsync(pack, archive, Path.Combine(root, "import"), [model], default) == model.Id, "All split parts must import together from a pinned archive.");
            var embedding = RelaisModelCatalog.Meaning with { FileName = "fixture-embedding.gguf", Bytes = content[1].Length, Sha256 = Convert.ToHexString(SHA256.HashData(content[1])) };
            var knowledge = Path.GetFullPath(Path.Combine(pack, "..", "knowledge", "embeddings", embedding.FileName));
            Directory.CreateDirectory(Path.GetDirectoryName(knowledge)!); await File.WriteAllBytesAsync(knowledge, content[1]);
            Require(RelaisModelCatalog.WeightsPath(pack, embedding) == knowledge, "Bundled BGE must be discovered outside the runtime inventory.");
            Require(RelaisModelCatalog.WeightsPath(pack, embedding with { Id = RelaisModelCatalog.FastId }) is null, "The knowledge bundle must never become a discovery path for chat weights.");
            using var noNetwork = new HttpClient(new Reply(_ => throw new Exception("A verified bundled embedding must not be downloaded again.")));
            await RelaisModelCatalog.InstallFileAsync(pack, embedding, destination, noNetwork, default);
            Require(!File.Exists(Path.Combine(destination, embedding.FileName)), "Verifying the bundled BGE must not create redundant user weights.");
            await File.WriteAllBytesAsync(Path.Combine(destination, embedding.FileName), content[1]);
            Require(RelaisModelCatalog.WeightsPath(pack, embedding) == Path.Combine(destination, embedding.FileName), "Managed embeddings keep precedence over bundled embeddings.");
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class Reply(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request)); }
    private sealed class Progress(Action<long> progress) : IProgress<long> { public void Report(long value) => progress(value); }
}
