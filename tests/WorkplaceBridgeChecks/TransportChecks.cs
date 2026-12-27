using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    private static async Task CheckBrowserBindingAsync(IBrowser browser)
    {
        const string root = "https://session.invalid/glpi";
        const string list = root + "/front/ticket.php";
        const string table = "<table><tr><td>42</td></tr></table>";
        var settings = new AppSettings { PortalUrl = list };
        await using var first = await browser.NewContextAsync();
        await using var second = await browser.NewContextAsync();
        foreach (var context in new[] { first, second })
            await context.RouteAsync("**/*", route => route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Body = table }));
        var service = new BrowserService();
        int passed = 0;
        void Require(bool ok, string description)
        {
            if (!ok) throw new InvalidDataException(description);
            passed++;
        }
        Require(service.ContextOperation(settings) == "open", "Fresh profile");
        service.AttachForTesting(first, list);
        Require(service.ContextOperation(settings) == "reuse", "Same profile");
        Require(service.ContextOperation(new AppSettings { PortalUrl = list.Replace("/glpi/", "/other/") }) == "replace", "Other installation");
        Require(service.ContextOperation(new AppSettings { PortalUrl = list, BrowserChannel = "chrome" }) == "replace", "Other browser");
        var page = await first.NewPageAsync();
        await page.GotoAsync(list);
        Require((await service.SessionAsync(page, settings)).TableAvailable, "Trusted table");
        await page.SetContentAsync("<form id=login>SSO</form>" + table);
        Require(!(await service.SessionAsync(page, settings)).TableAvailable, "Login over stale table");
        await page.SetContentAsync("<input type=password>" + table);
        Require(!(await service.SessionAsync(page, settings)).TableAvailable, "Password over stale table");
        await page.GotoAsync("https://identity.invalid/login");
        Require(!(await service.SessionAsync(page, settings)).TableAvailable, "External SSO");
        await page.GotoAsync(root + SupportPage);
        var other = await first.NewPageAsync();
        foreach (var navigation in new[] { "/front/logout.php", "/front/central.php?newprofile=2", "/front/central.php?active_entity=2", "/login.php" })
        {
            service._supportSession = new(page, page, root, "synthetic");
            Require(service.RequireRelaisSupportIdentity(settings) == "synthetic", "Live support proof");
            await other.GotoAsync(root + navigation);
            Require(!service.HasRelaisSupportSession(settings), "Cross-tab session invalidation");
        }
        service._supportSession = new(page, page, root, "synthetic");
        await page.ReloadAsync();
        Require(!service.HasRelaisSupportSession(settings), "Reopening the same URL must require a fresh proof");
        service.AttachForTesting(second, list);
        var waiter = service._downloadWaiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await first.CloseAsync();
        Require(!waiter.Task.IsCompleted && service.HasMatchingBrowserContext(settings), "Old close affected new profile");
        await second.CloseAsync();
        Require(waiter.Task.IsFaulted && !service.IsOpen, "Current close must fail pending export");
        _ = waiter.Task.Exception;
        // The legacy endpoint can start SSO yet return 404 after sign-in.
        await using var portal = await browser.NewContextAsync();
        int visits = 0;
        const string menu = "<div class='user-menu'><div class='dropdown-header'>Test</div><a href='/glpi/front/logout.php'>Quitter</a></div>";
        await portal.RouteAsync("**/*", async r =>
        {
            if (r.Request.Method != "GET") { await r.AbortAsync(); return; }
            if (r.Request.Url == root + SupportPage)
            {
                // A real 302 bypasses Playwright's handler on the second hop.
                if (++visits == 1) await r.FulfillAsync(new() { ContentType = "text/html",
                    Body = "<script>location.replace('/glpi/front/central.php')</script>" });
                else await r.FulfillAsync(new() { Status = 404, ContentType = "text/html", Body = "Absent" });
            }
            else if (r.Request.Url == root + "/front/central.php" || r.Request.Url == root + SupportHome)
                await r.FulfillAsync(new() { ContentType = "text/html", Body = menu });
            else await r.AbortAsync();
        });
        await using var connected = new BrowserService(_ => Task.FromResult(portal));
        settings.TimeoutSeconds = 6;
        await connected.ConnectRelaisSupportAsync(settings, default);
        Require(visits == 2 && connected.HasRelaisSupportSession(settings) && portal.Pages.Any(p => p.Url == root + SupportHome), "Helpdesk after SSO");
        await connected.ForgetRelaisSupportSessionAsync();
        Require(!connected.HasRelaisSupportSession(settings), "Forgotten support proof");
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await portal.RouteAsync(root + SupportPage, async r =>
        {
            arrived.TrySetResult();
            await resume.Task;
            await r.FulfillAsync(new() { ContentType = "text/html", Body = menu });
        });
        var attempt = connected.ConnectRelaisSupportAsync(settings, default);
        try
        {
            await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await connected.ForgetRelaisSupportSessionAsync();
        }
        finally { resume.TrySetResult(); }
        bool stale = false;
        try { await attempt; }
        catch (InvalidOperationException error) when (error.Message == ChangedSession) { stale = true; }
        Require(stale && !connected.HasRelaisSupportSession(settings), "Forgotten connection cannot publish a proof");
        Console.WriteLine($"PASS browser session {passed} checks");
    }

    // All requests are fulfilled or aborted by the test context, without a listener.
    internal static async Task CheckTransportAsync(IBrowser browser)
    {
        const string root = "https://transport.invalid/glpi";
        const string form = root + "/front/ticket.form.php";
        await using var context = await browser.NewContextAsync();
        int posts = 0, status = 200;
        await context.RouteAsync("**/*", async r =>
        {
            if (r.Request.Method == "POST") Interlocked.Increment(ref posts);
            if (status == 0) await r.AbortAsync("connectionrefused");
            else await r.FulfillAsync(new() { Status = status, ContentType = "text/html", Body = "<p>GLPI</p>" });
        });
        var page = await context.NewPageAsync();
        var service = new BrowserService();
        var settings = new AppSettings { PortalUrl = form };
        int passed = 0;
        void Require(bool ok, string description)
        {
            if (!ok) throw new InvalidDataException(description);
            passed++;
        }
        // Chromium reports the failed request before committing its error page.
        // Observe that navigation before testing recovery in the same tab.
        var errorPage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnNavigation(object? sender, IFrame frame)
        {
            if (frame == page.MainFrame) errorPage.TrySetResult();
        }
        foreach (var code in new[] { 200, 401, 403, 404, 429, 500, 502, 503, 504, 0 })
        {
            status = code;
            if (code == 0) page.FrameNavigated += OnNavigation;
            string result;
            try { await service.LiveGotoAsync(page, form, settings, default); result = "ok"; }
            catch (GlpiSilentException) { result = "silent"; }
            catch (InvalidOperationException) { result = "error"; }
            Require(result == (code switch { 200 => "ok", 0 or 502 or 503 or 504 => "silent", _ => "error" })
                && service.Reach(settings)?.State == (code == 0 || code >= 500 ? GlpiReach.Silent : GlpiReach.Answered), "HTTP " + code);
        }
        await errorPage.Task.WaitAsync(TimeSpan.FromSeconds(10));
        page.FrameNavigated -= OnNavigation;
        status = 200;
        await service.LiveGotoAsync(page, form, settings, default);
        Require(service.Reach(settings)?.State == GlpiReach.Answered, "Network recovery");
        Require(GlpiTransport.Begin("document", 0) == new GlpiTransport.Plan(10000, 3), "Download plan");
        Require(GlpiTransport.Download(302, 1, true, true, null) == "redirect", "Redirect");
        Require(GlpiTransport.Download(302, 0, true, false, 1) == "stop", "Last hop");
        Require(GlpiTransport.Download(302, 1, false, false, 1) == "stop", "Missing Location");
        Require(GlpiTransport.Download(200, 3, false, true, null) == "html", "Login instead of attachment");
        Require(GlpiTransport.Download(403, 3, false, false, 1) == "refused", "Forbidden document");
        Require(GlpiTransport.Download(200, 3, false, false, 52428800) == "body", "Exact size");
        Require(GlpiTransport.Download(200, 3, false, false, 52428801) == "oversize", "Oversize");
        Console.WriteLine($"PASS HTTP {passed} checks");
        await CheckBrowserBindingAsync(browser);
        // A pre-existing success notice or the preview itself cannot be a receipt.
        const string front = root + "/front/";
        const string old = form + "?id=6";
        await page.SetContentAsync("<div class='alert-success'><a href='?id=6'>Old</a></div>");
        await page.EvaluateAsync("() => document.documentElement.dataset.glpiPilotPreview='test'");
        var receipt = ReadCreationNoticeAsync(page, front, "test", [old], 3, default);
        await page.ReloadAsync();
        await page.SetContentAsync("<div class='alert-success'><a href='?id=6'>Old</a></div>");
        // The confirmation page can spend a full detail interval in transit
        // before its JavaScript redirect reaches the same URL on Windows.
        await Task.Delay(3300);
        Require(!receipt.IsCompleted, "Old receipt or timeout before the second document");
        await page.EvaluateAsync("() => document.querySelector('a').href='?id=7'");
        Require((await receipt)?.Id == "7" && posts == 0, "Delayed receipt");
        await page.SetContentAsync("<div class='alert-success'><a href='?id=7'>First</a><a href='?id=8'>Second</a></div>");
        Require(await ReadCreationNoticeAsync(page, front, "test", [], 3, default) == null, "Ambiguous receipt");
        Console.WriteLine("PASS delayed, existing and ambiguous notices without submission");
#if GLPI_PILOT_RUST
        var gate = new WriteGate(page.MainFrame, root, create: false);
        await page.RouteAsync("**/*", gate.Handle);
        Task<int> Post(params string[] targets) => page.EvaluateAsync<int>("""
            async urls => (await Promise.all(urls.map(url => fetch(url,{method:"POST"}).then(r=>r.ok,()=>false)))).filter(Boolean).length
            """,targets);
        Require(await Post(form) == 0, "Early submission");
        gate.Arm(true, DateTimeOffset.UtcNow.AddMinutes(1), true, form, true, true, true, default);
        Require(await Post(form + "?id=9", root + "/front/other.php") == 0, "Different destination");
        Require(await Post(form, form) == 1 && await Post(form) == 0 && posts == 1 && gate.Consumed, "Duplicate POST");
        await page.UnrouteAsync("**/*", gate.Handle);
        using var cancel = new CancellationTokenSource();
        var cancelled = new WriteGate(page.MainFrame, root, create: false);
        await page.RouteAsync("**/*", cancelled.Handle);
        cancelled.Arm(true, DateTimeOffset.UtcNow.AddMinutes(1), true, form, true, true, true, cancel.Token);
        cancel.Cancel();
        Require(await Post(form) == 0 && posts == 1, "Cancellation");
        Console.WriteLine("PASS single POST, destination, unarmed form and cancellation");
#endif
    }
}
