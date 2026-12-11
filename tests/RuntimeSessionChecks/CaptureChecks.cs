using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Data.Sqlite;
using Microsoft.Playwright;

internal static class LibraryCaptureRuntimeChecks
{
    internal const string TargetedRetryCase = "Real library capture counts failed and partial attempts and retries only currently accessible failures";
    internal const string FailedFinalCase = "Real final GLPI index failure leaves received bodies unconfirmed until a successful explicit retry";
    internal const string CancelFinalCase = "Cancelling after the last real ticket read commits a durable report without confirming its bodies";
    internal const string StorageMessagesCase = "A busy library database or a file held by another program is told as such, with its codes";
    // Bounds a whole capture, only to detect a blockage. A healthy explicit retry of three paced tickets took 38 s on a
    // runner (run 48780301677) and 45 s cut one that was still reading its third ticket (run 48822333551).
    internal static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(90);
    // Bounds one real transition observed by CancelFinal, only to detect a blockage: 45
    // seconds, half of CaptureTimeout, which bounds a whole capture. Between the index
    // and the first ticket the application legitimately chains several navigations paced
    // at 1000 ms (ConfigureFixturePacing), durable journal writes and waits bounded by
    // ListTimeoutSeconds: fifteen seconds per transition failed a slow runner (run
    // 48640172163, attempt 2) while the capture was still progressing.
    internal static readonly TimeSpan StageTimeout = TimeSpan.FromSeconds(45);
    private static IPlaywright? _playwright;
    private static IBrowser? _browser;
    public static IReadOnlyList<(string Name, Func<Task> Run)> Create() => new (string, Func<Task>)[]
    {
        ("Library capture journal survives interruption and exposes only paged fixed diagnostic categories", Journal),
        ("Library retry refuses a changed active source before any browser navigation", ChangedContext),
        (StorageMessagesCase, StorageMessages)
    };
    // FailedFinal failed on run 48775047149 with the generic local storage message after 16.6 s: a database kept busy past the
    // 10 s timeout of the store and a full disk read the same. Each cause now says itself.
    private static Task StorageMessages()
    {
        var busy = PilotApplication.LibraryCaptureFailureMessage(new SqliteException("database is locked", 5, 5));
        var disk = PilotApplication.LibraryCaptureFailureMessage(new SqliteException("disk I/O error", 10, 3850));
        var held = PilotApplication.LibraryCaptureFailureMessage(new IOException("in use", unchecked((int)0x80070020)));
        var other = PilotApplication.LibraryCaptureFailureMessage(new IOException("other"));
        Require(busy.StartsWith("La bibliothèque locale est restée occupée par une autre opération (SQLite 5/5).", StringComparison.Ordinal)
            && disk.StartsWith("L’enregistrement local n’a pas abouti (SQLite 10/3850).", StringComparison.Ordinal)
            && held.StartsWith("Un fichier de la bibliothèque locale est resté ouvert par un autre programme", StringComparison.Ordinal)
            && other == TicketLibraryCaptureMessages.For("local-storage"), "Storage failures must name their cause: " + string.Join(" | ", busy, disk, held, other));
        return Task.CompletedTask;
    }
    public static async Task<IReadOnlyList<(string Name, Func<Task> Run)>> CreateBrowser(string executable)
    {
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new() { ExecutablePath = executable, Headless = true, Args = ["--no-sandbox", "--disable-dev-shm-usage"] });
        return new (string, Func<Task>)[]
        {
            (TargetedRetryCase, TargetedRetry),
            (FailedFinalCase, FailedFinal),
            (CancelFinalCase, CancelFinal),
            ("A stalled close recovers only the owned temporary target and preserves the search and detail pages", StalledTemporaryClose)
        };
    }
    public static async Task DisposeAsync() { if (_browser is not null) await _browser.DisposeAsync(); _playwright?.Dispose(); }
    private static TicketLibraryStore Store() => new(new LibraryPreferencesStore().Load().DatabasePath);
    private static TicketLibrarySeed Seed(string id) => new()
    {
        Ticket = new(id, "http://session-glpi.test/glpi/front/ticket.form.php?id=" + id), Title = "Ticket de test " + id,
        Status = "Résolu", StatusCode = 5, LastModifiedRaw = "2026-10-20T12:34:00Z", LastModifiedAt = new(2026, 10, 20, 12, 34, 0, TimeSpan.Zero), LastModifiedReliable = true, LastModifiedPrecision = "seconds"
    };
    private static async Task<string> SeedJournal(SessionFixture f, int count)
    {
        var store = Store(); var context = TicketLibraryCaptureContext.FromSettings(f.App.Settings, new LibraryPreferencesStore().Load());
        var run = await store.BeginCaptureAsync(context, "incremental");
        var index = new TicketLibraryIndex { SourceUrl = SessionFixture.SourceA, AllStatuses = true, Complete = true, ScopeFingerprint = "runtime-scope", Tickets = Enumerable.Range(1, count).Select(i => Seed(i.ToString())).ToList() };
        await store.SetCaptureIndexAsync(run, index); return run;
    }
    private static async Task Journal()
    {
        await using var f = new SessionFixture(); Require((await f.Call("library.capture.latest")).ValueKind == JsonValueKind.Null);
        var store = Store(); var run = await SeedJournal(f, 130);
        await store.RecordCaptureFailureAsync(run, TicketLibraryRules.Key(Seed("1").Ticket), "read-timeout"); TicketLibraryStore.ReleaseCapture(run);
        var report = await f.Call("library.capture.latest");
        Require(report.GetProperty("status").GetString() == "interrupted" && report.GetProperty("retryCount").GetInt32() == 130);
        var first = await f.Call("library.capture.entries", new { runId = run, offset = 0, limit = 100, retryOnly = true });
        var next = await f.Call("library.capture.entries", new { runId = run, offset = 100, limit = 100, retryOnly = true });
        Require(first.GetProperty("items").GetArrayLength() == 100 && next.GetProperty("items").GetArrayLength() == 30);
        Require(first.GetProperty("items")[0].GetProperty("category").GetString() == "read-timeout");
        Require(!first.GetRawText().Contains("Ticket de test", StringComparison.Ordinal) && !report.GetRawText().Contains("http://", StringComparison.Ordinal));
        await Refuse(() => f.Call("library.capture.entries", new { runId = "../unsafe", limit = 25 }));
    }
    private static async Task ChangedContext()
    {
        await using var f = new SessionFixture(); var store = Store(); var run = await SeedJournal(f, 1); await store.FinishCaptureAsync(run, "cancelled", []);
        await f.SelectB(); await Refuse(() => f.Call("library.capture", new { mode = "retry", runId = run }));
        Require((await f.Call("library.capture.latest")).GetProperty("runId").GetString() == run);
    }
    private static async Task TargetedRetry()
    {
        await using var glpi = await TicketLibraryCaptureBrowserFixture.OpenAsync(_browser!, SessionFixture.SourceA);
        var initialActivePage = glpi.Service.ActivePage;
        glpi.FailDetails.Add("42"); glpi.PartialDetails.Add("43");
        await using var f = new SessionFixture(glpi.Service); f.App.Settings.ListTimeoutSeconds = 5; f.App.Settings.DetailTimeoutSeconds = 5;
        await ConfigureFixturePacing(f);
        using var initialDeadline = new CancellationTokenSource(CaptureTimeout);
        var first = await f.Call("library.capture", new { mode = "all", confirmedGlobal = true }, initialDeadline.Token); var run = first.GetProperty("runId").GetString();
        // A count that differs is told with all the others: the cause of an intermittent difference is in their combination.
        Require(first.GetProperty("observed").GetInt32() == 3 && first.GetProperty("read").GetInt32() == 2 && first.GetProperty("failed").GetInt32() == 1 && first.GetProperty("partial").GetInt32() == 1,
            "First pass: " + Received(first, "observed", "read", "failed", "partial", "retryCount"));
        Require(first.GetProperty("retryCount").GetInt32() == 2 && first.GetProperty("finalScopeVerified").GetBoolean(), "First pass: " + Received(first, "retryCount", "finalScopeVerified"));
        var before = glpi.DetailRequests.Count; glpi.FailDetails.Clear(); glpi.PartialDetails.Clear(); glpi.TicketIds.Remove("42");
        using var retryDeadline = new CancellationTokenSource(CaptureTimeout);
        var retry = await f.Call("library.capture", new { mode = "retry", runId = run }, retryDeadline.Token);
        Require(retry.GetProperty("observed").GetInt32() == 2 && retry.GetProperty("targeted").GetInt32() == 2 && retry.GetProperty("read").GetInt32() == 1,
            "Targeted retry: " + Received(retry, "observed", "targeted", "read", "failed", "partial", "retryCount", "finalScopeVerified") + "; details read: " + string.Join(", ", glpi.DetailRequests.Skip(before)));
        Require(glpi.DetailRequests.Skip(before).SequenceEqual(["43"]), "Targeted retry should read only ticket 43. Read: " + string.Join(", ", glpi.DetailRequests.Skip(before)));
        var entries = await f.Call("library.capture.entries", new { runId = retry.GetProperty("runId").GetString(), retryOnly = true });
        Require(entries.GetProperty("total").GetInt32() == 1 && entries.GetProperty("items")[0].GetProperty("ticketId").GetString() == "42"
            && entries.GetProperty("items")[0].GetProperty("category").GetString() == "no-longer-visible",
            "The inaccessible synthetic ticket should be the only retry entry. Received " + entries.GetRawText());
        Require(glpi.Context.Pages.All(p => ReferenceEquals(p, glpi.Page) || ReferenceEquals(p, glpi.Service.TicketPage))
            && glpi.Page.Url == SessionFixture.SourceA && ReferenceEquals(glpi.Service.ActivePage, initialActivePage));
    }
    private static async Task FailedFinal()
    {
        await using var glpi = await TicketLibraryCaptureBrowserFixture.OpenAsync(_browser!, SessionFixture.SourceA); glpi.FailIndexNumber = 2;
        await using var f = new SessionFixture(glpi.Service); f.App.Settings.ListTimeoutSeconds = 5; f.App.Settings.DetailTimeoutSeconds = 5;
        await ConfigureFixturePacing(f);
        using var initialDeadline = new CancellationTokenSource(CaptureTimeout);
        var result = await f.Call("library.capture", new { mode = "all", confirmedGlobal = true }, initialDeadline.Token);
        var run = result.GetProperty("runId").GetString();
        Require(result.GetProperty("read").GetInt32() == 3 && result.GetProperty("unconfirmed").GetInt32() == 3 && !result.GetProperty("finalScopeVerified").GetBoolean(),
            "The pass whose final index failed must keep its three received bodies unconfirmed and leave its scope unverified. Received " + Received(result, "status", "targeted", "read", "unconfirmed", "failed", "partial", "finalScopeVerified", "limitations") + ".");
        var store = Store();
        var pending = await store.SearchAsync(new() { ResolvedOnly = true });
        Require(pending.Total == 0, "A received but unconfirmed body must stay out of the resolved search before a successful final check. Received " + pending.Total + " resolved tickets.");
        var latest = (await new TicketLibraryStore(store.DatabasePath).LatestCaptureAsync())!;
        Require(latest.RunId == run, "The newest local journal must be this run " + run + ". Received " + latest.RunId + ".");
        glpi.FailIndexNumber = 0;
        using var retryDeadline = new CancellationTokenSource(CaptureTimeout);
        // On run 48640172163 (attempt 1) the retry published one progress line and returned without reading a ticket:
        // what it targeted, what the fake GLPI served and how long it ran tell an empty retry from a failed index read.
        var indexBefore = glpi.AllIndexRequests; var detailsBefore = glpi.DetailRequests.Count; var clock = System.Diagnostics.Stopwatch.StartNew();
        var retry = await f.Call("library.capture", new { mode = "retry", runId = run }, retryDeadline.Token);
        Require(retry.GetProperty("read").GetInt32() == 3 && retry.GetProperty("unconfirmed").GetInt32() == 0 && retry.GetProperty("retryCount").GetInt32() == 0,
            "The explicit retry must read the three bodies again, confirm all of them and leave nothing retryable. Received " + Received(retry, "status", "targeted", "processed", "read", "reused", "unconfirmed", "retryCount", "failed", "partial", "conflicts", "finalScopeVerified", "limitations")
            + "; the fake GLPI served " + (glpi.AllIndexRequests - indexBefore) + " index and " + (glpi.DetailRequests.Count - detailsBefore) + " detail requests to it in " + clock.ElapsedMilliseconds
            + " ms; last application progress: " + LastProgress(f) + ".");
        var confirmed = await store.SearchAsync(new() { ResolvedOnly = true });
        Require(confirmed.Total == 3, "The three bodies confirmed by the retry must be readable as resolved. Received " + confirmed.Total + " resolved tickets.");
    }
    private static async Task CancelFinal()
    {
        await using var glpi = await TicketLibraryCaptureBrowserFixture.OpenAsync(_browser!, SessionFixture.SourceA); glpi.PauseIndexNumber = 2;
        var closing = new System.Collections.Concurrent.ConcurrentQueue<string>(); glpi.Service.Log += message => { if (message.StartsWith("FICHE · fermeture", StringComparison.Ordinal)) closing.Enqueue(message); };
        await using var f = new SessionFixture(glpi.Service); f.App.Settings.ListTimeoutSeconds = 5; f.App.Settings.DetailTimeoutSeconds = 5;
        await ConfigureFixturePacing(f);
        using var captureCancellation = new CancellationTokenSource();
        var capture = f.Call("library.capture", new { mode = "all", confirmedGlobal = true }, captureCancellation.Token);
        // Bound each real transition, rather than all sequential reads, by StageTimeout.
        // Program bounds this whole scenario above the sum of these five waits: a slow
        // runner that passes every transition in time must not be failed by a shorter
        // outer deadline. Each measured step, the requests really served and the last
        // progress the application published are reported, so a slow runner can be told
        // apart from a real blockage without guessing where the capture stood.
        var whole = System.Diagnostics.Stopwatch.StartNew(); var passed = new List<string>();
        async Task WaitForStage(Func<bool> reached, string stage)
        {
            var step = System.Diagnostics.Stopwatch.StartNew();
            using var deadline = new CancellationTokenSource(StageTimeout);
            while (!reached())
            {
                if (capture.IsCompleted)
                {
                    await capture; // Preserve the real capture failure when there is one.
                    throw new InvalidOperationException("Capture completed before " + stage + " after " + step.ElapsedMilliseconds
                        + " ms; steps already passed: " + Describe(passed) + "; last application progress: " + LastProgress(f) + ".");
                }
                try { await Task.Delay(20, deadline.Token); }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException("Capture did not reach " + stage + " within " + StageTimeout.TotalSeconds
                        + " seconds. Expected a real GLPI request for it; observed " + glpi.AllIndexRequests + " index requests and "
                        + glpi.DetailRequests.Count + " detail requests (" + string.Join(",", glpi.DetailRequests)
                        + "); this step ran " + step.ElapsedMilliseconds + " ms, the steps already passed ran " + Describe(passed)
                        + ", the case ran " + whole.ElapsedMilliseconds + " ms; last application progress: " + LastProgress(f) + ".");
                }
            }
            step.Stop(); passed.Add(stage + " " + step.ElapsedMilliseconds + " ms");
        }
        try
        {
            await WaitForStage(() => glpi.AllIndexRequests >= 1, "the initial index");
            foreach (var id in glpi.TicketIds.ToArray())
                await WaitForStage(() => glpi.DetailRequests.Contains(id), "the exact ticket " + id);
            await WaitForStage(() => glpi.AllIndexRequests >= 2, "the final index after all ticket reads");
        }
        catch
        {
            // Drain the owned capture before fixture disposal; retain the first failure.
            captureCancellation.Cancel();
            try { await capture; } catch { }
            throw;
        }
        await f.Call("operations.cancel");
        try { await capture; throw new InvalidOperationException("Expected capture cancellation."); } catch (OperationCanceledException) { }
        var report = await f.Call("library.capture.latest");
        Require(report.GetProperty("status").GetString() == "cancelled" && report.GetProperty("read").GetInt32() == 3 && report.GetProperty("unconfirmed").GetInt32() == 3,
            "The cancelled capture must stay cancelled with its three received bodies unconfirmed. Received " + Received(report, "status", "read", "unconfirmed", "retryCount") + ".");
        Require((await Store().SearchAsync(new() { ResolvedOnly = true })).Total == 0, "Cancelled content became eligible for resolution.");
        // Closing a Chromium target is acknowledged separately from the context's
        // page-closed event. Observe the actual target disappearing, under a bound.
        var cleanup = System.Diagnostics.Stopwatch.StartNew();
        while (glpi.Context.Pages.Any(p => !ReferenceEquals(p, glpi.Page) && !ReferenceEquals(p, glpi.Service.TicketPage)) && cleanup.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(25);
        Require(glpi.Context.Pages.All(p => ReferenceEquals(p, glpi.Page) || ReferenceEquals(p, glpi.Service.TicketPage)),
            "Unexpected fixture page after cancellation: " + string.Join(" | ", glpi.Context.Pages.Select(p => $"{p.Url} closed={p.IsClosed} source={ReferenceEquals(p, glpi.Page)} detail={ReferenceEquals(p, glpi.Service.TicketPage)}")) + " / " + string.Join(" / ", closing));
        glpi.PauseIndexNumber = 0;
        var retry = await f.Call("library.capture", new { mode = "retry", runId = report.GetProperty("runId").GetString() });
        Require(retry.GetProperty("retryCount").GetInt32() == 0 && retry.GetProperty("finalScopeVerified").GetBoolean(),
            "The explicit retry after the cancellation must confirm the preserved bodies and verify its final scope. Received " + Received(retry, "retryCount", "finalScopeVerified", "read", "unconfirmed", "failed", "partial") + ".");
    }
    private static async Task StalledTemporaryClose()
    {
        await using var glpi = await TicketLibraryCaptureBrowserFixture.OpenAsync(_browser!, SessionFixture.SourceA);
        var detail = await glpi.Context.NewPageAsync(); await detail.GotoAsync(Seed("43").Ticket.Url);
        foreach (var stallStopLoading in new[] { false, true })
        {
            var temporary = await glpi.Context.NewPageAsync(); await temporary.GotoAsync(SessionFixture.SourceA);
            var trace = new TicketCleanupTrace(temporary, stallStopLoading);
            // Withhold the first close and optionally the renderer's stop command.
            // Recovery still closes a real Chromium target and must observe it gone.
            await glpi.Service.CloseTicketCleanupFixtureAsync(trace.Page, own: true).WaitAsync(TimeSpan.FromSeconds(9));
            Require(temporary.IsClosed && glpi.Context.Pages.Count == 2 && trace.CloseCalls == 1,
                "A stalled close left its real temporary target alive.");
            Require(trace.Commands.SequenceEqual(["Target.getTargetInfo", "Page.stopLoading", "Target.closeTarget"]) && trace.DetachCalls == 1,
                "The recovery must attempt stop and close on the attached target, then detach its CDP session.");
            Require(glpi.Context.Pages.Contains(glpi.Page) && glpi.Context.Pages.Contains(detail)
                && glpi.Page.Url == SessionFixture.SourceA && detail.Url == Seed("43").Ticket.Url,
                "Temporary cleanup changed the retained search or ticket detail page.");
        }
        await glpi.Service.CloseTicketCleanupFixtureAsync(glpi.Page, own: false);
        Require(!glpi.Page.IsClosed && glpi.Context.Pages.Count == 2, "Cleanup accepted a page not owned by the ticket flow.");
    }
    private static async Task ConfigureFixturePacing(SessionFixture fixture)
    {
        // Keep the real sequential limiter and every existing deadline. The
        // isolated portal has fifteen-second stage bounds; configure
        // its allowed pace explicitly instead of changing production defaults.
        var current = await fixture.Call("library.collection.get");
        await fixture.Call("library.collection.settings", new
        {
            revision = current.GetProperty("state").GetProperty("revision").GetInt64(),
            options = new LibraryCollectionOptions { Automatic = false, DelayMilliseconds = 1000, BatchSize = 500, BatchPauseSeconds = 0 }
        });
    }
    private static async Task Refuse(Func<Task> action)
    { try { await action(); } catch (Exception e) when (e is InvalidOperationException or InvalidDataException) { return; } throw new InvalidOperationException("Expected refusal."); }
    private static string Describe(List<string> steps) => steps.Count == 0 ? "none" : string.Join(" | ", steps);
    private static string LastProgress(SessionFixture fixture) => string.Join(" | ", fixture.Events
        .Where(entry => entry.Name == "operation.progress").TakeLast(3).Select(entry => JsonSerializer.Serialize(entry.Data, PilotApplication.Json)));
    private static string Received(JsonElement value, params string[] properties) => string.Join(", ", properties.Select(property => property
        + "=" + (value.TryGetProperty(property, out var item) ? item.ValueKind == JsonValueKind.String ? '"' + item.GetString() + '"' : item.GetRawText() : "absent")));
    private static void Require(bool condition, string message = "Library runtime capture assertion failed.") { if (!condition) throw new InvalidOperationException(message); }
}
