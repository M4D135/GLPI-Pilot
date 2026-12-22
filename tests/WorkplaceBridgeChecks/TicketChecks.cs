using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using static WorkAssert;

/// <summary>The ticket asked for, the ticket shown and the ticket written to are one number.</summary>
public static class WorkTicketChecks
{
    public static List<(string Name, Func<Task> Run)> Create()
    {
        var tests = new List<(string Name, Func<Task> Run)>();
        void Test(string name, Func<WorkFixture, Task> check) => tests.Add((name, async () => { await using var f = new WorkFixture(); await check(f); }));
        string Id(JsonElement view) => S(view.GetProperty("personal"), "id");
        Test("A number opens its ticket even after the rows moved", async f =>
        {
            var before = f.App.Revision; var moved = WorkFixture.SourceData();
            moved.Rows.Insert(0, new[] { "90", "Ticket arrivé entre-temps", "Nouveau", "Haute", "Réseau", "", "", "Nord" }); moved.ExpectedTotal = 5; f.App.LoadFixture(moved);
            var opened = await f.Call("workplace.ticket.open", new { rowIndex = 0, revision = before, ticketId = "42" });
            Check(Id(opened) == "42" && I(opened, "rowIndex") == 1 && S(opened, "listedNumber") == "42" && !opened.GetProperty("outsideList").GetBoolean());
        });
        Test("A number is read in every spelling and never replaced by another ticket", async f =>
        {
            foreach (var typed in new[] { "43", "#43", "n° 43", " 43 " }) Check(Id(await f.Call("workplace.ticket.open", new { ticketId = typed })) == "43", typed);
            await Refuse(() => f.Call("workplace.ticket.open", new { ticketId = "43 bis" }), "valide");
            await Refuse(() => f.Call("workplace.ticket.open", new { }), "Indiquez");
            var key = await f.Key(); await Refuse(() => f.Call("workplace.ticket.open", new { ticketKey = key, ticketId = "43" }), "43");
        });
        Test("A number absent from a live list opens the same GLPI and says so; a local copy refuses", async f =>
        {
            var opened = await f.Call("workplace.ticket.open", new { ticketId = "1 234" });
            Check(Id(opened) == "1234" && opened.GetProperty("outsideList").GetBoolean() && S(opened.GetProperty("personal"), "url") == WorkFixture.TicketUrl.Replace("42", "1234", StringComparison.Ordinal));
            f.App.LoadFixture(f.Source, new SnapshotDocument()); await Refuse(() => f.Call("workplace.ticket.open", new { ticketId = "9999" }), "pas dans cette liste");
        });
        Test("Opening many tickets asks nothing and loses no note, draft or pin", async f =>
        {
            var many = WorkFixture.SourceData(); many.Rows = Enumerable.Range(0, 40).Select(i => new[] { (100 + i).ToString(), "Ticket " + i, "Nouveau", "Haute", "Réseau", "", "", "Nord" }).ToList(); many.ExpectedTotal = 40; f.App.LoadFixture(many);
            for (var index = 0; index < 40; index++)
            {
                var opened = await f.Open(index); Check(!opened.TryGetProperty("replacement", out _) && Id(opened) == (100 + index).ToString());
                await f.Call("workplace.draft.save", new { ticketKey = S(opened.GetProperty("personal"), "key"), text = "Brouillon " + index });
            }
            var kept = WorkplaceStore.Load(Path.Combine(f.Folder, "workplace.json"));
            Check(kept.Tickets.Count == 40 && kept.Tickets.All(t => t.FollowupDraft.StartsWith("Brouillon", StringComparison.Ordinal)) && kept.OpenTicketKeys.Count == WorkplaceStore.MaximumOpenTickets);
        });
        Test("A sent action does not keep an empty dossier forever", _ =>
        {
            var document = new WorkplaceDocument();
            for (var index = 0; index < WorkplaceStore.MaximumTickets; index++)
                WorkplaceStore.Remember(document, new((index + 1).ToString(), WorkFixture.TicketUrl.Replace("42", (index + 1).ToString(), StringComparison.Ordinal)), "Essai", open: false).LastActionReceipt = "Envoi relu.";
            var added = WorkplaceStore.Remember(document, new("9001", WorkFixture.TicketUrl.Replace("42", "9001", StringComparison.Ordinal)), "Essai");
            Check(document.Tickets.Count == WorkplaceStore.MaximumTickets && document.Tickets.Contains(added)); return Task.CompletedTask;
        });
        Test("The list says how to sort its columns and where chosen tickets are now", async f =>
        {
            var list = await f.Call("records.list", new { revision = f.App.Revision, numbers = new[] { "44", "42", "777" } });
            var types = list.GetProperty("columnTypes").EnumerateArray().Select(value => value.GetString()).ToArray(); var rows = list.GetProperty("numberRows");
            Check(types[0] == "number" && types[1] == "text" && types[6] == "date" && I(rows, "44") == 2 && I(rows, "42") == 0 && !rows.TryGetProperty("777", out _));
        });
        Test("Kept dossiers are found by number and without accents", async f =>
        {
            await f.Open(3); var saved = await f.Call("workplace.ticket.list", new { saved = true, search = "etat personnalise" }); Check(I(saved, "total") == 1);
            Check(I(await f.Call("workplace.ticket.list", new { saved = true, search = "#45" }), "total") == 1);
        });
        Test("Composing adds under the text already written and never replaces it", async f =>
        {
            var key = await f.Key(); await f.Call("workplace.draft.save", new { ticketKey = key, text = "Écrit à la main." });
            var text = S(await f.Call("workplace.draft.compose", new { ticketKey = key, findings = "Constat ajouté" }), "text");
            Check(text.StartsWith("Écrit à la main.\n\n", StringComparison.Ordinal) && text.Contains("Constat ajouté", StringComparison.Ordinal));
            await f.Call("workplace.draft.save", new { ticketKey = key, text = new string('a', 19990) });
            await Refuse(() => f.Call("workplace.draft.compose", new { ticketKey = key, findings = "Constat ajouté" }), "Rien n’a été ajouté");
            Check(WorkplaceStore.Load(Path.Combine(f.Folder, "workplace.json")).Tickets.Single(t => t.Key == key).FollowupDraft.Length == 19990);
        });
        Test("A draft leaves only when GLPI showed the very same text", _ =>
        {
            const string marker = "\n\n[Référence GLPI Pilot : 0123456789ab]";
            Check(PilotApplication.SentDraft("Bonjour,\r\nposte remplacé." + marker, "Bonjour,\nposte remplacé. ") && PilotApplication.SentDraft("Bonjour", "Bonjour"));
            Check(!PilotApplication.SentDraft("Bonjour" + marker, "Bonjour Madame") && !PilotApplication.SentDraft("Résolu (identifiant 5)", "Bonjour") && !PilotApplication.SentDraft("", "")); return Task.CompletedTask;
        });
        Test("A rule is chosen among the measures of the source, and a new alert is announced once", async f =>
        {
            var measures = (await f.Call("alerts.measures", new { })).EnumerateArray().ToArray();
            var active = measures.Single(measure => S(measure, "key") == "active");
            Check(S(active, "label").Length > 0 && active.GetProperty("value").GetDouble() > 0 && measures.Any(measure => S(measure, "key") == "overdue-pending"));
            var rule = new AlertRule { Name = "Essai", MetricKey = S(active, "key"), Threshold = 0, RecoveryThreshold = -1, RequireComplete = false };
            await f.Call("alerts.rules", new { rules = new[] { rule } });
            await f.Call("alerts.evaluate", new { }); await f.Call("alerts.evaluate", new { });
            var opened = f.Events.Where(item => item.Name == "alerts.changed").Select(item => I(JsonSerializer.SerializeToElement(item.Data, PilotApplication.Json), "opened")).ToArray();
            Check(opened.SequenceEqual([1, 0]), string.Join(",", opened));
            Check((await f.Call("alerts.get", new { })).GetProperty("rules")[0].GetProperty("recoveryThreshold").GetDouble() == -1);
        });
        Test("Using the list leaves the synchronisation running", _ =>
        {
            foreach (var reading in new[] { "records.list", "records.cell", "records.export", "records.columns", "records.views", "records.saveView", "records.schema", "records.basket", "records.quality" }) Check(!PilotApplication.StopsSynchronisation(reading), reading);
            foreach (var replacing in new[] { "records.import", "records.file.close", "records.test.import", "records.test.exit", "collect.run", "sources.select", "cache.restore" }) Check(PilotApplication.StopsSynchronisation(replacing), replacing);
            return Task.CompletedTask;
        });
        return tests;
    }
}
