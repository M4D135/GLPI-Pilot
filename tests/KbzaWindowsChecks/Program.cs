using System.Diagnostics;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

if (RelaisLlamaWorker.TryRunBundled(args, out var worker)) { Environment.ExitCode = worker; return; }
if (args is not [var component, var data, var engine, var report])
    throw new ArgumentException("Usage: KBZA_COMPONENT PRIVATE_DATA INFERENCE_PACK REPORT.json");
if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This check must execute the real bundled Windows runtimes.");
component = Path.GetFullPath(component); data = Path.GetFullPath(data); engine = Path.GetFullPath(engine); report = Path.GetFullPath(report);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
var ct = deadline.Token;
var result = new Dictionary<string, object?> { ["schema"] = "glpi-kbza-real-windows/1", ["platform"] = "windows", ["vectorProjection"] = false, ["cancellation"] = false };
int embeddingCalls = 0, encodedTexts = 0;
var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
bool suspend = false;
var stage = "preparation";
var run = Guid.NewGuid().ToString("N");
var simulation = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Simulation-kbza-windows-" + Guid.NewGuid().ToString("N"));
try
{
    using var isolated = AppPaths.EnterSimulation(simulation);
    var host = new RelaisKbza(component, data);
    var runtime = await host.PrepareRuntimeAsync(ct);
    result["runtimeManifestSha256"] = runtime.ManifestSha256;
    stage = "bge-integrity";
    var model = RelaisModelCatalog.Meaning;
    var weights = RelaisModelCatalog.WeightsPath(engine, model) ?? throw new InvalidDataException("The bundled BGE weights are absent from the supplied inference pack.");
    if (new FileInfo(weights).Length != model.Bytes) throw new InvalidDataException("BGE weights have an unexpected length.");
    await using (var input = new FileStream(weights, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan))
    {
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(input, ct)).ToLowerInvariant();
        if (actual != model.Sha256) throw new InvalidDataException("BGE weights do not match the reviewed model.");
        result["bgeSha256"] = actual;
    }
    var scope = RelaisKbzaScope.Of("https://fixture.invalid/glpi", false, "");
    RelaisLocalModel.UseResident(RelaisLlamaWorker.ForPackAsync);
    async Task<object?> Callback(string name, JsonElement payload, CancellationToken token)
    {
        if (name == "visible") return payload.GetProperty("candidates").EnumerateArray().Select(row => row.GetProperty("id").GetString()).ToArray();
        if (name != "embed") throw new InvalidDataException("Unexpected callback.");
        embeddingCalls++;
        if (suspend) { waiting.TrySetResult(); await Task.Delay(Timeout.Infinite, token); }
        var texts = payload.GetProperty("texts").EnumerateArray().Select(value => value.GetString()!).ToArray();
        var vectors = await RelaisLocalModel.VectorsAsync(engine, texts, token) ?? throw new InvalidDataException("The real bundled BGE model did not produce vectors.");
        if (vectors.Length != texts.Length || vectors.Any(vector => vector.Length != 1024 || vector.All(value => value == 0)))
            throw new InvalidDataException("Real BGE vector shape or content differs from the KBZA profile.");
        encodedTexts += texts.Length;
        return new { profile = RelaisKbza.VectorProfile, vectors = vectors.Select(Convert.ToBase64String).ToArray() };
    }
    Task<JsonObject> Call(string action, object payload, CancellationToken token = default) =>
        host.CallAsync(scope, action, payload, true, Callback, token == default ? ct : token, TimeSpan.FromSeconds(90));
    stage = "capture";
    await Call("glpi-capture", new { conversation = "bge-fixture-" + run, turn = "bge-turn-" + run, question = "Le copieur de l’atelier reste bloqué avec du papier dans la file. Essai synthétique " + run + ".",
        answer = "Proposition : examiner la file d’impression avant de redémarrer. Essai synthétique " + run + ".", model = "sans-modele", sources = Array.Empty<object>(), learn = false });
    if (embeddingCalls != 0) throw new InvalidDataException("Capturing a conversation blocked on inference.");
    stage = "native-projection";
    var projection = await Call("engine-run", new { operation_id = "bge-project-" + run });
    if (projection["state"]?.GetValue<string>() != "complete") throw new InvalidDataException("The real BGE projection did not complete.");
    host = new RelaisKbza(component, data); // A new host process reads the durable KBZA/vector stores.
    stage = "durable-native-recall";
    var recalled = await Call("glpi-recall", new { query = "imprimante bloquée papier " + run });
    if (embeddingCalls < 2 || encodedTexts < 3 || recalled["backend"]?.GetValue<string>() != "local_native"
        || !(recalled["sources"]?.AsArray().Any(row => (row?["text"]?.GetValue<string>() ?? "") is { } text
            && text.Contains("papier", StringComparison.Ordinal) && text.Contains(run, StringComparison.Ordinal)) ?? false))
        throw new InvalidDataException("The native KBZA retrieval did not use the real BGE vectors after reopening.");
    result["vectorProjection"] = true;
    result["embeddingCalls"] = embeddingCalls; result["encodedTexts"] = encodedTexts;
    var before = RuntimeProcesses(runtime.Python);
    suspend = true;
    using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
    stage = "cancellation-at-embedding-callback";
    var interrupted = Call("glpi-recall", new { query = "copieur à interrompre " + run }, stop.Token);
    double stoppedMs;
    try
    {
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        var watch = Stopwatch.StartNew(); stop.Cancel();
        try { await interrupted.WaitAsync(TimeSpan.FromSeconds(5)); throw new InvalidDataException("Cancellation was ignored."); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        stoppedMs = watch.Elapsed.TotalMilliseconds;
    }
    finally
    {
        // A missing callback, timeout or assertion failure must not leave the
        // outstanding KBZA process running after this test exits.
        stop.Cancel(); suspend = false;
        try { await interrupted.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
    stage = "recovery-after-cancellation";
    await Call("glpi-status", new { });
    var exitWatch = Stopwatch.StartNew();
    while (RuntimeProcesses(runtime.Python).Except(before).Any())
    {
        if (exitWatch.Elapsed > TimeSpan.FromSeconds(5)) throw new InvalidDataException("A private KBZA Python child survived cancellation and recovery.");
        await Task.Delay(50, ct);
    }
    ct.ThrowIfCancellationRequested();
    result["cancellation"] = true; result["returnAfterCancelMs"] = Math.Round(stoppedMs, 1);
    result["cancellationPhase"] = "embedding-callback-wait";
    Console.WriteLine("PASS Windows KBZA: real BGE projection, durable recall, cancellation and subsequent operation.");
}
catch (Exception error)
{
    result["failedStage"] = stage; result["failureType"] = error.GetType().Name;
    throw;
}
finally
{
    deadline.Cancel();
    try
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await RelaisLocalModel.UnloadAsync(cleanup.Token);
        if (Directory.Exists(simulation)) Directory.Delete(simulation, true);
        result["cleanup"] = true;
    }
    catch (Exception error)
    {
        RelaisLocalModel.StopResident(); result["cleanup"] = false; result["cleanupFailureType"] = error.GetType().Name;
        result["cancellation"] = false; Environment.ExitCode = 1;
    }
    Directory.CreateDirectory(Path.GetDirectoryName(report)!);
    await File.WriteAllTextAsync(report, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }) + "\n");
}

static HashSet<int> RuntimeProcesses(string python)
{
    var result = new HashSet<int>();
    foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(python)))
    using (process)
    {
        try
        {
            if (!process.HasExited && string.Equals(process.MainModule?.FileName, python, StringComparison.OrdinalIgnoreCase)) result.Add(process.Id);
        }
        catch (InvalidOperationException) { } // The process exited while its path was read.
        catch (Win32Exception) when (process.HasExited) { }
    }
    return result;
}
