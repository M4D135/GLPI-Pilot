// Run only in the isolated AssistantChecks project of the pinned reference.
using GlpiPilot.Core;
using System.Text;
using System.Text.Json;

static object State(TeamWorkspaceItem item) => new {
    item.Id, item.Kind, item.Title, item.Body, item.Assignee, item.TicketKey, item.Status,
    item.Author, item.Deleted, item.Revision, item.CentralRevision, item.Pending, item.Conflicts
};
static async Task<string> Failure(Func<Task> call)
{
    try { await call(); }
    catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { return ex.Message; }
    throw new Exception("Échec attendu.");
}
var scratch = Directory.CreateTempSubdirectory("gp-ct-");
try
{
    var store = new TeamWorkspaceStore(Path.Combine(scratch.FullName, "contributions.db"));
    var note = new TeamWorkspaceItem {
        Id = new string('b', 32), Title = "Réseau & café", Body = " vérifier <VPN> + 🐈 ",
        TicketKey = "demo-4", Author = "Essai", Assignee = "Équipe" };
    var saved = await store.SaveAsync(note, null);
    var same = await store.SaveAsync(note, 1);
    var edit = note.Copy(); edit.Status = "done"; edit.Body = "Réparé";
    var updated = await store.SaveAsync(edit, 1);
    var wrong = edit.Copy(); wrong.Kind = "assignment";
    var stale = await Failure(() => store.SaveAsync(edit, 1));
    var kind = await Failure(() => store.SaveAsync(wrong, 2));
    var page = await Failure(() => store.ListAsync(limit: 201));
    foreach (var (letter, type) in new[] { ('c', "comment"), ('d', "assignment"), ('a', "knowledge") })
        await store.SaveAsync(new TeamWorkspaceItem { Id = new string(letter, 32), Kind = type, Title = "Essai " + type }, 0);
    var removed = await store.RemoveAsync(new string('c', 32), 1);
    var search = await store.ListAsync("note", note.TicketKey, "EQUIPE repare cafe");
    using var stream = new MemoryStream();
    await store.ExportAsync(stream);
    var export = Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => State(TeamWorkspaceCodec.Read(line))).ToArray();
    var left = note.Copy(); left.Kind = "statistics";
    left.Payload = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["a/b~"] = new object?[]{ null, true, "3" }, ["avant"] = 1 });
    var right = edit.Copy(); right.Kind = "statistics";
    right.Payload = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["a/b~"] = new object?[]{ "", false, 3, 5 }, ["après"] = "☀" });
    var ticket = TeamWorkspaceBusinessDocuments.PublicReference(new("4", "https://simulation.glpi-pilot.invalid/front/ticket.form.php?id=4&extra=omit"));
    var personal = new SharedPersonalNoteDocument {
        Installation = TeamWorkspaceBusinessDocuments.Installation(ticket.Url), Ticket = ticket,
        Title = "Site exemple A · Application de formation indisponible · cas fictif 4", Notes = "Note de simulation HP" };
    var shared = new TeamWorkspaceItem {
        Id = new string('f', 32), Kind = "personal-note", Author = "Simulation", Status = "published",
        Title = "Note du ticket 4", TicketKey = TicketLibraryRules.Key(ticket),
        Body = personal.Notes, Payload = TeamWorkspaceBusinessDocuments.Payload(personal) };
    TeamWorkspaceBusinessDocuments.Read(await store.SaveAsync(shared, null));
    personal.Notes = "  ";
    var empty = await Failure(() => Task.FromResult(TeamWorkspaceBusinessDocuments.Payload(personal)));
    var result = new {
        publication = new { shared.Kind, shared.Title, shared.TicketKey, shared.Author, shared.Status, shared.Body, shared.Payload }, empty,
        saved = State(saved), same = State(same), updated = State(updated), removed = State(removed),
        stale, kind, page, search = new { search.Total, items = search.Items.Select(State) }, export,
        currentHash = TeamWorkspaceCodec.ContentHash(left), incomingHash = TeamWorkspaceCodec.ContentHash(right),
        id = TeamWorkspaceCodec.ConflictKey(left, right), comparison = TeamWorkspaceConflictComparison.Compare(left, right)
    };
    File.WriteAllBytes(args.Single(), JsonSerializer.SerializeToUtf8Bytes(result, TeamWorkspaceCodec.Json));
    Console.WriteLine("OK contributions • SQLite, révisions, erreurs, recherche, export et différences typées");
}
finally { scratch.Delete(true); }
