using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

internal static class HistoryVolumeChecks
{
    internal static async Task RunAsync(string root, int total, bool brokenRange, int pageSize)
    {
        const string portal = "https://volume.example/glpi/front/ticket.php";
        const int active = 844;
        var breakAt = pageSize == 10 ? pageSize : 8000;
        var settings = new AppSettings { PortalUrl = portal, MaxRows = 8000, MaxPages = 8, ListTimeoutSeconds = 15 };
        var preferences = new LibraryPreferences { LocalFolder = Path.Combine(root, "volume"), SourceDateOrder = "ymd", SourceTimeZone = "UTC" };
        new LibraryPreferencesStore().Save(preferences);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = Environment.GetEnvironmentVariable("GLPI_TEST_CHROMIUM"), Headless = true });
        var context = await browser.NewContextAsync();
        var offsets = new HashSet<int>();
        var detailRequests = 0;
        await context.RouteAsync("**/*", async route =>
        {
            var uri = new Uri(route.Request.Url);
            if (uri.GetLeftPart(UriPartial.Path) != portal)
            {
                if (uri.AbsolutePath.EndsWith("ticket.form.php", StringComparison.Ordinal)) detailRequests++;
                await route.AbortAsync(); return;
            }
            var query = HttpUtility.ParseQueryString(uri.Query);
            var all = query["criteria[0][value]"] == "all";
            var start = int.TryParse(query["start"], out var parsed) ? parsed : 0;
            var count = all ? total : active;
            if (all) offsets.Add(start);
            var rows = new StringBuilder();
            for (var id = start + 1; id <= Math.Min(start + pageSize, count); id++)
                rows.Append($"<tr><td><a href='ticket.form.php?id={id}'>Imprimante {id}</a></td><td>{(id <= active ? "Nouveau" : "Clos")}</td><td>2026-01-10 10:11:12</td></tr>");
            var next = HttpUtility.ParseQueryString(uri.Query);
            next["start"] = (start + pageSize).ToString();
            // The incident appeared after 8,000 rows. This page deliberately has no arrow.
            var link = start != 7000 && start + pageSize < count ? $"<div class='search-pager'><a class='page-link-next' data-start='{start + pageSize}' href='?{WebUtility.HtmlEncode(next.ToString())}'>Suivant</a></div>" : "";
            var html = $$"""
                <html><body><a href='/glpi/front/logout.php'>Déconnexion</a><div class='page'><header class='navbar'>Entité A</header></div>
                <form name='searchformticket' class='search-form-container' method='get' action='ticket.php'>
                <select name='criteria[0][field]'><option value='12'>Statut</option><option value='2'>ID</option></select>
                <select name='criteria[0][searchtype]'><option value='equals'>est</option></select>
                <select name='criteria[0][value]'><option value='notold' {{(all ? "" : "selected")}}>Actifs</option><option value='all' {{(all ? "selected" : "")}}>Tous</option><option value='1'>Nouveau</option><option value='6'>Clos</option></select>
                <a class='search-reset' href='ticket.php?reset=reset'>Vider</a><button type='submit' name='search'>Rechercher</button></form>
                <form data-search-itemtype='Ticket' data-start='{{(brokenRange && start >= breakAt ? 0 : start)}}' data-count='{{count}}' data-limit='{{pageSize}}'>
                <table class='search-results'><thead><tr><th data-searchopt-id='1'>Titre</th><th data-searchopt-id='12'>Statut</th><th data-searchopt-id='19'>Dernière modification</th></tr></thead><tbody>{{rows}}</tbody></table>{{link}}</form></body></html>
                """;
            await route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = html });
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync(portal);
        var service = new BrowserService();
        service.AttachForTesting(context, portal);
        await service.FindBestPageAsync(settings, page, default);
        await using var app = new PilotApplication(new NullHost(), (name, value) =>
        {
            if (name != "operation.progress") return;
            var info = JsonSerializer.SerializeToElement(value, PilotApplication.Json);
            if (info.TryGetProperty("rows", out var rows) && rows.GetInt32() > 0 && rows.GetInt32() % 25000 == 0) Console.WriteLine(rows);
            if (info.TryGetProperty("message", out var message) && message.GetString()?.StartsWith("Mise en cache") == true) Console.WriteLine(message);
        }, settings, service);
        async Task<JsonElement> Call(string name, object args) => JsonSerializer.SerializeToElement(await app.ExecuteAsync(name, JsonSerializer.SerializeToElement(args)), PilotApplication.Json);
        if (brokenRange)
        {
            var result = await Call("library.capture", new { mode = "incremental", confirmedGlobal = true });
            if (result.GetProperty("isSuccessful").GetBoolean() || detailRequests != 0 || !offsets.Contains(breakAt))
                throw new Exception("Le collecteur maître a accepté un inventaire tronqué.");
            Console.WriteLine($"PASS Inventaire de {total} par pages de {pageSize}. Plage incohérente à {breakAt}. Collecte maître interrompue, zéro fiche ouverte.");
            return;
        }
        var watch = Stopwatch.StartNew();
        await Call("collect.run", new { fullHistory = true });
        var elapsed = watch.Elapsed;
        if (app.Result?.Rows.Count != total || app.Result.Quality?.ReceptionComplete != true || !app.Result.Complete || offsets.Count != (total + pageSize - 1) / pageSize) throw new Exception("Inventaire incomplet.");
        foreach (var (scope, expected) in new[] { ("all", total), ("active", active), ("completed", total - active), ("unknown", 0) })
        {
            var found = await Call("records.list", new { statusScope = scope, limit = 1 });
            if (found.GetProperty("total").GetInt32() != expected) throw new Exception($"Périmètre {scope} incorrect.");
        }
        var target = await Call("records.list", new { search = $"Imprimante {total}", statusScope = "completed", limit = 1 });
        if (target.GetProperty("total").GetInt32() != 1) throw new Exception("Dernier ticket clos absent de la recherche.");
        var state = await Call("cache.state", new {});
        if (!state.GetProperty("available").GetBoolean() || state.GetProperty("rows").GetInt32() != total) throw new Exception("Cache hors connexion incomplet.");
        await Call("cache.restore", new {});
        var restored = await Call("records.list", new { search = $"Imprimante {total}", limit = 1 });
        if (restored.GetProperty("total").GetInt32() != 1) throw new Exception("Dernier ticket absent du cache restauré.");
        var rowsInLibrary = await Call("library.search", new { text = total.ToString(), limit = 1 });
        if (rowsInLibrary.GetProperty("rows")[0].GetProperty("ticket").GetProperty("id").GetString() != total.ToString()) throw new Exception("Dernier ticket absent de la bibliothèque.");
        Console.WriteLine($"PASS {total} références / {offsets.Count} pages ; {active} actifs, {total - active} clos ; cache restauré, dernier ticket retrouvé. Actualisation {elapsed.TotalSeconds:F1} s.");
    }
}
