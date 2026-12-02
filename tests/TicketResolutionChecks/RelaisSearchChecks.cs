using GlpiPilot.Core;

// Local solution search: candidate ranking and the excerpt corroborated in GLPI.
internal static class RelaisSearchChecks
{
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static DateTimeOffset At(int hour) => new(2026, 10, 20, hour, 0, 0, TimeSpan.Zero);

    private static TicketLibrarySeed Seed(string id, string title) => new()
    {
        Ticket = new(id, "https://search.example/glpi/front/ticket.form.php?id=" + id), Title = title, StatusCode = 6, Status = "Clos",
        Category = "Technique", LastModifiedRaw = "2026-10-20 09:00:00", LastModifiedAt = At(9), LastModifiedReliable = true,
        LastModifiedPrecision = "seconds", ObservedAt = At(12)
    };

    private static Task<TicketLibraryWriteResult> Save(TicketLibraryStore store, TicketLibrarySeed seed, string solution) =>
        store.SaveDetailAsync(seed, new TicketDetailResult
        {
            Ticket = seed.Ticket, Title = seed.Title, ReadAt = At(12), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
            Sections = [new() { Name = "Traitement recueilli", Kind = "timeline", TabKey = "timeline", Data = new()
            { Headers = ["Type", "Date", "Auteur", "Contenu"], Rows = [new[] { "Solution", "2026-10-20 09:00", "Technicien synthétique", solution }], Complete = true } }]
        }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");

    // FTS orders tickets by their best bm25 chunk; Relais relevance rewards covering
    // every requested term. The best answer may therefore rank beyond the eighth hit.
    internal static async Task RankingAsync(string root)
    {
        var store = new TicketLibraryStore(Path.Combine(root, "relais-ranking.db"));
        for (var i = 0; i < 40; i++) await Save(store, Seed((600 + i).ToString(), "Poste bureautique " + i), "Mise à jour du poste " + i + " appliquée.");
        for (var i = 0; i < 10; i++)
        {
            await Save(store, Seed((700 + i).ToString(), "Imprimante imprimante"), "Imprimante imprimante imprimante redémarrée.");
            await Save(store, Seed((750 + i).ToString(), "Kyocera kyocera"), "Kyocera kyocera kyocera inventorié.");
        }
        var filler = string.Join(" ", Enumerable.Range(0, 260).Select(i => "contrôle" + i));
        await Save(store, Seed("800", "Demande atelier"), filler + " Le bac de l’imprimante Kyocera a été remplacé.");
        var installation = ObjectIdentity.Installation(Seed("800", "").Ticket.Url);
        var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Imprimante Kyocera", "", null, default);
        Require(answer.Mode == "sources" && answer.Sources.FirstOrDefault()?.Ticket.Id == "800",
            "La solution couvrant tous les termes doit passer devant les répétitions d’un seul terme : "
            + string.Join(", ", answer.Sources.Select(s => s.Ticket.Id)));
    }
}
