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
            Require(off.Temperature == (id == RelaisModelCatalog.FastId ? 1 : .7) && off.ThoughtTokens == 0, "Default off profile must match the model card.");
            Require(on.Temperature == 1 && on.TopP == .95 && on.TopK == 20 && on.ThoughtTokens == 512, "Default thinking profile must be real and bounded.");
            Require(on.PresencePenalty == (id == RelaisModelCatalog.Qwen4Id ? 0 : 1.5), "Qwen4 must not inherit Qwen3.5's thinking presence penalty.");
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
            Require(explicitThinking.Thinking == "high" && explicitThinking.Temperature == .8, "An explicit thinking/temperature choice must be respected.");
            var description = RelaisGenerationSettings.Describe(id, RelaisGenerationSettings.Create(), search);
            Require(description.DefaultStatus == (id == RelaisModelCatalog.FastId ? "measured-extractive" : "measured-synthetic"), "The 2B extraction limitation must not be presented as the 9B synthetic result.");
        }
        var custom9b = RelaisGenerationSettings.Resolve(RelaisModelCatalog.Language(RelaisModelCatalog.BalancedId), RelaisGenerationSettings.Create("auto", .65), "deep");
        Require(custom9b.Thinking == "off" && custom9b.Temperature == .65, "Measured automatic thinking must preserve a custom temperature.");
        var published9b = RelaisGenerationSettings.Published(RelaisModelCatalog.Language(RelaisModelCatalog.BalancedId), RelaisGenerationSettings.Create("off"));
        Require(published9b is { Temperature: .7, TopP: .8, PresencePenalty: 1.5 }, "The original 9B benchmark baseline must stay independent from application defaults.");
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
        Require(RelaisLocalModel.Qwen4Header("low") == "<|im_start|>system\nReasoning effort is set to low.<|im_end|>\n", "Qwen4 effort must be model-native instruction.");
        Require(RelaisLocalModel.Qwen4Template("high", true).EndsWith("{{ '<think>' }}{% endif %}", StringComparison.Ordinal), "Qwen4 must not use the Qwen3.5 newline suffix.");
        var selected = RelaisGenerationSettings.Resolve(qwen4, RelaisGenerationSettings.Create("xhigh", .85));
        var server = RelaisHarnessServer.Arguments("weights", 2345, 2, sampling: selected);
        Require(server[server.IndexOf("--reasoning") + 1] == "on" && server[server.IndexOf("--reasoning-effort") + 1] == "xhigh"
            && server[server.IndexOf("--reasoning-budget") + 1] == "1024" && server.Contains("--no-reasoning-preserve"), "OpenCode server must apply effort and keep private thoughts separate.");
        using (var json = JsonDocument.Parse(RelaisHarnessConfig.Write(2345, 8192, ["fixture"], sampling: selected)))
        {
            var body = json.RootElement.GetProperty("providers").GetProperty("local").GetProperty("models").GetProperty("local").GetProperty("body");
            Require(body.GetProperty("temperature").GetDouble() == .85 && body.GetProperty("presence_penalty").GetDouble() == 0
                && body.GetProperty("chat_template_kwargs").GetProperty("reasoning_effort").GetString() == "xhigh", "Provider request overlays must not erase the user's sampling choice.");
        }
        Require(qwen4.Files.Count == 3 && qwen4.DownloadBytes == 27_864_673_920 && qwen4.MetadataOnly
            && qwen4.Files.All(file => file.Sha256.Length == 64 && file.DownloadUrl.Contains("a13293c9b6e09d4a3d767b3f5cad8e0b8491eb11", StringComparison.Ordinal)), "Official Qwen4 parts must stay pinned as a complete set.");
        Require(RelaisModelCatalog.ChatIds.SequenceEqual(new[] { RelaisModelCatalog.FastId, RelaisModelCatalog.BalancedId, RelaisModelCatalog.Qwen4Id })
            && RelaisModelCatalog.SelectionNotice(RelaisModelCatalog.PortableId).Length > 0, "Exactly three visible chat models; legacy choice requires an explicit migration notice.");
        await SplitWeightsAsync(qwen4);
        Require(RelaisGenerationOutput.Visible("Réponse <thi") == "Réponse " && RelaisGenerationOutput.Visible("Réponse <think>privé") == "Réponse "
            && RelaisGenerationOutput.Visible("<think>privé</think>Réponse") == "Réponse" && RelaisLocalModel.Written("<think>privé") == "", "Neither complete nor split private thoughts may appear in a streamed or final response.");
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
            byte[][] content = [Bytes(1, true), Bytes(2), Bytes(3)];
            var parts = qwen4.Files.Select((part, index) => part with { FileName = $"split-{index}.gguf", RemoteFile = $"split-{index}.gguf", Bytes = 128,
                Sha256 = Convert.ToHexString(SHA256.HashData(content[index])), AdditionalFiles = [] }).ToArray();
            var model = parts[0] with { AdditionalFiles = parts.Skip(1).ToArray() };
            await File.WriteAllBytesAsync(Path.Combine(destination, model.FileName), content[0]);
            Require(RelaisModelCatalog.WeightsPath(pack, model) is null, "A metadata-only first shard is not an installed model.");
            Directory.CreateDirectory(Path.Combine(pack, "models"));
            for (int i = 1; i < 3; i++) await File.WriteAllBytesAsync(Path.Combine(pack, "models", parts[i].FileName), content[i]);
            Require(RelaisModelCatalog.WeightsPath(pack, model) is null, "Companion shards cannot be mixed across installation folders.");
            bool badLast = true;
            using var http = new HttpClient(new Reply(request =>
            {
                int index = int.Parse(Path.GetFileNameWithoutExtension(request.RequestUri!.AbsolutePath).Split('-')[1]);
                var bytes = content[index].ToArray(); if (badLast && index == 2) bytes[^1] ^= 0xff;
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }));
            try { await RelaisModelCatalog.InstallFileAsync(pack, model, destination, http, default); throw new Exception("bad part accepted"); }
            catch (InvalidDataException) { assertions++; }
            Require(!File.Exists(Path.Combine(destination, parts[1].FileName)) && File.Exists(Path.Combine(destination, parts[1].FileName + ".partial")), "No companion is published until all hashes pass; valid downloads remain resumable.");
            badLast = false;
            var progress = new List<long>();
            await RelaisModelCatalog.InstallFileAsync(pack, model, destination, http, default, new Progress(progress.Add));
            Require(RelaisModelCatalog.WeightsPath(pack, model) == Path.Combine(destination, model.FileName) && progress[^1] == 384, "Download must verify and report the entire model, not the small metadata file only.");
            var archive = Path.Combine(root, "model.zip");
            void Zip(bool duplicate)
            {
                File.Delete(archive); using var zip = ZipFile.Open(archive, ZipArchiveMode.Create);
                for (int i = 0; i < 3; i++) { using var item = zip.CreateEntry(parts[i].FileName).Open(); item.Write(content[i]); }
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
