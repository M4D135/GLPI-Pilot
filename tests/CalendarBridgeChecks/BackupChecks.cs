using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

/// <summary>A backup only counts once something has come back from it.</summary>
internal static class BackupChecks
{
    public static IEnumerable<(string Name, Func<CalendarFixture, Task> Run)> All()
    {
        yield return ("A deleted visit comes back from the backup, a later change stays", async f =>
        {
            var lost = CalendarFixture.Entry(await f.Save(f.Event("Visite à reprendre"))); var kept = CalendarFixture.Entry(await f.Save(f.Event("Visite gardée", "2026-11-03T09:00", "2026-11-03T10:00")));
            await f.Call("backup.create"); var name = Copies(await f.Call("backup.list"))[0].GetProperty("name").GetString();
            Check(Copies(await f.Call("backup.list"))[0].GetProperty("hasWorkspace").GetBoolean());
            await f.App.CalendarStoreFixture.RemoveAsync(lost.Id, (await f.App.CalendarStoreFixture.GetAsync(lost.Id))!.Revision);
            kept.Title = "Visite changée depuis"; await f.Save(kept, kept.Revision); Check((await Titles(f)).SequenceEqual(new[] { "Visite changée depuis" }));
            var preview = await f.Call("backup.preview", new { name });
            Check(preview.GetProperty("deleted").GetInt32() == 1 && preview.GetProperty("changed").GetInt32() == 1 && preview.GetProperty("missing").GetInt32() == 0 && preview.GetProperty("unknown").GetInt32() == 0);
            Check((await Titles(f)).Length == 1, "a preview changes nothing");
            try { await f.Call("backup.restore", new { name, deleted = true }); throw new Exception("An unconfirmed restoration ran."); } catch (InvalidOperationException) { }
            Check((await f.Call("backup.restore", new { name, deleted = true, confirmed = true })).GetProperty("restored").GetInt32() == 1);
            Check((await Titles(f)).SequenceEqual(new[] { "Visite à reprendre", "Visite changée depuis" }));
            await f.Call("backup.restore", new { name, changed = true, confirmed = true }); Check((await Titles(f)).SequenceEqual(new[] { "Visite à reprendre", "Visite gardée" }));
        });
        yield return ("An emptied database gets its visits back", async f =>
        {
            await f.Save(f.Event("Visite unique")); await f.Call("backup.create"); var name = Copies(await f.Call("backup.list"))[0].GetProperty("name").GetString();
            f.App.MoveLibraryFixture(Path.Combine(f.Root, "NewLibrary")); Check((await Titles(f)).Length == 0);
            Check((await f.Call("backup.preview", new { name })).GetProperty("missing").GetInt32() == 1);
            await f.Call("backup.restore", new { name, confirmed = true }); Check((await Titles(f)).SequenceEqual(new[] { "Visite unique" }));
        });
        yield return ("A visit written since by a newer version stays, and does not hold back the others", async f =>
        {
            var first = CalendarFixture.Entry(await f.Save(f.Event("Visite A"))); var second = CalendarFixture.Entry(await f.Save(f.Event("Visite B", "2026-11-03T09:00", "2026-11-03T10:00")));
            await f.Call("backup.create"); var name = Copies(await f.Call("backup.list"))[0].GetProperty("name").GetString();
            foreach (var entry in new[] { first, second }) { entry.Title += " changée"; await f.Save(entry, entry.Revision); }
            var store = f.App.CalendarStoreFixture; var known = (await store.GetAsync(first.Id))!;
            var node = JsonNode.Parse(TeamWorkspaceCodec.Write(known))!; node["payload"]!["state"] = "paused"; await store.SaveAsync(TeamWorkspaceCodec.Read(node.ToJsonString()), known.Revision);
            Check((await f.Call("calendar.get", f.Range())).GetProperty("newer").GetInt32() == 1, "the planning says that one visit is missing from it");
            var preview = await f.Call("backup.preview", new { name });
            Check(preview.GetProperty("newer").GetInt32() == 1 && preview.GetProperty("changed").GetInt32() == 1, "the preview says what cannot come back");
            var back = await f.Call("backup.restore", new { name, changed = true, confirmed = true });
            Check(back.GetProperty("restored").GetInt32() == 1 && back.GetProperty("left").GetInt32() == 0 && (await Titles(f)).SequenceEqual(new[] { "Visite B" }));
            Check((await store.GetAsync(first.Id))!.Unreadable, "the newer document is untouched");
        });
        yield return ("The demonstration does not touch the backups of the computer", async f =>
        {
            f.Host.OpenPath = Path.Combine(f.Root, "demo.csv"); await File.WriteAllTextAsync(f.Host.OpenPath, "ID;Titre;Statut;Technicien;Groupe\n42;Essai;Nouveau;Agent A;Support\n");
            await f.Call("records.test.import");
            try { await f.Call("backup.create"); throw new Exception("The demonstration wrote a backup."); } catch (InvalidOperationException) { }
        });
    }
    private static JsonElement[] Copies(JsonElement state) => state.GetProperty("copies").EnumerateArray().ToArray();
    private static async Task<string[]> Titles(CalendarFixture f)
        => (await f.Call("calendar.get", f.Range())).GetProperty("occurrences").EnumerateArray().Select(row => row.GetProperty("title").GetString()!).ToArray();
    private static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new InvalidOperationException(message); }
}
