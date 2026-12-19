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
        await SolutionEqualityAsync(root);
        await NumericPrecisionAsync(root);
        await SingleCaseAsync(root);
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
        var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Imprimante Kyocera", "", default);
        Require(answer.Mode == "sources" && answer.Sources.FirstOrDefault()?.Ticket.Id == "800",
            "La solution couvrant tous les termes doit passer devant les répétitions d’un seul terme : "
            + string.Join(", ", answer.Sources.Select(s => s.Ticket.Id)));
    }

    private static async Task SingleCaseAsync(string root)
    {
        var reads = new List<string>();
        var store = new TicketLibraryStore(Path.Combine(root, "relais-single.db")) { RelaisRead = reads.Add };
        const string question = "Scanner bloqué";
        var seed = Seed("18100", question);
        await Save(store, seed, "Débrancher puis rebrancher le câble du scanner.");
        var installation = ObjectIdentity.Installation(seed.Ticket.Url);
        var key = TicketLibraryRules.Key(seed.Ticket);
        var ranking = new RelaisRanking([key], new Dictionary<string, double>(), []);
        var calls = 0;
        Task<float[]?> Rank(string _, IReadOnlyList<string> passages, CancellationToken ct)
        {
            calls++;
            return Task.FromResult<float[]?>([0, 1]);
        }
        var plain = await RelaisSearch.ReadAsync(store, installation, ranking, question, null, false, default);
        var expected = new[] { nameof(TicketLibraryStore.RelaisClosuresAsync), nameof(TicketLibraryStore.RelaisTicketsAsync) };
        Require(plain.Count == 1 && plain[0].Score is null && reads.SequenceEqual(expected),
            "Sans reclassement, une lecture des clôtures et une du ticket.");
        reads.Clear();
        var single = await RelaisSearch.ReadAsync(store, installation, ranking, question, null, false, default, Rank);
        Require(calls == 1 && single.Count == 1 && single[0].Score is null && single[0].Ticket.Document.Key == key && single[0].Ticket.Excerpt == plain[0].Ticket.Excerpt,
            "Le cas unique garde sa source et son extrait quand le reclasseur ne peut pas le noter.");
        Require(reads.SequenceEqual([.. expected, .. expected]), "Lectures pour un cas unique avec reclassement : " + string.Join(", ", reads));
        calls = 0;
        var other = Seed("18101", question);
        await Save(store, other, "Redémarrer le service de numérisation.");
        var second = TicketLibraryRules.Key(other.Ticket);
        var pair = await RelaisSearch.ReadAsync(store, installation, ranking with { Keys = [key, second] }, question, null, false, default, Rank);
        Require(calls == 1 && pair.Select(c => c.Ticket.Document.Key).SequenceEqual([second, key]), "Deux cas restent reclassés selon leur score.");
        Require(pair.Select(c => c.Score).SequenceEqual([1f, 0f]), "Chaque cas garde sa note, y compris zéro.");
    }

    internal static async Task SolutionEqualityAsync(string root)
    {
        var store = new TicketLibraryStore(Path.Combine(root, "relais-solution-equality.db"));
        var installation = ObjectIdentity.Installation(Seed("18000", "").Ticket.Url);
        var next = 18000;
        async Task<List<RelaisCase>> Pair(string first, string second)
        {
            var seeds = new[] { Seed((next++).ToString(), "Imprimante bloquée"), Seed((next++).ToString(), "Imprimante bloquée") };
            await Save(store, seeds[0], first); await Save(store, seeds[1], second);
            return await RelaisSearch.CasesAsync(store, installation, seeds.Select(s => ObjectIdentity.Key(installation, "Ticket", s.Ticket.Id)).ToList(),
                "Comment corriger l’imprimante ?", 8, false, default);
        }
        var opposed = await Pair("Il faut redémarrer l’imprimante réseau.", "Il ne faut pas redémarrer l’imprimante réseau.");
        Require(opposed.Count == 2 && opposed.All(c => c.Also.Count == 0), "Deux solutions opposées restent deux sources distinctes.");
        var left = await RelaisSearch.CasesAsync(store, installation, opposed.Select(c => c.Ticket.Document.Key).ToList(),
            "Comment corriger l’imprimante ?", 8, false, default, [opposed[0].Ticket.Document.Key]);
        Require(left.Count == 1 && left[0].Ticket.Document.Key == opposed[1].Ticket.Document.Key,
            "Écarter une solution ne doit pas écarter celle qui dit le contraire.");
        var same = await Pair("Il faut redémarrer l’imprimante réseau.", "\tIL  FAUT redémarrer\r\n l’imprimante réseau.  ");
        Require(same.Count == 1 && same[0].Also.Count == 1, "La casse et les espaces seuls ne créent pas une deuxième solution.");
        var duplicates = same[0].Also.Prepend(same[0].Ticket).Select(t => t.Document.Key).ToList();
        Require((await RelaisSearch.CasesAsync(store, installation, duplicates, "Comment corriger l’imprimante ?", 8, false, default, [duplicates[0]])).Count == 0,
            "Les vrais doublons d’une solution écartée restent écartés.");
        var empty = new RelaisRanking([], new Dictionary<string, double>(), []);
        var separate = await RelaisSearch.CandidatesAsync(store, installation, empty, "Imprimante", null, same, [], default);
        Require(separate.Select(c => c.Ticket.Document.Key).SequenceEqual(duplicates) && separate.All(c => c.Also.Count == 0),
            "Deux tickets de même solution sont lus séparément.");
        var other = opposed[1].Ticket.Document.Key;
        var ranking = new RelaisRanking([], new Dictionary<string, double>(), []) { ToConfirm = [duplicates[1], other], Left = [duplicates[0]] };
        var candidates = await RelaisSearch.CandidatesAsync(store, installation, ranking, "Imprimante", null, [], [], default);
        Require(candidates.Single().Ticket.Document.Key == other, "Le voisin par le sens ne réintroduit pas une solution écartée par la mémoire.");
        var pool = new List<RelaisCase>();
        foreach (var (first, second) in new[]
        {
            ("Régler l’attente sur 5 secondes.", "Régler l’attente sur 8 secondes."),
            ("Redémarrer le service.", "Redémarrer, redémarrer le service."),
            ("Contrôler le réseau.", "Controler le réseau."),
            ("Ouvrir le menu; valider.", "Ouvrir le menu, valider.")
        })
        {
            var pair = await Pair(first, second);
            Require(pair.Count == 2, "Seuls les espaces et la casse peuvent être ignorés dans une solution : " + second);
            pool.AddRange(pair);
        }
        var keys = pool.Select(c => c.Ticket.Document.Key).ToList();
        var full = await RelaisSearch.CandidatesAsync(store, installation, empty, "Imprimante", null, pool, [], default);
        var extra = empty with { ToConfirm = [keys[0], keys[4], keys[5], keys[6]] };
        var completed = await RelaisSearch.CandidatesAsync(store, installation, extra, "Imprimante", null, pool[..4], pool[4..], default);
        Require(full.Select(c => c.Ticket.Document.Key).SequenceEqual(keys.Take(6))
            && completed.Select(c => c.Ticket.Document.Key).SequenceEqual(keys.Take(6)),
            "Six tickets distincts au plus, compléments compris.");
        var filtered = await RelaisSearch.CandidatesAsync(store, installation, extra with { Left = [keys[4]] },
            "Imprimante", [keys[5]], pool[..1], pool[1..], default);
        Require(filtered.Select(c => c.Ticket.Document.Key).SequenceEqual([keys[0], keys[6]]),
            "Un complément du reclasseur ne rétablit ni refus mémorisé ni solution déjà essayée.");
        var prefix = "Débrancher puis rebrancher le câble. " + new string('x', 64 * TicketLibrarySearch.ChunkCharacters);
        var longSolutions = await Pair(prefix + " Couper l’alimentation.", prefix + " Rétablir l’alimentation.");
        Require(longSolutions.Count == 2 && longSolutions.All(c => c.Ticket.Best!.Parts.Count == 64),
            "Une différence après les fragments lus empêche aussi la fusion des solutions complètes.");
    }

    internal static async Task NumericPrecisionAsync(string root)
    {
        Require(RelaisSearch.PreciseQueries("Adresse IP 10.1.2.3").SequenceEqual(["\"10 1 2 3\""])
            && RelaisSearch.PreciseQueries("Erreur 404").SequenceEqual(["\"404\""]),
            "Une adresse ou une valeur numérique ne doit pas être recherchée par préfixe.");
        Require(RelaisSearch.PreciseQueries("Code E742 et fichier 123.log et extension .xml").SequenceEqual(["\"e742\"*", "\"123 log\"*", "\"xml\""]),
            "Les codes alphanumériques, fichiers et extensions gardent leur requête habituelle.");
        Require(RelaisSearch.PreciseQueries("Valeur 1234,5 et date 04/11/2047").SequenceEqual(["\"1234 5\"", "\"04 11 2047\""])
            && RelaisSearch.PreciseQueries("Valeur 1234, puis vérifier.").SequenceEqual(["\"1234\""])
            && RelaisSearch.PreciseQueries("Fichier 1234.5.log").SequenceEqual(["\"1234 5 log\"*"]),
            "Les séparateurs internes restent dans la valeur numérique sans absorber la ponctuation ni couper les noms de fichier.");
        var store = new TicketLibraryStore(Path.Combine(root, "relais-numeric-precision.db"));
        var installation = ObjectIdentity.Installation(Seed("19000", "").Ticket.Url);
        string Key(int id) => ObjectIdentity.Key(installation, "Ticket", id.ToString());
        var addresses = new[] { "10.1.2.3", "10.1.2.30", "10.1.2.3.4", "10-1-2-3", "10 1 2 3" };
        for (var i = 0; i < addresses.Length; i++)
            await Save(store, Seed((19000 + i).ToString(), "Adresse IP " + addresses[i]), "Le raccordement réseau a été rétabli.");
        const string question = "Comment dépanner l’adresse IP 10.1.2.3 ?";
        var exact = await RelaisSearch.RankAsync(store, installation, question, null, false, default, message: question);
        Require(exact.Precise.SequenceEqual([Key(19000)]), "Seule l’adresse entière doit rendre un ticket précis : " + string.Join(",", exact.Precise));
        await Save(store, Seed("19010", "Erreur 404"), "Le raccordement réseau a été rétabli.");
        await Save(store, Seed("19011", "Erreur 4040"), "Le raccordement réseau a été rétabli.");
        var number = await RelaisSearch.RankAsync(store, installation, "erreur 404", null, false, default, message: "Comment corriger l’erreur 404 ?");
        Require(number.Precise.SequenceEqual([Key(19010)]), "Un code numérique complet reste précis, jamais son prolongement.");
        await Save(store, Seed("19100", "Mesure réseau"), "La valeur est 1234,5.");
        await Save(store, Seed("19101", "Valeur 1234, puis vérifier."), "Le raccordement réseau a été rétabli.");
        await Save(store, Seed("19102", "Valeur 1234,50"), "Le raccordement réseau a été rétabli.");
        var integer = await RelaisSearch.RankAsync(store, installation, "valeur 1234", null, false, default, message: "Chercher la valeur 1234.");
        Require(integer.Precise.SequenceEqual([Key(19101)]), "La partie entière d’un décimal n’est pas sa valeur complète, mais une virgule de ponctuation termine le nombre.");
        var fraction = await RelaisSearch.RankAsync(store, installation, "valeur 1234,5", null, false, default, message: "Chercher la valeur 1234,5.");
        Require(fraction.Precise.SequenceEqual([Key(19100)]), "Un décimal conserve toute sa partie fractionnaire, sans préfixe.");
        await Save(store, Seed("19110", "Date 04/11/2047"), "Le raccordement réseau a été rétabli.");
        await Save(store, Seed("19111", "Valeur 2047"), "Le raccordement réseau a été rétabli.");
        var year = await RelaisSearch.RankAsync(store, installation, "valeur 2047", null, false, default, message: "Chercher la valeur 2047.");
        Require(year.Precise.SequenceEqual([Key(19111)]), "Une composante de date ne remplace pas la date complète.");
        var date = await RelaisSearch.RankAsync(store, installation, "date 04/11/2047", null, false, default, message: "Chercher la date 04/11/2047.");
        Require(date.Precise.SequenceEqual([Key(19110)]), "Une date donnée en entier reste une correspondance précise.");
        var seed = Seed("19020", "Adresse IP 10.1.2.3");
        await store.SaveDetailAsync(seed, new TicketDetailResult
        {
            Ticket = seed.Ticket, Title = seed.Title, ReadAt = At(12), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
            Sections = [new() { Name = "Traitement recueilli", Kind = "timeline", TabKey = "timeline", Data = new()
            { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"],
                Rows = [new[] { "Solution", "2026-10-20 09:00", "", "Contrôler les valeurs 10 1 2 3.", "", "Publique" }], Complete = true } }]
        }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
        var publicAnswer = await RelaisSearch.RankAsync(store, installation, question, null, true, default, message: question);
        Require(publicAnswer.Precise.Count == 0, "Un titre interne exact ne rend pas précise une solution publique qui contient seulement des nombres séparés.");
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
            var answer = await TicketLibraryRelaisAssistant.AskAsync(store, ObjectIdentity.Installation(seed.Ticket.Url), title, "", default);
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
