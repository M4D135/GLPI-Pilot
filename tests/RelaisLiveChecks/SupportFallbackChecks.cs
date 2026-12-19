using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

// Empty library: the technician's support question falls back to GLPI titles,
// which the native "contains" criterion matches as one contiguous substring.
internal static class SupportFallbackChecks
{
    internal static async Task RunAsync(IBrowser browser)
    {
        const string source = "https://glpi-fallback.invalid/glpi/front/ticket.php";
        var tickets = new (string Id, string Title)[] { ("71", "Kyocera FS-2100 : bourrage papier dans le bac 2"),
            ("72", "Imprimante Kyocera hors ligne"), ("73", "Écran noir au démarrage") };
        var titleSearches = new List<string>(); var details = new List<string>(); bool renamed = false;
        static string H(string s) => WebUtility.HtmlEncode(s);
        static string N(string s) => new string(s.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
        static string Select(string name, string selected, params (string Key, string Label)[] options) => "<select name='" + H(name) + "'>"
            + string.Concat(options.Select(o => "<option value='" + H(o.Key) + "' " + (o.Key == selected ? "selected" : "") + ">" + H(o.Label) + "</option>")) + "</select>";
        await using var context = await browser.NewContextAsync();
        await context.RouteAsync("**/*", async r =>
        {
            var uri = new Uri(r.Request.Url);
            if (r.Request.Method != "GET" || uri.Host != "glpi-fallback.invalid") { await r.AbortAsync(); throw new Exception("Unexpected external request"); }
            var query = TicketReferenceResolver.ParseQuery(uri).ToDictionary(p => p.Key, p => p.Value);
            string Q(int i, string part) => query.GetValueOrDefault("criteria[" + i + "][" + part + "]") ?? "";
            const string header = "<div id='header_top'>Profil Technicien · Entité Nord</div>";
            if (uri.AbsolutePath.EndsWith("ticket.form.php"))
            {
                var id = query["id"]; details.Add(id);
                var title = renamed && id == "71" ? "Autre incident au démarrage" : tickets.Single(t => t.Id == id).Title;
                await r.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = $$"""
                    <!doctype html><meta charset=utf-8><title>Ticket fixture</title>{{header}}<a href='logout.php'>Déconnexion</a>
                    <div id=itil-form role=tabpanel><form name=form action='ticket.form.php?id={{id}}'>
                    <input type=hidden name=id value='{{id}}'><label for=name>Titre</label><input id=name name=name value='{{H(title)}}'>
                    <label for=content>Description</label><textarea id=content name=content>Procédure appliquée au ticket {{id}}</textarea></form></div>
                    """ }); return;
            }
            if (!uri.AbsolutePath.EndsWith("ticket.php")) { await r.AbortAsync(); return; }
            var count = Math.Max(1, query.Keys.Count(p => p.EndsWith("[field]")));
            var controls = ""; var rows = tickets.AsEnumerable();
            for (var i = 0; i < count; i++)
            {
                var prefix = "criteria[" + i + "]"; var field = Q(i, "field"); var value = Q(i, "value");
                if (field == "") { field = "12"; value = "notold"; }
                controls += Select(prefix + "[field]", field, ("1", "Titre"), ("2", "ID"), ("12", "Statut"));
                if (i > 0) controls += Select(prefix + "[link]", Q(i, "link"), ("AND", "Et"));
                controls += Select(prefix + "[searchtype]", Q(i, "searchtype") is { Length: > 0 } op ? op : "equals", field switch
                    { "1" => [("contains", "contient")], "2" => [("contains", "est")], _ => [("equals", "est")] });
                controls += field == "12" ? Select(prefix + "[value]", value, ("all", "Tous"), ("notold", "Actifs"), ("old", "Résolus et clos"), ("5", "Résolu"), ("6", "Clos"))
                    : "<input name='" + prefix + "[value]' value='" + H(value) + "'>";
                // GLPI "contains": one contiguous, case- and accent-insensitive substring.
                if (field == "1") { titleSearches.Add(value); rows = rows.Where(t => N(t.Title).Contains(N(value))).ToArray(); }
                if (field == "2") rows = rows.Where(t => t.Id == value).ToArray();
            }
            var found = rows.ToArray();
            await r.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = "<!doctype html><meta charset=utf-8>" + header
                + "<form name=searchformticket method=get action='ticket.php'>" + controls + "<input name=is_deleted type=hidden value=0><a class=search-reset href='ticket.php?reset=reset'>Recommencer</a></form>"
                + "<form data-search-itemtype=Ticket data-start=0 data-limit=30 data-count=" + found.Length + "><table class=search-results><thead><tr><th data-searchopt-id=1>Titre</th><th data-searchopt-id=12>Statut</th></tr></thead><tbody>"
                + string.Concat(found.Select(t => "<tr><td><a href='ticket.form.php?id=" + t.Id + "'>" + H(t.Title) + "</a></td><td>Clos</td></tr>")) + "</tbody></table></form>" });
        });
        var anchor = await context.NewPageAsync(); await anchor.GotoAsync(source);
        var service = new BrowserService(); service.AttachForTesting(context, source);
        var settings = new AppSettings { PortalUrl = source, BrowserChannel = "msedge", DetailTimeoutSeconds = 6, ListTimeoutSeconds = 6, TimeoutSeconds = 6 };
        var oldRoot = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_ROOT"); var oldMode = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_MODE");
        var scratch = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-SupportFallback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", "1"); Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", scratch);
            await using var app = new PilotApplication(new AgentJourney.NoDialogs(), (_, _) => { }, settings, service);
            async Task<JsonElement> Call(string name, object input) => JsonSerializer.SerializeToElement(await app.ExecuteAsync(name, JsonSerializer.SerializeToElement(input)), PilotApplication.Json);
            if (!(await Call("relais.agent.status", new { })).GetProperty("available").GetBoolean()) throw new Exception("Live assistant unavailable.");
            var failures = new List<string>();
            async Task Ask(string question, string expected, int searches, string label, bool sheets = true)
            {
                titleSearches.Clear(); details.Clear();
                var reply = await Call("relais.agent.ask", new { question, reasoning = "fast", modelId = RelaisModelCatalog.ExpertId, sheets });
                var cited = reply.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("ticketId").GetString()).ToArray();
                var leads = reply.TryGetProperty("similar", out var similar) ? similar.EnumerateArray().ToArray() : [];
                var titleOnly = leads is [var match] && match.GetProperty("ticket").GetProperty("id").GetString() == expected
                    && match.GetProperty("passages").EnumerateArray().ToArray() is [var passage] && passage.GetProperty("section").GetString() == "Titre du ticket"
                    && passage.GetProperty("texte").GetString() == tickets.Single(t => t.Id == expected).Title;
                var points = reply.GetProperty("points").EnumerateArray().ToArray();
                // Since 5.9.9 OpenCode alone writes: without it the reply has no text, says why and keeps what was verified.
                var unwritten = reply.GetProperty("answer").GetString() == "" && reply.TryGetProperty("draftIssue", out var issue)
                    && issue.ValueKind == JsonValueKind.String && issue.GetString()!.Length > 0;
                var guidance = unwritten && (sheets ? points is [var point] && point.GetProperty("sheet").GetProperty("title").GetString() == "Bourrage papier"
                    : points.Length == 0);
                if (cited.Length != 0 || !titleOnly || !guidance
                    || titleSearches.Count != searches || details.Distinct().Count() > 2
                    || titleSearches.Any(value => value.Contains(' ')) || details.Contains("73"))
                {
                    // Every question is asked before the check fails, so that one run reports each of them.
                    failures.Add(label + " · recherches de titre [" + string.Join(" | ", titleSearches) + "], fiches lues [" + string.Join(",", details) + "], tickets cités [" + string.Join(",", cited) + "], pistes [" + string.Join(",", leads.Select(m => m.GetProperty("ticket").GetProperty("id").GetString())) + "]"
                        // The assistant's own steps tell whether a search came back empty or another phase searched again.
                        + " · étapes [" + (reply.TryGetProperty("steps", out var steps) ? string.Join(" | ", steps.EnumerateArray().Select(step => step.GetRawText())) : "") + "] · réponse " + reply.GetRawText());
                    return;
                }
                Console.WriteLine("PASS Support fallback · " + label);
            }
            // Since 5.8, a question asked without a ready model is answered by quoting verified tickets
            // (AnswerRelaisTicketQuotesAsync). Since 5.9.20 a title ends the search only when it names a failure in general words:
            // « bourrage papier » is one, and the make stands for the word « imprimante », absent from this title: one search is enough.
            await Ask("Mon imprimante Kyocera ne fonctionne plus, bourrage papier dans le bac", "71", 1, "the first distinctive title term finds the closed ticket and ends the search");
            await Ask("Bourrage persistant sur la Kyocera, je n’arrive pas à imprimer", "71", 1, "the failure named in the title stops the search before the remaining words");
            await Ask("Mon imprimante Kyocera ne fonctionne plus, bourrage papier dans le bac", "71", 1, "without a sheet, only the matching ticket title is shown", sheets: false);
            // A title visible in the list can change before the detail is read.
            renamed = true;
            var changed = await Call("relais.agent.ask", new { question = "Bourrage persistant sur la Kyocera, je n’arrive pas à imprimer", reasoning = "fast", modelId = RelaisModelCatalog.ExpertId });
            if (changed.GetProperty("similar").EnumerateArray().Any(card => card.GetProperty("ticket").GetProperty("id").GetString() == "71"))
                failures.Add("the obsolete title is shown despite the live detail change");
            else Console.WriteLine("PASS Support fallback · a renamed ticket cannot contribute its obsolete title");
            if (failures.Count > 0) throw new Exception(string.Join(" ‖ ", failures));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", oldMode); Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", oldRoot);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(scratch, true);
        }
    }
}
