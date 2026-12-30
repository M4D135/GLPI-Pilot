// Calls the real calendar.tickets handler in a disposable Windows session.
// Every row is synthetic. No browser, external profile, or shared database.
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CalendarTickets
{
    public static async Task Run(string path)
    {
        if (File.Exists(path)) throw new ArgumentException("Expected a new output file");
        var cases = new List<object>();
        foreach (var source in new[] { "none", "browser", "file" })
        {
            await using var f = new SessionFixture(loadResult: false);
            var database = Path.GetFullPath(new LibraryPreferences().DatabasePath);
            if (!database.StartsWith(Path.GetFullPath(f.Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Calendar database outside the temporary workspace");
            const string home = "https://calendar.invalid/glpi/";
            var portal = home + "front/ticket.php";
            f.App.Settings.PortalUrl = portal;
            var d = SessionFixture.Data();
            d.Provenance.SourceKind = source;
            d.Provenance.RunId = "55555555555555555555555555555555";
            d.Provenance.ScopeFingerprint = source == "file" ? "file:" + new string('b', 64) : "scope-fictif";
            d.Provenance.RequestedUrl = d.SourceUrl = source == "file" ? "" : portal;
            d.Headers = new() { "ID", "Titre", "Statut", "Attribution", "Équipes", "Type", "Lieu", "Échéance", "Note" };
            d.Rows = new()
            {
                new[] { "41", "École 📅", "Nouveau", "Éloïse Martin;Luc Brun", "Nord", "Incident", "Salle A", "2026-10-25", "INTERNE" },
                new[] { "42", "Réseau", "Résolu", "Ana Test", "Sud", "Demande", "Salle B", "", "" },
                new[] { "43", "Courriel", "En attente", "Luc Brun;Luc Brun", "Nord;Sud", "", "", "", "" },
                new[] { "44", "Poste mobile", "Inconnu", "", "", "Demande", "Bâtiment C", "", "" },
                new[] { "45", "Doublon A", "Nouveau", "Ana Test", "Est", "", "", "", "" },
                new[] { "45", "Doublon B", "Nouveau", "Ana Test", "Est", "", "", "", "" },
                new[] { "46", "Archivage", "Clos", "", "", "", "", "", "" },
                new[] { "", "Sans identifiant", "Nouveau", "", "", "", "", "", "" },
            };
            var mapping = SessionFixture.MappingA();
            foreach (var (role, header) in new[] { ("assignee", "Attribution"), ("group", "Équipes"), ("type", "Type"), ("location", "Lieu"), ("due", "Échéance") })
                mapping.ColumnMappings[role] = header;
            // Configure the isolated source before loading it. Saving a changed
            // portal with mapping.save invalidates a live result by design.
            f.App.Settings.Dashboard = mapping;
            f.App.Settings.Sources.Single(s => s.Id == SessionFixture.ProfileA).Capture(f.App.Settings);
            if (source != "none") f.App.LoadSessionFixture(d);
            var rev = f.App.Revision;
            var calls = new List<object>();
            // Keep a single immutable copy of each full row, and compare the
            // rows and tickets aliases byte for byte before projecting pages.
            var catalog = new Dictionary<int, JsonElement>();
            async Task Read(object input)
            {
                f.Events.Clear();
                object? page = null;
                string? error = null;
                try
                {
                    var reply = await f.Call("calendar.tickets", input);
                    var rows = reply.GetProperty("rows");
                    if (rows.GetRawText() != reply.GetProperty("tickets").GetRawText())
                        throw new Exception("Different rows and tickets aliases");
                    var indices = new List<int>();
                    foreach (var row in rows.EnumerateArray())
                    {
                        var i = row.GetProperty("rowIndex").GetInt32();
                        indices.Add(i);
                        if (!catalog.TryAdd(i, row) && row.GetRawText() != catalog[i].GetRawText())
                            throw new Exception("Calendar row changed between reads");
                    }
                    page = new { indices, total = reply.GetProperty("total"), offset = reply.GetProperty("offset"),
                        limit = reply.GetProperty("limit"), revision = reply.GetProperty("revision"), sourceRevision = reply.GetProperty("sourceRevision") };
                }
                catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
                {
                    if (calls.Count == 0) throw;
                    error = e.Message;
                }
                var events = f.Events.Select(e => e.Name)
                    .Where(name => name is "calendar.changed" or "workplace.changed" or "session.changed" or "settings.changed").ToArray();
                calls.Add(new { input, page, error, events, delta = f.App.Revision - rev });
            }

            await Read(new { });
            if (source != "none" && !catalog.ContainsKey(0))
                throw new Exception($"Missing {source} ticket 41 in initial calendar.tickets (count {catalog.Count})");
            await Read(new { revision = rev - 1 });
            await Read(new { indices = Array.Empty<int>() });
            await Read(new { indices = new[] { 99 } });
            await Read(new { ticketSearch = new { revision = rev, search = "Réseau" } });
            await Read(new { unplanned = true, from = "2026-10-19", to = "2026-10-27", timeZoneId = "Europe/Paris" });
            if (source != "none")
            {
                var key = catalog[0].GetProperty("key").GetString();
                await Read(new { ticketKey = key });
                await Read(new { ticketKey = "absent" });
                await Read(new { revision = rev, indices = new[] { 3, 0, 3 }, rowIndex = 2 });
                await Read(new { rowIndex = 4 });
                await Read(new { rowIndex = 9 });
                await Read(new { scope = "mine" });
                await Read(new { technicians = new[] { "@unassigned" } });
                await Read(new { technicians = new[] { "LUC BRUN" } });
                await Read(new { search = "ecole" });
                await Read(new { search = "bâtiment" });
                await Read(new { search = "45" });
                await Read(new { limit = 2, offset = 1 });
                await Read(new { limit = 1, offset = 999 });
            }
            if (source == "browser")
            {
                var team = catalog[0].GetProperty("teamKeys").EnumerateArray().First().GetString();
                await Read(new { teams = new[] { team } });
                await Read(new { teams = new[] { "group:Absent" } });
                await Read(new { teams = new[] { team }, technicians = new[] { "ÉLOÏSE MARTIN" } });
                await Read(new { teams = new[] { "" } });
                await Read(new { technicians = false });
                await Read(new { indices = false });
                await Read(new { offset = -1 });
                await Read(new { limit = 2001 });
                await Read(new { unplanned = "true" });
                await Read(new { search = new string('a', 299) + "📅" });
                await Read(new { ticketSearch = false });
                await Read(new { ticketSearch = new { revision = rev - 1 } });
                await Read(new { ticketSearch = new { revision = rev, indices = new[] { 800 } } });
                await Read(new { ticketSearch = new { revision = rev, search = "INTERNE", selectedRows = new[] { 1 } } });
                await Read(new { ticketSearch = new { revision = rev, indices = new[] { 3, 0, 2 }, selectedRows = new[] { 2, 0 } } });
                await Read(new { ticketSearch = new { revision = rev, search = "INTERNE", offset = 1, limit = 1 } });
                await Read(new { ticketSearch = new { revision = rev, basketOnly = true } });
            }
            cases.Add(new { source, home, fingerprint = d.Provenance.ScopeFingerprint, run = d.Provenance.RunId,
                headers = d.Headers, rows = d.Rows, columns = mapping.ColumnMappings, revision = rev, catalog = catalog.Values, calls });
        }
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(cases,
            new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }));
    }
}
