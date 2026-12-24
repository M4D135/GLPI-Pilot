using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisDocumentRuntimeChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() =>
    [
        ("Relais documents: explicit import analyzes every passage then indexes original text and opens its sources", ImportAsync),
        ("Relais documents: a question cancels background inference and nested pauses defer its automatic resume", PriorityAsync),
        ("Relais documents: cancellation preserves complete analysis and embedding batches for a real resume", ResumeAsync),
        ("Relais documents: invalid analysis keeps originals searchable and a later preparation repairs it", FailureAsync),
        ("Relais documents: the user profile cannot read, import or change private workstation documents", ProfileAsync)
    ];

    private static async Task ImportAsync()
    {
        await using var f = new SessionFixture(loadResult: false);
        var path = await FixtureTextAsync(f, "procedure.md"); f.Host.OpenPath = path;
        int analyzed = 0, embedded = 0;
        f.App.ConfigureDocumentFixture((prompt, _) => { analyzed++; return Task.FromResult(Answer(prompt)); }, (texts, _) =>
        {
            Require(analyzed > 0, "BGE ran before the local analysis"); embedded += texts.Count;
            Require(texts.All(text => text.Contains("Atlas", StringComparison.Ordinal)) && texts.All(text => !text.StartsWith("Extrait :", StringComparison.Ordinal)), "BGE received derived notes instead of the original passages");
            return Task.FromResult<byte[][]?>(texts.Select(_ => new byte[] { 70, 30, 1 }).ToArray());
        });
        await CommitImportAsync(f, new { path = Path.Combine(f.Root, "not-selected.txt") });
        await f.App.WaitDocumentFixtureAsync();
        var status = await f.Call("relais.documents.status"); var item = status.GetProperty("documents").EnumerateArray().Single();
        Require(item.GetProperty("name").GetString() == "procedure.md" && analyzed > 1, "only the native picker source is accepted, and every batch is analyzed");
        Require(item.GetProperty("analysisState").GetString() == "ready" && item.GetProperty("indexState").GetString() == "ready", "preparation was not complete");
        Require(embedded == item.GetProperty("passages").GetInt32() && embedded == item.GetProperty("analyzed").GetInt32(), "analysis/index progress differs from original passage count");
        var id = item.GetProperty("id").GetString()!;
        var read = await f.Call("relais.documents.read", new { id });
        Require(read.GetProperty("summary").GetString()!.Contains("Extrait", StringComparison.Ordinal), "verified notes are missing");
        var passage = read.GetProperty("passages")[0];
        var cited = await f.Call("relais.documents.read", new { id, passageId = passage.GetProperty("id").GetString() });
        Require(cited.GetProperty("passages").GetArrayLength() == 1 && cited.GetProperty("passages")[0].GetProperty("text").GetString() == passage.GetProperty("text").GetString(), "citation does not reopen the exact source passage");
        await f.Call("relais.documents.remove", new { id });
        Require((await f.Call("relais.documents.status")).GetProperty("documents").GetArrayLength() == 0, "removed document remained listed");
        await RefusedAsync(() => f.Call("relais.documents.read", new { id }), "removed source remained readable");
        Require(!status.ToString().Contains(f.Root, StringComparison.Ordinal), "native file path leaked to the page");
    }

    private static async Task PriorityAsync()
    {
        await using var f = new SessionFixture(loadResult: false);
        f.Host.OpenPath = await FixtureTextAsync(f, "priorite.txt");
        var began = Signal(); var interrupted = Signal(); int calls = 0;
        f.App.ConfigureDocumentFixture(async (prompt, ct) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                began.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, ct); }
                finally { interrupted.TrySetResult(); }
            }
            return Answer(prompt);
        }, Vectors);
        await CommitImportAsync(f); await f.App.WaitDocumentFixtureAsync(began.Task);
        using (f.App.QuietDocumentFixture())
        {
            using (f.App.QuietDocumentFixture()) await interrupted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Delay(250);
            Require(calls == 1, "a document generation resumed while the question still held its pause");
        }
        await f.App.WaitDocumentFixtureAsync();
        Require(calls > 1 && (await f.Call("relais.documents.status")).GetProperty("job").GetProperty("state").GetString() == "done", "the interrupted document batch did not resume");
    }

    private static async Task ResumeAsync()
    {
        await using var f = new SessionFixture(loadResult: false);
        f.Host.OpenPath = await FixtureTextAsync(f, "reprise.txt");
        int analysis = 0, vectorCalls = 0;
        var waiting = Signal();
        f.App.ConfigureDocumentFixture((prompt, _) => { analysis++; return Task.FromResult(Answer(prompt)); }, async (texts, ct) =>
        {
            if (++vectorCalls == 2) { waiting.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); }
            return await Vectors(texts, ct);
        });
        await CommitImportAsync(f); await f.App.WaitDocumentFixtureAsync(waiting.Task);
        await f.Call("relais.documents.cancel");
        var cancelled = await f.Call("relais.documents.status"); var item = cancelled.GetProperty("documents")[0];
        Require(cancelled.GetProperty("job").GetProperty("state").GetString() == "cancelled" && item.GetProperty("indexed").GetInt32() == 8, "the completed embedding batch was lost");
        int previous = analysis; int remaining = 0;
        f.App.ConfigureDocumentFixture((prompt, _) => { analysis++; return Task.FromResult(Answer(prompt)); }, (texts, ct) => { remaining += texts.Count; return Vectors(texts, ct); });
        await f.Call("relais.documents.process", new { id = item.GetProperty("id").GetString() }); await f.App.WaitDocumentFixtureAsync();
        var resumed = (await f.Call("relais.documents.status")).GetProperty("documents")[0];
        Require(analysis == previous && remaining == resumed.GetProperty("passages").GetInt32() - 8, "resume repeated completed analysis or embeddings");
        Require(resumed.GetProperty("indexState").GetString() == "ready", "resumed index incomplete");
    }

    private static async Task FailureAsync()
    {
        await using var f = new SessionFixture(loadResult: false);
        f.Host.OpenPath = await FixtureTextAsync(f, "echec.txt");
        f.App.ConfigureDocumentFixture((_, _) => Task.FromResult("Texte non structuré"), Vectors);
        await CommitImportAsync(f); await f.App.WaitDocumentFixtureAsync();
        var item = (await f.Call("relais.documents.status")).GetProperty("documents")[0];
        Require(item.GetProperty("analysisState").GetString() == "failed" && item.GetProperty("indexState").GetString() == "ready", "analysis failure hid usable indexed originals");
        Require(await f.App.DocumentSearchFixtureAsync("Atlas") > 0, "original passages disappeared after invalid LLM output");
        f.App.ConfigureDocumentFixture((prompt, _) => Task.FromResult(Answer(prompt)), Vectors);
        await f.Call("relais.documents.process", new { id = item.GetProperty("id").GetString() }); await f.App.WaitDocumentFixtureAsync();
        Require((await f.Call("relais.documents.status")).GetProperty("documents")[0].GetProperty("analysisState").GetString() == "ready", "failed analysis could not resume");
    }

    private static async Task ProfileAsync()
    {
        await using var f = new SessionFixture(loadResult: false);
        await f.Call("profile.select", new { audience = "user" });
        foreach (var operation in new[] { "status", "import", "process", "read", "enable", "remove", "cancel" })
            await RefusedAsync(() => f.Call("relais.documents." + operation), "user profile reached documents " + operation);
        Require(!Directory.Exists(Path.Combine(f.Root, "Documents")), "forbidden operations touched the document store");
    }

    // L’import ne fait qu’exposer le lot ; seul le commit confirmé lance la préparation.
    private static async Task CommitImportAsync(SessionFixture f, object? args = null)
    {
        var selection = await f.Call("relais.documents.import", args);
        Require(selection.GetProperty("eligible").GetInt32() > 0, "les fichiers choisis ont tous été refusés par les quotas");
        var started = await f.Call("relais.documents.commit", new { selection = selection.GetProperty("selection").GetString(), confirmed = true });
        Require(started.GetProperty("started").GetBoolean(), "import did not start");
    }

    private static async Task<string> FixtureTextAsync(SessionFixture f, string name)
    {
        var file = Path.Combine(f.Root, name);
        await File.WriteAllTextAsync(file, string.Join("\n\n", Enumerable.Range(1, 21).Select(i => "Procédure Atlas " + i + ". Le serveur Atlas utilise le port 8443. La maintenance commence à 22 heures.")));
        return file;
    }
    private static string Answer(string prompt)
    {
        using var data = JsonDocument.Parse(prompt);
        var first = data.RootElement.GetProperty("passages")[0];
        var text = first.GetProperty("texte").GetString()!;
        return JsonSerializer.Serialize(new { informations = new[] { new { passage = first.GetProperty("id").GetString(), extrait = text[..Math.Min(text.Length, 200)], information = "Informations extraites du passage d’origine." } } });
    }
    private static Task<byte[][]?> Vectors(IReadOnlyList<string> texts, CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); return Task.FromResult<byte[][]?>(texts.Select(_ => new byte[] { 70, 30, 1 }).ToArray()); }
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task RefusedAsync(Func<Task> work, string why)
    {
        try { await work(); } catch (Exception error) when (error is InvalidDataException or InvalidOperationException) { return; }
        throw new InvalidOperationException(why);
    }
    private static void Require(bool good, string why) { if (!good) throw new InvalidOperationException(why); }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void ConfigureDocumentFixture(Func<string, CancellationToken, Task<string>> analysis, Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>> vectors)
        { RelaisDocumentTestAnalysis = analysis; RelaisTestVectors = vectors; }
        // The preparation commits every step to the disk before the next one. About eleven minutes after a GitHub machine starts, Windows itself
        // keeps its system disk busy: a commit then takes up to 12 s instead of 20 ms, and the preparation stayed silent for up to 26 s. Its total
        // duration therefore says nothing. The checks follow its progress, and only a preparation that no longer moves at all has failed.
        private static readonly TimeSpan DocumentStandstill = TimeSpan.FromSeconds(60);
        /// <summary>Waits for the end of the preparation, or for <paramref name="step"/> when the check expects something during it.</summary>
        internal async Task WaitDocumentFixtureAsync(Task? step = null)
        {
            RelaisDocumentJob? job;
            Task completion;
            lock (_relaisDocumentsGate) { job = _relaisDocumentsJob; completion = job?.Completion ?? Task.CompletedTask; }
            var reached = step is null ? completion : Task.WhenAny(step, completion);
            try
            {
                while (!reached.IsCompleted)
                {
                    var still = TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref job!.ChangedAt));
                    if (still >= DocumentStandstill) throw new TimeoutException($"The document preparation has not moved for {still.TotalSeconds:0} s.");
                    await Task.WhenAny(reached, Task.Delay(DocumentStandstill - still));
                }
                await reached;
                if (step is { IsCompleted: false }) throw new InvalidOperationException("The document preparation ended before the expected step.");
            }
            catch (TimeoutException)
            {
                // Capture before fixture disposal cancels the job. Diagnostics must neither wait for a gate nor hide this timeout.
                try
                {
                    object snapshot;
                    var entered = Monitor.TryEnter(_relaisDocumentsGate);
                    try
                    {
                        snapshot = new
                        {
                            completionStatus = completion.Status.ToString(), progressAvailable = entered,
                            state = entered ? job?.State : null, phase = entered ? job?.Phase : null,
                            completed = entered ? job?.Completed : null, total = entered ? job?.Total : null,
                            // A step in flight waits for the scripted analysis or vectors; none, for the store between two steps.
                            message = entered ? job?.Message : null, stepInFlight = entered ? _relaisDocumentStep is not null : (bool?)null,
                            unchangedMs = entered && job is not null ? Environment.TickCount64 - job.ChangedAt : (long?)null,
                            isBusy = IsBusy, currentOperation = CurrentOperation,
                            pauseCount = entered ? (int?)_relaisDocumentPauses : null,
                            sessionLocked = SessionLocked, conversationOnly = ConversationOnly, testMode = IsTestMode
                        };
                    }
                    finally { if (entered) Monitor.Exit(_relaisDocumentsGate); }
                    Console.WriteLine("TRACE document wait timeout " + JsonSerializer.Serialize(snapshot, Json));
                }
                catch (Exception) { }
                throw;
            }
        }
        internal IDisposable QuietDocumentFixture() => QuietRelais();
        internal async Task<int> DocumentSearchFixtureAsync(string words) => (await RelaisDocuments.SearchAsync(words, 20, default)).Count;
    }
}
