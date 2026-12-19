using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

// The interface shipped with the application, in a browser context of its own, over the application's own bridge. The question is
// typed in the composer and the answer is read on screen: what the page shows, not only what the host returned to it.
internal sealed class Window : IAsyncDisposable
{
    internal sealed record Card(string Number, string Title, bool Shown);
    internal sealed record Screen(string Text, string Mark, string Label, string Error, string Comparison, string[] References, Card[] Cards, string[] Near, string[] Next, bool Failed, string Whole);
    internal sealed record Step(double Seconds, string Text);
    internal sealed record Turn(JsonElement Answer, JsonElement Request, Screen Screen, IReadOnlyList<Step> Steps, string[] Dividers, string Failure, bool LinksOpen);

    internal const string Stopping = "clic sur Arrêter";
    private const string Origin = "glpi-pilot.local";
    private static readonly string Files = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../web"));
    private readonly object _gate = new();
    private readonly Session _session;
    private readonly IBrowserContext _context;
    private readonly IPage _page;
    private readonly WebBridge _bridge;
    // The engine's counts go to whoever observes the flow that starts it. An event of the browser carries none: the calls of the page take the
    // one in which the window was opened.
    private readonly ExecutionContext? _flow = ExecutionContext.Capture();
    private readonly ConcurrentDictionary<string, int> _operations = new(StringComparer.Ordinal);
    private Task _delivery = Task.CompletedTask;
    private JsonElement _answer, _request;
    private int _external;

    internal ConcurrentQueue<string> Errors { get; } = new();
    internal int ExternalRequests => Volatile.Read(ref _external);
    internal SortedDictionary<string, int> Operations => new(_operations, StringComparer.Ordinal);

    private Window(Session session, IBrowserContext context, IPage page)
    {
        _session = session; _context = context; _page = page;
        _bridge = new WebBridge(session.App.Operations.Concat(["app.ready", "host.editor"]), ExecuteAsync, Post);
        _page.PageError += (_, error) => Errors.Enqueue(error);
    }

    internal static async Task<Window> OpenAsync(Session session)
    {
        var context = await session.Browser.NewContextAsync(new() { ViewportSize = new() { Width = 1440, Height = 1000 }, Locale = "fr-FR", ReducedMotion = ReducedMotion.Reduce });
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(60_000);
        var window = new Window(session, context, page);
        await context.RouteAsync("**/*", window.ServeAsync);
        await page.ExposeBindingAsync("__pilotSend", (BindingSource _, string json) => window._bridge.Receive(json));
        await page.AddInitScriptAsync("""
            (() => {
              const listeners = new Set(); window.chrome ||= {};
              window.chrome.webview = { postMessage: message => window.__pilotSend(JSON.stringify(message)),
                addEventListener: (name, handler) => { if (name === 'message') listeners.add(handler); }, removeEventListener: (name, handler) => listeners.delete(handler) };
              window.__pilotDeliver = message => { for (const handler of listeners) handler({ data: message }); };
            })();
            """);
        session.Relay = window._bridge.Publish;
        await page.GotoAsync($"https://{Origin}/index.html");
        await page.Locator("body[data-ready=true]").WaitForAsync();
        await page.Locator(".nav-item[data-page='relais']").ClickAsync();
        // The application does one thing at a time: a collection at opening holds the first reads of this page back.
        await page.Locator("#assistant-input").WaitForAsync(new() { Timeout = 600_000 });
        return window;
    }

    private async Task<object?> ExecuteAsync(string operation, JsonElement arguments, CancellationToken ct)
    {
        _operations.AddOrUpdate(operation, 1, (_, count) => count + 1);
        if (operation == "app.ready") return new { ready = true };
        if (operation == "host.editor") { _session.App.EditorOpen = arguments.GetProperty("open").GetBoolean(); return new { updated = true }; }
        if (operation != "relais.agent.ask") return await RunAsync(operation, arguments, ct);
        lock (_gate) _request = arguments.Clone();
        var result = await RunAsync(operation, arguments, ct);
        var answer = JsonSerializer.SerializeToElement(result, PilotApplication.Json);
        lock (_gate) _answer = answer;
        return result;
    }

    private Task<object?> RunAsync(string operation, JsonElement arguments, CancellationToken ct)
    {
        if (_flow is null) return _session.App.ExecuteAsync(operation, arguments, ct);
        Task<object?>? running = null;
        ExecutionContext.Run(_flow, _ => { running = _session.App.ExecuteAsync(operation, arguments, ct); }, null);
        return running!;
    }

