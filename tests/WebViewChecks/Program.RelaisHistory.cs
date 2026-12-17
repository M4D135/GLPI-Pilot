using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

internal static partial class Program
{
    private static async Task CheckRelaisHistoryInterfaceAsync()
    {
        var pack = Environment.GetEnvironmentVariable("GLPI_KBZA_PACK");
        if (string.IsNullOrEmpty(pack) || !Directory.Exists(pack))
            throw new InvalidDataException("GLPI_KBZA_PACK doit désigner le composant privé KBZA vérifié.");
        var python = OperatingSystem.IsWindows() ? null : Environment.GetEnvironmentVariable("GLPI_KBZA_PYTHON") ?? "/usr/bin/python3";
        const string first = "Conversation classeur. Le repère synthétique est Alizé Saphir.";
        const string second = "Le vidéoprojecteur synthétique porte le repère Trèfle Ambre.";
        const string continuation = "Merci pour cette précision.";
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("GLPI_TEST_CHROMIUM"), Args = ["--no-sandbox"] });

        async Task OpenChat(LocalProfileWebView ui)
        {
            await ui.App.PrepareHistoryWebFixtureAsync(pack, Path.Combine(_root, "kbza"), python);
            await ClickNavigationAsync(ui.Page, "relais");
            await WaitForNavigationTargetAsync(ui.Page, "relais");
            await ui.Page.Locator("#assistant-input").WaitForAsync();
            var usable = await ui.Page.Locator(".assistant-workspace").EvaluateAsync<bool>("""
                grid => {
                  const width = element => element.getBoundingClientRect().width;
                  const available = grid.parentElement.clientWidth;
                  const chat = grid.querySelector('.assistant');
                  const input = chat.querySelector('#assistant-input');
                  return width(grid) >= Math.min(available, 1220) - 2
                    && width(chat) >= Math.min(available - 2, 540)
                    && width(input) >= Math.min(available * .45, 280)
                    && grid.scrollWidth <= grid.clientWidth + 2;
                }
                """);
            if (!usable) throw new InvalidDataException("La conversation ou le champ de saisie est trop étroit.");
        }
        static ILocator Open(IPage page, string question) =>
            page.GetByRole(AriaRole.Button, new() { Name = "Ouvrir " + question, Exact = true });
        static async Task Send(IPage page, string question)
        {
            await page.Locator("#assistant-input").FillAsync(question);
            await page.GetByRole(AriaRole.Button, new() { Name = "Envoyer", Exact = true }).ClickAsync();
            await page.Locator(".assistant-history-panel [aria-busy=false]").WaitForAsync(new() { Timeout = 30000 });
        }
        static Task<JsonElement> Journal(PilotApplication app, string action, object arguments) =>
            Call(app, "relais.kbza.operation", new { source = "cache", installation = "", action, arguments });
        static async Task<JsonElement[]> Read(PilotApplication app, string id)
        {
            var result = await Journal(app, "glpi-conversation-read", new { conversation = id, limit = 40 });
            return result.GetProperty("messages").EnumerateArray().ToArray();
        }
        static string EventId(JsonElement message) => message.GetProperty("id").GetString()!;
        // Both contexts are empty on entry. Only the application's synthetic local profile is shared.
        // Disable the optional model, separate cross-conversation memory and automatic learning.
        const string preferences = """
            for (const name of ['use-model','memory','learning']) localStorage.setItem('glpi-pilot:relais:'+name,'off');
            """;
        string a, b;
        JsonElement[] originalA, originalB;
        await using (var ui = await LocalProfileWebView.CreateAsync(browser, new AppSettings(), initialScript: preferences))
        {
            await OpenChat(ui);
            await Send(ui.Page, first);
            try { await Open(ui.Page, first).WaitForAsync(new() { Timeout = 30000 }); }
            catch (TimeoutException error)
            {
                throw new InvalidDataException(await ui.Page.Locator(".assistant-history-panel").InnerTextAsync() + "\n" + await ui.Page.Locator(".assistant-items").InnerTextAsync(), error);
            }
            await ui.Page.Locator(".assistant-history-panel").GetByRole(AriaRole.Button, new() { Name = "Nouvelle conversation", Exact = true }).ClickAsync();
            await Send(ui.Page, second);
            await Open(ui.Page, second).WaitForAsync();
            var list = await Journal(ui.App, "glpi-conversations", new { limit = 30 });
            string Id(string title) => list.GetProperty("sessions").EnumerateArray()
                .Single(x => x.GetProperty("title").GetString() == title).GetProperty("id").GetString()!;
            a = Id(first); b = Id(second);
            originalA = await Read(ui.App, a); originalB = await Read(ui.App, b);
            Require(a != b && originalA.Length == 2 && originalB.Length == 2
                && originalA[0].GetProperty("content").GetString() == first && originalB[0].GetProperty("content").GetString() == second,
                "Deux conversations créées depuis le formulaire portent chacune leur repère synthétique dans le journal.");
        }
        await using (var ui = await LocalProfileWebView.CreateAsync(browser, initialScript: preferences))
        {
            await OpenChat(ui);
            var thread = ui.Page.Locator(".assistant-items");
            await Open(ui.Page, second).ClickAsync();
            await thread.GetByRole(AriaRole.Heading, new() { Name = second, Exact = true }).WaitForAsync();
            await Open(ui.Page, first).ClickAsync();
            await thread.GetByRole(AriaRole.Heading, new() { Name = first, Exact = true }).WaitForAsync();
            Require(await thread.Locator("[data-message]").AllInnerTextsAsync() is { Count: 2 } displayed
                && displayed[0].Contains(first, StringComparison.Ordinal) && displayed.All(text => !text.Contains("Trèfle Ambre", StringComparison.Ordinal)),
                "Après recréation de l’hôte et du contexte Chromium, le clic sur l’ancienne conversation affiche son repère.");
            // No ID is supplied by the test. The actual composer selects the journal and the history window.
            await Send(ui.Page, continuation);
            var resumed = await Read(ui.App, a);
            Require(resumed.Length == 4 && JsonElement.DeepEquals(resumed[0], originalA[0]) && JsonElement.DeepEquals(resumed[1], originalA[1])
                && resumed[2].GetProperty("content").GetString() == continuation && resumed[3].GetProperty("role").GetString() == "assistant",
                "La continuation envoyée depuis le formulaire ajoute deux messages à la conversation ouverte.");
            var expected = originalA.Select(EventId).ToHashSet(StringComparer.Ordinal);
            foreach (var message in resumed.Skip(2))
            {
                var references = message.GetProperty("sources").EnumerateArray()
                    .Where(source => !string.IsNullOrEmpty(source.GetProperty("conversation").GetString()))
                    .Select(source => JsonSerializer.Deserialize<JsonElement>(source.GetProperty("conversation").GetString()!)).ToArray();
                Require(references.All(reference => reference.GetProperty("conversation").GetString() == a)
                    && expected.SetEquals(references.Select(EventId)),
                    $"Le nouveau message {message.GetProperty("role").GetString()} cite les deux événements du fil Alizé Saphir.");
            }
            // The history search takes a topic. It must surface the original operator text, including
            // the marker that was never entered in the search field.
            var search = ui.Page.GetByRole(AriaRole.Searchbox, new() { Name = "Rechercher dans les conversations", Exact = true });
            await search.FillAsync("classeur");
            await search.PressAsync("Enter");
            var hit = ui.Page.Locator(".assistant-history-panel li").Filter(new() { HasText = first });
            await hit.GetByRole(AriaRole.Button, new() { Name = "Ouvrir " + first, Exact = true }).First.WaitForAsync();
            await hit.Locator("p").Filter(new() { HasText = first }).First.WaitForAsync();
            Require(await hit.Locator("p").Filter(new() { HasText = first }).CountAsync() > 0
                && !(await ui.Page.Locator(".assistant-history-panel").InnerTextAsync()).Contains("Trèfle Ambre", StringComparison.Ordinal),
                "La recherche par le sujet classeur affiche le passage original contenant Alizé Saphir.");
            await search.FillAsync("");
            await search.PressAsync("Enter");
            const string recall = "Conversation classeur ?";
            await ui.Page.Locator(".assistant-conversation-preferences summary").ClickAsync();
            await ui.Page.GetByLabel("Utiliser la mémoire dans cette conversation", new() { Exact = true }).CheckAsync();
            await Send(ui.Page, recall);
            var reply = thread.Locator(".assistant-msg.is-assistant").Last;
            var quote = reply.Locator(".assistant-conversation-source blockquote").Filter(new() { HasText = first });
            try { await quote.First.WaitForAsync(); }
            catch (TimeoutException error) { throw new InvalidDataException(await reply.InnerTextAsync(), error); }
            Require(!(await reply.InnerTextAsync()).Contains("Trèfle Ambre", StringComparison.Ordinal),
                "La réponse à « Conversation classeur ? » cite le marqueur exact du premier fil sans reprendre celui du second.");
            await Open(ui.Page, second).ClickAsync();
            await thread.GetByRole(AriaRole.Heading, new() { Name = second, Exact = true }).WaitForAsync();
            var kept = await Read(ui.App, b);
            Require(kept.Length == 2 && JsonElement.DeepEquals(kept[0], originalB[0]) && JsonElement.DeepEquals(kept[1], originalB[1])
                && !(await thread.InnerTextAsync()).Contains(continuation, StringComparison.Ordinal)
                && !(await thread.InnerTextAsync()).Contains(recall, StringComparison.Ordinal),
                "Le second fil conserve exactement ses messages et ses références après la reprise du premier.");
            Require(ui.Errors.IsEmpty && ui.ExternalRequests == 0, "L’interface termine sans erreur JavaScript ni requête extérieure.");
        }
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal async Task PrepareHistoryWebFixtureAsync(string pack, string directory, string? python)
        {
            RelaisKbzaTest = new(pack, directory, python);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await RelaisKbzaTest.PrepareRuntimeAsync(timeout.Token);
        }
    }
}
