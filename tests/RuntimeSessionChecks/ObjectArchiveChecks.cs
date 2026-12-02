using GlpiPilot.Core;
using Microsoft.Playwright;

internal static class ObjectArchiveChecks
{
    internal static async Task ArchiveAndResume(IBrowser browser)
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        const string baseUrl = "http://session-glpi.test/glpi/front/computer.php";
        var duplicate = true;
        var legacy = false;
        await context.RouteAsync("**/*", async route =>
        {
            var url = new Uri(route.Request.Url);
            if (route.Request.Method != "GET" || url.Host != "session-glpi.test")
                throw new InvalidOperationException("Unexpected fixture request");
            if (url.AbsolutePath.EndsWith("computer.form.php", StringComparison.Ordinal))
            {
                var id = url.Query["?id=".Length..];
                await route.FulfillAsync(new() { ContentType = "text/html", Body = $"""
                    <!doctype html><meta charset=utf-8><form action='computer.form.php' method=post>
                    <input type=hidden name=id value='{id}'>
                    <label>Numéro de série<input name=serial value='SN-{id}'></label>
                    <label>Clé API<input name=api_key value='identifiant-test-exclu'></label>
                    <label>Mot de passe<input name=password type=password value='identifiant-test-exclu'></label></form>
                    """ });
                return;
            }
            var second = url.Query == "?start=2";
            var ids = second ? new[] { duplicate ? 2 : 3 } : [1, 2];
            var rows = string.Join("", ids.Select(id => $"<tr><td><a href='computer.form.php?id={id}'>Poste {id}</a></td><td>Atelier</td><td>valeur-factice-exclue</td></tr>"));
            if (legacy)
            {
                await route.FulfillAsync(new() { ContentType = "text/html", Body = $"""
                    <!doctype html><meta charset=utf-8><div id=header_top>Technicien · Entité synthétique
                    <nav><a href='computer.php'>Ordinateurs</a><a href='logout.php'>Quitter</a></nav></div>
                    <table class=tab_cadre_pager><tr><td class=b>Affichage de {(second ? 3 : 1)} à {(second ? 3 : 2)} sur 3</td>
                    <td><select name=glpilist_limit><option selected value=2>2</option></select></td></tr></table>
                    <table class=tab_cadrehov><thead><tr><th>Nom</th><th>Lieu</th><th>Mot de passe</th></tr></thead><tbody>{rows}</tbody></table>
                    """ });
                return;
            }
            await route.FulfillAsync(new() { ContentType = "text/html", Body = $"""
                <!doctype html><meta charset=utf-8><title>GLPI</title><div id=header_top>Technicien · Entité synthétique
                <nav><a href='computer.php'>Ordinateurs</a><a href='logout.php'>Quitter</a><a href='computer.php?purge=1'>Ignorer</a></nav></div>
                <form data-search-itemtype=Computer data-start='{(second ? 2 : 0)}' data-count=3 data-limit=2>
                <table class=search-results><thead><tr><th>Nom</th><th>Lieu</th><th>Mot de passe</th></tr></thead><tbody>{rows}</tbody></table></form>
                """ });
        });
        await page.GotoAsync(SessionFixture.SourceA);
        var service = new BrowserService();
        service.AttachForTesting(context, SessionFixture.SourceA);
        await using var fixture = new SessionFixture(service);
        var settings = fixture.App.Settings.Copy();
        var store = new TicketLibraryStore(Path.Combine(fixture.Root, "objects-test.sqlite"));
        var installation = ObjectIdentity.Installation(settings.PortalUrl);
        var modules = await service.DiscoverObjectModulesAsync(settings, default);
        Ensure(modules.Length == 1 && modules[0].Key == "computer", "menu scope");
        try
        {
            await service.ArchiveObjectModuleAsync(settings, "computer", store, false, _ => { }, default);
            throw new Exception("Duplicate page unexpectedly committed");
        }
        catch (InvalidDataException e) when (e.Message.Contains("répété", StringComparison.Ordinal)) { }
        var state = (await store.ObjectArchiveListAsync(installation, default)).Single();
        Ensure(state.Records == 2 && !state.Complete, "atomic checkpoint");
        duplicate = false;
        await service.ArchiveObjectModuleAsync(settings, "computer", store, false, _ => { }, default);
        state = (await store.ObjectArchiveListAsync(installation, default)).Single();
        Ensure(state.Records == 3 && state.Complete, "resumed range");
        var rows = await store.FindObjectsAsync(installation, "computer", "Atelier", 0, default);
        Ensure(rows.Count == 3 && rows.All(x => x.Headers.Length == 2 && x.Cells.Length == 2), "archived public columns");
        Ensure((await store.FindObjectsAsync(installation, "computer", "factice", 0, default)).Count == 0, "credential header");
        Ensure((await store.FindObjectsAsync("http://different.invalid", "computer", "", 0, default)).Count == 0, "installation boundary");
        await service.ArchiveObjectModuleAsync(settings, "computer", store, true, _ => { }, default, includeFields: true);
        var detailed = (await store.FindObjectsAsync(installation, "computer", "SN-2", 0, default)).Single();
        Ensure(detailed.Id == "2" && detailed.Fields.Single().Value == "SN-2", "detail form fields");
        Ensure((await store.FindObjectsAsync(installation, "computer", "identifiant-test-exclu", 0, default)).Count == 0, "detail secret excluded");

