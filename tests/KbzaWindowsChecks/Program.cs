using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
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
var result = new Dictionary<string, object?> { ["schema"] = "glpi-kbza-real-windows/1", ["platform"] = "windows", ["vectorProjection"] = false, ["cancellation"] = false, ["legacyJournals"] = false };
int embeddingCalls = 0, encodedTexts = 0;
var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
bool suspend = false;
var stage = "preparation";
var run = Guid.NewGuid().ToString("N");
var simulation = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Simulation-kbza-windows-" + Guid.NewGuid().ToString("N"));
try
{
    using var isolated = AppPaths.EnterSimulation(simulation);
    using var host = new RelaisKbza(component, data);
    result["runtimeManifestSha256"] = RelaisKbzaWindows.ApprovedRuntimeManifestSha256; // The only one this host starts.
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
    await host.StopAsync(); // Another process reads the durable KBZA/vector stores.
    stage = "durable-native-recall";
    var recalled = await Call("glpi-recall", new { query = "imprimante bloquée papier " + run });
    if (embeddingCalls < 2 || encodedTexts < 3 || recalled["backend"]?.GetValue<string>() != "local_native"
        || !(recalled["sources"]?.AsArray().Any(row => (row?["text"]?.GetValue<string>() ?? "") is { } text
            && text.Contains("papier", StringComparison.Ordinal) && text.Contains(run, StringComparison.Ordinal)) ?? false))
        throw new InvalidDataException("The native KBZA retrieval did not use the real BGE vectors after reopening.");
    result["vectorProjection"] = true;
    result["embeddingCalls"] = embeddingCalls; result["encodedTexts"] = encodedTexts;
    var interruptedProcess = host.ProcessId ?? throw new InvalidDataException("The resident process ended with its operation.");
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
    if (host.ProcessId == interruptedProcess || Process.GetProcesses().Any(process => process.Id == interruptedProcess))
        throw new InvalidDataException("A private KBZA Python child survived cancellation and recovery.");
    result["cancellation"] = true; result["returnAfterCancelMs"] = Math.Round(stoppedMs, 1);
    result["cancellationPhase"] = "embedding-callback-wait";
    stage = "journals-of-the-former-runtime";
    await host.StopAsync();
    var written = Contents(data);
    foreach (var path in written.Keys) LeaveFormerRights(new FileInfo(path));
    foreach (var folder in new DirectoryInfo(data).EnumerateDirectories("*", SearchOption.AllDirectories)) LeaveFormerRights(folder);
    using (var reopened = new RelaisKbza(component, data))
    {
        var resumed = await reopened.CallAsync(scope, "glpi-conversation-read", new { conversation = "bge-fixture-" + run }, true, Callback, ct);
        if (resumed["messages"]?.AsArray().Count != 2) throw new InvalidDataException("A journal of the former runtime was not read again.");
    }
    if (!written.OrderBy(item => item.Key).SequenceEqual(Contents(data).OrderBy(item => item.Key)))
        throw new InvalidDataException("Giving a journal its private rights changed its content.");
    stage = "return-to-the-former-runtime";
    using (var later = new RelaisKbza(component, data))
    {
        // A second space: this runtime creates its files itself. They too must be left as the former one accepts them.
        await later.CallAsync(RelaisKbzaScope.Of("https://second.invalid/glpi", false, ""), "glpi-capture", new { conversation = "rights-" + run, turn = "rights-turn-" + run,
            question = "Le scanner du bureau reste muet. Essai synthétique " + run + ".", answer = "Proposition : relancer son service. Essai synthétique " + run + ".",
            model = "sans-modele", sources = Array.Empty<object>(), learn = false }, true, Callback, ct);
        await later.StopAsync();
        if (Contents(data).Count <= written.Count) throw new InvalidDataException("The second space created no file.");
        if (new DirectoryInfo(data).EnumerateFiles("*", SearchOption.AllDirectories).FirstOrDefault(file => !AcceptedByTheFormerRuntime(file)) is { } refused)
            throw new InvalidDataException("A person who goes back to a version with the former runtime would lose the memory: " + refused.Name);
    }
    result["legacyJournals"] = true;
    Console.WriteLine("PASS Windows KBZA: real BGE projection, durable recall, cancellation, subsequent operation and journals of the former runtime.");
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

static Dictionary<string, string> Contents(string root) => new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories)
    .ToDictionary(file => file.FullName, file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullName))));

// Cygwin shows a file as private, 0600, when its own list lets its owner read and write, not execute, and gives nobody else a right. An inherited
// list would be widened again as soon as the former version prepares its folder.
static bool AcceptedByTheFormerRuntime(FileInfo file)
{
    if (!OperatingSystem.IsWindows()) return false;
    var acl = file.GetAccessControl(); var me = WindowsIdentity.GetCurrent().User!;
    return acl.AreAccessRulesProtected && me.Equals(acl.GetOwner(typeof(SecurityIdentifier)))
        && acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray() is [{ AccessControlType: AccessControlType.Allow } only]
        && me.Equals(only.IdentityReference) && only.FileSystemRights.HasFlag(FileSystemRights.Read | FileSystemRights.Write) && !only.FileSystemRights.HasFlag(FileSystemRights.ExecuteFile);
}

// Cygwin wrote its own explicit list on each entry: every right for the owner, reading of the attributes for the group and for everyone.
static void LeaveFormerRights(FileSystemInfo item)
{
    if (!OperatingSystem.IsWindows()) return;
    FileSystemSecurity acl = item is DirectoryInfo ? new DirectorySecurity() : new FileSecurity();
    acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
    acl.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
    foreach (var other in new[] { WellKnownSidType.BuiltinUsersSid, WellKnownSidType.WorldSid })
        acl.AddAccessRule(new(new SecurityIdentifier(other, null), FileSystemRights.ReadAttributes | FileSystemRights.ReadPermissions | FileSystemRights.Synchronize, AccessControlType.Allow));
    if (item is DirectoryInfo folder) folder.SetAccessControl((DirectorySecurity)acl); else ((FileInfo)item).SetAccessControl((FileSecurity)acl);
}
