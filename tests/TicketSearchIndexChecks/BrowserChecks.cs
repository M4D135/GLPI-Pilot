using System.Globalization;
using System.Net;
using GlpiPilot.Core;
using Microsoft.Playwright;

internal static class BrowserChecks
{
    internal static async Task RunAsync(string root)
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = Environment.GetEnvironmentVariable("GLPI_TEST_CHROMIUM"), Headless = true, Args = ["--no-sandbox"] });
        await using var context = await browser.NewContextAsync();
        const string source = "https://glpi-index.invalid/glpi/front/ticket.php";
        int size = 25, total = 2305, details = 0; string who = "Alice", mode = ""; var calls = new List<string>();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unblock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        static string H(string value) => WebUtility.HtmlEncode(value);
        static string Select(string name, string selected, params (string Key, string Label)[] options) => "<select name='" + H(name) + "'>"
            + string.Concat(options.Select(option => "<option value='" + H(option.Key) + "' " + (option.Key == selected ? "selected" : "") + ">" + H(option.Label) + "</option>")) + "</select>";
        await context.RouteAsync("**/*", async route =>
        {
            var uri = new Uri(route.Request.Url);
            if (route.Request.Method != "GET" || uri.Host != "glpi-index.invalid") throw new Exception("Unexpected external request");
            if (uri.AbsolutePath.EndsWith("ticket.form.php", StringComparison.Ordinal)) { details++; await route.AbortAsync(); return; }
            calls.Add(uri.PathAndQuery);
            var query = TicketReferenceResolver.ParseQuery(uri).ToDictionary(pair => pair.Key, pair => pair.Value);
            if (mode == "pager-stall" && query.ContainsKey("glpilist_limit") || mode == "request-stall" && query.Values.Contains("all"))
            {
                blocked.TrySetResult(); await unblock.Task;
                try { await route.AbortAsync(); } catch (PlaywrightException) { }
                return;
            }
            if (query.TryGetValue("glpilist_limit", out var limit)) size = int.Parse(limit, CultureInfo.InvariantCulture);
            string Q(int i, string part) => query.GetValueOrDefault("criteria[" + i + "][" + part + "]") ?? "";
            int count = Math.Max(1, query.Keys.Count(key => key.EndsWith("[field]", StringComparison.Ordinal))), start = int.Parse(query.GetValueOrDefault("start") ?? "0", CultureInfo.InvariantCulture);
            if (mode == "offset" && start > 0) start = 0;
            var controls = ""; bool old = false;
            var fields = new (string, string)[] { ("1", "Titre"), ("2", "ID"), ("12", "Statut"), ("3", "Priorité"), ("15", "Date d'ouverture"), ("5", "Technicien"), ("8", "Groupe"), ("80", "Entité"), ("7", "Catégorie") };
            for (int i = 0; i < count; i++)
            {
                string prefix = "criteria[" + i + "]", field = Q(i, "field"), value = Q(i, "value"), op = Q(i, "searchtype");
                if (field == "") { field = "12"; value = "notold"; } if (op == "") op = "equals";
                if (field == "12" && value == "old") old = true;
                controls += Select(prefix + "[field]", field, fields);
                if (i > 0) controls += Select(prefix + "[link]", Q(i, "link"), ("AND", "Et"), ("AND NOT", "Et pas"));
                controls += Select(prefix + "[searchtype]", op, field switch { "1" => [("contains", "contient")], "2" => [("contains", "est")], "15" => [("lessthan", "avant")], _ => [("equals", "est")] });
                controls += field switch
                {
                    "12" => Select(prefix + "[value]", value, ("all", "Tous"), ("notold", "Actifs"), ("old", "Résolus et clos"), ("1", "Nouveau"), ("5", "Résolu"), ("6", "Clos")),
                    "3" => Select(prefix + "[value]", value, ("1", "Très basse"), ("4", "Haute")),
                    "5" or "8" or "80" or "7" => Select(prefix + "[value]", value, ("0", "-----"), ("17", "Atelier")),
                    _ => "<input name='" + prefix + "[value]' value='" + H(mode == "ignored" && field == "1" ? "" : value) + "'>"
                };
            }
            int observedTotal = mode == "empty" ? 0 : total; int observedSize = mode == "oversized" ? 2000 : size;
            int skip = mode == "boundary" ? 1 : 0;
            var ids = Enumerable.Range(start + 1, Math.Min(observedSize, Math.Max(0, observedTotal - start))).Select(id => (old ? id * 2 : id) + skip).ToArray();
            var rows = string.Concat(ids.Select(id => "<tr><td><a href='ticket.form.php?id=" + id + "'>Imprimante ticket " + id + "</a></td><td>" + (old || id % 2 == 0 ? "Clos" : "Nouveau") + "</td><td>Atelier</td><td>2026-12-01 10:00</td><td>AgenceLune</td></tr>"));
            var pagerPrefix = source + "?" + string.Join('&', query.Where(pair => pair.Key != "glpilist_limit").Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value))) + "&glpilist_limit=";
            var onchange = "location.href='" + pagerPrefix + "'+this.value+''";
            var pager = "<div class=search-pager><span class=page-infos>" + (start + 1) + "–" + Math.Min(start + observedSize, observedTotal) + " sur " + observedTotal + "</span><select class=search-limit-dropdown name=glpilist_limit onchange=\"" + H(onchange) + "\">"
                + string.Concat(new[] { 25, 1000, 2000 }.Select(value => "<option value=" + value + (value == size ? " selected" : "") + ">" + value + "</option>")) + "</select></div>";
            await route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = "<!doctype html><meta charset=utf-8><div id=header_top>Profil Technicien · Entité Nord · " + H(who)
                + "</div><form name=searchformticket method=get action='ticket.php'>" + controls + "<input type=hidden name=is_deleted value=0><a class=search-reset href='ticket.php?reset=reset'>Réinitialiser</a></form>"
                + "<form data-search-itemtype=Ticket data-start=" + start + " data-limit=" + observedSize + " data-count=" + observedTotal + ">" + pager
                + "<table class=search-results><thead><tr><th data-searchopt-id=1>Titre</th><th data-searchopt-id=12>Statut</th><th data-searchopt-id=7>Catégorie</th><th data-searchopt-id=19>Dernière modification</th><th data-searchopt-id=80>Entité</th></tr></thead><tbody>" + rows + "</tbody></table></form>" });
        });
        var anchor = await context.NewPageAsync(); await anchor.GotoAsync(source);
        var service = new BrowserService(); service.AttachForTesting(context, source);
        var settings = new AppSettings { PortalUrl = source, BrowserChannel = "msedge", ListTimeoutSeconds = 5, DetailTimeoutSeconds = 5 };
        // A live assistant search uses the same native list but a different
        // sort and page size. Its cursor must not affect the index below.
        var request = new RelaisLiveQuery(Text: "Imprimante", PreferRecent: true);
        var live = await service.SearchRelaisLiveAsync(settings, request, null, default);
        Check(live.Total == total && live.Rows.Count == 25 && live.Rows[0].Id == "1" && live.NextCursor.Length > 0
            && calls.Any(url => url.Contains("sort=19&order=DESC")), "live assistant requests recent tickets first");
        var following = await service.SearchRelaisLiveAsync(settings, request, live.NextCursor, default);
        Check(following.Start == 25 && following.Rows.Count == 25 && following.Rows[0].Id == "26"
            && following.Rows[^1].Id == "50" && details == 0 && context.Pages.Count == 1 && anchor.Url == source,
            "live continuation reads the next 25 tickets and leaves the original browser tab intact");
        calls.Clear();
        var store = new TicketLibraryStore(Path.Combine(root, "browser.sqlite"));
        var filter = new TicketSearchIndexFilter { Text = "Imprimante", DateFrom = "2026-01-01", DateTo = "2026-12-31", Priority = 4, Technician = "Atelier", Group = "Atelier", Entity = "Atelier", Category = "Atelier" };
        var state = await store.BeginSearchIndexAsync("browser", "https://glpi-index.invalid/glpi", filter);
        var first = await service.ReadTicketSearchIndexPageAsync(settings, state, default, "ymd");
        Check(first.PageSize == 1000 && first.Rows.Count == 1000 && size == 1000, "native page-size choice capped and verified at 1000, not offered 2000");
        Check(calls.Select(Uri.UnescapeDataString).Any(call => call.Contains("[value]=all") && call.Contains("[value]=Imprimante") && call.Contains("[value]=17") && call.Contains("2027-01-01") && call.Contains("[link]=AND NOT")), "title, all statuses, native dropdowns and inclusive dates sent together to GLPI");
        Check(first.Rows[1].StatusCode == 6 && first.Rows[1].IndexHeaders.Count == 5 && first.Rows[1].Fields["Entité"] == "AgenceLune", "closed ticket and all native table columns captured");
        state = await store.AppendSearchIndexPageAsync(state.RunId, first);
        mode = "ignored"; await Reject(() => service.ReadTicketSearchIndexPageAsync(settings, state, default), "ignored native filter refuses a continuation"); mode = "";
        mode = "boundary"; await Reject(() => service.ReadTicketSearchIndexPageAsync(settings, state, default), "shifted page boundary refuses an unsafe resume"); mode = "";
        var second = await service.ReadTicketSearchIndexPageAsync(settings, state, default); state = await store.AppendSearchIndexPageAsync(state.RunId, second);
        Check(second.Start == 1000 && second.Rows[0].Ticket.Id == "1001" && second.Rows[^1].Ticket.Id == "2000", "saved boundary verified then next distinct native page resumed");
        mode = "offset"; await Reject(() => service.ReadTicketSearchIndexPageAsync(settings, state, default), "wrong native offset rejected"); mode = "";
        var last = await service.ReadTicketSearchIndexPageAsync(settings, state, default); state = await store.AppendSearchIndexPageAsync(state.RunId, last);
        Check(last.Rows.Count == 305 && await service.VerifyTicketSearchIndexAsync(settings, state, default) == 2305, "short final native page and first/last verification prove exact coverage");
        state = await store.SetSearchIndexStateAsync(state.RunId, "completed", "browser verified");
        Check(state.Complete && details == 0 && context.Pages.Count == 1 && anchor.Url == source, "complete list index opens zero ticket details and closes its temporary tabs");
        var scope = await service.ReadTicketSearchIndexScopeAsync(settings, default);
        Check(scope == state.Scope, "fresh GLPI scope matches durable title index after browser page cleanup");
        who = "Bruno"; Check(await service.ReadTicketSearchIndexScopeAsync(settings, default) != state.Scope, "fresh account change invalidates index even while original tab is stale");
        await Reject(() => service.ReadTicketSearchIndexPageAsync(settings, state, default), "another GLPI account cannot resume the previous index"); who = "Alice";
        mode = "empty"; var empty = await store.BeginSearchIndexAsync("empty-browser", state.Installation, new());
        var none = await service.ReadTicketSearchIndexPageAsync(settings, empty, default); Check(none.Total == 0 && none.Rows.Count == 0, "native zero-ticket result remains exact"); mode = "";
        mode = "oversized"; await Reject(() => service.ReadTicketSearchIndexPageAsync(settings, empty, default), "native page above bounded capacity refused"); mode = "";
        total = 180000; var large = await store.BeginSearchIndexAsync("large-browser", state.Installation, new());
        var largePage = await service.ReadTicketSearchIndexPageAsync(settings, large, default);
        Check(largePage.Total == 180000 && largePage.Rows.Count == 1000 && details == 0, "180000-ticket native total accepted with a single bounded page and no detail fan-out");
        mode = "request-stall";
        using (var cancellation = new CancellationTokenSource())
        {
            var pending = service.ReadTicketSearchIndexPageAsync(settings, large, cancellation.Token);
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancellation.Cancel();
            bool cancelled = false;
            try { await pending.WaitAsync(TimeSpan.FromSeconds(8)); } catch (OperationCanceledException) { cancelled = true; }
            finally { unblock.TrySetResult(); }
            Check(cancelled && context.Pages.Count == 1, "cancelling an unanswered native list request closes its page and releases the reader");
        }
        blocked = new(TaskCreationOptions.RunContinuationsAsynchronously); unblock = new(TaskCreationOptions.RunContinuationsAsynchronously);
        mode = "pager-stall"; size = 25; int beforePager = calls.Count;
        bool bounded = false;
        try { await service.ReadTicketSearchIndexPageAsync(settings, large, default).WaitAsync(TimeSpan.FromSeconds(12)); }
        catch (TimeoutException error) { bounded = error.Message.Contains("pagination", StringComparison.Ordinal); }
        finally { unblock.TrySetResult(); }
        Check(bounded && context.Pages.Count == 1 && calls.Skip(beforePager).Count(call => call.Contains("glpilist_limit=1000", StringComparison.Ordinal)) == 1,
            "unanswered native pager command stops at its deadline without resending or waiting indefinitely");
        mode = "";
        await UiChecks.RunAsync(browser);
    }
    private static void Check(bool success, string label) { if (!success) throw new Exception(label); Console.WriteLine("PASS " + label); }
    private static async Task Reject(Func<Task> run, string label)
    {
        try { await run(); } catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
        { Check(true, label); return; } throw new Exception("Unexpected acceptance: " + label);
    }
}
