using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Data.Sqlite;
using Microsoft.Playwright;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// End-to-end verification of manual learning in the REAL web UI (web/js/pages/relais.js,
// relais-memory.js, assistant-memory.js, bridge.js) wired directly to a REAL PilotApplication,
// encrypted SQLite RelaisMemoryStore on disk, full close & restart, and synthetic GLPI portal.
internal static class ManualLearningUiChecks
{
    private sealed record Ticket(string Id, string Title, string Problem, string Solution);

    private static string FindWebRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "web");
            if (File.Exists(Path.Combine(candidate, "index.html"))) return candidate;
        }
        throw new DirectoryNotFoundException("Dossier web/ introuvable depuis " + AppContext.BaseDirectory);
    }

    private static string MimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".js" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".html" => "text/html; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".json" => "application/json; charset=utf-8",
        _ => "application/octet-stream"
    };

    private sealed class UiHost : IAsyncDisposable
    {
        public PilotApplication App { get; }
        public IBrowserContext Context { get; }
        public IPage Page { get; }
        public List<string> PageErrors { get; } = [];
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _inflight = new(StringComparer.Ordinal);
        private readonly SemaphoreSlim _deliverLock = new(1, 1);
        private volatile bool _closed;

        private UiHost(PilotApplication app, IBrowserContext context, IPage page)
        {
            App = app; Context = context; Page = page;
        }

        public static async Task<UiHost> StartAsync(
            IBrowser browser,
            BrowserService service,
            AppSettings settings,
            byte[] fixedKey,
            string webRoot,
            Func<string, string, CancellationToken, Task<string>> modelScript)
        {
            UiHost? holder = null;
            var app = new PilotApplication(new AgentJourney.NoDialogs(), (name, data) =>
            {
                if (holder is { _closed: false } h)
                    _ = h.DeliverAsync(new { type = "event", name, data });
            }, settings, service);
            app.SealRelaisMemoryFixture(fixedKey);
            app.DecideRelaisFixture(_ => new("", 0, "Indisponible"));
            app.ScriptRelaisModelFixture(modelScript);

            var uiContext = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 1280, Height = 860 } });
            var indexHtml = await File.ReadAllTextAsync(Path.Combine(webRoot, "index.html"));
            var styles = string.Concat(Regex.Matches(indexHtml, @"href=""(css/[\w-]+\.css)""")
                .Select(m => $"<link rel=\"stylesheet\" href=\"/{m.Groups[1].Value}\">"));
            await uiContext.RouteAsync("**/*", async route =>
            {
                var uri = new Uri(route.Request.Url);
                if (uri.Host != "pilot-ui.invalid") { await route.AbortAsync(); return; }
                if (uri.AbsolutePath == "/")
                {
                    await route.FulfillAsync(new()
                    {
                        ContentType = "text/html; charset=utf-8",
                        Body = "<!doctype html><html lang=\"fr\" data-theme=\"light\" data-motion=\"reduce\"><head><meta charset=\"utf-8\">"
                             + styles + "</head><body><main class=\"workspace\"><div class=\"page-content\"></div></main></body></html>"
                    });
                    return;
                }
                var rel = uri.AbsolutePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                var full = Path.GetFullPath(Path.Combine(webRoot, rel));
                if (!full.StartsWith(Path.GetFullPath(webRoot), StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                {
                    await route.AbortAsync();
                    return;
                }
                await route.FulfillAsync(new()
                {
                    ContentType = MimeType(full),
                    BodyBytes = await File.ReadAllBytesAsync(full)
                });
            });

            var page = await uiContext.NewPageAsync();
            page.SetDefaultTimeout(15000);
            holder = new UiHost(app, uiContext, page);
            page.PageError += (_, msg) => holder.PageErrors.Add(msg);

            await page.AddInitScriptAsync("""
                (() => {
                  const listeners = new Set();
                  window.chrome = {
                    webview: {
                      addEventListener(type, fn) { if (type === 'message') listeners.add(fn); },
                      removeEventListener(type, fn) { if (type === 'message') listeners.delete(fn); },
                      postMessage(msg) { window.__pilotPost(JSON.stringify(msg)); }
                    }
                  };
                  window.__pilotDeliver = raw => {
                    const data = JSON.parse(raw);
                    for (const fn of [...listeners]) {
                      try { fn({ data }); } catch {}
                    }
                  };
                })();
                """);

            await page.ExposeFunctionAsync("__pilotPost", (string raw) => holder.HandleMessage(raw));
            await page.GotoAsync("https://pilot-ui.invalid/");
            await holder.MountRelaisAsync();
            return holder;
        }

        private void HandleMessage(string raw)
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement.Clone();
            if (root.TryGetProperty("type", out var kind) && kind.GetString() == "cancel")
            {
                if (root.TryGetProperty("id", out var cancelId) && _inflight.TryRemove(cancelId.GetString() ?? "", out var existing))
                {
                    existing.Cancel();
                    existing.Dispose();
                }
                return;
            }
            var id = root.GetProperty("id").GetString()!;
            var op = root.GetProperty("op").GetString()!;
            var args = root.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Object
                ? a.Clone()
                : JsonDocument.Parse("{}").RootElement.Clone();
            var cts = new CancellationTokenSource();
            _inflight[id] = cts;
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await App.ExecuteAsync(op, args, cts.Token).ConfigureAwait(false);
                    await DeliverAsync(new { id, ok = true, result }).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await DeliverAsync(new { id, ok = false, error = new { code = "CANCELLED", message = "Opération annulée." } }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    await DeliverAsync(new { id, ok = false, error = new { code = "ERROR", message = ex.Message } }).ConfigureAwait(false);
                }
                finally
                {
                    if (_inflight.TryRemove(id, out var done)) done.Dispose();
                }
            });
        }

        private async Task DeliverAsync(object message)
        {
            if (_closed) return;
            var json = JsonSerializer.Serialize(message, PilotApplication.Json);
            await _deliverLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_closed) return;
                await Page.EvaluateAsync("raw => window.__pilotDeliver(raw)", json).ConfigureAwait(false);
            }
            catch (PlaywrightException) { }
            catch (ObjectDisposedException) { }
            finally { _deliverLock.Release(); }
        }

        public async Task MountRelaisAsync(string entity = "Nord")
        {
            await Page.EvaluateAsync("""
                async entity => {
                  window.__pilotUnmount?.();
                  const { api } = await import('/js/bridge.js');
                  const { renderRelais } = await import('/js/pages/relais.js');
                  const root = document.createElement('div');
                  root.className = 'page-content';
                  document.querySelector('.page-content').replaceWith(root);
                  const controller = new AbortController();
                  const state = { session: { revision: 1, accountScope: 'TECH-7', entityScope: entity, profile: { active: 'tech' } } };
                  window.__pilotApi = api;
                  await renderRelais({ root, api, state, signal: controller.signal, navigate: () => {} });
                  window.__pilotUnmount = () => { controller.abort(); window.__pilotUnmount = null; };
                }
                """, entity);
        }

        public async Task MountMemorySettingsAsync()
        {
            await Page.EvaluateAsync("""
                async () => {
                  window.__pilotUnmount?.();
                  const { api } = await import('/js/bridge.js');
                  const { assistantMemoryPanel } = await import('/js/pages/assistant-memory.js');
                  const root = document.createElement('div');
                  root.className = 'page-content';
                  document.querySelector('.page-content').replaceWith(root);
                  const controller = new AbortController();
                  const panel = assistantMemoryPanel({ api, signal: controller.signal });
                  root.append(panel.element);
                  await panel.load();
                  window.__pilotUnmount = () => { controller.abort(); window.__pilotUnmount = null; };
                }
                """);
        }

        public async Task<ILocator> AskAsync(string question)
        {
            var replies = Page.Locator(".assistant-msg.is-assistant");
            var before = await replies.CountAsync();
            var input = Page.Locator("#assistant-input");
            await input.FillAsync(question);
            await input.PressAsync("Enter");
            await replies.Nth(before).WaitForAsync();
            await Page.WaitForFunctionAsync("() => !document.querySelector('.assistant-msg.is-pending')");
            return replies.Nth(before);
        }

        public async Task<JsonElement> CallAsync(string op, object? args = null) =>
            JsonSerializer.SerializeToElement(
                await App.ExecuteAsync(op, JsonSerializer.SerializeToElement(args ?? new { })),
                PilotApplication.Json);

        public async ValueTask DisposeAsync()
        {
            _closed = true;
            foreach (var kv in _inflight) { try { kv.Value.Cancel(); kv.Value.Dispose(); } catch { } }
            _inflight.Clear();
            try { await Page.CloseAsync(); } catch { }
            try { await Context.CloseAsync(); } catch { }
            await App.DisposeAsync();
            _deliverLock.Dispose();
        }
    }

    internal static async Task RunAsync(IBrowser browser)
    {
        const string source = "https://glpi-learn.invalid/glpi/front/ticket.php";
        var webRoot = FindWebRoot();
        Ticket[] tickets =
        [
            new("101", "VPN connecté mais aucun accès aux ressources", "Le VPN se connecte mais aucun accès aux ressources sur Windows 11.",
                "La passerelle VPN a été vérifiée et la route du tunnel rétablie."),
            new("102", "VPN refuse la connexion sur Windows 11", "Le VPN refuse la connexion sur Windows 11.",
                "Le certificat du client VPN a été renouvelé sur Windows 11."),
            new("103", "VPN actif mais intranet inaccessible", "Le VPN est actif mais l’intranet reste inaccessible sur Windows 11.",
                "Le profil de routage Split-Tunnel a été réactivé sur le poste.")
        ];

        string entity = "Nord", hidden = "";
        static string H(string s) => WebUtility.HtmlEncode(s);
        static string N(string s) => new string(s.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
        static string Select(string name, string selected, params (string Key, string Label)[] options) =>
            "<select name='" + H(name) + "'>" + string.Concat(options.Select(o =>
                "<option value='" + H(o.Key) + "' " + (o.Key == selected ? "selected" : "") + ">" + H(o.Label) + "</option>")) + "</select>";
        static string Entry(string kind, string text) =>
            "<div class='h_item' data-visibility='public'><span class='h_date'>2026-12-18 10:00:00</span><div class='h_content " + kind + "'><div class='rich_text_container'>" + H(text) + "</div></div></div>";

        async Task<(IBrowserContext Context, BrowserService Service)> OpenPortalAsync()
        {
            var portalContext = await browser.NewContextAsync();
            await portalContext.RouteAsync("**/*", async r =>
            {
                var uri = new Uri(r.Request.Url);
                if (r.Request.Method != "GET" || uri.Host != "glpi-learn.invalid") { await r.AbortAsync(); return; }
                var query = TicketReferenceResolver.ParseQuery(uri).ToDictionary(p => p.Key, p => p.Value);
                string Q(int i, string part) => query.GetValueOrDefault("criteria[" + i + "][" + part + "]") ?? "";
                var header = "<div id='header_top' data-user-id='7'>Profil Technicien · Entité " + entity + "</div><div id='profile-selector'>Technicien</div><div id='global_entity_select'>" + entity + "</div>";
                if (uri.AbsolutePath.EndsWith("ticket.form.php"))
                {
                    var ticket = tickets.Single(t => t.Id == query["id"]);
                    if (ticket.Id == hidden) { await r.FulfillAsync(new() { Status = 403, Body = "Accès refusé" }); return; }
                    await r.FulfillAsync(new()
                    {
                        ContentType = "text/html; charset=utf-8",
                        Body = $$"""
                            <!doctype html><meta charset=utf-8><title>Ticket fixture</title>{{header}}<a href='logout.php'>Déconnexion</a>
                            <div id=itil-form role=tabpanel><form name=form action='ticket.form.php?id={{ticket.Id}}'>
                            <input type=hidden name=id value='{{ticket.Id}}'><label for=name>Titre</label><input id=name name=name value='{{H(ticket.Title)}}'></form>
                            <div class='timeline_history'>{{Entry("ITILContent", ticket.Problem)}}{{Entry("ITILSolution", ticket.Solution)}}</div></div>
                            """
                    });
                    return;
                }
                if (!uri.AbsolutePath.EndsWith("ticket.php")) { await r.AbortAsync(); return; }
                var count = Math.Max(1, query.Keys.Count(p => p.EndsWith("[field]")));
                var controls = "";
                IEnumerable<Ticket> rows = tickets.Where(t => t.Id != hidden);
                for (var i = 0; i < count; i++)
                {
                    var prefix = "criteria[" + i + "]"; var field = Q(i, "field"); var value = Q(i, "value");
                    if (field == "") { field = "12"; value = "notold"; }
                    controls += Select(prefix + "[field]", field, ("1", "Titre"), ("2", "ID"), ("12", "Statut"));
                    if (i > 0) controls += Select(prefix + "[link]", Q(i, "link"), ("AND", "Et"));
                    controls += Select(prefix + "[searchtype]", Q(i, "searchtype") is { Length: > 0 } op ? op : "equals",
                        field switch { "1" => [("contains", "contient")], "2" => [("contains", "est")], _ => [("equals", "est")] });
                    controls += field == "12"
                        ? Select(prefix + "[value]", value, ("all", "Tous"), ("notold", "Actifs"), ("old", "Résolus et clos"), ("5", "Résolu"), ("6", "Clos"))
                        : "<input name='" + prefix + "[value]' value='" + H(value) + "'>";
                    if (field == "1") rows = rows.Where(t => N(t.Title).Contains(N(value))).ToArray();
                    if (field == "2") rows = rows.Where(t => t.Id == value).ToArray();
                }
                var found = rows.ToArray();
                await r.FulfillAsync(new()
                {
                    ContentType = "text/html; charset=utf-8",
                    Body = "<!doctype html><meta charset=utf-8>" + header
                        + "<form name=searchformticket method=get action='ticket.php'>" + controls
                        + "<input name=is_deleted type=hidden value=0><a class=search-reset href='ticket.php?reset=reset'>Recommencer</a></form>"
                        + "<form data-search-itemtype=Ticket data-start=0 data-limit=30 data-count=" + found.Length
                        + "><table class=search-results><thead><tr><th data-searchopt-id=1>Titre</th><th data-searchopt-id=12>Statut</th></tr></thead><tbody>"
                        + string.Concat(found.Select(t => "<tr><td><a href='ticket.form.php?id=" + t.Id + "'>" + H(t.Title) + "</a></td><td>Clos</td></tr>"))
                        + "</tbody></table></form>"
                });
            });
            var portalPage = await portalContext.NewPageAsync();
            await portalPage.GotoAsync(source);
            var svc = new BrowserService();
            svc.AttachForTesting(portalContext, source);
            return (portalContext, svc);
        }

        var (portal1, service) = await OpenPortalAsync();
        await using var portal1Guard = portal1;
        var settings = new AppSettings { PortalUrl = source, BrowserChannel = "msedge", DetailTimeoutSeconds = 6, ListTimeoutSeconds = 6, TimeoutSeconds = 6 };

        var oldRoot = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_ROOT");
        var oldMode = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_MODE");
        var scratch = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-ManualLearning-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var fixedKey = RandomNumberGenerator.GetBytes(32);

        // Deterministic scripted model that quotes the first verified ticket solution faithfully.
        Task<string> ScriptedModel(string kind, string prompt, CancellationToken _)
        {
            if (kind == "understand")
                return Task.FromResult(JsonSerializer.Serialize(new { objet = "VPN", genre = "recherche", recherche = "VPN" }));
            if (kind == "write")
            {
                var match = Regex.Match(prompt, @"Réglé ainsi\s*:\s*([^\r\n]+)");
                if (match.Success) return Task.FromResult("Utiles : 1\n" + match.Groups[1].Value.Trim() + " [1]");
                return Task.FromResult("Utiles : aucun");
            }
            return Task.FromResult("");
        }

        var failures = new List<string>();
        void Ensure(bool condition, string label, string detail = "")
        {
            if (condition) return;
            failures.Add(label);
            Console.WriteLine("FAIL Apprentissage manuel UI · " + label + (detail.Length > 0 ? " · " + detail : ""));
        }
        var reported = 0;
        void Pass(string label)
        {
            if (failures.Count == reported) Console.WriteLine("PASS Apprentissage manuel UI · " + label);
            reported = failures.Count;
        }

        try
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", "1");
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", scratch);

            const string initialQuestion = "Le VPN se connecte mais aucun accès aux ressources sur Windows 11";
            const string manualCorrection = "Vérifier le profil de routage Split-Tunnel dans le client VPN";
            const string manualContext = "VPN connecté sans accès aux ressources";
            const string editedCorrection = "Contrôler la route par défaut et le split-tunnel du client VPN";
            const string editedContext = "VPN actif mais intranet inaccessible";

            // ----- Session 1 : « c’est pas bon » sans stockage, puis Retenir et relancer -----
            await using (var session1 = await UiHost.StartAsync(browser, service, settings, fixedKey, webRoot, ScriptedModel))
            {
                var firstReply = await session1.AskAsync(initialQuestion);
                var firstText = await firstReply.InnerTextAsync();
                Ensure(firstText.Contains("passerelle VPN", StringComparison.OrdinalIgnoreCase),
                    "la première réponse affiche la solution GLPI vérifiée", firstText);

                // Typing « C’est pas bon » opens the correction form without searching or storing anything.
                var repliesBefore = await session1.Page.Locator(".assistant-msg.is-assistant").CountAsync();
                var input = session1.Page.Locator("#assistant-input");
                await input.FillAsync("C’est pas bon");
                await input.PressAsync("Enter");
                var repair = firstReply.GetByRole(AriaRole.Region, new() { Name = "Corriger cette réponse" });
                await repair.WaitForAsync();
                Ensure(await session1.Page.Locator(".assistant-msg.is-assistant").CountAsync() == repliesBefore,
                    "« C’est pas bon » ouvre le panneau de correction sans lancer de recherche");
                await repair.GetByLabel("Motif").SelectOptionAsync("procedure");
                await repair.GetByLabel("Phrase à retenir").FillAsync("Rechercher plutôt la route du tunnel Split-Tunnel");
                await repair.GetByRole(AriaRole.Button, new() { Name = "Relancer sans retenir" }).ClickAsync();
                await session1.Page.Locator(".assistant-msg.is-assistant").Nth(repliesBefore).WaitForAsync();
                await session1.Page.WaitForFunctionAsync("() => !document.querySelector('.assistant-msg.is-pending')");
                var listAfterRetry = await session1.CallAsync("relais.memory.list");
                Ensure(listAfterRetry.GetProperty("total").GetInt32() == 0,
                    "« Relancer sans retenir » relance la recherche sans rien stocker en mémoire", listAfterRetry.GetRawText());
                Pass("« c’est pas bon » + relance sans rien stocker par défaut");

                // Now save explicitly with « Retenir et relancer ».
                var secondReply = await session1.AskAsync(initialQuestion);
                var beforeSaveCount = await session1.Page.Locator(".assistant-msg.is-assistant").CountAsync();
                await secondReply.GetByRole(AriaRole.Button, new() { Name = "Corriger cette réponse…" }).ClickAsync();
                var panel = secondReply.GetByRole(AriaRole.Region, new() { Name = "Corriger cette réponse" });
                await panel.GetByLabel("Phrase à retenir").FillAsync(manualCorrection);
                await panel.GetByLabel("Contexte à reconnaître la prochaine fois").FillAsync(manualContext);
                await panel.GetByRole(AriaRole.Button, new() { Name = "Retenir et relancer" }).ClickAsync();
                await secondReply.GetByText("Correction retenue et recherche relancée.").WaitForAsync();
                await session1.Page.Locator(".assistant-msg.is-assistant").Nth(beforeSaveCount).WaitForAsync();
                await session1.Page.WaitForFunctionAsync("() => !document.querySelector('.assistant-msg.is-pending')");
                var listAfterSave = await session1.CallAsync("relais.memory.list");
                var savedItems = listAfterSave.GetProperty("items").EnumerateArray().ToArray();
                Ensure(savedItems.Length == 1
                    && savedItems[0].GetProperty("kind").GetString() == "correction"
                    && savedItems[0].GetProperty("text").GetString() == manualCorrection
                    && savedItems[0].GetProperty("context").GetString() == manualContext
                    && savedItems[0].GetProperty("ticket").GetString() == "",
                    "« Retenir et relancer » enregistre la correction avec son contexte sans bloquer de ticket", listAfterSave.GetRawText());
                Ensure(session1.PageErrors.Count == 0, "aucune erreur JS en session 1", string.Join(" | ", session1.PageErrors));
                Pass("« Retenir et relancer » stocke la correction dans memoire.sqlite chiffrée");
            }

            // Force complete teardown of SQLite connections before restart and open a brand-new GLPI portal session.
            SqliteConnection.ClearAllPools();
            var (portal2, service2) = await OpenPortalAsync();
            await using var portal2Guard = portal2;

            // ----- Session 2 : fermeture complète, redémarrage, reformulation, autre contexte, édition, oubli, isolation -----
            await using (var session2 = await UiHost.StartAsync(browser, service2, settings, fixedKey, webRoot, ScriptedModel))
            {
                // Rephrased same incident -> must visibly apply the persisted correction after full restart!
                var rephrased = await session2.AskAsync("Le VPN se connecte sur Windows 11, aucun accès aux ressources");
                var rephrasedText = await rephrased.InnerTextAsync();
                var summary = rephrased.Locator("summary", new() { HasTextString = "Correction retenue appliquée" });
                Ensure(await summary.CountAsync() == 1
                    && rephrasedText.Contains(manualCorrection, StringComparison.Ordinal)
                    && await rephrased.GetByRole(AriaRole.Button, new() { Name = "Voir la mémoire" }).CountAsync() >= 1
                    && await rephrased.GetByRole(AriaRole.Button, new() { Name = "Oublier : " + manualCorrection }).CountAsync() == 1,
                    "après fermeture complète et redémarrage, la reformulation affiche « Correction retenue appliquée », Voir la mémoire et Oublier…",
                    rephrasedText);
                Pass("redémarrage complet + reformulation : « Correction retenue appliquée » visible dans la vraie UI");

                // Different context -> correction NOT applied AND ticket #102 NOT blocked!
                var otherContext = await session2.AskAsync("Le VPN refuse la connexion sur Windows 11");
                var otherText = await otherContext.InnerTextAsync();
                Ensure(!otherText.Contains("Correction retenue appliquée", StringComparison.Ordinal)
                    && !otherText.Contains(manualCorrection, StringComparison.Ordinal)
                    && otherText.Contains("certificat du client VPN a été renouvelé", StringComparison.OrdinalIgnoreCase),
                    "un autre contexte n’applique pas la correction et ne bloque pas les tickets", otherText);
                Pass("autre contexte : correction non appliquée et aucun ticket bloqué globalement");

                // Edit text AND context in Réglages › Assistant › Mémoire!
                await session2.MountMemorySettingsAsync();
                var settingsPanel = session2.Page.Locator(".assistant-memory-settings");
                await settingsPanel.GetByText("1 souvenir.", new() { Exact = true }).WaitForAsync();
                await settingsPanel.GetByLabel("Chercher").FillAsync("ressources");
                Ensure(await settingsPanel.Locator(".assistant-memory-list > li").CountAsync() == 1,
                    "la recherche dans Réglages › Mémoire retrouve la correction par un mot de son contexte");
                await settingsPanel.GetByLabel("Chercher").FillAsync("");
                await settingsPanel.GetByRole(AriaRole.Button, new() { Name = "Corriger : " + manualCorrection }).ClickAsync();
                var editDialog = session2.Page.GetByRole(AriaRole.Dialog, new() { Name = "Corriger ce souvenir" });
                await editDialog.WaitForAsync();
                await editDialog.GetByLabel("Phrase à retenir").FillAsync(editedCorrection);
                await editDialog.GetByLabel("Contexte à reconnaître").FillAsync(editedContext);
                await editDialog.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" }).ClickAsync();
                await settingsPanel.GetByText("Souvenir corrigé.", new() { Exact = true }).WaitForAsync();
                Ensure(await settingsPanel.GetByText("1 version remplacée").CountAsync() == 1,
                    "l’édition conserve l’historique de version");

                // Return to Assistant and verify edited correction + new context apply.
                await session2.MountRelaisAsync();
                var editedReply = await session2.AskAsync("Le VPN est actif mais l’intranet est inaccessible sur Windows 11");
                var editedText = await editedReply.InnerTextAsync();
                Ensure(editedText.Contains("Correction retenue appliquée", StringComparison.Ordinal)
                    && editedText.Contains(editedCorrection, StringComparison.Ordinal)
                    && !editedText.Contains(manualCorrection, StringComparison.Ordinal),
                    "la version éditée (texte + contexte) est appliquée immédiatement", editedText);
                Pass("édition du texte et du contexte dans Réglages › Mémoire + application immédiate");

                // Forget in two steps directly from the applied correction button!
                await editedReply.GetByRole(AriaRole.Button, new() { Name = "Oublier : " + editedCorrection }).ClickAsync();
                var forgetDialog = session2.Page.GetByRole(AriaRole.Dialog, new() { Name = "Oublier ?" });
                await forgetDialog.WaitForAsync();
                await forgetDialog.GetByRole(AriaRole.Button, new() { Name = "Oublier définitivement" }).ClickAsync();
                var listAfterForget = await session2.CallAsync("relais.memory.list");
                Ensure(listAfterForget.GetProperty("total").GetInt32() == 0,
                    "l’oubli en deux temps supprime définitivement le souvenir et son historique", listAfterForget.GetRawText());
                var afterForgetReply = await session2.AskAsync("Le VPN est actif mais l’intranet est inaccessible sur Windows 11");
                var afterForgetText = await afterForgetReply.InnerTextAsync();
                Ensure(!afterForgetText.Contains("Correction retenue appliquée", StringComparison.Ordinal)
                    && !afterForgetText.Contains(editedCorrection, StringComparison.Ordinal),
                    "après oubli, la correction n’est plus rappelée", afterForgetText);
                Pass("oubli en deux temps depuis l’UI : suppression définitive et absence de rappel");

                // Re-save a correction and test memory disabled + profile / rights / entity isolation.
                await session2.CallAsync("relais.memory.save", new
                {
                    source = "live",
                    kind = "correction",
                    text = editedCorrection,
                    context = editedContext,
                    confirmed = true
                });
                await session2.Page.EvaluateAsync("async () => (await import('/js/assistant-preferences.js')).savePreference('memory', 'off')");
                await session2.MountRelaisAsync();
                var disabledReply = await session2.AskAsync("Le VPN est actif mais l’intranet est inaccessible sur Windows 11");
                var disabledText = await disabledReply.InnerTextAsync();
                Ensure(!disabledText.Contains("Correction retenue appliquée", StringComparison.Ordinal)
                    && !disabledText.Contains(editedCorrection, StringComparison.Ordinal)
                    && await disabledReply.GetByRole(AriaRole.Group, new() { Name = "Mémoire" }).CountAsync() == 0,
                    "mémoire désactivée : aucun rappel ni bouton de mémoire", disabledText);
                await session2.Page.EvaluateAsync("async () => (await import('/js/assistant-preferences.js')).savePreference('memory', 'on')");

                // Profile isolation: technician correction must never appear in User profile space.
                session2.App.RelaisTestIdentityFixture("alice-user");
                await session2.CallAsync("profile.select", new { audience = "user" });
                var userList = await session2.CallAsync("relais.memory.list");
                Ensure(userList.GetProperty("total").GetInt32() == 0,
                    "isolation des profils : la correction Technicien n’est pas visible en profil Utilisateur", userList.GetRawText());
                await session2.CallAsync("profile.select", new { audience = "tech" });

                // Entity / ticket-rights isolation: ticket-linked note disappears when ticket is denied, and entity change stops conversation.
                await session2.MountRelaisAsync();
                var tiedReply = await session2.AskAsync(initialQuestion);
                var tiedAsk = await session2.CallAsync("relais.agent.ask", new
                {
                    question = initialQuestion,
                    reasoning = "balanced",
                    modelId = RelaisModelCatalog.ExpertId,
                    requestId = "tied-check",
                    memory = true
                });
                var tiedConv = tiedAsk.GetProperty("conversationId").GetString()!;
                var tiedKey = tiedAsk.GetProperty("sources").EnumerateArray().First(s => s.GetProperty("ticketId").GetString() == "101").GetProperty("key").GetString()!;
                const string tiedNote = "Consigne liée au ticket 101 uniquement";
                await session2.CallAsync("relais.memory.save", new
                {
                    source = "live",
                    conversationId = tiedConv,
                    key = tiedKey,
                    kind = "consigne",
                    text = tiedNote,
                    confirmed = true
                });
                hidden = "101";
                session2.App.SessionLocked = true;
                session2.App.SessionLocked = false;
                var hiddenAsk = await session2.CallAsync("relais.agent.ask", new
                {
                    question = initialQuestion,
                    reasoning = "balanced",
                    modelId = RelaisModelCatalog.ExpertId,
                    requestId = "hidden-check",
                    memory = true
                });
                var hiddenMem = hiddenAsk.TryGetProperty("memory", out var hm) ? hm.GetRawText() : "";
                Ensure(!hiddenMem.Contains(tiedNote, StringComparison.Ordinal),
                    "isolation des droits : un souvenir lié à un ticket refusé n’est plus rappelé", hiddenMem);
                hidden = "";

                entity = "Sud";
                var entityChanged = false;
                try
                {
                    await session2.CallAsync("relais.agent.ask", new
                    {
                        question = "et ensuite ?",
                        conversationId = tiedConv,
                        reasoning = "balanced",
                        modelId = RelaisModelCatalog.ExpertId,
                        requestId = "entity-check",
                        memory = true
                    });
                }
                catch (InvalidOperationException) { entityChanged = true; }
                entity = "Nord";
                Ensure(entityChanged, "isolation des entités : un changement d’entité coupe la conversation et son rappel");
                Ensure(session2.PageErrors.Count == 0, "aucune erreur JS en session 2", string.Join(" | ", session2.PageErrors));
                Pass("mémoire désactivée et isolation profils, droits et entités vérifiées");
            }

            if (failures.Count > 0)
                throw new InvalidDataException(failures.Count + " échec(s) apprentissage manuel UI : " + string.Join(" ‖ ", failures));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", oldMode);
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", oldRoot);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(scratch, true); } catch { }
        }
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void RelaisTestIdentityFixture(string? identity) => RelaisTestIdentity = identity;
    }
}
