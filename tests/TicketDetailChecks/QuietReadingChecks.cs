using System.Collections.Concurrent;
using System.Net;
using System.Text;
using GlpiPilot.Core;
using Microsoft.Playwright;

/// <summary>Two real local servers: GLPI, and a site that a message of a ticket names. The second must never learn that the ticket was read.</summary>
internal static class QuietReadingChecks
{
    private const string Pixel = "/pixel.gif", Icon = "/glpi/pics/logo.gif", SignIn = "/connexion", SignInPicture = "/connexion.gif";

    internal static IEnumerable<(string Name, Func<Task> Run)> Cases(IBrowser browser, string html)
    {
        yield return ("Lecture : aucun autre site n’est prévenu par les images, cadres et médias d’un message", () => Quiet(browser, html));
        yield return ("Lecture : la connexion sur un autre site garde ses images, puis la fiche redevient muette", () => SignedInElsewhere(browser, html));
        yield return ("Lecture : le Firefox du pack refuse les images des autres sites", () => FirefoxRefuses());
    }

    private static async Task Quiet(IBrowser browser, string html)
    {
        using var other = new Site(_ => (200, "image/gif", ""));
        using var glpi = new Site(path => Ticket(path, html, other.Origin));
        await using var context = await browser.NewContextAsync();
        // The same page, opened without the application: it does tell the other site.
        var plain = await context.NewPageAsync(); await plain.GotoAsync(glpi.Origin + "/glpi/front/ticket.form.php?id=42"); await other.VisitedAsync(Pixel);
        await plain.CloseAsync(); other.Visits.Clear(); glpi.Visits.Clear();
        await ReadAsync(context, glpi.Origin);
        Require(other.Visits.IsEmpty, "Autre site prévenu : " + string.Join(", ", other.Visits));
        Require(glpi.Visits.Contains(Icon), "Les images de GLPI ne se chargent plus.");
    }

    private static async Task SignedInElsewhere(IBrowser browser, string html)
    {
        var signed = false; string back = "";
        using var other = new Site(path =>
        {
            if (path != SignIn) return (200, "image/gif", "");
            signed = true;
            return (200, "text/html", $"<!doctype html><title>Connexion</title><img src='{SignInPicture}'><script>addEventListener('load',()=>setTimeout(()=>location.replace('{back}'),50))</script>");
        });
        using var glpi = new Site(path => !signed && path.StartsWith("/glpi/front/ticket.form.php", StringComparison.Ordinal) ? (302, other.Origin + SignIn, "") : Ticket(path, html, other.Origin));
        back = glpi.Origin + "/glpi/front/ticket.form.php?id=42";
        await using var context = await browser.NewContextAsync();
        await ReadAsync(context, glpi.Origin);
        Require(other.Visits.Contains(SignInPicture), "La page de connexion a perdu ses images.");
        Require(other.Visits.All(path => path is SignIn or SignInPicture), "Autre site prévenu après la connexion : " + string.Join(", ", other.Visits));
    }

    private static async Task FirefoxRefuses()
    {
        Require(BrowserService.FirefoxPreferences(false)["permissions.default.image"] is 3, "Firefox charge les images des autres sites.");
        // The real browser, when the machine has it.
        if (Environment.GetEnvironmentVariable("GLPI_TEST_FIREFOX") != "1") return;
        using var other = new Site(_ => (200, "image/gif", ""));
        using var glpi = new Site(path => path == Icon ? (200, "image/gif", "") : (200, "text/html", $"<!doctype html><title>Essai</title><img src='{Icon}'><img src='{other.Origin.Replace("127.0.0.1", "localhost")}{Pixel}'>"));
        using var playwright = await Playwright.CreateAsync();
        var profile = Path.Combine(Path.GetTempPath(), "glpi-firefox-" + Guid.NewGuid().ToString("N"));
        await using (var context = await playwright.Firefox.LaunchPersistentContextAsync(profile, new() { Headless = true, FirefoxUserPrefs = BrowserService.FirefoxPreferences(true) }))
        {
            await (await context.NewPageAsync()).GotoAsync(glpi.Origin); await glpi.VisitedAsync(Icon); await Task.Delay(500);
        }
        Directory.Delete(profile, true);
        Require(other.Visits.IsEmpty, "Firefox a prévenu l’autre site : " + string.Join(", ", other.Visits));
    }

    private static (int, string, string) Ticket(string path, string html, string other) => path == Icon ? (200, "image/gif", "")
        : path.StartsWith("/glpi/front/ticket.form.php", StringComparison.Ordinal) ? (200, "text/html", html.Replace("<section id=\"timeline\">",
            $"<img src='{Icon}'><img src='{other}{Pixel}'><iframe src='{other}/cadre'></iframe><video src='{other}/film.mp4' preload='auto'></video><p style=\"background-image:url('{other}/fond.gif')\">Message</p><section id=\"timeline\">", StringComparison.Ordinal))
        : (200, "text/html", "<!doctype html><title>GLPI</title>");

    private static async Task ReadAsync(IBrowserContext context, string origin)
    {
        await using var service = new BrowserService(); service.AttachForTesting(context, origin + "/glpi/front/ticket.php");
        var settings = new AppSettings { PortalUrl = origin + "/glpi/front/ticket.php", TimeoutSeconds = 7, DetailTimeoutSeconds = 8, TicketDetails = new() };
        var detail = await service.ReadTicketDetailsAsync(new("42", origin + "/glpi/front/ticket.form.php?id=42"), settings, null, CancellationToken.None);
        Require(detail.Sections.Count > 0, "La fiche n’a pas été lue.");
        await Task.Delay(500); // A late image would arrive now.
    }

    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

    private sealed class Site : IDisposable
    {
        private readonly HttpListener listener = new();
        internal string Origin { get; }
        internal ConcurrentQueue<string> Visits { get; } = new();

        /// <summary>Answers each path with a status, a type (or the address of a redirection), and a body.</summary>
        internal Site(Func<string, (int Status, string Type, string Body)> answer)
        {
            var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); free.Start(); var port = ((IPEndPoint)free.LocalEndpoint).Port; free.Stop();
            Origin = "http://127.0.0.1:" + port;
            listener.Prefixes.Add(Origin + "/"); listener.Prefixes.Add("http://localhost:" + port + "/"); listener.Start();
            _ = Task.Run(async () =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext visit;
                    try { visit = await listener.GetContextAsync(); } catch (Exception error) when (error is HttpListenerException or ObjectDisposedException) { return; }
                    var path = visit.Request.Url!.PathAndQuery;
                    if (path != "/favicon.ico") Visits.Enqueue(path);
                    var (status, type, body) = answer(path);
                    visit.Response.StatusCode = status;
                    if (status == 302) visit.Response.RedirectLocation = type; else visit.Response.ContentType = type;
                    try { visit.Response.Close(Encoding.UTF8.GetBytes(body), true); } catch (HttpListenerException) { }
                }
            });
        }

        internal async Task VisitedAsync(string path)
        {
            for (var wait = 0; wait < 100 && !Visits.Contains(path); wait++) await Task.Delay(50);
            Require(Visits.Contains(path), "Visite attendue : " + path);
        }

        public void Dispose() => listener.Close();
    }
}
