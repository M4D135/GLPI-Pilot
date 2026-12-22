using GlpiPilot.Core;
using Microsoft.Playwright;

/// <summary>The same private follow-up in the page of each GLPI, read by the reader of the application in a real browser.</summary>
internal static class NativeTickets
{
    private const string InternalOnly = "Cette entrée est &quot;interne&quot; (visible seulement par les techniciens)";

    // The structure of each published GLPI: inc/commonitilobject.class.php 9.5.13, timeline.html.twig and timeline_item_header.html.twig 10.0.18, 11.0.14 and 12.0.3.
    private static readonly (string Version, Func<string, bool, string> Item)[] Versions =
    [
        ("9.5", (text, hidden) => $"""
            <div class="h_item"><div class="h_content ITILFollowup"><div class="displayed_content"><div class="h_controls">{(hidden ? "<span class='private'><i class='fas fa-lock control_item' title='Privé'></i><span class='sr-only'>Privé</span></span>" : "")}</div>
            <div class="item_content"><div class="rich_text_container">{text}</div></div></div></div></div>
            """),
        ("10", (text, hidden) => Modern(text, hidden ? "<span class=\"is-private ms-2\" title=\"Privé\"><i class=\"ti ti-lock\" aria-label=\"Privé\"></i></span>" : "")),
        ("11", (text, hidden) => Modern(text, hidden ? $"<span class=\"is-private ms-2\" title=\"{InternalOnly}\"><i class=\"ti ti-eye-off\" aria-label=\"Privé\"></i></span>" : "", hidden ? "private-item" : "")),
        ("12", (text, hidden) => Modern(text, hidden ? $"<span class=\"is-private ms-2\" title=\"{InternalOnly}\"><i class=\"ti ti-eye-off\" aria-hidden=\"true\"></i><span class=\"visually-hidden\">Privé</span></span>" : "", hidden ? "private-item" : ""))
    ];

    private static string Modern(string text, string mark, string item = "") => $"""
        <div class="timeline-item mb-3 {item} ITILFollowup" data-itemtype="ITILFollowup" data-items-id="7"><div class="timeline-content card"><div class="timeline-header"><span>Créé</span>{mark}</div>
        <div class="read-only-content"><div class="rich_text_container">{text}</div></div></div></div>
        """;

    internal static async Task<List<Nest>> ReadAsync(IBrowser browser)
    {
        var read = new List<Nest>();
        foreach (var (version, item) in Versions)
        {
            var id = (907100 + read.Count).ToString();
            var url = RelaisResponseBrowser.TicketUrl(id);
            var html = $"""
                <!doctype html><html lang="fr"><title>GLPI</title><style>.visually-hidden,.sr-only{"{"}position:absolute;width:1px;height:1px;overflow:hidden{"}"}</style><a href="/glpi/front/logout.php">Déconnexion</a>
                <form id="itil-form" method="post" action="{url}"><input name="id" type="hidden" value="{id}"><div class="form-field"><label for="name">Titre</label><div class="field-container"><input id="name" name="name" value="Imprimante du quai Merisier muette"></div></div></form>
                <div class="timeline_history" id="treatment-timeline">{item("Le pilote de l'imprimante a été réinstallé depuis le coffre Zibeline.", true)}{item("Le câble de l'imprimante a été remplacé par celui de la réserve Merisier.", false)}</div></html>
                """;
            await using var context = await browser.NewContextAsync();
            await context.RouteAsync("**/*", route => route.Request.Url == url ? route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = html }) : route.AbortAsync());
            await using var service = new BrowserService(); service.AttachForTesting(context, SessionFixture.SourceA);
            var settings = new AppSettings { PortalUrl = SessionFixture.SourceA, BrowserChannel = "msedge", TimeoutSeconds = 7, DetailTimeoutSeconds = 8, TicketDetails = new() };
            var rows = (await service.ReadTicketDetailsAsync(new(id, url), settings, null, CancellationToken.None)).Sections.Single(section => section.Kind == "timeline").Data.Rows;
            if (rows.Count != 2) throw new InvalidOperationException($"GLPI {version} : {rows.Count} suivis lus au lieu de 2.");
            read.Add(Nest.Of("un suivi privé, tel que GLPI " + version + " l'affiche", 100 + read.Count, rows));
        }
        return read;
    }
}
