using System.Collections.Concurrent;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

internal static partial class Program
{
    // The whole window during a question: every page opens and shows its data, the application is not greyed, and the frame
    // keeps saying that the assistant is searching. The question itself is held by the check; everything else is the real host.
    private static async Task CheckQuestionLaneInterfaceAsync(string[] args)
    {
        var web = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../web"));
        var settings = new AppSettings { Theme = "light", PortalUrl = "https://quality-fixture.invalid/front/ticket.php", ExportFolder = Path.Combine(_root, "Exports") };
        settings.Automation.CollectOnStartup = false; settings.Interface.OnboardingCompleted = true; settings.Interface.FollowWindowsTheme = false;
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        { Headless = true, ExecutablePath = Environment.GetEnvironmentVariable("GLPI_TEST_CHROMIUM"), Args = ["--no-sandbox", "--disable-dev-shm-usage"] });
        await using var context = await browser.NewContextAsync(new()
        { ViewportSize = new() { Width = 1440, Height = 1000 }, Locale = "fr-FR", TimezoneId = "Europe/Paris", ReducedMotion = ReducedMotion.Reduce });
        var page = await context.NewPageAsync(); page.SetDefaultTimeout(15000);
        var errors = new ConcurrentQueue<string>(); page.PageError += (_, error) => errors.Enqueue(error);
        await context.RouteAsync("**/*", async route =>
        {
            var uri = new Uri(route.Request.Url);
            var relative = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/'); if (relative.Length == 0) relative = "index.html";
            var path = Path.GetFullPath(Path.Combine(web, relative));
            if (uri.Host != "glpi-pilot.local") { await route.AbortAsync(); return; }
            if (!path.StartsWith(web + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(path)) { await route.FulfillAsync(new() { Status = 404 }); return; }
            var mime = Path.GetExtension(path) switch { ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css", ".svg" => "image/svg+xml", ".png" => "image/png", _ => "application/octet-stream" };
            await route.FulfillAsync(new() { ContentType = mime, BodyBytes = await File.ReadAllBytesAsync(path) });
        });
        var waiting = new ConcurrentQueue<string>();
        var host = new TestHost(_root) { Page = page }; WebBridge? bridge = null; Task delivery = Task.CompletedTask; var gate = new object();
        void Post(string json)
        {
            lock (gate) delivery = delivery.ContinueWith(async _ =>
            { if (!page.IsClosed) await page.EvaluateAsync("json => window.__pilotDeliver(JSON.parse(json))", json); }, TaskScheduler.Default).Unwrap();
        }
        await using var app = new PilotApplication(host, (name, data) =>
        {
            if (name == "operation.waiting") waiting.Enqueue(JsonSerializer.SerializeToElement(data, PilotApplication.Json).GetProperty("operation").GetString()!);
            bridge?.Publish(name, data);
        }, settings);
        app.LoadQualityFixture(QualityFixture());
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.HoldQuestionFixture(async ct => { asked.TrySetResult(); await release.Task.WaitAsync(ct); return new { message = "Réponse de contrôle" }; });
        await using var actualBridge = new WebBridge(app.Operations.Concat(["app.ready", "host.editor"]), async (op, data, ct) =>
        {
            if (op == "app.ready") return new { ready = true };
            if (op == "host.editor") { app.EditorOpen = data.GetProperty("open").GetBoolean(); return new { updated = true }; }
            return await app.ExecuteAsync(op, data, ct);
        }, Post); bridge = actualBridge;
        await page.ExposeBindingAsync("__pilotSend", (BindingSource _, string json) => bridge.Receive(json));
        await page.AddInitScriptAsync("""
            (() => { const listeners = new Set(); window.chrome ||= {}; window.chrome.webview = {
              postMessage: message => window.__pilotSend(JSON.stringify(message)),
              addEventListener: (name, handler) => { if (name === 'message') listeners.add(handler); },
              removeEventListener: (name, handler) => listeners.delete(handler)
            }; window.__pilotDeliver = message => { for (const listener of listeners) listener({ data: message }); }; })();
            """);
        async Task Capture(string name)
        {
            var index = Array.IndexOf(args, "--screenshots"); if (index < 0 || index + 1 >= args.Length) return;
            Directory.CreateDirectory(args[index + 1]); await page.ScreenshotAsync(new() { Path = Path.Combine(args[index + 1], name + ".png") });
        }
        const string frame = "()=>({status:document.querySelector('.status-text').textContent,busy:document.querySelector('#app').dataset.busy,cancel:[...document.querySelectorAll('button')].some(b=>b.textContent.trim()==='Annuler'&&!b.hidden&&b.offsetParent)})";
        async Task Searching(string label)
        {
            JsonElement seen = default;
            try
            {
                await WaitForPageAsync(page, "()=>document.querySelector('.status-text').textContent==='Assistant · recherche en cours…'&&document.querySelector('#app').dataset.busy==='false'");
            }
            catch (TimeoutException) { }
            seen = await page.EvaluateAsync<JsonElement>(frame);
            Require(seen.GetProperty("status").GetString() == "Assistant · recherche en cours…" && seen.GetProperty("busy").GetString() == "false" && seen.GetProperty("cancel").GetBoolean(),
                label + " : le bas dit que l’assistant cherche, « Annuler » reste offert, rien n’est grisé. " + seen.GetRawText());
        }
        await page.GotoAsync("https://glpi-pilot.local/index.html"); await ReadyAsync(page);
        await WaitForPageAsync(page, "async()=>!(await import('/js/bridge.js')).api.pending");
        await page.EvaluateAsync("async()=>{const {api}=await import('/js/bridge.js');window.__answer=api.call('assistant.ask',{question:'essai',requestId:'essai-1'}).then(r=>r.message,e=>'ERREUR '+e.message);}");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // Each page is recognised by what it shows last: a page that waits for one more request stays without it.
        foreach (var (id, shown) in new[]
        {
            ("records", ".page-content[data-page=records] [data-focus-key=open-0]"), ("interventions", ".interventions-workspace:not([aria-busy])"),
            ("pilot", ".page-content[data-page=pilot] .pilot-block"),
            ("settings", ".cfg-slot[data-editor-card='Historique local'] button"), ("data", ".page-content[data-page=data] [data-open-panel=library]"),
            ("home", ".home-workspace")
        })
        {
            await page.Locator($".nav-item[data-page='{id}']").ClickAsync();
            var clock = System.Diagnostics.Stopwatch.StartNew(); var opened = true;
            try { await page.Locator(shown).First.WaitForAsync(new() { State = WaitForSelectorState.Attached }); await WaitForPageAsync(page, "()=>!document.querySelector('#content').hasAttribute('aria-busy')"); }
            catch (TimeoutException) { opened = false; }
            Require(opened, $"{id} s’ouvre et se remplit pendant la question ({clock.ElapsedMilliseconds} ms).");
            await Searching(id); await Capture("question-" + id);
            if (id == "records")
            {
                await page.Locator("[data-focus-key=open-0]").ClickAsync(); opened = true;
                try { await page.Locator(".work-ticket-reader").GetByText("Ticket synthétique 1").First.WaitForAsync(); } catch (TimeoutException) { opened = false; }
                await Capture("question-ticket"); Require(opened, "Un ticket du relevé s’ouvre pendant la question.");
            }
            if (id == "data")
            {
                await page.Locator(".page-content [data-open-panel=library]").First.ClickAsync();
                await page.Locator("dialog[open] .library-results:not([aria-busy]) > *").First.WaitForAsync();
                await Searching("Bibliothèque"); await Capture("question-bibliotheque");
                await page.Locator("dialog[open]").Last.GetByRole(AriaRole.Button, new() { Name = "Fermer", Exact = true }).First.ClickAsync();
            }
        }
        await page.Locator("#zoom-label + button").ClickAsync();
        await WaitForPageAsync(page, "()=>document.querySelector('#zoom-label').textContent.includes('105')");
        Require(app.Settings.InterfaceZoomPercent == 105 && AppSettings.Load().InterfaceZoomPercent == 105, "Un réglage changé pendant la question est enregistré.");
        // Reading a ticket again in GLPI, and the state of the assistant itself, are the only things a visit leaves for later.
        var late = waiting.Distinct().Where(operation => !operation.StartsWith("relais.", StringComparison.Ordinal)
            && operation is not ("library.relais.status" or "library.tickets.total" or "workplace.ticket.read")).ToArray();
        Require(late.Length == 0, "Aucune page n’a attendu la réponse pour se remplir. " + string.Join(" ", late));
        release.TrySetResult();
        Require(await page.EvaluateAsync<string>("()=>window.__answer") == "Réponse de contrôle", "La réponse arrive à la page après toutes ces visites.");
        await WaitForPageAsync(page, "()=>document.querySelector('#app').dataset.busy==='false'&&!document.querySelector('.status-text').textContent.includes('ssistant')");
        Console.WriteLine("Opérations qui ont attendu la réponse : " + string.Join(" ", waiting.Distinct()));
        Require(errors.IsEmpty, "Aucune erreur dans la page. " + string.Join(" | ", errors));
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        public void HoldQuestionFixture(Func<CancellationToken, Task<object?>> answers) => _handlers["assistant.ask"] = (_, ct) => answers(ct);
    }
}
