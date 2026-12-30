// Real 6.4 calendar.item against the isolated SQLite workspace of SessionFixture.
// Seed through the team store, never through an answer from the WebView.
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CalendarProbe
{
    private static readonly DateTimeOffset Stamp = new(2026, 10, 12, 8, 15, 0, TimeSpan.Zero);

    public static async Task Run(string path)
    {
        if (File.Exists(path)) throw new ArgumentException("Expected a new output file");
        var cases = new List<object>();
        await using var f = new SessionFixture(loadResult: false);
        var database = Path.GetFullPath(new LibraryPreferences().DatabasePath);
        if (!database.StartsWith(Path.GetFullPath(f.Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Calendar database outside the temporary workspace");
        var store = new TeamWorkspaceStore(database);
        const string id = "77777777777777777777777777777777";

        async Task Read(object args, string? lookup = null)
        {
            var before = lookup == null ? null : await store.GetAsync(lookup);
            var baseline = f.App.Revision;
            f.Events.Clear();
            JsonNode? response = null;
            string? error = null;
            try
            {
                var reply = await f.Call("calendar.item", args);
                response = JsonNode.Parse(reply.GetRawText());
            }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
            {
                error = e.Message;
            }
            JsonNode? document = null;
            if (before != null)
            {
                var after = await store.GetAsync(lookup!);
                if (after == null || TeamWorkspaceCodec.Write(before) != TeamWorkspaceCodec.Write(after))
                    throw new Exception("calendar.item modified the stored document");
                // Verify actual time before replacing the two non-deterministic store timestamps.
                if (response != null)
                {
                    if (response["updatedAt"]!.GetValue<DateTimeOffset>() != before.UpdatedAt)
                        throw new Exception("calendar.item returned the wrong update time");
                    response["updatedAt"] = Stamp;
                }
                document = JsonNode.Parse(TeamWorkspaceCodec.Write(before))!;
                document["createdAt"] = Stamp;
                document["updatedAt"] = Stamp;
            }
            var events = f.Events.Select(e => e.Name)
                .Where(name => name is "calendar.changed" or "workplace.changed" or "session.changed" or "settings.changed").ToArray();
            cases.Add(new { input = args, document, response, error, events, delta = f.App.Revision - baseline });
        }

        await Read(new { });
        await Read(new { id = (string?)null });
        await Read(new { id = 42 });
        await Read(new { id = new string('a', 30) + "📅" });
        await Read(new { id = new string('a', 31) + "📅" });
        await Read(new { id }, id);

        var visit = new CalendarIntervention
        {
            Id = id, Title = "Visite équipe école 📅", Kind = "maintenance",
            StartLocal = "2026-10-19T10:00", EndLocal = "2026-10-19T11:00",
            TimeZoneId = "Europe/Paris", ParticipantKeys = ["A TEST", "B TEST"],
            Location = "Salle de test", Notes = "Fictif\nDeuxième ligne", TravelBeforeMinutes = 20,
            ReminderMinutes = 15, RequiredSkills = ["Réseau"],
            Tickets = [new CalendarTicketReference { Key = "ticket-fictif", Installation = "https://calendar.invalid",
                Id = "42", Url = "https://calendar.invalid/front/ticket.form.php?id=42", Title = "Essai" }],
            History = [new CalendarChange { AtUtc = Stamp, Actor = "Alice", Action = "create", Detail = "Version initiale" }]
        };
        var first = await store.SaveAsync(CalendarWorkspaceDocuments.ForIntervention(visit, "Alice"), null);
        await Read(new { id, revision = -5, intervention = new { title = "Ignored" } }, id);
        f.App.LoadSessionFixture(SessionFixture.Data());
        visit.Title = "Visite reportée";
        visit.State = "confirmed";
        visit.Recurrence = new CalendarRecurrence { Frequency = "weekly", WeekDays = [1], Count = 3 };
        visit.Exceptions = [new CalendarOccurrenceException { OriginalStartLocal = "2026-10-26T10:00", Cancelled = true }];
        visit.History.Add(new CalendarChange { AtUtc = Stamp.AddHours(1), Actor = "Bob", Action = "edit", Detail = "Série" });
        var next = await store.SaveAsync(CalendarWorkspaceDocuments.ForIntervention(visit, "Bob"), first.Revision);
        await Read(new { id }, id);
        await store.RemoveAsync(id, next.Revision);
        await Read(new { id }, id);

        var resource = await store.SaveAsync(CalendarWorkspaceDocuments.ForResource(
            new CalendarResource { Key = "A TEST", Label = "Alice", TimeZoneId = "Europe/Paris" }, "Alice"), null);
        await Read(new { id = resource.Id }, resource.Id);
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(cases,
            new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }));
    }
}
