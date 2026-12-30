// Test-only entry point. The production methods and the session harness
// are compiled from the pinned 6.3.1 tree by compare.py.
using GlpiPilot.Core;
using System.Text.Json;

var rows = new List<object>();
foreach (var includeTeam in new[] { false, true })
{
    await using var f = new SessionFixture();
    var path = new LibraryPreferencesStore().Load().DatabasePath;
    var store = new TicketLibraryStore(path);
    var team = new TeamWorkspaceStore(path);
    var seed = new TicketLibrarySeed { Ticket = new("42", "https://synthetic.invalid/front/ticket.form.php?id=42"), Title = "Ticket fictif" };
    await store.ObserveSeedAsync(seed);
    await team.SaveAsync(new TeamWorkspaceItem { Id = Guid.NewGuid().ToString("N"), Title = "Note commune fictive", Body = "À conserver", Kind = "note" }, null);
    var personal = Path.Combine(f.Root, "personal-sentinel.txt");
    await File.WriteAllTextAsync(personal, "preserved");

    async Task<JsonElement> Preview() => await f.Call("admin.local.preview", new { includeTeam });
    async Task<JsonElement> Reset(JsonElement p) => await f.Call("admin.local.reset", new { token = p.GetProperty("token").GetString(), confirmed = true });
    async Task<bool> Refuses(JsonElement p, string reason) {
        try { await Reset(p); }
        catch (InvalidOperationException e) when (e.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return true; }
        throw new InvalidOperationException("Unexpected reset behavior");
    }
    static object Counts(JsonElement p) => new {
        tickets = p.GetProperty("tickets").GetInt64(),
        pendingTickets = p.GetProperty("pendingTickets").GetInt64(),
        teamItems = p.GetProperty("teamItems").GetInt64(),
        pendingTeam = p.GetProperty("pendingTeam").GetInt64(),
        includeTeam = p.GetProperty("includeTeam").GetBoolean()
    };
    var before = await Preview();
    var result = await Reset(before);
    var backup = result.GetProperty("backupPath").GetString()!;
    var replayRejected = await Refuses(before, "bilan");
    var after = Counts(await Preview());
    // Isolate concurrent changes from the one-ticket outbox scenario.
    await store.ObserveSeedAsync(seed);
    var obsolete = await Preview();
    seed.Title = "Modification concurrente";
    await store.ObserveSeedAsync(seed);
    var staleRejected = await Refuses(obsolete, "changé");
    rows.Add(new {
        before = Counts(before),
        staleRejected,
        replayRejected,
        after,
        saved = (await new TicketLibraryStore(backup).GetStateAsync()).TicketCount,
        digestVerified = UpdateService.HashFile(backup) == result.GetProperty("backupSha256").GetString(),
        personalPreserved = await File.ReadAllTextAsync(personal) == "preserved"
    });
}
Console.WriteLine("RESET_RESULT " + JsonSerializer.Serialize(rows));
