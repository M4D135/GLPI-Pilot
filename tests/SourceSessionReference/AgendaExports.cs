using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class AgendaExports
{
    public static async Task Run(string path)
    {
        var stamp = new DateTimeOffset(2031, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var examples = new List<object>();
        void Example(params CalendarOccurrence[] occurrences)
        {
            examples.Add(new { occurrences,
                ics = InterventionCalendarService.ExportIcs(occurrences, createdAt: stamp),
                html = InterventionCalendarService.ExportHtml(occurrences) });
        }
        CalendarOccurrence Item(string key, string state, int hour) => new() {
            Key = key, Title = "Visite du site " + key, State = state, Revision = 14,
            StartUtc = stamp.AddHours(hour), EndUtc = stamp.AddHours(hour + 1),
            TimeZoneId = "Europe/Paris",
            StartLocal = $"2031-05-01T{14 + hour:00}:00",
            EndLocal = $"2031-05-01T{15 + hour:00}:00",
        };
        Example();
        var meeting = Item("B", "planned", 0);
        meeting.Title = "<Visite> d’été & équipement \"temporaire\" 🧑‍🔧";
        meeting.Location = "Bâtiment A";
        meeting.Address = "1, place du Test";
        meeting.ReminderMinutes = 0;
        meeting.Notes = "Nouveau\r\nBEGIN:VEVENT\nLigne, point-virgule; " + new string('à', 71);
        meeting.Contact = "Équipe Fictive";
        meeting.Equipment = @"A\B";
        meeting.Warnings = ["Prudence", "À vérifier"];
        meeting.ParticipantKeys = ["Équipe A", "Technicien B"];
        meeting.Tickets = [new(){Id="37",Title="Réseau",Url="https://example.invalid/never"},
            new(){Id="42"}];
        var cancelled = Item("A", "cancelled", 0);
        cancelled.Remote = true;
        cancelled.ReminderMinutes = 30;
        var day = Item("Journée", "confirmed", 2);
        day.StartLocal = "2031-05-03T00:00";
        day.EndLocal = "2031-05-04T00:00";
        day.StartUtc = new DateTimeOffset(2031,5,2,22,0,0,TimeSpan.Zero);
        day.EndUtc = day.StartUtc.AddDays(1);
        day.AllDay = true;
        day.ReminderMinutes = 60;
        Example(day, meeting, cancelled, Item("B", "done", -1));
        Example(Item("N", "done", 2), Item("P", "inProgress", 1));
        await using var target = new FileStream(path, FileMode.CreateNew);
        await JsonSerializer.SerializeAsync(target, new {stamp, examples}, PilotApplication.Json);
    }
}