    private async Task ServeAsync(IRoute route)
    {
        var uri = new Uri(route.Request.Url);
        if (uri.Host != Origin) { Interlocked.Increment(ref _external); await route.AbortAsync(); return; }
        var relative = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
        var path = Path.GetFullPath(Path.Combine(Files, relative.Length == 0 ? "index.html" : relative));
        if (!path.StartsWith(Files + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(path)) { await route.FulfillAsync(new() { Status = 404 }); return; }
        var type = Path.GetExtension(path) switch { ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css", ".svg" => "image/svg+xml", ".png" => "image/png", ".json" => "application/json", _ => "application/octet-stream" };
        await route.FulfillAsync(new() { ContentType = type, BodyBytes = await File.ReadAllBytesAsync(path) });
    }

    // One message after the other, in the order of the host, like the message queue of the desktop window.
    private void Post(string json)
    {
        lock (_gate)
            _delivery = _delivery.ContinueWith(async _ =>
            {
                try { if (!_page.IsClosed) await _page.EvaluateAsync("json => window.__pilotDeliver(JSON.parse(json))", json); }
                catch (PlaywrightException) when (_page.IsClosed) { }
            }, TaskScheduler.Default).Unwrap();
    }

    private const string Last = "[...document.querySelectorAll('.assistant-thread .assistant-msg.is-assistant')].at(-1)";
    private ILocator Reply => _page.Locator(".assistant-thread .assistant-msg.is-assistant").Last;

    // What the thread holds on screen: questions and answers.
    internal Task<int> MessagesAsync() => _page.Locator(".assistant-thread .assistant-msg").CountAsync();
    internal Task<string> HeaderAsync() => _page.Locator(".assistant-bar").First.InnerTextAsync();
    private Task<int> RepliesAsync() => _page.Locator(".assistant-thread .assistant-msg.is-assistant").CountAsync();

    private async Task SubmitAsync(string question, bool another)
    {
        var next = Reply.GetByRole(AriaRole.Button, new() { Name = "Chercher une autre piste", Exact = true });
        if (another && await next.CountAsync() > 0) { await next.First.ClickAsync(); return; }
        if (!another && await RepliesAsync() > 0)
            await _page.Locator(".assistant-history-panel").GetByRole(AriaRole.Button, new() { Name = "Nouvelle conversation", Exact = true }).ClickAsync();
        await _page.Locator("#assistant-input").FillAsync(question);
        await _page.GetByRole(AriaRole.Button, new() { Name = "Envoyer", Exact = true }).ClickAsync();
    }

    // Asks on screen and waits for the end of the turn. « another » follows the previous answer with the page's own button.
    internal async Task<Turn> AskAsync(string question, bool another, TimeSpan ceiling, Func<double, string, bool>? stop = null)
    {
        lock (_gate) { _answer = default; _request = default; }
        var dividers = await _page.Locator(".assistant-divider").CountAsync();
        var known = another ? await RepliesAsync() : 0;
        var watch = Stopwatch.StartNew();
        await SubmitAsync(question, another);
        var steps = new List<Step>(); var failure = ""; var stopped = false; var seen = false;
        while (true)
        {
            var state = await _page.EvaluateAsync<JsonElement>($$"""
                () => { const replies = document.querySelectorAll('.assistant-thread .assistant-msg.is-assistant'), reply = {{Last}};
                  const text = name => (reply?.querySelector(name)?.innerText || '').replace(/\s+/g, ' ').trim();
                  return { count: replies.length, pending: !!reply?.classList.contains('is-pending'), step: text('.assistant-progress .assistant-step'), coverage: text('.assistant-progress-coverage') }; }
                """);
            var pending = Stages.Flag(state, "pending"); seen |= pending;
            var step = string.Join(" · ", new[] { Stages.Text(state, "step"), Stages.Text(state, "coverage") }.Where(part => part.Length > 0));
            if (step.Length > 0 && (steps.Count == 0 || steps[^1].Text != step)) steps.Add(new(Math.Round(watch.Elapsed.TotalSeconds, 1), step));
            if (!pending && Stages.Int(state, "count") > known && (seen || watch.Elapsed.TotalSeconds > 3)) break;
            if (!seen && watch.Elapsed.TotalSeconds > 60) { failure = "la question n'est pas partie de la fenêtre : " + await _page.Locator("#assistant-hint").InnerTextAsync(); break; }
            if (!stopped && (watch.Elapsed > ceiling || stop?.Invoke(watch.Elapsed.TotalSeconds, step) == true))
            {
                stopped = true;
                if (watch.Elapsed > ceiling) failure = $"plafond du banc atteint ({ceiling.TotalMinutes} min)";
                steps.Add(new(Math.Round(watch.Elapsed.TotalSeconds, 1), Stopping));
                await _page.GetByRole(AriaRole.Button, new() { Name = "Arrêter", Exact = true }).ClickAsync();
            }
            await Task.Delay(400);
        }
        steps.Add(new(Math.Round(watch.Elapsed.TotalSeconds, 1), "fin"));
        var screen = await ReadAsync();
        var links = await LinksOpenAsync();
        var told = await _page.Locator(".assistant-divider").AllInnerTextsAsync();
        lock (_gate) return new(_answer, _request, screen, steps, [.. told.Skip(dividers)], failure, links);
    }

    // The words on screen, with « [n] » in place of each reference, and the cards that these references open.
    private async Task<Screen> ReadAsync()
    {
        var read = await _page.EvaluateAsync<JsonElement>($$"""
            () => {
              const bubble = {{Last}}?.querySelector('.assistant-bubble');
              const flat = value => (value || '').replace(/\u00a0/g, ' ').trim();
              const visible = node => !!node && node.checkVisibility();
              const words = node => { if (!visible(node)) return ''; const copy = node.cloneNode(true);
                for (const mark of copy.querySelectorAll('.assistant-ref')) mark.replaceWith('[' + mark.textContent + ']');
                if (copy.tagName === 'P') return flat(copy.textContent);
                return flat([...copy.children].flatMap(block => /^(?:OL|UL)$/.test(block.tagName)
                  ? [...block.children].map((item, index) => (block.tagName === 'OL' ? (block.start + index) + '. ' : '- ') + item.textContent) : [block.textContent]).join('\n')); };
              const all = name => [...(bubble?.querySelectorAll(name) || [])];
              // An answer without any source is one paragraph of another kind.
              const written = all('.assistant-written')[0] || all('.assistant-answer')[0];
              return {
                text: words(written), mark: flat(all('.assistant-advice-mark')[0]?.textContent), label: flat(all('.assistant-label')[0]?.textContent),
                error: all('.assistant-error').filter(visible).map(node => flat(node.textContent)).join(' '),
                comparison: all('.assistant-evidence[open]').map(node => flat(node.textContent)).join(' ').slice(0, 1200),
                references: [...(written?.querySelectorAll('.assistant-ref') || [])].map(node => node.textContent),
                cards: all('.assistant-sources .assistant-source').map(card => ({ number: card.querySelector('.assistant-source-n')?.textContent || '',
                  title: flat(card.querySelector('.assistant-source-title')?.textContent), shown: visible(card) })),
                near: all('.assistant-similar li .assistant-link').map(node => flat(node.textContent)),
                next: all('.assistant-suggestions button').map(node => flat(node.textContent)),
                failed: !!{{Last}}?.classList.contains('is-error'), whole: flat({{Last}}?.innerText).slice(0, 3000)
              };
            }
            """);
        return read.Deserialize<Screen>(PilotApplication.Json) ?? throw new InvalidDataException("Écran illisible.");
    }

    // A click on each reference must bring the card of the same number under the eyes of the reader.
    private Task<bool> LinksOpenAsync() => _page.EvaluateAsync<bool>($$"""
        () => [...({{Last}}?.querySelectorAll('.assistant-written .assistant-ref') || [])].every(mark => {
          mark.click(); const card = document.activeElement?.closest('.assistant-source');
          return !!card && card.checkVisibility() && card.querySelector('.assistant-source-n')?.textContent === mark.textContent; })
        """);

    internal async Task CaptureAsync(string path)
    {
        await _page.EvaluateAsync("() => [...document.querySelectorAll('.assistant-thread .assistant-msg.is-operator')].at(-1)?.scrollIntoView({ block: 'start' })");
        await _page.ScreenshotAsync(new() { Path = path, Animations = ScreenshotAnimations.Disabled });
    }

    // What the host returned, told the way the page lays it out: no emphasis marks, one line per paragraph or item.
    internal static string Layout(string text) => Regex.Replace(string.Join("\n", text.Replace("**", "").Replace('\u00a0', ' ').Split('\n')
        .Select(line => Regex.Replace(line.Trim(), @"^(?:\d{1,2}[.)]|[-•*])\s+", "")).Where(line => line.Length > 0)), @"[ \t]+(?=\[\d)|(?<=[ \t])[ \t]+", "");

    public async ValueTask DisposeAsync()
    {
        _session.Relay = null;
        Task delivery;
        lock (_gate) delivery = _delivery;
        try { await delivery.WaitAsync(TimeSpan.FromSeconds(20)); } catch (Exception error) when (error is TimeoutException or PlaywrightException) { }
        await _bridge.DisposeAsync();
        try { await _context.CloseAsync(); } catch (PlaywrightException) { }
    }
}
