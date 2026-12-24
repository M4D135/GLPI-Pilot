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
        yield return ("Lecture : le Firefox du pack refuse les images des autres sites", () => FirefoxRefuses(html));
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

    // As GLPI does, the messages come after the page. The pack ships Firefox; the machine of the checks may not have it.
    private static async Task FirefoxRefuses(string html)
    {
        if (Environment.GetEnvironmentVariable("GLPI_TEST_FIREFOX") != "1") { Console.WriteLine("SKIP Firefox absent : GLPI_TEST_FIREFOX=1 lance cet essai."); return; }
        using var other = new Site(_ => (200, "image/gif", ""));
        using var glpi = new Site(path => Ticket(path, html, other.Origin, late: true));
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Firefox.LaunchAsync();
        await using var context = await browser.NewContextAsync();
        var plain = await context.NewPageAsync(); await plain.GotoAsync(glpi.Origin + "/glpi/front/ticket.form.php?id=42"); await other.VisitedAsync(Pixel);
        await plain.CloseAsync(); other.Visits.Clear(); glpi.Visits.Clear();
        await ReadAsync(context, glpi.Origin, BrowserChannels.Firefox);
        Require(other.Visits.IsEmpty, "Firefox a prévenu l’autre site : " + string.Join(", ", other.Visits));
        Require(glpi.Visits.Contains("/glpi/front/ticket.form.php?id=42"), "La fiche n’a pas été ouverte.");
    }

    private static (int, string, string) Ticket(string path, string html, string other, bool late = false) => path == Icon ? (200, "image/gif", "")
        : path.StartsWith("/glpi/front/ticket.form.php", StringComparison.Ordinal) ? (200, "text/html", html.Replace("<section id=\"timeline\">",
            (late ? "<div id='message'></div><script>document.querySelector('#message').innerHTML=atob('" + Convert.ToBase64String(Encoding.UTF8.GetBytes(Message(other))) + "')</script>" : Message(other)) + "<section id=\"timeline\">", StringComparison.Ordinal))
        : (200, "text/html", "<!doctype html><title>GLPI</title>");

    private static string Message(string other) =>
        $"<img src='{Icon}'><img src='{other}{Pixel}'><iframe src='{other}/cadre'></iframe><video src='{other}/film.mp4' preload='auto'></video><p style=\"background-image:url('{other}/fond.gif')\">Message</p>";

    private static async Task ReadAsync(IBrowserContext context, string origin, string channel = "msedge")
    {
        await using var service = new BrowserService(); service.AttachForTesting(context, origin + "/glpi/front/ticket.php", channel);
        var settings = new AppSettings { PortalUrl = origin + "/glpi/front/ticket.php", BrowserChannel = channel, TimeoutSeconds = 7, DetailTimeoutSeconds = 8, TicketDetails = new() };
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
            listener.Prefixes.Add(Origin + "/"); listener.Start();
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
