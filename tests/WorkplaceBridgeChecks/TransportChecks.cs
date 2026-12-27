using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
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
        foreach (var code in new[] { 200, 401, 403, 404, 429, 500, 502, 503, 504, 0 })
        {
            status = code;
            string result;
            try { await service.LiveGotoAsync(page, form, settings, default); result = "ok"; }
            catch (GlpiSilentException) { result = "silent"; }
            catch (InvalidOperationException) { result = "error"; }
            Require(result == (code switch { 200 => "ok", 0 or 502 or 503 or 504 => "silent", _ => "error" })
                && service.Reach(settings)?.State == (code == 0 || code >= 500 ? GlpiReach.Silent : GlpiReach.Answered), "HTTP " + code);
        }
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
