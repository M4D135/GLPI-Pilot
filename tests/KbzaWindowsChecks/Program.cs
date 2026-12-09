using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

if (RelaisLlamaWorker.TryRunBundled(args, out var worker)) { Environment.ExitCode = worker; return; }
if (args is not [var component, var data, var engine, var report])
    throw new ArgumentException("Usage: KBZA_COMPONENT PRIVATE_DATA INFERENCE_PACK REPORT.json");
if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This check must execute the real bundled Windows runtimes.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
var ct = deadline.Token;
var result = new Dictionary<string, object?> { ["schema"] = "glpi-kbza-real-windows/1", ["platform"] = "windows", ["vectorProjection"] = false, ["cancellation"] = false };
int embeddingCalls = 0, encodedTexts = 0;
var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
bool suspend = false;
var simulation = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Simulation-kbza-windows-" + Guid.NewGuid().ToString("N"));
try
{
    using var isolated = AppPaths.EnterSimulation(simulation);
    var host = new RelaisKbza(component, data);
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
    await Call("glpi-capture", new { conversation = "bge-fixture", turn = "bge-turn", question = "Le copieur de l’atelier reste bloqué avec du papier dans la file.",
        answer = "Proposition : examiner la file d’impression avant de redémarrer.", model = "sans-modele", sources = Array.Empty<object>(), learn = false });
    if (embeddingCalls != 0) throw new InvalidDataException("Capturing a conversation blocked on inference.");
    var projection = await Call("engine-run", new { operation_id = "bge-project" });
    if (projection["state"]?.GetValue<string>() != "complete") throw new InvalidDataException("The real BGE projection did not complete.");
    host = new RelaisKbza(component, data); // A new host process reads the durable KBZA/vector stores.
    var recalled = await Call("glpi-recall", new { query = "imprimante bloquée papier" });
    if (embeddingCalls < 2 || encodedTexts < 3 || recalled["backend"]?.GetValue<string>() != "local_native"
        || !(recalled["sources"]?.AsArray().Any(row => (row?["text"]?.GetValue<string>() ?? "").Contains("papier", StringComparison.Ordinal)) ?? false))
        throw new InvalidDataException("The native KBZA retrieval did not use the real BGE vectors after reopening.");
    result["vectorProjection"] = true;
    result["embeddingCalls"] = embeddingCalls; result["encodedTexts"] = encodedTexts;
    var before = Process.GetProcessesByName("python3.12").Select(process => { using (process) return process.Id; }).ToHashSet();
    suspend = true;
    using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
    var interrupted = Call("glpi-recall", new { query = "copieur à interrompre" }, stop.Token);
    await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
    var watch = Stopwatch.StartNew(); stop.Cancel();
    try { await interrupted; throw new InvalidDataException("Cancellation was ignored."); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    if (watch.Elapsed > TimeSpan.FromSeconds(5)) throw new InvalidDataException("Cancellation took longer than five seconds.");
    var stoppedMs = watch.Elapsed.TotalMilliseconds;
    suspend = false;
    await Call("glpi-status", new { });
    var after = Process.GetProcessesByName("python3.12").Select(process => { using (process) return process.Id; }).ToHashSet();
    if (after.Except(before).Any()) throw new InvalidDataException("A KBZA Python child survived cancellation and recovery.");
    result["cancellation"] = true; result["returnAfterCancelMs"] = Math.Round(stoppedMs, 1);
    Console.WriteLine("PASS Windows KBZA: real BGE projection, durable recall, cancellation and subsequent operation.");
}
finally
{
    await RelaisLocalModel.UnloadAsync();
    if (Directory.Exists(simulation)) Directory.Delete(simulation, true);
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
    await File.WriteAllTextAsync(report, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }) + "\n");
}
