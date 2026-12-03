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

    // The live read keeps the first RelaisEvidenceCharacters of a solution. The cached
    // excerpt must fit that window, and a whitespace reflow must not discard it.
    internal static async Task CorroborationAsync(string root)
    {
        var store = new TicketLibraryStore(Path.Combine(root, "relais-corroboration.db"));
        static string Live(string text) => text[..Math.Min(text.Length, BrowserService.RelaisEvidenceCharacters)];
        async Task<string> Cached(string id, string title, string solution)
        {
            var seed = Seed(id, title); await Save(store, seed, solution);
            var answer = await TicketLibraryRelaisAssistant.AskAsync(store, ObjectIdentity.Installation(seed.Ticket.Url), title, "", null, default);
            Require(answer.Mode == "sources" && answer.Sources.Count == 1 && answer.Sources[0].Ticket.Id == id, "Solution absente du cache : " + id);
            return answer.Sources[0].Excerpt;
        }
        var steps = string.Concat(Enumerable.Range(1, 30).Select(i => $"Controler le bac {i} de l'imprimante Orion. "));
        var sentences = await Cached("900", "Imprimante Orion bac", steps);
        var corroborated = TicketLibraryRelaisAssistant.CorroboratedExcerpt(sentences, [Live(steps)]);
        Require(corroborated.Length > 700 && Live(steps).Contains(corroborated, StringComparison.Ordinal),
            $"Une longue solution est réduite à {corroborated.Length} caractères : extrait du cache {sentences.Length}, fenêtre en direct {Live(steps).Length}.");
        var oneLine = string.Join(" ; ", Enumerable.Range(1, 60).Select(i => "contrôle " + i + " du scanner Vega"));
        var block = await Cached("901", "Scanner Vega contrôle", oneLine);
        Require(TicketLibraryRelaisAssistant.CorroboratedExcerpt(block, [Live(oneLine)]).Length > 700, "Une solution longue sans phrase courte est écartée.");
        const string original = "Ouvrir le panneau Réseau.\nCocher « Wi-Fi Atlas » puis valider.";
        var reflowed = await Cached("902", "Wi-Fi Atlas panneau", original);
        const string shown = "Ouvrir le panneau Réseau.\r\n  Cocher « Wi-Fi Atlas »  puis valider.";
        Require(TicketLibraryRelaisAssistant.CorroboratedExcerpt(reflowed, ["Suivi · autre texte", shown]) == shown,
            "Le texte affiché diffère seulement par ses espaces : la tranche exacte affichée doit être citée.");
        Require(TicketLibraryRelaisAssistant.CorroboratedExcerpt(reflowed, ["Ouvrir le panneau Imprimantes. Fermer la session."]) == "",
            "Un texte affiché différent ne corrobore pas la solution.");
        Require(TicketLibraryRelaisAssistant.CorroboratedExcerpt(reflowed, ["Cocher « Wi-Fi Atlas » puis valider."]) == "Cocher « Wi-Fi Atlas » puis valider.",
            "Une phrase encore affichée reste citable seule.");
        // A solution whose first ticket can no longer be read in GLPI is cited from another ticket recording it.
        static RelaisSolutionSource Source(string id, int group) => new("S" + id, Seed(id, "Solution " + group).Ticket, "Solution " + group, "Traitement",
            At(12), "chunk-" + id, "hash-" + id, "Texte " + group) { Group = group };
        var tried = new List<string>();
        var kept = await TicketLibraryRelaisAssistant.CorroborateAsync([Source("1", 0), Source("2", 0), Source("3", 0), Source("4", 1), Source("5", 1), Source("6", 2), Source("7", 3)],
            source => { tried.Add(source.Ticket.Id); return Task.FromResult(source.Ticket.Id != "1"); });
        Require(kept == 3 && string.Join(',', tried) == "1,2,4,6", "Une solution dont le premier ticket est illisible doit être citée d’un autre ticket : " + string.Join(',', tried));
        tried.Clear();
        kept = await TicketLibraryRelaisAssistant.CorroborateAsync(Enumerable.Range(0, 12).Select(i => Source((10 + i).ToString(), i / 3)),
            source => { tried.Add(source.Ticket.Id); return Task.FromResult(false); });
        Require(kept == 0 && tried.Count == 6, "Les lectures dans GLPI restent bornées quand rien ne se corrobore : " + tried.Count);
    }
}
