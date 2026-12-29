using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    internal static async Task CheckKnowledgeStreamsAsync(IBrowser browser)
    {
        const string root = "https://knowledge.invalid/glpi";
        const string front = root + "/front/";
        const string shelf = front + "knowbaseitem.php";
        const string query = "Écran + USB & câble";
        const string initial = "Recherche précédente";
        const string account = "<div class='user-menu'><div class='dropdown-header'>Test</div><a href='/glpi/front/logout.php'>Quitter</a></div>";
        const string inert = "<script>fetch('https://outside.invalid')</script><img src='https://outside.invalid/image'><iframe src='https://outside.invalid'></iframe>";
        var settings = new AppSettings { PortalUrl = front + "ticket.php", ListTimeoutSeconds = 25 };
        await using var context = await browser.NewContextAsync();
        await context.AddCookiesAsync([new Cookie { Name = "fixture", Value = "yes", Url = root + "/", HttpOnly = true, Secure = true }]);
        var portal = await context.NewPageAsync();
        var service = new BrowserService();
        service.AttachForTesting(context, settings.PortalUrl);
        string current = initial, mode = "";
        int denied = 0, requests = 0, views = 0, checkedCount = 0;
        bool faq = false;
        void Require(bool ok, string step)
        {
            if (!ok) throw new InvalidDataException("Knowledge " + step);
            checkedCount++;
        }
        await context.RouteAsync("**/*", async r =>
        {
            string url = r.Request.Url;
            var uri = new Uri(url);
            async Task Reply(string body) => await r.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = body });
            if (r.Request.Method == "GET" && url.StartsWith(root + "/", StringComparison.Ordinal)
                && await r.Request.HeaderValueAsync("cookie") == "fixture=yes")
            {
                if (url == shelf && mode is "root" or "unrelated")
                {
                    var destination = front + (mode == "root" ? "knowbaseitem.form.php?id=17" : "ticket.form.php?id=17");
                    // Model the landing URL without making a real request to the synthetic origin.
                    await Reply(account + $"<script>history.replaceState(null, '', '{destination}')</script>");
                    return;
                }
                if (url == shelf || url == root + SupportHelp || url == root + SupportHome)
                {
                    await Reply(account);
                    return;
                }
                if (uri.GetLeftPart(UriPartial.Path) == root + "/ajax/common.tabs.php")
                {
                    Interlocked.Increment(ref requests);
                    var args = TicketReferenceResolver.ParseQuery(uri).ToDictionary(p => p.Key, p => p.Value);
                    bool article = args.TryGetValue("id", out var id);
                    string target = "/glpi" + (faq ? SupportHelp : article ? "/front/knowbaseitem.form.php" : "/front/knowbaseitem.php");
                    if (args.GetValueOrDefault("_target") == target &&
                        args.GetValueOrDefault("_glpi_tab") == (article ? "KnowbaseItem$1" : "Knowbase$1"))
                    {
                        if (article)
                        {
                            Interlocked.Increment(ref views);
                            await Reply($"<h2 data-glpi-kb-subject>Notice {id}</h2><div id='kbanswer'><p>Débrancher le câble.</p>{inert}</div>");
                            return;
                        }
                        if (mode == "oversize") { await Reply(new string('x', 2097153)); return; }
                        if (mode == "redirect")
                        {
                            await r.FulfillAsync(new() { Status = 302, Headers = new Dictionary<string, string> { ["Location"] = "https://outside.invalid" }, Body = "" });
                            return;
                        }
                        if (args.TryGetValue("contains", out var search)) current = search;
                        string links = string.Concat(Enumerable.Range(1, 4).Select(n =>
                            $"<div class='kb'><a href='{(faq ? root + SupportHelp : front + "knowbaseitem.form.php")}?id={n}'>Article {n}</a>{(n != 2 ? "<i class='faq'></i>" : "")}</div>"));
                        await Reply("<form><input name='contains' value='" + System.Net.WebUtility.HtmlEncode(current) + "'></form>" + links + inert);
                        return;
                    }
                }
            }
            Interlocked.Increment(ref denied);
            await r.AbortAsync();
        });

        async Task<IReadOnlyList<GlpiArticle>> Search(bool concurrent)
        {
            var found = await service.SearchKnowledgeBaseAsync(settings, query, (rows, _) =>
            {
                if (current != query) throw new InvalidDataException("Query round-trip");
                if (concurrent) current = "Saisie concurrente";
                return Task.FromResult(rows);
            }, default);
            await service.KnowledgeLeft;
            return found;
        }

        var rows = await Search(false);
        Require(rows.Count == 2 && views == 2 && rows.All(x => x.Text == "Débrancher le câble."), "bounded inert articles");
        Require(current == initial && context.Pages.Count == 1, "restored previous search");
        await service.CheckArticlesAsync(settings, [(rows[0].Url, initial), (rows[1].Url, query)], (_, _) => { }, default);
        await service.KnowledgeLeft;
        Require(current == initial && views == 2, "batch starting with previous search");
        await service.CheckArticlesAsync(settings, [(rows[0].Url, "Autre"), (rows[1].Url, query)],
            (url, _) => { if (url == rows[1].Url) current = "Autre"; }, default);
        await service.KnowledgeLeft;
        Require(current == "Autre" && views == 2, "concurrent edit matching earlier search in batch");
        await Search(true);
        Require(current == "Saisie concurrente", "concurrent edit");
        mode = "root";
        var prior = current;
        var redirected = await Search(false);
        Require(redirected.Count == 2 && current == prior, "GLPI 12 root article and restoration");
        mode = "unrelated";
        int readBefore = requests;
        bool refused = false;
        try { await Search(false); }
        catch (InvalidOperationException error) when (error.Message == ChangedSession) { refused = true; }
        Require(refused && requests == readBefore && current == prior, "unrelated redirect refused before reading");
        mode = "";
        faq = true;
        await portal.GotoAsync(root + SupportHome);
        service._supportSession = new(portal, portal, root, await RelaisSupportIdentityAsync(portal, root, default));
        Require((await service.SearchPublicFaqAsync(settings, query, default)).Count == 0, "FAQ not offered by profile");
        await portal.EvaluateAsync("() => document.body.insertAdjacentHTML('beforeend', \"<nav><a href='/glpi/front/helpdesk.faq.php'>FAQ</a></nav>\")");
        var hits = await service.SearchPublicFaqAsync(settings, query, default);
        await service.KnowledgeLeft;
        Require(hits.Count > 0 && hits.All(x => !x.Url.EndsWith("id=2", StringComparison.Ordinal)), "published FAQ only");
        faq = false;
#if GLPI_PILOT_RUST
        foreach (var scenario in new[] { "oversize", "redirect" })
        {
            int before = requests;
            mode = scenario;
            bool failed = false;
            try { await Search(false); }
            catch (InvalidDataException) { failed = true; }
            Require(failed && requests == before + 1, scenario);
        }
#endif
        Require(denied == 0 && context.Pages.Count == 1 && !portal.IsClosed, "no external requests or leaked pages");
        Console.WriteLine($"PASS knowledge {checkedCount} checks");
    }
}
