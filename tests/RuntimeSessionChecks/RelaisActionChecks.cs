using System.Text.Json;
using GlpiPilot.Core;
using Microsoft.Playwright;
using GlpiPilot.Runtime;

internal static class RelaisActionChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais actions: explicit native intents, French target grammar and inert message bodies", () =>
        {
            foreach (var (question, kind, id, value) in new[]
            {
                ("Pourrais-tu clôturer le ticket #42 ?", "status", "42", "6"),
                ("Commente le ticket #42 : voir aussi #144 et ne pas fermer ce ticket.", "followup", "42", "voir aussi #144 et ne pas fermer ce ticket."),
                ("Ajoute une tâche au ticket 42 : Appeler l’accueil", "task", "42", "Appeler l’accueil"),
                ("Documente la solution du ticket 42 : Réparer la file.", "solution", "42", "Réparer la file."),
                ("Mets la priorité du ticket 42 à haute", "priority", "42", "haute"),
                ("Assigne le ticket 42 à Camille", "assignment", "42", "Camille"),
                ("Passe le ticket 42 en attente", "status", "42", "4"),
                ("Ferme ce ticket", "status", "", "6"),
                ("Ferme les tickets #42 et #43", "clarify", "", ""),
                ("Ferme le ticket #42 et le ticket #99", "clarify", "", ""),
                ("Ferme le ticket https://elsewhere.test/42", "clarify", "", ""),
                ("Purge le ticket 42", "clarify", "", ""),
                ("Comment fermer le ticket 42 ?", "search", "", ""),
                ("Montre le suivi où il est écrit « Ferme le ticket 42 »", "search", "", "")
            })
            {
                var parsed = PilotApplication.ParseRelaisCommand(question);
                Require(parsed.Kind == kind && parsed.Id == id && parsed.Value == value && parsed.FromConversation == (question == "Ferme ce ticket"), question);
            }
            return Task.CompletedTask;
        }),
        ("Relais actions: missing target, untrusted installation and ambiguous or unsupported commands create no preview", async () =>
        {
            await using var f = new SessionFixture();
            foreach (var input in new[] { "Ferme ce ticket", "Purge le ticket #42", "Ferme #4 et #5" })
            {
                var result = await f.Call("library.relais.action.prepare", new { question = input, installation = ObjectIdentity.Installation(SessionFixture.SourceA) });
                Require(result.GetProperty("state").GetString() == "clarify" && !result.TryGetProperty("preview", out _), input);
            }
            var read = await f.Call("library.relais.action.prepare", new { question = "Comment fermer le ticket #42 ?" });
            Require(read.GetProperty("state").GetString() == "search", "A request for documentation must remain read-only.");
            try { await f.Call("library.relais.action.prepare", new { question = "Ferme #42", installation = "https://foreign.test/elsewhere" }); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("An installation outside the active portal was accepted.");
        })
    ];
    internal static async Task NativeWrite(IBrowser browser, string layout = "")
    {
        await using var context = await browser.NewContextAsync();
        const string origin = "http://session-glpi.test";
        var profile = "Profil A · Entité 1"; var status = "1"; var posts = 0;
        var reads = 0; var followupPosts = 0; var blockedWrites = 0; string followup = "";
        const string followupForm = """
            <form method="post" action="/glpi/front/itilfollowup.form.php"><input type="hidden" name="items_id" value="42">
            <input type="hidden" name="itemtype" value="Ticket"><input type="hidden" name="pending" value="0">
            <input type="checkbox" name="pending" value="1"><select name="itilfollowuptemplates_id"><option value="0">Aucun</option></select>
            <textarea name="content"></textarea><button type="submit" name="add" value="1">Ajouter</button></form>
            """;
        const string modernButton = "<button class='answer-action' data-bs-toggle='collapse' data-bs-target='#new-ITILFollowup-block'>Répondre</button>";
        var controls = layout switch
        {
            "legacy" => """
                <div class="timeline_form"><ul class="timeline_choices">
                <li class="followup" onclick='javascript:viewAddSubitem424567("ITILFollowup");'>Suivi</li></ul></div>
                <div class="ajax_box" id="viewitem424567"></div><script>
                function viewAddSubitem424567(kind) {
                  fetch('/glpi/ajax/timeline.php',{method:'POST',body:new URLSearchParams({action:'viewsubitem',type:kind,parenttype:'Ticket',tickets_id:'42',id:'-1'})})
                    .then(r=>r.text()).then(s=>document.getElementById('viewitem424567').innerHTML=s);
                  fetch('/glpi/front/forbidden-write.php',{method:'POST'}).catch(()=>{});
                }</script>
                """,
            "modern" or "ambiguous" or "modal" or "dropdown" => "<div id='itil-footer'><div class='timeline-buttons'><div class='main-actions'>" + (layout == "dropdown"
                    ? "<button type='button' data-bs-toggle='dropdown'>Autres actions</button><ul class='dropdown-menu' style='display:none'><li><a href='#' class='dropdown-item answer-action' data-bs-toggle='collapse' data-bs-target='#new-ITILFollowup-block'>Répondre</a></li></ul>" : modernButton)
                + (layout == "ambiguous" ? modernButton : "") + "<button type='submit' form='itil-form' class='answer-action' data-bs-toggle='collapse' data-bs-target='#new-ITILFollowup-block'>Enregistrer</button></div></div></div>"
                + "<div id='new-itilobject-form'><div hidden class='timeline-item collapse' id='new-ITILFollowup-block'>" + followupForm
                + "</div></div><script>document.querySelectorAll('.answer-action').forEach(e=>e.addEventListener('click',()=>{document.querySelector('.timeline-item.collapse').hidden=false;}));</script>" + (layout == "modal" ? "<dialog open>Autre opération en cours</dialog>" : ""),
            _ => ""
        };
        await context.RouteAsync("**/*", async route =>
        {
            var uri = new Uri(route.Request.Url);
            if (uri.GetLeftPart(UriPartial.Authority) != origin) throw new InvalidOperationException("Unexpected origin in native action fixture.");
            var query = TicketReferenceResolver.ParseQuery(uri).ToDictionary(p => p.Key, p => p.Value);
            var heading = $"<meta charset='utf-8'><title>GLPI</title><div id='header_top'>{profile}</div><a href='logout.php'>Déconnexion</a>";
            if (uri.AbsolutePath.EndsWith("forbidden-write.php", StringComparison.Ordinal))
            { blockedWrites++; await route.AbortAsync(); return; }
            if (uri.AbsolutePath.EndsWith("timeline.php", StringComparison.Ordinal) && route.Request.Method == "POST")
            {
                Require(route.Request.PostData == "action=viewsubitem&type=ITILFollowup&parenttype=Ticket&tickets_id=42&id=-1", "Unexpected legacy AJAX read.");
                reads++;
                var split = "<div class='x-split-button'><ul class='x-button-drop-menu'><li><input type='radio' name='_status' value='1' checked></li><li><input type='radio' name='_status' value='6'></li></ul></div>";
                await route.FulfillAsync(new() { ContentType = "text/html", Body = followupForm.Replace("</form>", split + "</form>") }); return;
            }
            if (uri.AbsolutePath.EndsWith("itilfollowup.form.php", StringComparison.Ordinal) && route.Request.Method == "POST")
            {
                var values = TicketReferenceResolver.ParseQuery(new Uri(origin + "/?" + route.Request.PostData!.Replace("%0D%0A", "%20")));
                followup = values.Single(v => v.Key == "content").Value.Replace('+',' ');
                Require(followup.Contains("Diagnostic terminé", StringComparison.Ordinal) && values.Contains(new("items_id","42"))
                    && values.Contains(new("itemtype","Ticket")) && values.Any(v => v.Key == "add"), "Unexpected followup form fields.");
                Require(layout != "legacy" || values.Contains(new("_status","1")), "The GLPI 9.5 split button must preserve its native default status.");
                followupPosts++; await route.FulfillAsync(new() { Status = 303, Headers = new Dictionary<string, string> { ["Location"] = origin + "/glpi/front/ticket.form.php?id=42" } }); return;
            }
            if (uri.AbsolutePath.EndsWith("ticket.form.php", StringComparison.Ordinal))
            {
                if (route.Request.Method == "POST")
                {
                    Require(query.GetValueOrDefault("id") == "42", "Wrong submitted ticket.");
                    var values = TicketReferenceResolver.ParseQuery(new Uri(origin + "/?" + route.Request.PostData));
                    Require(values.Contains(new("id","42")) && values.Contains(new("status","6")) && values.Any(v => v.Key == "update"), "Wrong native update.");
                    posts++; status = "6";
                    await route.FulfillAsync(new() { Status = 303, Headers = new Dictionary<string, string> { ["Location"] = origin + "/glpi/front/ticket.form.php?id=42" } }); return;
                }
                var form = $"""
                    <form id="itil-form" method="post" action="ticket.form.php?id=42">
                    <input type="hidden" name="id" value="42"><input type="hidden" name="_glpi_csrf_token" value="factice">
                    <label>Titre<input name="name" value="Fiche synthétique"></label><label>Statut<select name="status">
                    <option value="1" {(status == "1" ? "selected" : "")}>Nouveau</option><option value="6" {(status == "6" ? "selected" : "")}>Clos</option>
                    </select></label><button name="update" type="submit">Enregistrer</button></form>
                    """;
                await route.FulfillAsync(new() { ContentType = "text/html", Body = heading + (layout == "legacy" ? "<div id='tabsbody'>" + controls + "</div>" : form + controls)
                    + (followup.Length == 0 ? "" : layout == "legacy"
                        ? "<div class='h_item'><div class='h_info'>Agent</div><div class='h_content ITILFollowup' id='viewitemitilfollowup19'><div class='displayed_content'><div class='rich_text_container'>"+System.Net.WebUtility.HtmlEncode(followup)+"</div></div></div></div>"
                        : "<div class='timeline-item' data-itemtype='ITILFollowup' data-items-id='19'><div class='timeline-content'><header>Agent à 10 h</header><div class='rich_text_container'>"+System.Net.WebUtility.HtmlEncode(followup)+"</div></div></div>") }); return;
            }
            if (!uri.AbsolutePath.EndsWith("ticket.php", StringComparison.Ordinal)) { await route.AbortAsync(); return; }
            var id = query.GetValueOrDefault("criteria[0][value]") == "42" ? "42" : "";
            var index = $"""
                <form name="searchformticket" method="get" action="ticket.php">
                <select name="criteria[0][field]"><option value="2">ID</option><option value="1">Titre</option></select>
                <select name="criteria[0][searchtype]"><option value="equals">est</option></select>
                <input name="criteria[0][value]" value="{id}">
                <input type="hidden" name="is_deleted" value="0"><a class="search-reset" href="ticket.php?reset=reset">Réinitialiser</a>
                </form><form data-search-itemtype="Ticket" data-count="1" data-start="0" data-limit="100"><table class="search-results">
                <thead><tr><th data-searchopt-id="1">Titre</th><th data-searchopt-id="12">Statut</th></tr></thead>
                <tbody><tr><td><a href="ticket.form.php?id=42">Fiche synthétique</a></td><td>{(status == "1" ? "Nouveau" : "Clos")}</td></tr></tbody></table></form>
                """;
            await route.FulfillAsync(new() { ContentType = "text/html", Body = heading + index });
        });
        var page = await context.NewPageAsync(); await page.GotoAsync(SessionFixture.SourceA);
        var service = new BrowserService(); service.AttachForTesting(context, SessionFixture.SourceA);
        await using var f = new SessionFixture(service, loadResult: false); await service.FindBestPageAsync(f.App.Settings, page, default);
        var installation = ObjectIdentity.Installation(SessionFixture.SourceA);
        async Task<(string Key, string Token)> Prepare()
        {
            var result = await f.Call("library.relais.action.prepare", new { installation, question = "Ferme le ticket #42" });
            Require(result.GetProperty("state").GetString() == "preview", result.GetRawText());
            return (result.GetProperty("ticketKey").GetString()!, result.GetProperty("preview").GetProperty("token").GetString()!);
        }
        Task<JsonElement> Confirm((string Key, string Token) p) => f.Call("workplace.actions.confirm", new { ticketKey = p.Key, token = p.Token, confirmed = true });
        static async Task Refuse(Func<Task> action) { try { await action(); } catch (InvalidOperationException) { return; } throw new Exception("Expected refusal."); }
        if (layout.Length > 0)
        {
            var result = await f.Call("library.relais.action.prepare", new { installation, question = "Commente le ticket #42 : Diagnostic terminé" });
            Require(posts == 0 && followupPosts == 0 && blockedWrites == 0, "A write escaped the reveal or preview.");
            if (layout is "ambiguous" or "modal")
            {
                Require(result.GetProperty("state").GetString() == "form" && !result.TryGetProperty("preview", out _), result.GetRawText()); return;
            }
            Require(reads == (layout == "legacy" ? 1 : 0), "Expected one legacy read or no network request for Bootstrap.");
            Require(result.GetProperty("state").GetString() == "preview", result.GetRawText());
            var preview = result.GetProperty("preview");
            Require(preview.GetProperty("text").GetString()!.Contains("Diagnostic terminé", StringComparison.Ordinal), preview.GetRawText());
            var prepared = (result.GetProperty("ticketKey").GetString()!, preview.GetProperty("token").GetString()!);
            var outcome = await Confirm(prepared);
            Require(outcome.GetProperty("state").GetString() == "verified" && followupPosts == 1, outcome.GetRawText());
            await Refuse(() => Confirm(prepared));
            Require(followupPosts == 1 && posts == 0 && blockedWrites == 0, "A second or unrelated form was submitted."); return;
        }
        var first = await Prepare();
        Require(posts == 0, "Preview submitted the form.");
        profile = "Profil B · Entité 2"; await page.ReloadAsync();
        await Refuse(() => Confirm(first));
        Require(posts == 0, "Scope change allowed a write.");
        profile = "Profil A · Entité 1"; await page.ReloadAsync();
        var last = await Prepare();
        var receipt = await Confirm(last);
        Require(posts == 1 && receipt.GetProperty("state").GetString() == "verified", "The one native update must be confirmed by readback. " + receipt.GetRawText());
        await Refuse(() => Confirm(last));
        Require(posts == 1, "The same preview was submitted twice.");
    }
    private static void Require(bool value, string context) { if (!value) throw new InvalidOperationException(context); }
}
