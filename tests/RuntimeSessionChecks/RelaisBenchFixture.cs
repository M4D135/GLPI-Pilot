using GlpiPilot.Core;

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        // The bench draws its history questions from the library of the current installation. The checks fill it with synthetic tickets.
        public Task SaveRelaisBenchLibraryFixture(string id, string title, int status, string kind = "Solution", string problem = "", string text = "")
        {
            var date = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero).AddDays(int.Parse(id, System.Globalization.CultureInfo.InvariantCulture) % 97);
            var seed = new TicketLibrarySeed
            {
                Ticket = new(id, "http://session-glpi.test/glpi/front/ticket.form.php?id=" + id), Title = title, StatusCode = status, Status = status == 6 ? "Clos" : "En cours",
                Category = "Catégorie " + (id[^1] - '0') % 2, LastModifiedRaw = date.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddHours(1)
            };
            return TicketLibrary.SaveDetailAsync(seed, new TicketDetailResult
            {
                Ticket = seed.Ticket, Title = title, ReadAt = seed.ObservedAt, Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                Sections = [new() { Name = "Traitement recueilli", Kind = "timeline", TabKey = "timeline", Data = new()
                { Headers = ["Type", "Date", "Auteur", "Contenu"], Rows = [.. problem.Length == 0 ? [] : new[] { new[] { "Description initiale", "2026-03-01 08:00", "Demandeur synthétique", problem } },
                    new[] { kind, "2026-03-01 09:00", "Technicien synthétique", text.Length > 0 ? text : "Texte privé de la solution " + id + "." }], Complete = true } }]
            }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
        }
    }
}
