using System.Collections.Concurrent;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

internal static partial class Program
{
    private sealed partial class LocalProfileWebView : IAsyncDisposable
    {
        private readonly object _gate = new();
        private Task _delivery = Task.CompletedTask;
        private WebBridge _bridge = null!;
        private IBrowserContext _context = null!;
        public IPage Page { get; private set; } = null!;
        public PilotApplication App { get; private set; } = null!;
        public ConcurrentQueue<string> Errors { get; } = new();
        public ConcurrentQueue<string> Operations { get; } = new();
        public int ExternalRequests;
        public static async Task<LocalProfileWebView> CreateAsync(IBrowser browser, AppSettings? settings = null, string? source = null, string? initialScript = null)
        {
            var ui = new LocalProfileWebView();
            settings?.Save();
            ui._context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 1440, Height = 1000 }, Locale = "fr-FR", ReducedMotion = ReducedMotion.Reduce });
            ui.Page = await ui._context.NewPageAsync(); ui.Page.SetDefaultTimeout(15000); ui.Page.PageError += (_, error) => ui.Errors.Enqueue(error);
            var web = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../web"));
            await ui._context.RouteAsync("**/*", async route =>
            {
                var uri = new Uri(route.Request.Url);
                if (uri.Host != "glpi-pilot.local") { Interlocked.Increment(ref ui.ExternalRequests); await route.AbortAsync(); return; }
                var relative = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/'); if (relative.Length == 0) relative = "index.html";
                var path = Path.GetFullPath(Path.Combine(web, relative));
                if (!path.StartsWith(web + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(path)) { await route.FulfillAsync(new() { Status = 404 }); return; }
                var mime = Path.GetExtension(path) switch { ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css", ".svg" => "image/svg+xml", _ => "application/octet-stream" };
                await route.FulfillAsync(new() { ContentType = mime, BodyBytes = await File.ReadAllBytesAsync(path) });
            });
            var host = new TestHost(_root) { Page = ui.Page, NextOpen = source };
            ui.App = new PilotApplication(host, (name, data) => ui._bridge?.Publish(name, data), settings);
            if (source is not null) await Call(ui.App, "records.import");
            ui._bridge = new WebBridge(ui.App.Operations.Concat(["app.ready", "host.editor"]), async (op, data, ct) =>
            {
                ui.Operations.Enqueue(op);
                if (op == "app.ready") return new { ready = true };
                if (op == "host.editor") { ui.App.EditorOpen = data.GetProperty("open").GetBoolean(); return new { updated = true }; }
                return await ui.App.ExecuteAsync(op, data, ct);
            }, ui.Post);
            await ui.Page.ExposeBindingAsync("__pilotSend", (BindingSource _, string json) => ui._bridge.Receive(json));
            await ui.Page.AddInitScriptAsync("""
                (() => {
                  const listeners=new Set(); window.chrome||={}; window.chrome.webview={postMessage:message=>window.__pilotSend(JSON.stringify(message)),
                  addEventListener:(name,handler)=>{if(name==='message')listeners.add(handler);},removeEventListener:(name,handler)=>listeners.delete(handler)};
                  window.__pilotDeliver=message=>{for(const handler of listeners)handler({data:message});};})();
                """);
            if (initialScript is not null) await ui.Page.AddInitScriptAsync(initialScript);
            await ui.Page.GotoAsync("https://glpi-pilot.local/index.html"); await ReadyAsync(ui.Page);
            return ui;
        }
        private void Post(string json) { lock (_gate) _delivery = _delivery.ContinueWith(async _ => { if (!Page.IsClosed) await Page.EvaluateAsync("json=>window.__pilotDeliver(JSON.parse(json))", json); }, TaskScheduler.Default).Unwrap(); }
        public Task Flush() { lock (_gate) return _delivery; }
        public async ValueTask DisposeAsync() { await Flush(); await _bridge.DisposeAsync(); await App.DisposeAsync(); await _context.CloseAsync(); }
    }
}
