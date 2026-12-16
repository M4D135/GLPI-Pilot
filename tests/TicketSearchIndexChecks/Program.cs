using GlpiPilot.Core;
using Microsoft.Data.Sqlite;

var root = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-TicketIndex-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    if (!args.Contains("--browser-only"))
    {
        var path = Path.Combine(root, "titles.sqlite"); var store = new TicketLibraryStore(path);
        Check(new TicketSearchIndexFilter().Normalize().Status == "all", "all statuses is the explicit index default");
        await Reject(() => Task.FromResult(new TicketSearchIndexFilter { DateFrom = "2026-03-20", DateTo = "2026-03-01" }.Normalize()), "invalid date range");
        await Reject(() => Task.FromResult(new TicketSearchIndexFilter { Status = "notold" }.Normalize()), "unknown status rejected");
        var state = await store.BeginSearchIndexAsync("source", "https://glpi-index.invalid/glpi", new());
        state = await store.AppendSearchIndexPageAsync(state.RunId, Page(0, 1000, 180000));
        await Reject(() => store.SetSearchIndexStateAsync(state.RunId, "completed", "incorrect"), "partial count cannot become complete");
        await Reject(() => store.AppendSearchIndexPageAsync(state.RunId, Page(1000, 1000, 180000) with { Scope = "other-account" }), "foreign account/profile/entity cannot append");
        await Reject(() => store.AppendSearchIndexPageAsync(state.RunId, Page(0, 1000, 180000)), "wrong checkpoint rejected");
        var duplicate = Page(1000, 1000, 180000); duplicate = duplicate with { Rows = duplicate.Rows.Take(1).Concat(new[] { duplicate.Rows[0] }).Concat(duplicate.Rows.Skip(2)).ToArray() };
        int duplicatePagesRejected = 0, rolledBack = 0;
        async Task RejectDuplicate(TicketSearchIndexPage page)
        {
            await Reject(() => store.AppendSearchIndexPageAsync(state.RunId, page), "duplicate title identities roll back the entire page");
            duplicatePagesRejected++;
        }
        await RejectDuplicate(duplicate);
        state = await store.GetSearchIndexRunAsync(state.RunId);
        Check(state.Indexed == 1000 && (await store.SearchTicketIndexAsync(state.RunId, state.Scope, "1001")).Total == 0, "no partial page is committed after a failed append");
        for (int start = 1000; start < 70000; start += 1000) state = await store.AppendSearchIndexPageAsync(state.RunId, Page(start, 1000, 180000));
        state = await store.SetSearchIndexStateAsync(state.RunId, "paused", "test restart");
        store = new TicketLibraryStore(path); state = await store.ReadSearchIndexStateAsync("source");
        Check(state.Indexed == 70000 && state.NextStart == 70000 && state.Pages == 70 && state.State == "paused", "70000 titles and next offset survive a database reopen");
        state = await store.SetSearchIndexStateAsync(state.RunId, "running", "resume");
        var timings = new List<double>();
        var resumedAt = state.Pages;
        for (int start = 70000; start < 180000; start += 1000)
        {
            if (start == 120000)
            {
                var current = state;
                using var interruption = new CancellationTokenSource();
                interruption.Cancel();
                try
                {
                    await store.AppendSearchIndexPageAsync(state.RunId, Page(start, 1000, 180000), interruption.Token);
                    throw new Exception("A cancelled index page was written.");
                }
                catch (OperationCanceledException) { rolledBack++; }
                store = new TicketLibraryStore(path);
                state = await store.ReadSearchIndexStateAsync("source");
                Check(state.Pages == current.Pages && state.Indexed == current.Indexed && state.NextStart == start,
                    "an interrupted page is resumed at the same offset");
                var repeat = Page(start, 1000, 180000);
                await RejectDuplicate(repeat with { Rows = [repeat.Rows[0], .. repeat.Rows.Take(999)] });
            }
            var append = store.AppendSearchIndexPageAsync(state.RunId, Page(start, 1000, 180000));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var active = await store.SearchTicketIndexAsync(state.RunId, state.Scope, "1001");
            timings.Add(watch.Elapsed.TotalMilliseconds);
            Check(active.Total == 1, "an earlier ticket remains searchable during resume");
            state = await append;
        }
        timings.Sort();
        double Quantile(double q) => Math.Round(timings[(int)Math.Ceiling(q * timings.Count) - 1], 2);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { titles = state.Indexed, resumedPages = state.Pages - resumedAt,
            requests = timings.Count, p50Ms = Quantile(.50), p95Ms = Quantile(.95), duplicatePagesRejected, interruptedPages = rolledBack }));
        state = await store.SetSearchIndexStateAsync(state.RunId, "completed", "exact fixture");
        Check(state.Complete && state.Indexed == 180000 && state.Pages == 180 && state.NextStart == 180000, "180000 active/resolved/closed titles completed without a hidden row ceiling");
        var last = await store.SearchTicketIndexAsync(state.RunId, state.Scope, "180000");
        Check(last.Total == 1 && last.Items[0].Seed.StatusCode == 6 && last.Items[0].Seed.Title.Contains("Clôture"), "closed last ticket searchable by ID");
        var match = await store.SearchTicketIndexAsync(state.RunId, state.Scope, "Clôture");
        Check(match.Total == 90000 && match.Items.All(hit => hit.IndexOnly), "FTS finds closed titles and marks every hit index-only");
        Check((await store.SearchTicketIndexAsync(state.RunId, state.Scope, "AgenceLune")).Total == 180000, "table metadata is searchable without detailed ticket content");
        var library = await store.GetStateAsync();
        Check(library.TicketCount == 0 && library.PendingCount == 0, "mass title index produces no detailed documents or replication outbox");
        await Reject(() => store.SearchTicketIndexAsync(state.RunId, "other-account", "Clôture"), "FTS refuses another live GLPI scope");
        var missing = await store.MissingSearchIndexVectorsAsync(state.RunId, 8);
        byte[] vector = new byte[1024]; vector[0] = 127;
        Check(await store.SaveSearchIndexVectorAsync(state.RunId, missing[0].Key, missing[0].TextHash, vector), "BGE vector bound to exact title hash");
        await store.SaveSearchIndexVectorAsync(state.RunId, missing[0].Key, missing[0].TextHash, vector);
        Check((await store.GetSearchIndexRunAsync(state.RunId)).Embedded == 1, "replayed vector does not double-count progress");
        Check((await store.MissingSearchIndexVectorsAsync(state.RunId, 8))[0].Seed.Ticket.Id == "2", "next BGE batch starts at the first missing title");
        var semantic = await store.SearchTicketIndexMeaningAsync(state.RunId, state.Scope, vector);
        Check(semantic.Compared == 1 && semantic.Items.Single().Seed.Ticket.Id == "1", "BGE coverage is explicit and returns actual prepared titles only");
        Check(!await store.SaveSearchIndexVectorAsync(state.RunId, missing[0].Key, "stale-hash", vector), "stale title vector cannot be attached");
        await Reject(() => store.SearchTicketIndexMeaningAsync(state.RunId, "other-account", vector), "BGE refuses another live GLPI scope");
        var refreshed = await store.BeginSearchIndexAsync("source", state.Installation, new() { Status = "closed", Text = "Clôture" });
        refreshed = await store.AppendSearchIndexPageAsync(refreshed.RunId, Page(0, 2, 2));
        Check(refreshed.Embedded == 1 && (await store.GetSearchIndexRunAsync(state.RunId)).Complete, "refresh reuses exact scoped title vectors while preserving the previous completed generation");
        Check((await store.SearchTicketIndexAsync(refreshed.RunId, refreshed.Scope, "Clôture")).Total == 1, "filter generation never mixes old rows into the new index");
        var huge = await store.BeginSearchIndexAsync("huge", state.Installation, new());
        await Reject(() => store.AppendSearchIndexPageAsync(huge.RunId, Page(0, 1, 1000001)), "capacity above one million fails explicitly, never reports complete");
        var empty = await store.BeginSearchIndexAsync("empty", state.Installation, new());
        empty = await store.AppendSearchIndexPageAsync(empty.RunId, new("scope", 0, 0, 25, []));
        empty = await store.SetSearchIndexStateAsync(empty.RunId, "completed", "verified empty");
        Check(empty.Complete && empty.Indexed == 0, "verified empty result has an exact complete state");
        await RuntimeChecks.RunAsync(root);
    }
    if (args.Contains("--browser") || args.Contains("--browser-only")) await BrowserChecks.RunAsync(root);
}
finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static TicketSearchIndexPage Page(int start, int size, int total) => new("scope", total, start, size,
    Enumerable.Range(start + 1, Math.Min(size, total - start)).Select(id => new TicketLibrarySeed
    {
        Ticket = new(id.ToString(), "https://glpi-index.invalid/glpi/front/ticket.form.php?id=" + id),
        Title = id % 2 == 0 ? "Clôture imprimante ticket " + id : "Actif ordinateur ticket " + id,
        StatusCode = id % 2 == 0 ? 6 : 1, Status = id % 2 == 0 ? "Clos" : "Nouveau", Category = "Matériel",
        IndexHeaders = ["Titre", "Entité"], IndexValues = ["Ticket " + id, "AgenceLune"], ObservedAt = DateTimeOffset.UtcNow
    }).ToArray());
static void Check(bool success, string label) { if (!success) throw new Exception(label); Console.WriteLine("PASS " + label); }
static async Task Reject(Func<Task> run, string label)
{
    try { await run(); } catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
    { Check(true, label); return; }
    throw new Exception("Unexpected acceptance: " + label);
}
