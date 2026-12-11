using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Web;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

internal static class CollectionJourneyChecks
{
    public static async Task RunAsync(string root, Func<string, Func<Task>, Task> check)
    {
        const string portal = "https://collection-journey.example/glpi/front/ticket.php";
        var preferences = new LibraryPreferences { LocalFolder = Path.Combine(root, "journey-library"), SourceTimeZone = "UTC", SourceDateOrder = "ymd" };
        new LibraryPreferencesStore().Save(preferences);
        var settings = new AppSettings { PortalUrl = portal, SelectorOrigin = "https://collection-journey.example", TimeoutSeconds = 15, ListTimeoutSeconds = 5, DetailTimeoutSeconds = 5, MaxPages = 5, MaxRows = 100, ResumePagination = false };
        var reads = new ConcurrentDictionary<string, int>(); var requests = 0; var expanded = false;
        var indexFailureStatus = 0; var gateUsed = 0;
        var indexDateOverride = ""; var finalIndexFailureAfterReads = 0; var replaceIdentityAfterReads = 0;
        TaskCompletionSource? indexReached = null, releaseIndex = null;
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true, ExecutablePath = Environment.GetEnvironmentVariable("GLPI_TEST_CHROMIUM"), Args = ["--no-sandbox", "--disable-dev-shm-usage"] });
        async Task<PilotApplication> Open(string? stopAction = null)
        {
            var context = await browser.NewContextAsync();
            await context.RouteAsync("**/*", async route =>
            {
                Interlocked.Increment(ref requests); var uri = new Uri(route.Request.Url);
                if (uri.Host != "collection-journey.example") { await route.AbortAsync(); throw new InvalidOperationException("Unexpected external fixture request."); }
                var query = HttpUtility.ParseQueryString(uri.Query);
                string body;
                if (uri.AbsolutePath.EndsWith("/ticket.php", StringComparison.Ordinal))
                {
                    var refusedStatus = indexFailureStatus != 0 ? indexFailureStatus
                        : finalIndexFailureAfterReads > 0 && reads.Values.Sum() >= finalIndexFailureAfterReads ? 403 : 0;
                    if (refusedStatus != 0) { await route.FulfillAsync(new() { Status = refusedStatus, Body = "Fixture index access refused." }); return; }
                    var arrived = indexReached; var release = releaseIndex;
                    if (arrived is not null && release is not null && Interlocked.Exchange(ref gateUsed, 1) == 0)
                    { arrived.TrySetResult(); await release.Task; }
                    var all = query["criteria[0][value]"] == "all";
                    var ids = !all ? new[] { "41" } : expanded ? new[] { "41", "42", "43" } : new[] { "41", "42" };
                    if (all && replaceIdentityAfterReads > 0 && reads.Values.Sum() >= replaceIdentityAfterReads)
                        ids = ids.Select(id => id == "42" ? "44" : id).ToArray();
                    var rows = string.Join("", ids.Select(id => $"<tr><td><a href='ticket.form.php?id={id}'>Incident synthétique {id}</a></td><td>{(indexDateOverride.Length > 0 ? indexDateOverride : expanded && id == "42" ? "2025-01-02 12:00" : "2025-01-01 12:00")}</td><td>{(id == "42" ? "Clos" : "Résolu")}</td></tr>"));
                    body = $"<html><title>GLPI</title><body><form name='searchformticket' method='get' action='ticket.php'><select name='criteria[0][field]'><option value='12' selected>Statut</option></select><select name='criteria[0][searchtype]'><option value='equals'>est</option></select><select name='criteria[0][value]'><option value='notold' {(!all ? "selected" : "")}>Non clos</option><option value='all' {(all ? "selected" : "")}>Tous</option><option value='5'>Résolu</option><option value='6'>Clos</option></select><input name='is_deleted' value='0' type='hidden'><input name='as_map' value='0' type='hidden'><input name='browse' value='0' type='hidden'><a class='search-reset' href='ticket.php?reset=reset'>Réinitialiser</a></form><form data-search-itemtype='Ticket' data-count='{ids.Length}' data-start='0' data-limit='100'><table class='search-results'><thead><tr><th data-searchopt-id='1'>Titre</th><th data-searchopt-id='19'>Dernière modification</th><th data-searchopt-id='12'>Statut</th></tr></thead><tbody>{rows}</tbody></table></form></body></html>";
                }
                else if (uri.AbsolutePath.EndsWith("/ticket.form.php", StringComparison.Ordinal))
                {
                    var id = query["id"] ?? throw new InvalidOperationException("Missing fixture ticket identity.");
                    if (id is not ("41" or "42" or "43")) throw new InvalidOperationException("Foreign fixture identity.");
                    reads.AddOrUpdate(id, 1, (_, old) => old + 1);
                    body = $"<html><title>Ticket {id}</title><body><form id='itil-form'><input type='hidden' name='id' value='{id}'><textarea name='name'>Incident synthétique {id}</textarea><textarea name='content'>Description {(expanded && id == "42" ? "modifiée" : "initiale")} pour le test</textarea><select name='status'><option value='5' selected>Résolu</option></select></form></body></html>";
                }
                else { await route.FulfillAsync(new() { Status = 404, Body = "Unknown fixture" }); return; }
                await route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = body });
            });
            var page = await context.NewPageAsync(); await page.GotoAsync(portal);
            var service = new BrowserService(); service.AttachForTesting(context, portal); await service.FindBestPageAsync(settings, page, default);
            PilotApplication? app = null; var sent = false;
            app = new PilotApplication(new NullHost(), (name, data) =>
            {
                if (name != "library.collection.progress" || stopAction is null || sent) return;
                var value = JsonSerializer.SerializeToElement(data, PilotApplication.Json);
                if (value.GetProperty("state").GetString() != "running" || value.GetProperty("processed").GetInt32() != 1) return;
                sent = true;
                if (stopAction == "sleep") { Require(app!.PauseLibraryCollectionForSleep(), "The sleep of the computer did not pause the active capture."); return; }
                // ExecuteAsync's narrow control fast lane completes synchronously even
                // while capture owns the normal business semaphore.
                var result = app!.ExecuteAsync("library.collection.control", JsonSerializer.SerializeToElement(new { action = stopAction, sessionId = value.GetProperty("sessionId").GetString() })).GetAwaiter().GetResult();
                Require(JsonSerializer.SerializeToElement(result, PilotApplication.Json).GetProperty("requested").GetBoolean(), "Pause/stop was not admitted during the active capture.");
            }, settings, service);
            return app;
        }
        await check("Relais preview reads 816 then 180361 from the GLPI 9.5 pager without opening tickets and saves both counts in the journal", async () =>
        {
            const string address = "https://glpi95.test/front/ticket.php";
            var fixtures = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures/glpi95"));
            var filtered = await File.ReadAllTextAsync(Path.Combine(fixtures, "list-default.html"));
            var unfiltered = await File.ReadAllTextAsync(Path.Combine(fixtures, "list-all-start0.html"));
            static string WithPager(string html, int nativeTotal, int total) =>
                System.Text.RegularExpressions.Regex.Replace(
                    html.Replace($"De 1 à 10 sur {nativeTotal}", $"De 1 à 20 sur {total}"),
                    """<select name="glpilist_limit"[^>]*>.*?</select>""",
                    m => m.Value.Replace("<option value=\"10\" selected=\"\"", "<option value=\"10\"")
                        .Replace("<option value=\"20\">", "<option value=\"20\" selected>"),
                    System.Text.RegularExpressions.RegexOptions.Singleline);
            filtered = WithPager(filtered, 20, 816); unfiltered = WithPager(unfiltered, 30, 180361);
            var totalAfterReset = 180361; var resetSeen = false; var resets = 0; var searches = 0; var detailReads = 0; var nextPages = 0;
            await using var isolated = await browser.NewContextAsync();
            await isolated.RouteAsync("**/*", async route =>
            {
                var uri = new Uri(route.Request.Url);
                if (uri.AbsolutePath != "/front/ticket.php" || route.Request.ResourceType != "document")
                {
                    if (uri.AbsolutePath.EndsWith("ticket.form.php", StringComparison.Ordinal)) detailReads++;
                    await route.AbortAsync(); return;
                }
                var query = HttpUtility.ParseQueryString(uri.Query);
                if (query["start"] is not (null or "0")) nextPages++;
                if (query.Count == 1 && query["reset"] == "reset") { resets++; resetSeen = true; }
                var all = resetSeen && query["reset"] is null && query["criteria[0][value]"] == "all";
                if (all) { searches++; resetSeen = false; }
                await route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = all ? unfiltered.Replace("sur 180361", $"sur {totalAfterReset}") : filtered });
            });
            var search = await isolated.NewPageAsync(); await search.GotoAsync(address);
            var legacySettings = new AppSettings { PortalUrl = address, ListTimeoutSeconds = 5, MaxRows = 100000 };
            var service = new BrowserService(); service.AttachForTesting(isolated, address);
            await service.FindBestPageAsync(legacySettings, search, CancellationToken.None);
            await using var app = new PilotApplication(new NullHost(), (_, _) => { }, legacySettings, service);
            var preview = await Call(app, "library.collection.preview", new { scope = new { enabled = false }, countGlobal = true });
            Require(preview.GetProperty("globalTotal").GetInt32() == 180361 && preview.GetProperty("message").GetString()!.Contains("816")
                && preview.GetProperty("previewToken").GetString()!.Length > 0,
                "The full inventory inherited the displayed-search row limit or lost the observed totals.");
            // A separate explicitly expected count must still reject an unexpected scope.
            app.Settings.ExpectedTotal = 100000;
            var result = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
            var events = await Call(app, "library.collection.events", new { runId = result.GetProperty("runId").GetString() });
            var eventsList = events.GetProperty("items").EnumerateArray().ToArray();
            Require(eventsList.Any(e => e.GetProperty("code").GetString() == "global-count")
                && eventsList.Any(e => e.GetProperty("code").GetString() == "index-limit")
                && !result.GetProperty("isSuccessful").GetBoolean() && resets == 2 && searches == 2 && detailReads == 0 && nextPages == 0,
                "The truncated capture was accepted, read bodies, lost its counts or skipped the independent native reset.");
            app.Settings.MaxRows = 200000; app.Settings.ExpectedTotal = 180361;
            var larger = await Call(app, "library.collection.preview", new { scope = new { enabled = false }, countGlobal = true });
            Require(larger.GetProperty("globalTotal").GetInt32() == 180361 && larger.GetProperty("previewToken").GetString()!.Length > 0,
                "The full count was refused after increasing the row limit.");
            totalAfterReset = 816;
            var restricted = await Call(app, "library.collection.preview", new { scope = new { enabled = false }, countGlobal = true });
            Require(restricted.GetProperty("globalTotal").GetInt32() == 816 && restricted.GetProperty("previewToken").GetString() == ""
                && restricted.GetProperty("warnings").GetArrayLength() > 0 && detailReads == 0 && nextPages == 0,
                "A session still exposing only 816 tickets bypassed the expected total.");
        });
        var runId = "";
        await check("Production controller pauses after one real synthetic browser read and persists its journal", async () =>
        {
            await using var app = await Open("pause");
            app.LoadTargetedCollectionFixture(new ExtractionResult
            {
                SourceUrl = portal, Complete = true, ExpectedTotal = 1, Headers = ["ID", "Titre", "Statut"],
                Rows = [["41", "Incident synthétique 41", "Résolu"]],
                Provenance = new() { RequestedUrl = portal, SourceKind = "browser", SearchVerified = true, ScopeVerified = true, ScopeFingerprint = "filtered" }
            });
            var page = await Call(app, "library.collection.get", new { });
            var options = page.GetProperty("state").GetProperty("options").Deserialize<LibraryCollectionOptions>(PilotApplication.Json)!;
            options.DelayMilliseconds = 1000; options.BatchPauseSeconds = 0; options.MaximumMinutes = 5;
            await Call(app, "library.collection.settings", new { revision = page.GetProperty("state").GetProperty("revision").GetInt64(), options });
            var scope = page.GetProperty("scope");
            Require(!scope.GetProperty("enabled").GetBoolean() && page.GetProperty("catalog").GetProperty("inventoryCount").GetInt32() == 1,
                "Fresh collection incorrectly inherited the filtered inventory.");
            var preview = await Call(app, "library.collection.preview", new { scope });
            var result = await Call(app, "library.capture", new { mode = "incremental", scope, previewToken = preview.GetProperty("previewToken").GetString(), confirmedGlobal = true }); runId = result.GetProperty("runId").GetString()!;
            Require(result.GetProperty("collectionState").GetString() == "paused" && reads.GetValueOrDefault("41") == 1 && reads.GetValueOrDefault("42") == 0, "Pause did not preserve the first-only read boundary.");
        });
        await check("Reopening the production controller resumes the same run without rereading the saved body", async () =>
        {
            await using var app = await Open();
            var state = await Call(app, "library.collection.get", new { });
            Require(state.GetProperty("state").GetProperty("state").GetString() == "paused", "Pause was not durable.");
            var result = await Call(app, "library.capture", new { mode = "resume", runId });
            Require(result.GetProperty("runId").GetString() == runId && result.GetProperty("collectionState").GetString() == "completed", "Resume changed identity or failed.");
            Require(result.GetProperty("retryCount").GetInt32() == 0 && reads.GetValueOrDefault("41") == 1 && reads.GetValueOrDefault("42") == 1, "Already saved body was re-read or remains unconfirmed.");
            var readiness = result.GetProperty("readiness");
            Require(result.GetProperty("isSuccessful").GetBoolean() && !result.GetProperty("needsAttention").GetBoolean()
                && readiness.GetProperty("isReady").GetBoolean() && readiness.GetProperty("tickets").GetInt32() == 2
                && readiness.GetProperty("eligibleTickets").GetInt32() == 2, "A successful resumed passage disagrees with current SQL knowledge readiness.");
            var persisted = await Call(app, "library.collection.get", new { });
            Require(persisted.GetProperty("report").GetProperty("isSuccessful").GetBoolean()
                && persisted.GetProperty("readiness").GetProperty("isReady").GetBoolean()
                && persisted.GetProperty("state").GetProperty("lastSuccess").ValueKind == JsonValueKind.String,
                "The successful result was not persisted with its quality proof and success timestamp.");
        });
        await check("Incremental production acquisition reads only one modified ticket and one new ticket", async () =>
        {
            await using var app = await Open();
            await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
            Require(reads.GetValueOrDefault("41") == 1 && reads.GetValueOrDefault("42") == 1, "Unchanged content was downloaded again.");
            expanded = true; var result = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
            Require(result.GetProperty("read").GetInt32() == 2 && result.GetProperty("reused").GetInt32() == 1 && result.GetProperty("retryCount").GetInt32() == 0, "Wrong delta scope or incomplete confirmation.");
            Require(reads.GetValueOrDefault("41") == 1 && reads.GetValueOrDefault("42") == 2 && reads.GetValueOrDefault("43") == 1, "New/changed content boundary was not preserved.");
        });
        await check("Forced refresh retains its unread targets and cumulative counts through two pauses", async () =>
        {
            string refreshRun;
            await using (var app = await Open("pause"))
            {
                var result = await Call(app, "library.capture", new { mode = "all", confirmedGlobal = true });
                refreshRun = result.GetProperty("runId").GetString()!;
                Require(result.GetProperty("collectionState").GetString() == "paused" && reads.GetValueOrDefault("41") == 2
                    && reads.GetValueOrDefault("42") == 2 && reads.GetValueOrDefault("43") == 1, "Forced refresh did not stop after its first fresh read.");
            }
            await using (var app = await Open("pause"))
            {
                var result = await Call(app, "library.capture", new { mode = "resume", runId = refreshRun });
                Require(result.GetProperty("collectionState").GetString() == "paused" && result.GetProperty("read").GetInt32() == 1
                    && reads.GetValueOrDefault("41") == 2, "First resume lost the durable read count or reread the saved ticket.");
            }
            await using (var app = await Open())
            {
                var result = await Call(app, "library.capture", new { mode = "resume", runId = refreshRun });
                Require(result.GetProperty("runId").GetString() == refreshRun && result.GetProperty("mode").GetString() == "all"
                    && result.GetProperty("collectionState").GetString() == "completed" && result.GetProperty("retryCount").GetInt32() == 0,
                    "The forced run changed its identity, intent or completion status.");
                Require(reads.GetValueOrDefault("41") == 2 && reads.GetValueOrDefault("42") == 3 && reads.GetValueOrDefault("43") == 2,
                    "Resume skipped still-required forced reads or repeated its already completed read.");
                Require(result.GetProperty("read").GetInt32() == 3 && result.GetProperty("reused").GetInt32() == 0,
                    "The durable journal lost completed reads or counted a ticket twice.");
            }
        });
        await check("A later incremental cycle does not inherit the previous forced refresh", async () =>
        {
            await using var app = await Open();
            var result = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
            Require(result.GetProperty("read").GetInt32() == 0 && result.GetProperty("reused").GetInt32() == 3
                && reads.GetValueOrDefault("41") == 2 && reads.GetValueOrDefault("42") == 3 && reads.GetValueOrDefault("43") == 2,
                "Forced refresh leaked into the next incremental cycle.");
        });
        await check("Explicit stop remains held after reopening even when the stored schedule is overdue", async () =>
        {
            await using (var app = await Open("stop"))
            {
                var result = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
                Require(result.GetProperty("collectionState").GetString() == "stopped", "Stop was not persisted.");
            }
            var local = new TicketLibraryStore(preferences.DatabasePath); var fingerprint = TicketLibraryCaptureContext.FromSettings(settings, preferences).Fingerprint;
            var state = await local.CollectionStateAsync(fingerprint); state.Options.Automatic = true; state.NextAt = DateTimeOffset.UtcNow.AddMinutes(-5);
            await local.SaveCollectionStateAsync(fingerprint, state, state.Revision);
            await using var reopened = await Open(); var before = requests;
            await reopened.TickAsync();
            Require(requests == before && (await local.CollectionStateAsync(fingerprint)).State == "stopped", "An automatic tick resumed a manual stop.");
        });
        await check("Global collection checks live metadata but makes zero detail requests for unchanged thirty-day-old copies", async () =>
        {
            var original = new TicketLibraryStore(preferences.DatabasePath);
            preferences.LocalFolder = Path.Combine(root, "aged-journey-library");
            new LibraryPreferencesStore().Save(preferences);
            var aged = new TicketLibraryStore(preferences.DatabasePath);
            var before = new Dictionary<string, int>(reads); var retained = new Dictionary<string, TicketLibraryDocument>();
            foreach (var id in new[] { "41", "42", "43" })
            {
                var ticket = new TicketReference(id, portal.Replace("ticket.php", "ticket.form.php", StringComparison.Ordinal) + "?id=" + id);
                var saved = (await original.GetAsync(ticket))!;
                saved.Detail!.ReadAt = DateTimeOffset.UtcNow.AddDays(-30);
                var seeded = (await aged.SaveDetailAsync(saved.Seed, saved.Detail, saved.Coverage, saved.ReaderSignature)).Document;
                Require(TicketLibraryRules.IsContentConfirmed(seeded)
                    && DateTimeOffset.UtcNow - seeded.ReadAt >= TimeSpan.FromDays(30)
                    && TicketLibraryStore.CanSkip(saved.Seed, seeded, saved.ReaderSignature), "A complete unchanged thirty-day-old body must remain reusable.");
                retained.Add(id, seeded);
            }
            await using var app = await Open();
            var page = await Call(app, "library.collection.get", new { });
            await Call(app, "library.collection.settings", new { revision = page.GetProperty("state").GetProperty("revision").GetInt64(),
                options = new LibraryCollectionOptions { DelayMilliseconds = 1000, BatchPauseSeconds = 0, MaximumMinutes = 5 } });
            var result = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
            Require(result.GetProperty("read").GetInt32() == 0 && result.GetProperty("reused").GetInt32() == 3
                && result.GetProperty("retryCount").GetInt32() == 0 && result.GetProperty("finalScopeVerified").GetBoolean()
                && before.All(pair => reads[pair.Key] == pair.Value),
                "The production collector downloaded unchanged bodies because of their age or omitted final metadata verification.");
            foreach (var (id, saved) in retained)
            {
                var after = (await aged.GetAsync(saved.Seed.Ticket))!;
                Require(after.ReadAt == saved.ReadAt && after.ContentHash == saved.ContentHash
                    && after.ConfirmationId == saved.ConfirmationId && after.ConfirmedContentHash == saved.ConfirmedContentHash
                    && JsonSerializer.Serialize(after.Detail) == JsonSerializer.Serialize(saved.Detail),
                    "A reused old body was replaced, redated or assigned a new content proof: " + id);
            }
        });
        await check("An unchanged thirty-day-old global collection stays free of detail reads after a pause and restart", async () =>
        {
            var before = new Dictionary<string, int>(reads); string agedRun;
            await using (var app = await Open("pause"))
            {
                var paused = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
                agedRun = paused.GetProperty("runId").GetString()!;
                Require(paused.GetProperty("collectionState").GetString() == "paused" && paused.GetProperty("read").GetInt32() == 0,
                    "The aged-cache run did not pause after reusing its first body.");
            }
            await using var reopened = await Open();
            var result = await Call(reopened, "library.capture", new { mode = "resume", runId = agedRun });
            Require(result.GetProperty("runId").GetString() == agedRun && result.GetProperty("collectionState").GetString() == "completed"
                && result.GetProperty("read").GetInt32() == 0 && result.GetProperty("reused").GetInt32() == 3
                && result.GetProperty("retryCount").GetInt32() == 0 && before.All(pair => reads[pair.Key] == pair.Value),
                "Restart turned an unchanged old copy into a new detail download.");
        });
        await check("Global collection still reads changed, partial and absent bodies when the other stored copies are old", async () =>
        {
            var original = new TicketLibraryStore(preferences.DatabasePath);
            preferences.LocalFolder = Path.Combine(root, "aged-mixed-journey-library"); new LibraryPreferencesStore().Save(preferences);
            var mixed = new TicketLibraryStore(preferences.DatabasePath); var before = new Dictionary<string, int>(reads);
            foreach (var id in new[] { "41", "42" })
            {
                var ticket = new TicketReference(id, portal.Replace("ticket.php", "ticket.form.php", StringComparison.Ordinal) + "?id=" + id);
                var saved = (await original.GetAsync(ticket))!;
                if (id == "41")
                {
                    saved.Coverage.Complete = false;
                    saved.Coverage.Limitations.Add("Un onglet fictif reste à lire.");
                }
                else
                {
                    saved.Seed.LastModifiedAt = new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);
                    saved.Seed.LastModifiedRaw = "2025-01-01 12:00";
                }
                await mixed.SaveDetailAsync(saved.Seed, saved.Detail!, saved.Coverage, saved.ReaderSignature);
            }
            await using var app = await Open();
            var state = await Call(app, "library.collection.get", new { });
            await Call(app, "library.collection.settings", new { revision = state.GetProperty("state").GetProperty("revision").GetInt64(),
                options = new LibraryCollectionOptions { DelayMilliseconds = 1000, BatchPauseSeconds = 0, MaximumMinutes = 5 } });
            var result = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
            Require(result.GetProperty("read").GetInt32() == 3 && result.GetProperty("reused").GetInt32() == 0
                && result.GetProperty("retryCount").GetInt32() == 0 && before.All(pair => reads[pair.Key] == pair.Value + 1),
                "Age-independent reuse skipped a changed, partial or missing body.");
        });
        await check("An initial index HTTP failure appears in both durable collection events and the general operation journal with zero tickets", async () =>
        {
            preferences.LocalFolder = Path.Combine(root, "index-error-journey-library"); new LibraryPreferencesStore().Save(preferences);
            string failedRun; var before = reads.Values.Sum();
            await using (var app = await Open())
            {
                indexFailureStatus = 403;
                JsonElement result;
                try { result = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true }); }
                finally { indexFailureStatus = 0; }
                failedRun = result.GetProperty("runId").GetString()!;
                Require(result.GetProperty("collectionState").GetString() == "attention" && result.GetProperty("observed").GetInt32() == 0
                    && result.GetProperty("retryCount").GetInt32() == 0 && reads.Values.Sum() == before, "Index failure started a detail read or fabricated a retry ticket.");
                var events = await Call(app, "library.collection.events", new { runId = failedRun });
                Require(events.GetProperty("persisted").GetBoolean() && events.GetProperty("items").EnumerateArray().Any(e =>
                    e.GetProperty("level").GetString() == "error" && e.GetProperty("code").GetString() == "index-session"
                    && e.GetProperty("message").GetString()!.Contains("403", StringComparison.Ordinal)), "The initial error is absent from the durable collection journal.");
                var history = await Call(app, "operations.list", new { });
                Require(history.GetProperty("entries").EnumerateArray().Any(e => e.GetProperty("title").GetString() == "Collecte globale des tickets"
                    && e.GetProperty("state").GetString() == "À vérifier" && e.GetProperty("code").GetString() == "index-session"), "Global collection was omitted from operation history.");
                Require(history.GetProperty("log").EnumerateArray().Any(e => e.GetString()!.Contains("index-session", StringComparison.Ordinal)), "Session log omitted the index failure.");
            }
            await using var reopened = await Open();
            var restored = await Call(reopened, "library.collection.events", new { runId = failedRun });
            Require(restored.GetProperty("persisted").GetBoolean() && restored.GetProperty("total").GetInt32() >= 2
                && restored.GetProperty("items").EnumerateArray().Any(e => e.GetProperty("code").GetString() == "index-session"), "Reopening lost the failed initial capture journal.");
        });
        await check("Live collection events bypass the business semaphore and pause remains available during an unfinished index response", async () =>
        {
            preferences.LocalFolder = Path.Combine(root, "live-journal-journey-library"); new LibraryPreferencesStore().Save(preferences);
            await using var app = await Open(); var before = reads.Values.Sum();
            indexReached = new(TaskCreationOptions.RunContinuationsAsynchronously); releaseIndex = new(TaskCreationOptions.RunContinuationsAsynchronously); gateUsed = 0;
            var capture = Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
            try
            {
                await indexReached.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var status = await Call(app, "library.collection.status", new { }).WaitAsync(TimeSpan.FromSeconds(5));
                Require(status.GetProperty("state").GetString() == "running", "Collector was not active on the held index request.");
                JsonElement events = default;
                for (var attempt = 0; attempt < 50; attempt++)
                {
                    events = await Call(app, "library.collection.events", new { runId = status.GetProperty("runId").GetString() }).WaitAsync(TimeSpan.FromSeconds(5));
                    if (events.GetProperty("total").GetInt32() > 0) break;
                    await Task.Delay(50);
                }
                Require(events.GetProperty("total").GetInt32() > 0 && !capture.IsCompleted, "Live journal was blocked until capture completion or remained empty.");
                var paused = await Call(app, "library.collection.control", new { action = "pause", sessionId = status.GetProperty("sessionId").GetString() }).WaitAsync(TimeSpan.FromSeconds(5));
                Require(paused.GetProperty("requested").GetBoolean(), "Pause was blocked by a live journal read.");
            }
            finally { releaseIndex.TrySetResult(); indexReached = null; releaseIndex = null; }
            var result = await capture.WaitAsync(TimeSpan.FromSeconds(15));
            Require(result.GetProperty("collectionState").GetString() == "paused" && reads.Values.Sum() == before, "Pausing an unfinished index did not preserve the no-detail-read boundary.");
            var journal = await Call(app, "library.collection.events", new { runId = result.GetProperty("runId").GetString() });
            Require(journal.GetProperty("items").EnumerateArray().Any(e => e.GetProperty("code").GetString() == "collection-paused"), "Pause outcome was not recorded durably.");
        });
        await check("Global date preflight refuses an unconfigured timezone or ambiguous date order before reading any body", async () =>
        {
            var originalFolder = preferences.LocalFolder; var originalZone = preferences.SourceTimeZone; var originalOrder = preferences.SourceDateOrder;
            try
            {
                foreach (var (name, zone, order, raw) in new[]
                {
                    ("missing-zone", "", "ymd", ""),
                    ("ambiguous-order", "UTC", "", "03/04/2025 12:00")
                })
                {
                    preferences.LocalFolder = Path.Combine(root, "date-preflight-" + name);
                    preferences.SourceTimeZone = zone; preferences.SourceDateOrder = order; indexDateOverride = raw;
                    new LibraryPreferencesStore().Save(preferences);
                    await using var app = await Open(); var before = reads.Values.Sum();
                    var result = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
                    var run = result.GetProperty("runId").GetString()!;
                    Require(result.GetProperty("collectionState").GetString() == "attention"
                        && !result.GetProperty("isSuccessful").GetBoolean() && result.GetProperty("needsAttention").GetBoolean()
                        && result.GetProperty("read").GetInt32() == 0 && reads.Values.Sum() == before,
                        "Invalid source dates permitted a body request or a successful outcome: " + name);
                    Require(result.GetProperty("preflight").GetProperty("state").GetString() == "blocked"
                        && result.GetProperty("preflight").GetProperty("checked").GetInt32() == 3
                        && result.GetProperty("preflight").GetProperty("reliableDates").GetInt32() == 0,
                        "The live date preflight does not describe the three unusable source dates.");
                    var status = await Call(app, "library.collection.status", new { });
                    var events = await Call(app, "library.collection.events", new { runId = run });
                    Require(status.GetProperty("errorCode").GetString() == "collection-date-preflight"
                        && events.GetProperty("items").EnumerateArray().Any(item => item.GetProperty("code").GetString() == "collection-date-preflight"
                            && item.GetProperty("level").GetString() == "error"), "Date preparation failure was absent from the durable diagnosis.");
                    var local = new TicketLibraryStore(preferences.DatabasePath);
                    var state = await local.CollectionStateAsync(TicketLibraryCaptureContext.FromSettings(settings, preferences).Fingerprint);
                    Require(state.State == "attention" && state.LastSuccess is null, "An unusable date inventory advanced LastSuccess.");
                    foreach (var id in new[] { "41", "42", "43" })
                    {
                        var ticket = new TicketReference(id, portal.Replace("ticket.php", "ticket.form.php", StringComparison.Ordinal) + "?id=" + id);
                        Require((await local.GetAsync(ticket))?.Detail is null, "A body was fabricated during blocked date preparation.");
                    }
                }
            }
            finally
            {
                indexDateOverride = ""; preferences.LocalFolder = originalFolder; preferences.SourceTimeZone = originalZone; preferences.SourceDateOrder = originalOrder;
                new LibraryPreferencesStore().Save(preferences);
            }
        });
        await check("A failed final verification preserves received bodies, reports attention and never advances the last successful passage", async () =>
        {
            preferences.LocalFolder = Path.Combine(root, "final-quality-journey-library"); new LibraryPreferencesStore().Save(preferences);
            await using var app = await Open();
            var page = await Call(app, "library.collection.get", new { });
            await Call(app, "library.collection.settings", new { revision = page.GetProperty("state").GetProperty("revision").GetInt64(),
                options = new LibraryCollectionOptions { DelayMilliseconds = 1000, BatchPauseSeconds = 0, MaximumMinutes = 5 } });
            var first = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
            Require(first.GetProperty("isSuccessful").GetBoolean() && first.GetProperty("readiness").GetProperty("isReady").GetBoolean(),
                "The baseline browser passage was not fully confirmed.");
            var local = new TicketLibraryStore(preferences.DatabasePath); var fingerprint = TicketLibraryCaptureContext.FromSettings(settings, preferences).Fingerprint;
            var lastSuccess = (await local.CollectionStateAsync(fingerprint)).LastSuccess;
            Require(lastSuccess is not null, "The baseline success timestamp was not stored.");
            var retained = new Dictionary<string, TicketLibraryDocument>();
            foreach (var id in new[] { "41", "42", "43" })
                retained[id] = (await local.GetAsync(new TicketReference(id, portal.Replace("ticket.php", "ticket.form.php", StringComparison.Ordinal) + "?id=" + id)))!;
            var before = reads.Values.Sum(); finalIndexFailureAfterReads = before + 3;
            JsonElement result;
            try { result = await Call(app, "library.capture", new { mode = "all", confirmedGlobal = true }); }
            finally { finalIndexFailureAfterReads = 0; }
            Require(reads.Values.Sum() == before + 3 && result.GetProperty("read").GetInt32() == 3
                && result.GetProperty("status").GetString() == "completed" && result.GetProperty("collectionState").GetString() == "attention"
                && !result.GetProperty("isSuccessful").GetBoolean() && result.GetProperty("needsAttention").GetBoolean()
                && result.GetProperty("unconfirmed").GetInt32() == 3 && result.GetProperty("retryCount").GetInt32() == 3,
                "Completed reads with a failed final check were exposed as successful or lost their retry membership.");
            var readiness = result.GetProperty("readiness");
            Require(readiness.GetProperty("tickets").GetInt32() == 3 && readiness.GetProperty("eligibleTickets").GetInt32() == 0
                && readiness.GetProperty("unconfirmed").GetInt32() == 3 && !readiness.GetProperty("isReady").GetBoolean(),
                "Current SQL quality converted received bodies into confirmed content.");
            var state = await local.CollectionStateAsync(fingerprint);
            Require(state.State == "attention" && state.LastSuccess == lastSuccess, "An incomplete passage advanced or erased the previous LastSuccess.");
            foreach (var (id, original) in retained)
            {
                var after = (await local.GetAsync(original.Seed.Ticket))!;
                Require(after.Detail is not null && after.DetailComplete && after.ContentHash == original.ContentHash
                    && after.ConfirmationPending && !TicketLibraryRules.IsContentConfirmed(after), "A received body was lost or falsely confirmed: " + id);
            }
            var status = await Call(app, "library.collection.status", new { });
            Require(status.GetProperty("errorCode").GetString() == "collection-incomplete", "The incomplete terminal state has no explicit quality diagnosis.");
        });
        await check("An equally large final GLPI index with a replaced ticket cannot certify the collection", async () =>
        {
            preferences.LocalFolder = Path.Combine(root, "scope-change-journey-library"); new LibraryPreferencesStore().Save(preferences);
            await using var app = await Open();
            var page = await Call(app, "library.collection.get", new { });
            await Call(app, "library.collection.settings", new { revision = page.GetProperty("state").GetProperty("revision").GetInt64(),
                options = new LibraryCollectionOptions { DelayMilliseconds = 1000, BatchPauseSeconds = 0, MaximumMinutes = 5 } });
            replaceIdentityAfterReads = reads.Values.Sum() + 3;
            try
            {
                var result = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
                Require(result.GetProperty("read").GetInt32() == 3 && !result.GetProperty("isSuccessful").GetBoolean()
                    && result.GetProperty("collectionState").GetString() == "attention", "A different final list was accepted as complete.");
                var local = new TicketLibraryStore(preferences.DatabasePath);
                foreach (var id in new[] { "41", "42", "43" })
                {
                    var ticket = new TicketReference(id, portal.Replace("ticket.php", "ticket.form.php", StringComparison.Ordinal) + "?id=" + id);
                    var doc = await local.GetAsync(ticket);
                    Require(doc?.Detail is not null && TicketLibraryRules.IsContentConfirmed(doc) == (id != "42"),
                        "The final verification used another ticket's presence or absence to certify this body: " + id);
                }
            }
            finally { replaceIdentityAfterReads = 0; }
        });
        await check("Global all-tabs coverage survives a pause, settings change and host restart", async () =>
        {
            preferences.LocalFolder = Path.Combine(root, "full-tabs-journey-library"); new LibraryPreferencesStore().Save(preferences);
            string run;
            async Task Configure(PilotApplication app, bool enabled)
            {
                var page = await Call(app, "library.collection.get", new { });
                await Call(app, "library.collection.settings", new { revision = page.GetProperty("state").GetProperty("revision").GetInt64(),
                    options = new LibraryCollectionOptions { AllTicketTabs = enabled, LargeInventory = true, DelayMilliseconds = 100, BatchPauseSeconds = 0, MaximumMinutes = 5 } });
            }
            await using (var app = await Open("pause"))
            {
                await Configure(app, true);
                var paused = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
                Require(paused.GetProperty("collectionState").GetString() == "paused" && paused.GetProperty("allTicketTabs").GetBoolean(), "The first full-coverage checkpoint was not saved.");
                run = paused.GetProperty("runId").GetString()!;
                await Configure(app, false);
            }
            await using var reopened = await Open();
            var resumed = await Call(reopened, "library.capture", new { mode = "resume", runId = run });
            Require(resumed.GetProperty("collectionState").GetString() == "completed" && resumed.GetProperty("allTicketTabs").GetBoolean()
                && resumed.GetProperty("retryCount").GetInt32() == 0, "Resume lost the saved coverage or confirmation.");
            var local = new TicketLibraryStore(preferences.DatabasePath);
            foreach (var id in expanded ? new[] { "41", "42", "43" } : new[] { "41", "42" })
            {
                var doc = await local.GetAsync(new TicketReference(id, portal.Replace("ticket.php", "ticket.form.php", StringComparison.Ordinal) + "?id=" + id));
                Require(doc?.ReaderSignature == TicketLibraryAcquisition.AllTabsReader && TicketLibraryRules.IsContentConfirmed(doc), "The resumed run read a narrower body.");
            }
            var next = await Call(reopened, "library.capture", new { mode = "incremental", confirmedGlobal = true });
            Require(!next.GetProperty("allTicketTabs").GetBoolean() && next.GetProperty("read").GetInt32() == 0, "A new standard run did not reuse fully archived bodies.");
        });
        await check("A sleep pauses the collection after the read in progress and waking resumes the same run once", async () =>
        {
            // Reads are shared by every check: each one counts its own.
            int Read() => reads.Values.Sum();
            static async Task Slow(PilotApplication app)
            {
                var page = await Call(app, "library.collection.get", new { });
                await Call(app, "library.collection.settings", new { revision = page.GetProperty("state").GetProperty("revision").GetInt64(),
                    options = new LibraryCollectionOptions { LargeInventory = true, DelayMilliseconds = 500, BatchPauseSeconds = 0, MaximumMinutes = 5 } });
            }
            static string State(JsonElement collection) => collection.GetProperty("state").GetProperty("state").GetString() ?? "";
            var total = expanded ? 3 : 2;
            preferences.LocalFolder = Path.Combine(root, "sleep-journey-library"); new LibraryPreferencesStore().Save(preferences);
            await using (var app = await Open("sleep"))
            {
                await Slow(app);
                var before = Read();
                var paused = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
                var run = paused.GetProperty("runId").GetString()!;
                var told = (await Call(app, "library.collection.status", new { })).GetProperty("message").GetString() ?? "";
                Require(paused.GetProperty("collectionState").GetString() == "paused" && Read() - before == 1 && told.Contains("veille", StringComparison.Ordinal),
                    $"The sleep did not pause after the read in progress: {paused.GetProperty("collectionState").GetString()}, {Read() - before} read, « {told} »");
                // Asleep, the schedule resumes nothing.
                await app.TickAsync();
                Require(State(await Call(app, "library.collection.get", new { })) == "paused" && Read() - before == 1, "A collection paused by the sleep was resumed before the computer woke.");
                app.ResumeLibraryCollectionAfterSleep();
                await app.TickAsync();
                var woken = await Call(app, "library.collection.get", new { });
                Require(State(woken) == "completed" && woken.GetProperty("state").GetProperty("runId").GetString() == run && Read() - before == total,
                    $"Waking did not resume the same run once: {State(woken)}, {Read() - before} reads of {total}");
                await app.TickAsync();
                Require(Read() - before == total, "A second pass of the schedule read again after the resumed run.");
            }
            // A pause asked for is never resumed by the computer waking.
            preferences.LocalFolder = Path.Combine(root, "sleep-pause-journey-library"); new LibraryPreferencesStore().Save(preferences);
            await using (var app = await Open("pause"))
            {
                await Slow(app);
                var before = Read();
                var paused = await Call(app, "library.capture", new { mode = "incremental", confirmedGlobal = true });
                app.ResumeLibraryCollectionAfterSleep();
                await app.TickAsync();
                Require(paused.GetProperty("collectionState").GetString() == "paused" && State(await Call(app, "library.collection.get", new { })) == "paused" && Read() - before == 1,
                    "A pause asked for was resumed when the computer woke.");
            }
        });

    }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static async Task<JsonElement> Call(PilotApplication app, string operation, object args) =>
        JsonSerializer.SerializeToElement(await app.ExecuteAsync(operation, JsonSerializer.SerializeToElement(args, PilotApplication.Json)), PilotApplication.Json);
}
