using System.Diagnostics;
using GlpiPilot.Core;

internal static class InventoryBenchmark
{
    internal static async Task RunAsync(TicketLibraryStore store, int count)
    {
        var now = new DateTimeOffset(2026, 12, 1, 11, 0, 0, TimeSpan.Zero);
        const string prefix = "https://inventaire.invalid/glpi/front/ticket.form.php?id=";
        var seeds = Enumerable.Range(1, count).Select(i =>
        {
            var id = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var title = "Incident fictif " + id;
            var status = i % 2 == 0 ? "Clos" : "En cours";
            return new TicketLibrarySeed
            {
                Ticket = new(id, prefix + id), Title = title, Status = status, StatusCode = i % 2 == 0 ? 6 : 2,
                Category = "Postes", LastModifiedRaw = "2026-11-28 09:00:00", LastModifiedAt = now.AddDays(-3),
                LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = now,
                IndexHeaders = ["ID", "Titre", "Statut"], IndexValues = [id, title, status],
                Fields = new() { ["ID"] = id, ["Titre"] = title, ["Statut"] = status }
            };
        }).ToArray();
        await store.InitializeAsync();
        for (var pass = 1; pass <= 2; pass++)
        {
            var timer = Stopwatch.StartNew();
            await store.ObserveInventoryAsync(seeds, default);
            timer.Stop();
            var state = await store.GetStateAsync();
            var mutations = await store.Run(c => TicketLibraryStore.ScalarLong(c, null, "SELECT COUNT(*) FROM ticket_library_outbox"), default);
            var last = await store.GetAsync(seeds[^1].Ticket);
            if (state.TicketCount != count || state.PendingCount != count || mutations != count || last?.Seed.ObservedAt != seeds[^1].ObservedAt)
                throw new InvalidOperationException("Les métadonnées ou la file de partage ne correspondent pas à l’inventaire.");
            Console.WriteLine($"Inventaire {pass}: {count} tickets, {timer.Elapsed.TotalSeconds:F2} s, base {new FileInfo(store.DatabasePath).Length} octets, {mutations} mutations en attente.");
            foreach (var seed in seeds) seed.ObservedAt = now.AddHours(1);
        }
    }
}
