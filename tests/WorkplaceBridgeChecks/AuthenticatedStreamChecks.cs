#if GLPI_PILOT_RUST
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    private sealed class CancelAfterBlock(CancellationTokenSource stop) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            base.Write(buffer, offset, count);
            stop.Cancel();
        }
    }

    internal static async Task CheckAuthenticatedStreamsAsync(IBrowser browser)
    {
        await CheckKnowledgeStreamsAsync(browser);
        const string root = "https://stream.invalid/glpi";
        const string front = root + "/front/";
        const string resource = front + "document.send.php?docid=8&tickets_id=3";
        var settings = new AppSettings { PortalUrl = front + "ticket.php", DownloadTimeoutSeconds = 12 };
        var ticket = new TicketReference("3", front + "ticket.form.php?id=3");
        var doc = new TicketObservedItem { Kind = "document", Identity = "8", Url = resource };
        var binary = new byte[185001];
        new Random(7).NextBytes(binary);
        var folder = Directory.CreateTempSubdirectory("GLPI-Pilot-Checks-Stream-");
        var file = Path.Combine(folder.FullName, "test.bin");
        try
        {
            await using var context = await browser.NewContextAsync();
            await context.AddCookiesAsync([new Cookie { Name = "fixture", Value = "yes", Url = root + "/", HttpOnly = true, Secure = true }]);
            var anchor = await context.NewPageAsync();
            var service = new BrowserService();
            service.AttachForTesting(context, settings.PortalUrl);
            int hops = 0, hits = 0, invalid = 0, passed = 0;
            string mode = "";
            using var cancel = new CancellationTokenSource();
            await context.RouteAsync("**/*", async r =>
            {
                if (r.Request.Method != "GET" || r.Request.Url != resource || await r.Request.HeaderValueAsync("cookie") != "fixture=yes")
                {
                    Interlocked.Increment(ref invalid);
                    await r.AbortAsync();
                    return;
                }
                int n = Interlocked.Increment(ref hits);
                if (n <= hops)
                {
                    var location = mode switch
                    {
                        "login" => "/glpi/front/login.php",
                        "other" => "https://other.invalid/file",
                        "binding" => "document.send.php?docid=8",
                        "wrong" => "document.send.php?docid=9&tickets_id=3",
                        _ => "document.send.php?docid=8&tickets_id=3"
                    };
                    await r.FulfillAsync(new() { Status = 302, Headers = new Dictionary<string, string> { ["Location"] = location }, Body = "" });
                    return;
                }
                if (mode == "stale") service.InvalidateSession(context);
                if (mode == "cancel") cancel.Cancel();
                try
                {
                    await r.FulfillAsync(new() {
                        Status = mode switch { "unauthorized" => 401, "partial" => 206, _ => 200 },
                        ContentType = mode == "html" ? "Text/HTML; charset=utf-8" : "application/octet-stream",
                        Headers = new Dictionary<string,string> { ["Content-Disposition"] = "attachment" },
                        BodyBytes = binary
                    });
                }
                catch (PlaywrightException) when (mode == "cancel") { }
            });
            async Task Check(string scenario, bool success, int redirects, int expected)
            {
                mode = scenario;
                hops = redirects;
                hits = 0;
                File.WriteAllBytes(file, [9]);
                long revision = service._sessionRevision;
                bool done = false;
                try
                {
                    await service.DownloadTicketDocumentAsync(ticket, doc, settings, file, scenario == "cancel" ? cancel.Token : default);
                    done = true;
                }
                catch (Exception ex) when (!success && ex is InvalidDataException or InvalidOperationException) { }
                catch (OperationCanceledException) when (scenario == "cancel" && cancel.IsCancellationRequested) { }
                if (success != done || hits != expected || invalid != 0 || context.Pages.Count != 1 || anchor.IsClosed
                    || folder.EnumerateFiles().Count() != 1 || !File.ReadAllBytes(file).SequenceEqual(success ? binary : new byte[] {9})
                    || (scenario is "unauthorized" or "html" or "login") && service._sessionRevision == revision)
                    throw new Exception($"Stream contract {scenario} hits={hits} escaped={invalid} pages={context.Pages.Count}");
                Console.WriteLine($"PASS authenticated stream {scenario}");
                passed++;
            }
            await Check("binary", true, 0, 1);
            await Check("relative", true, 3, 4);
            await Check("loop", false, 4, 4);
            foreach (var name in new[] { "other", "binding", "wrong", "login" }) await Check(name, false, 1, 1);
            foreach (var name in new[] { "unauthorized", "partial", "html", "stale", "cancel" }) await Check(name, false, 0, 1);
            mode = "mid-read";
            hits = 0;
            using var interrupted = new CancellationTokenSource();
            using var partial = new CancelAfterBlock(interrupted);
            try
            {
                await service.ReadAuthenticatedAsync(context, new Uri(resource), (_, _) => throw new InvalidDataException(),
                    partial, () => !anchor.IsClosed, interrupted.Token);
                throw new Exception("Mid-stream cancellation ignored");
            }
            catch (OperationCanceledException) when (interrupted.IsCancellationRequested) { }
            if (partial.Length is <= 0 or > 65536 || hits != 1 || context.Pages.Count != 1 || anchor.IsClosed)
                throw new Exception("Mid-stream cancellation leaked a target or read another block");
            Console.WriteLine("PASS authenticated stream mid-read");
            passed++;
            await Check("after-cancel", true, 0, 1);
            Console.WriteLine($"PASS Chromium {passed} document streams");
        }
        finally { folder.Delete(true); }
    }
}
#endif
