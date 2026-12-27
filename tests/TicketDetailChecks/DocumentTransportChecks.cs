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
            long? size = null, bool success = false, bool cancel = false)
        {
            using var cancellation = new CancellationTokenSource();
            int sent = 0, bodies = 0, disposed = 0;
            var api = DocumentDouble.For<IAPIRequestContext>((method, args) =>
            {
                if (method.Name != "GetAsync" || args[0] is not string url || !url.StartsWith(source, StringComparison.Ordinal)
                    || args[1] is not APIRequestContextOptions { MaxRedirects: 0, Timeout: 10000 } || ++sent > calls)
                    throw new Exception("Unexpected request " + name);
                int code = success && sent > 1 ? 200 : status;
                var headers = new Dictionary<string, string>();
                if (location != null) headers["location"] = location;
                if (html) headers["content-type"] = "Text/HTML;charset=utf-8";
                if (size.HasValue) headers["content-length"] = size.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Task.FromResult(DocumentDouble.For<IAPIResponse>((op, _) =>
                {
                    if (op.Name == "DisposeAsync")
                    {
                        disposed++;
                        if (op.ReturnType == typeof(ValueTask)) return ValueTask.CompletedTask;
                        return Task.CompletedTask;
                    }
                    if (op.Name == "BodyAsync")
                    {
                        bodies++;
                        if (cancel) cancellation.Cancel();
                        return Task.FromResult(new byte[] { 1, 2, 3 });
                    }
                    return op.Name switch
                    {
                        "get_Status" => code, "get_Ok" => code == 200, "get_Headers" => headers,
                        _ => throw new Exception(op.Name)
                    };
                }));
            });
            var context = DocumentDouble.For<IBrowserContext>((method, _) => method.Name switch
            {
                "get_APIRequest" => api, "get_Pages" => Array.Empty<IPage>(),
                "SetDefaultTimeout" or "SetDefaultNavigationTimeout" or "add_Close" or "add_Page" => null,
                _ => throw new Exception(method.Name)
            });
            var service = new BrowserService();
            service.AttachForTesting(context, settings.PortalUrl);
            File.WriteAllBytes(file, [9]);
            bool completed = false;
            try
            {
                await service.DownloadTicketDocumentAsync(ticket, item, settings, file, cancellation.Token);
                completed = true;
            }
            catch (Exception ex) when (!success && !cancel && ex is InvalidDataException or InvalidOperationException) { }
            catch (OperationCanceledException) when (cancel && cancellation.IsCancellationRequested) { }
            if (completed != success || sent != calls || disposed != sent || bodies != (success || cancel ? 1 : 0)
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
            Console.WriteLine($"{count}/11 document transfers passed.");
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
