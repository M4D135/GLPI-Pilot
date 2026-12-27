using System.Reflection;
using GlpiPilot.Core;
using Microsoft.Playwright;

// Script the Playwright API boundary only. The production download loop,
// link validation, temporary file, move and cleanup run unmodified.
internal static class DocumentTransportChecks
{
    internal static async Task<int> RunAsync()
    {
        const string front = "https://download.invalid/glpi/front/";
        const string source = front + "document.send.php?docid=7&tickets_id=42";
        var ticket = new TicketReference("42", front + "ticket.form.php?id=42");
        var item = new TicketObservedItem { Kind = "document", Identity = "7", Url = source };
        var settings = new AppSettings { PortalUrl = front + "ticket.php", DownloadTimeoutSeconds = 1 };
        var folder = Directory.CreateTempSubdirectory("GLPI-Pilot-Checks-Document-");
        var file = Path.Combine(folder.FullName, "document.bin");
        int count = 0;
        async Task Case(string name, int status, int calls, string? location = null, bool html = false,
            long? size = null, bool success = false, bool cancel = false, string change = "")
        {
            using var cancellation = new CancellationTokenSource();
            int sent = 0, bodies = 0, disposed = 0;
            var service = new BrowserService();
            var pending = new TaskCompletionSource<IAPIResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            IAPIResponse? late = null;
            bool delayed = change is "late" or "lateError";
            IBrowserContext Context(IAPIRequestContext? requests) => DocumentDouble.For<IBrowserContext>((method, _) => method.Name switch
            {
                "get_APIRequest" when requests != null => requests,
                "get_Browser" => null, "get_Pages" => Array.Empty<IPage>(),
                "SetDefaultTimeout" or "SetDefaultNavigationTimeout" or "add_Close" or "add_Page" => null,
                _ => throw new Exception("Unexpected context call " + method.Name)
            });
            void Replace(string point)
            {
                if (change == point) service.AttachForTesting(Context(null), settings.PortalUrl);
            }
            var api = DocumentDouble.For<IAPIRequestContext>((method, args) =>
            {
                if (method.Name != "GetAsync" || args[0] is not string url || !url.StartsWith(source, StringComparison.Ordinal)
                    || args[1] is not APIRequestContextOptions { MaxRedirects: 0, Timeout: 10000 } || ++sent > calls)
                    throw new Exception("Unexpected request " + name);
                int code = success && sent == calls ? 200 : status;
                var headers = new Dictionary<string, string>();
                if (location != null) headers["Location"] = location;
                if (change == "badLength") headers["Content-Length"] = "-1";
                if (html) headers["Content-Type"] = "Text/HTML;charset=utf-8";
                if (size.HasValue) headers["content-length"] = size.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var result = DocumentDouble.For<IAPIResponse>((op, _) =>
                {
                    if (op.Name == "DisposeAsync")
                    {
                        disposed++;
                        Replace("dispose");
                        released.TrySetResult();
                        if (op.ReturnType == typeof(ValueTask)) return ValueTask.CompletedTask;
                        return Task.CompletedTask;
                    }
                    if (op.Name == "BodyAsync")
                    {
                        bodies++;
                        Replace("body");
                        if (cancel) cancellation.Cancel();
                        return Task.FromResult(new byte[] { 1, 2, 3 });
                    }
                    return op.Name switch
                    {
                        "get_Status" => code, "get_Ok" => code == 200, "get_Headers" => headers,
                        _ => throw new Exception(op.Name)
                    };
                });
                Replace("redirect");
                if (!delayed || sent != 1) return Task.FromResult(result);
                late = result;
                cancellation.Cancel();
                return pending.Task;
            });
            service.AttachForTesting(Context(api), change == "installation" ? settings.PortalUrl.Replace("/glpi/", "/other/") : settings.PortalUrl,
                change == "channel" ? "chrome" : settings.BrowserChannel);
            File.WriteAllBytes(file, [9]);
            bool completed = false;
            try
            {
                await service.DownloadTicketDocumentAsync(ticket, item, settings, file, cancellation.Token);
                completed = true;
            }
            catch (Exception ex) when (!success && !cancel && ex is InvalidDataException or InvalidOperationException) { }
            catch (OperationCanceledException) when (cancel && cancellation.IsCancellationRequested) { }
            if (delayed)
            {
                if (completed || sent != 1 || !File.ReadAllBytes(file).SequenceEqual(new byte[] { 9 }))
                    throw new Exception("Premature publication after cancellation");
                using var waiting = new CancellationTokenSource();
                var abandoned = service.DownloadTicketDocumentAsync(ticket, item, settings, file, waiting.Token);
                if (sent != 1 || abandoned.IsCompleted) throw new Exception("Overlapping GET after cancellation");
                waiting.Cancel();
                try { await abandoned; throw new Exception("Waiting download ignored cancellation"); }
                catch (OperationCanceledException) when (waiting.IsCancellationRequested) { }
                var next = service.DownloadTicketDocumentAsync(ticket, item, settings, file, default);
                if (sent != 1 || next.IsCompleted) throw new Exception("Overlapping GET before drain");
                if (change == "lateError") pending.SetException(new IOException("Driver closed"));
                else pending.SetResult(late!);
                await next.WaitAsync(TimeSpan.FromSeconds(3));
                await released.Task.WaitAsync(TimeSpan.FromSeconds(3));
                completed = success = true;
            }
            bool bodyRead = success || cancel || change is "body" or "dispose" or "short";
            if (completed != success || sent != calls || disposed != sent - (change == "lateError" ? 1 : 0) || bodies != (bodyRead ? 1 : 0)
                || !File.ReadAllBytes(file).SequenceEqual(success ? new byte[] { 1, 2, 3 } : new byte[] { 9 })
                || folder.EnumerateFiles().Count() != 1) throw new Exception("Download contract " + name);
            count++;
            Console.WriteLine("PASS document " + name);
        }
        try
        {
            await Case("direct", 200, 1, success: true);
            await Case("same ticket", 307, 2, source, success: true);
            await Case("loop", 308, 4, source);
            await Case("no Location", 302, 1);
            await Case("foreign origin", 303, 1, "https://foreign.invalid/glpi/front/document.send.php?docid=7");
            await Case("different ticket", 302, 1, source.Replace("=42", "=43"));
            await Case("wrong document", 302, 1, source.Replace("=7", "=8"));
            await Case("session expired", 200, 1, html: true);
            await Case("denied", 403, 1);
            await Case("oversize", 200, 1, size: 52428801);
            await Case("cancel", 200, 1, cancel: true);
            await Case("other installation", 200, 0, change: "installation");
            await Case("other channel", 200, 0, change: "channel");
            await Case("replacement on redirect", 302, 1, source, change: "redirect");
            await Case("replacement reading body", 200, 1, change: "body");
            await Case("replacement before publish", 200, 1, change: "dispose");
            await Case("late response released", 200, 2, cancel: true, change: "late");
            await Case("late error releases next request", 200, 2, cancel: true, change: "lateError");
            await Case("three relative redirects", 302, 4, "document.send.php?docid=7&tickets_id=42", success: true);
            await Case("truncated", 200, 1, size: 4, change: "short");
            await Case("negative length", 200, 1, change: "badLength");
            await Case("partial content", 206, 1);
            await Case("login redirect", 302, 1, front + "login.php");
            await Case("ticket binding removed", 302, 1, source.Split('&')[0]);
            await Case("ambiguous location", 302, 1, source + "&docid=7");
            Console.WriteLine($"{count}/25 document transfers passed.");
            return 0;
        }
        finally { folder.Delete(true); }
    }
}

public class DocumentDouble : DispatchProxy
{
    private Func<MethodInfo, object?[], object?> _handle = null!;
    internal static T For<T>(Func<MethodInfo, object?[], object?> handle) where T : class
    {
        var proxy = Create<T, DocumentDouble>();
        ((DocumentDouble)(object)proxy)._handle = handle;
        return proxy;
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args) => _handle(method!, args ?? []);
}
