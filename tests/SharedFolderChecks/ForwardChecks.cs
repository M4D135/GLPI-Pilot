using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

/// <summary>Computers of one team are never updated at the same minute. The newer version is played by documents this one has never seen.</summary>
internal static class ForwardChecks
{
    public static async Task RunAsync(string root, Func<string, Func<Task>, Task> check)
    {
        string Share(string name) { var path = Path.Combine(root, "forward-" + name); Directory.CreateDirectory(path); return path; }
        FolderTeamWorkspaceReplica Team(string folder, string peer) => new(folder, Path.Combine(root, "forward-cache-" + peer));
        TeamWorkspaceStore Store(string name) => new(Path.Combine(root, "forward-" + name + ".db"));

        await check("A document of a newer version passes through this computer and comes back whole", async () =>
        {
            var folder = Share("roundtrip"); var newer = Team(folder, "roundtrip-newer"); var store = Store("roundtrip"); var team = Team(folder, "roundtrip-here");
            var visit = Visit("Visite commune"); visit.Exceptions = [new() { OriginalStartLocal = "2026-11-09T09:00", Replacement = Visit("Visite déplacée", "2026-11-10") }];
            visit.Recurrence = new() { Frequency = "weekly", Count = 4 };
            var raw = Edit(CalendarWorkspaceDocuments.ForIntervention(visit, "Poste récent"), node =>
            {
                node["teamColour"] = "bleu"; var payload = node["payload"]!.AsObject(); payload["vehicle"] = new JsonObject { ["name"] = "Kangoo", ["seats"] = 3 };
                payload["recurrence"]!["skipHolidays"] = true; payload["exceptions"]![0]!["reason"] = "Client absent"; payload["exceptions"]![0]!["replacement"]!["vehicle"] = "Vélo";
            });
            await newer.PushBatchAsync(Batch(raw, 0)); await TeamWorkspaceSyncService.SynchronizeAsync(store, team);
            Require(await store.NewerCountAsync() == 0, "Unknown fields alone do not make a document unreadable.");
            var item = (await store.GetAsync(raw.Id))!; var entry = CalendarWorkspaceDocuments.ReadIntervention(item);
            entry.Notes = "Modifiée sur l’ancien poste"; entry.Exceptions[0].Replacement!.Location = "Nouvelle salle";
            await store.SaveCalendarBatchAsync([(CalendarWorkspaceDocuments.ForIntervention(entry, "Poste ancien"), item.Revision)]); await TeamWorkspaceSyncService.SynchronizeAsync(store, team);
            var back = JsonNode.Parse(TeamWorkspaceCodec.Write((await newer.ChangesAsync(0, 50)).Last().Item))!; var content = back["payload"]!;
            Require((string?)content["notes"] == "Modifiée sur l’ancien poste" && (string?)content["exceptions"]![0]!["replacement"]!["location"] == "Nouvelle salle", "The edit itself must arrive.");
            Require((string?)back["teamColour"] == "bleu" && (int?)content["vehicle"]!["seats"] == 3 && (bool?)content["recurrence"]!["skipHolidays"] == true
                && (string?)content["exceptions"]![0]!["reason"] == "Client absent" && (string?)content["exceptions"]![0]!["replacement"]!["vehicle"] == "Vélo", "Nothing unknown may be lost, at any depth.");
        });
        await check("Unknown kinds and formats are kept, counted and never stop what follows them", async () =>
        {
            var folder = Share("kinds"); var newer = Team(folder, "kinds-newer"); var store = Store("kinds"); var team = Team(folder, "kinds-here");
            var future = Edit(Note("Relevé de clés"), node => { node["kind"] = "team-keys"; node["payload"] = new JsonObject { ["keys"] = new JsonArray("A", "B") }; });
            var format = Edit(Note("Note au format 2"), node => { node["format"] = 2; node["status"] = "waiting"; });
            var state = Edit(CalendarWorkspaceDocuments.ForIntervention(Visit("Visite suspendue"), "Poste récent"), node => node["payload"]!["state"] = "paused");
            Require(future.Unreadable && format.Unreadable && state.Unreadable, "These three are beyond this version.");
            await newer.PushAsync(new(Guid.NewGuid().ToString("N"), 0, future)); await newer.PushAsync(new(Guid.NewGuid().ToString("N"), 0, format)); await newer.PushBatchAsync(Batch(state, 0));
            var ordinary = Note("Note ordinaire"); await newer.PushAsync(new(Guid.NewGuid().ToString("N"), 0, ordinary));
            await TeamWorkspaceSyncService.SynchronizeAsync(store, team);
            Require((await store.GetAsync(ordinary.Id))?.Title == "Note ordinaire" && await store.NewerCountAsync() == 3, "The exchange goes on and says how many it cannot open.");
            Require((await store.CalendarItemsAsync("2026-11-01T00:00", "2026-11-30T00:00")).Count == 0, "An unreadable visit does not break the planning.");
            try { var edited = Note("Remplacée"); edited.Id = format.Id; await store.SaveAsync(edited, (await store.GetAsync(format.Id))!.Revision); throw new Exception("An older version replaced a newer document."); }
            catch (InvalidOperationException error) when (error.Message == TeamWorkspaceCodec.NewerMessage) { }
            // Changing the shared folder sends everything again: the unknown documents leave as they came.
            var second = Share("kinds-second"); await TeamWorkspaceSyncService.SynchronizeAsync(store, Team(second, "kinds-second"));
            var moved = (await Team(second, "kinds-third").ChangesAsync(0, 50)).ToDictionary(change => change.Item.Id, change => change.Item);
            foreach (var item in new[] { future, format, state })
                Require(moved.TryGetValue(item.Id, out var copy) && JsonElement.DeepEquals(copy.Payload ?? default, item.Payload ?? default) && copy.Format == item.Format && copy.Kind == item.Kind && copy.Status == item.Status, "Unchanged through this computer: " + item.Title);
        });
        await check("Knowing fewer fields than the shared document is not a change", async () =>
        {
            var store = Store("material"); var skills = SharedBusinessDocuments.Create("team-technician", "alex", "Capacités", new SharedTechnicianBusiness());
            var raw = Edit(skills, node => node["payload"]!["data"]!["badge"] = "Bleu"); Require(!raw.Unreadable, "An added field is not another format.");
            var saved = await store.SaveAsync(raw, null); var same = await store.StageBusinessAsync(SharedBusinessDocuments.Create("team-technician", "alex", "Capacités", new SharedTechnicianBusiness()), saved.Revision, saved.CentralRevision);
            Require(same.Revision == saved.Revision, "Knowing less is not a change to send.");
        });
        await check("Files left by Windows or a copy do not stop the exchange", async () =>
        {
            var folder = Share("foreign"); await Team(folder, "foreign-a").PushAsync(new(Guid.NewGuid().ToString("N"), 0, Note("Première")));
            var domain = Path.Combine(folder, "GLPI-Pilot-Shared", "team");
            foreach (var name in new[] { "desktop.ini", "Thumbs.db", ".DS_Store", "00000000000000000001 - Copie.json", "~$notes.docx" }) await File.WriteAllTextAsync(Path.Combine(domain, name), "étranger");
            var here = Team(folder, "foreign-b"); await here.PushAsync(new(Guid.NewGuid().ToString("N"), 0, Note("Deuxième")));
            Require((await Team(folder, "foreign-c").ChangesAsync(0, 20)).Count == 2, "Only transactions count.");
            Require(File.Exists(Path.Combine(domain, "desktop.ini")), "A foreign file is left in place.");
        });
        await check("A changed date alone is verified by the content, a changed content still stops the exchange", async () =>
        {
            var folder = Share("dates"); var here = Team(folder, "dates-a"); await here.PushAsync(new(Guid.NewGuid().ToString("N"), 0, Note("Contenu A")));
            var file = Path.Combine(folder, "GLPI-Pilot-Shared", "team", "00000000000000000001.json"); File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(3));
            Require((await here.ChangesAsync(0, 20)).Count == 1, "A date moved by a copy or a restoration is not a change."); await here.PushAsync(new(Guid.NewGuid().ToString("N"), 0, Note("Suite")));
            var text = await File.ReadAllTextAsync(file); await File.WriteAllTextAsync(file, text.Replace("Contenu A", "Contenu B")); File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(4));
            Require(text.Contains("Contenu A"), "fixture");
            try { await here.ChangesAsync(0, 20); throw new Exception("An altered transaction was accepted."); } catch (InvalidDataException) { }
        });
    }
    private static TeamWorkspaceItem Edit(TeamWorkspaceItem item, Action<JsonObject> change)
    {
        var node = JsonNode.Parse(TeamWorkspaceCodec.Write(item))!.AsObject(); change(node); return TeamWorkspaceCodec.Read(node.ToJsonString());
    }
    private static TeamWorkspaceBatchMutation Batch(TeamWorkspaceItem item, long revision) => new(Guid.NewGuid().ToString("N"), [new(Guid.NewGuid().ToString("N"), revision, item)]);
    private static TeamWorkspaceItem Note(string title) => new() { Id = Guid.NewGuid().ToString("N"), Kind = "note", Title = title, Body = "Texte d’essai", Author = "Essai" };
    private static CalendarIntervention Visit(string title, string day = "2026-11-02") => new() { Title = title, StartLocal = day + "T09:00", EndLocal = day + "T10:00", TimeZoneId = "Europe/Paris" };
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