        var export = Path.Combine(fixture.Root, "objects.jsonl");
        Ensure(await store.ExportObjectArchiveAsync(installation, "computer", export, default) == 3, "portable export count");
        var records = File.ReadAllLines(export);
        Ensure(records.Length == 5 && !records.Any(line => line.Contains("test-exclu", StringComparison.Ordinal)), "portable records");
        legacy = true;
        var runtime = await fixture.Call("objects.collect", new { module = "computer", restart = true });
        Ensure(runtime.GetProperty("completed").GetInt32() == 1, "GLPI 9.5 Standard runtime path");
        var search = await fixture.Call("objects.search", new { module = "computer", text = "Atelier" });
        Ensure(search.GetProperty("rows").GetArrayLength() == 3, "Standard paginated archive");
        var ticket = new TicketReference("42", installation + "/front/ticket.form.php?id=42");
        var doc = new TicketObservedItem { Kind = "document", Identity = "17", Title = "Manuel.pdf", Url = installation + "/front/document.send.php?docid=17&tickets_id=42" };
        var detail = new TicketDetailResult { Ticket = ticket, ObservedItems = [doc] };
        await store.SaveDetailAsync(new() { Ticket = ticket }, detail, new() { Complete = true }, "fixture-reader");
        var batch = await store.DocumentRefsAsync(installation, "", default);
        var attachment = batch.Items.Single();
        Ensure(attachment.Document.Identity == "17" && attachment.Ticket == ticket && batch.Cursor.Length > 0, "ticket links in SQLite");
        Ensure((await store.DocumentRefsAsync(installation, batch.Cursor, default)).Items.Count == 0, "keyset cursor");
        var folder = Path.Combine(fixture.Root, "files");
        Directory.CreateDirectory(folder);
        var downloads = 0;
        Task Download(string file, CancellationToken token) { downloads++; return File.WriteAllTextAsync(file, "document fictif", token); }
        Ensure(await GlpiAttachmentArchive.SaveAsync(folder, attachment, Download, default), "first download");
        Ensure(!await GlpiAttachmentArchive.SaveAsync(folder, attachment, Download, default) && downloads == 1, "verified resume");
        File.WriteAllText(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Single(), "donnée modifiée");
        Ensure(await GlpiAttachmentArchive.SaveAsync(folder, attachment, Download, default) && downloads == 2, "tampered file repaired");
        Ensure(!await GlpiAttachmentArchive.SaveAsync(folder, attachment, Download, default) && downloads == 2, "repaired copy reusable");
        try { _ = BrowserService.ObjectListUrl(baseUrl, "../logout"); throw new Exception("Unexpected action route"); }
        catch (InvalidDataException) { }
    }

    private static void Ensure(bool condition, string context)
    { if (!condition) throw new InvalidOperationException("Object archive fixture: " + context); }
}
