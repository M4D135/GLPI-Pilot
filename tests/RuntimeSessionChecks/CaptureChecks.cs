using System.Text.Json;
using GlpiPilot.Core;
using Microsoft.Playwright;

internal static class LibraryCaptureRuntimeChecks
{
    internal const string TargetedRetryCase = "Real library capture counts failed and partial attempts and retries only currently accessible failures";
    internal const string FailedFinalCase = "Real final GLPI index failure leaves received bodies unconfirmed until a successful explicit retry";
    internal const string CancelFinalCase = "Cancelling after the last real ticket read commits a durable report without confirming its bodies";
    internal static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(45);
    private static IPlaywright? _playwright;
    private static IBrowser? _browser;
    public static IReadOnlyList<(string Name, Func<Task> Run)> Create() => new (string, Func<Task>)[]
    {
        ("Library capture journal survives interruption and exposes only paged fixed diagnostic categories", Journal),
        ("Library retry refuses a changed active source before any browser navigation", ChangedContext)
    };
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
        Require(first.GetProperty("observed").GetInt32() == 3 && first.GetProperty("read").GetInt32() == 2 && first.GetProperty("failed").GetInt32() == 1 && first.GetProperty("partial").GetInt32() == 1);
        Require(first.GetProperty("retryCount").GetInt32() == 2 && first.GetProperty("finalScopeVerified").GetBoolean());
        var before = glpi.DetailRequests.Count; glpi.FailDetails.Clear(); glpi.PartialDetails.Clear(); glpi.TicketIds.Remove("42");
        using var retryDeadline = new CancellationTokenSource(CaptureTimeout);
        var retry = await f.Call("library.capture", new { mode = "retry", runId = run }, retryDeadline.Token);
        Require(retry.GetProperty("observed").GetInt32() == 2 && retry.GetProperty("targeted").GetInt32() == 2 && retry.GetProperty("read").GetInt32() == 1);
        Require(glpi.DetailRequests.Skip(before).SequenceEqual(["43"]));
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
        Require(result.GetProperty("read").GetInt32() == 3 && result.GetProperty("unconfirmed").GetInt32() == 3 && !result.GetProperty("finalScopeVerified").GetBoolean());
        var store = Store(); Require((await store.SearchAsync(new() { ResolvedOnly = true })).Total == 0);
        Require((await new TicketLibraryStore(store.DatabasePath).LatestCaptureAsync())!.RunId == run);
        glpi.FailIndexNumber = 0;
        using var retryDeadline = new CancellationTokenSource(CaptureTimeout);
        var retry = await f.Call("library.capture", new { mode = "retry", runId = run }, retryDeadline.Token);
        Require(retry.GetProperty("read").GetInt32() == 3 && retry.GetProperty("unconfirmed").GetInt32() == 0 && retry.GetProperty("retryCount").GetInt32() == 0);
        Require((await store.SearchAsync(new() { ResolvedOnly = true })).Total == 3);
    }
    private static async Task CancelFinal()
    {
        await using var glpi = await TicketLibraryCaptureBrowserFixture.OpenAsync(_browser!, SessionFixture.SourceA); glpi.PauseIndexNumber = 2;
        var closing = new System.Collections.Concurrent.ConcurrentQueue<string>(); glpi.Service.Log += message => { if (message.StartsWith("FICHE · fermeture", StringComparison.Ordinal)) closing.Enqueue(message); };
        await using var f = new SessionFixture(glpi.Service); f.App.Settings.ListTimeoutSeconds = 5; f.App.Settings.DetailTimeoutSeconds = 5;
        await ConfigureFixturePacing(f);
        using var captureCancellation = new CancellationTokenSource();
        var capture = f.Call("library.capture", new { mode = "all", confirmedGlobal = true }, captureCancellation.Token);
        // Bound each real transition, rather than all sequential reads, by the
        // existing fifteen seconds. Program bounds this whole scenario above the sum
        // of these five waits: a slow runner that passes every transition in time
        // must not be failed by a shorter outer deadline.
        async Task WaitForStage(Func<bool> reached, string stage)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!reached())
            {
                if (capture.IsCompleted)
                {
                    await capture; // Preserve the real capture failure when there is one.
                    throw new InvalidOperationException("Capture completed before " + stage + ".");
                }
                try { await Task.Delay(20, deadline.Token); }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException("Capture did not reach " + stage + " within 15 seconds. Index requests: "
                        + glpi.AllIndexRequests + "; detail IDs: " + string.Join(",", glpi.DetailRequests) + ".");
                }
            }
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
        Require(report.GetProperty("status").GetString() == "cancelled" && report.GetProperty("read").GetInt32() == 3 && report.GetProperty("unconfirmed").GetInt32() == 3);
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
        Require(retry.GetProperty("retryCount").GetInt32() == 0 && retry.GetProperty("finalScopeVerified").GetBoolean());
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
    private static void Require(bool condition, string message = "Library runtime capture assertion failed.") { if (!condition) throw new InvalidOperationException(message); }
}
