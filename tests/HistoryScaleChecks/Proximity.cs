using System.Diagnostics;
using GlpiPilot.Core;

// What the vectors and the reranker of the published pack make of the reports of every family, read beside an ordinary question. Once each
// solution of the same breakdown was told, a relance keeps a ticket told in other words only above a score of the product: this says which
// families pass it, and how many reports of the right one stay below. It measures, it judges no answer.
internal static class Proximity
{
    private const int Reports = 6;

    // The breakdowns of the ordinary questions, in words that the tickets of the corpus do not use.
    private static readonly (string Question, string Family)[] OtherWords =
    [
        ("La liaison sécurisée vers l'entreprise tombe sans arrêt quand je travaille de chez moi.", "vpn-coupures"),
        ("Plus personne ne peut sortir de papier, la machine du couloir est vue comme déconnectée.", "imprimante-hors-ligne"),
        ("Mes courriels ne partent pas, ils s'entassent sans être transmis.", "messagerie"),
        ("Je ne retrouve plus le disque partagé de mon équipe dans Windows.", "lecteur-reseau"),
        ("Pendant les réunions à distance, personne n'entend ma voix.", "audio"),
        ("Les documents changés dans le train ne reviennent pas sur le serveur.", "synchronisation"),
        ("Le moniteur externe reste éteint quand je branche le dock.", "ecran"),
        ("Le logiciel de gestion refuse de s'ouvrir depuis ce matin.", "application-inaccessible")
    ];

    internal static async Task RunAsync(Options options, Report report)
    {
        var pack = RelaisModelCatalog.PackDirectory;
        var weights = RelaisModelCatalog.WeightsPath(pack, RelaisModelCatalog.Ranking) ?? throw new FileNotFoundException(RelaisModelCatalog.Ranking.FileName);
        var known = Corpus.Families.Select(family => family.Key).ToHashSet(StringComparer.Ordinal);
        Ticket[] tickets = [.. Enumerable.Range(1, options.Total).Select(id => Corpus.Make(id, options.Total))
            .Where(ticket => ticket.Useful && !ticket.Denied && known.Contains(ticket.Family)).GroupBy(ticket => ticket.Family).SelectMany(family => family.Take(Reports))];
        string[] reported = [.. tickets.Select(ticket => RelaisVectors.Cut(ticket.Title + "\n" + ticket.Description, RelaisSearch.RankedCharacters))];
        (string Question, string Family, bool Other)[] questions = [.. Corpus.Ordinary.Where(item => item.Verdict == "solution-famille").Select(item => (item.Question, item.Note, false)),
            .. OtherWords.Select(item => (item.Question, item.Family, true))];

        var clock = Stopwatch.StartNew();
        var vectors = new List<byte[]>();
        foreach (var part in questions.Select(item => item.Question).Concat(reported).Chunk(16))
            vectors.AddRange(await RelaisLocalModel.VectorsAsync(pack, part, default) ?? throw new InvalidOperationException("BGE n'a rendu aucun vecteur."));
        var embedding = clock.Elapsed.TotalSeconds;
        var rows = new List<Pair>();
        for (var asked = 0; asked < questions.Length; asked++)
        {
            var (question, family, other) = questions[asked];
            var scores = new List<float>();
            foreach (var part in reported.Chunk(RelaisLocalModel.MaxRankedPassages))
                scores.AddRange(await RelaisLocalModel.RankAsync(pack, weights, question, part, default) ?? throw new InvalidOperationException("Le reclasseur n'a rendu aucun score."));
            Pair[] pairs = [.. tickets.Select((ticket, i) => new Pair(question, family, other, ticket.Family, ticket.Id, Math.Round((double)scores[i], 2),
                Math.Round(RelaisVectors.Cosine(vectors[asked], vectors[questions.Length + i]), 3)))];
            rows.AddRange(pairs);
            report.Line("PROXIMITE", new
            {
                question, famille = family, autresMots = other,
                familles = pairs.GroupBy(pair => pair.Ticket).Select(group => new
                {
                    famille = group.Key, retenus = group.Count(Kept), sur = group.Count(), mini = group.Min(pair => pair.Score), maxi = group.Max(pair => pair.Score),
                    cosinus = group.Max(pair => pair.Close)
                }).OrderByDescending(item => item.famille == family).ThenByDescending(item => item.maxi).Take(5)
            });
        }
        foreach (var other in new[] { false, true })
        {
            Pair[] asked = [.. rows.Where(pair => pair.Other == other)];
            Pair[] right = [.. asked.Where(pair => pair.Ticket == pair.Family)], wrong = [.. asked.Where(pair => pair.Ticket != pair.Family)];
            report.Line("SEUIL_RELANCE", new
            {
                autresMots = other, seuil = RelaisThresholds.MeantScore, memePanne = $"{right.Count(Kept)}/{right.Length}", autrePanne = $"{wrong.Count(Kept)}/{wrong.Length}",
                autresFamilles = wrong.Where(Kept).GroupBy(pair => pair.Family + " ← " + pair.Ticket).ToDictionary(group => group.Key, group => group.Count()),
                // Where the limit would have to be for no other breakdown to pass, and for none of the same one to be lost.
                plusHautAutrePanne = wrong.Max(pair => pair.Score), plusBasMemePanne = right.Min(pair => pair.Score)
            });
        }
        report.Save("proximite.json", rows);
        var passed = rows.Where(pair => !pair.Other && pair.Ticket != pair.Family && Kept(pair)).Select(pair => pair.Family + " ← #" + pair.Id + " " + pair.Ticket).ToArray();
        report.Check("Proximité : avec les mots des tickets, aucune autre panne ne passe pour la même", passed.Length == 0, string.Join(", ", passed.Take(6)));
        report.Check("Proximité : chaque question lue avec chaque famille", rows.Count == questions.Length * tickets.Length && rows.All(pair => double.IsFinite(pair.Score)),
            $"{rows.Count} paires, {tickets.Length} fiches de {known.Count} familles, vecteurs en {embedding:F1} s, scores en {clock.Elapsed.TotalSeconds - embedding:F1} s");
        await RelaisLocalModel.UnloadAsync();
    }

    private static bool Kept(Pair pair) => pair.Score >= RelaisThresholds.MeantScore;

    private sealed record Pair(string Question, string Family, bool Other, string Ticket, int Id, double Score, double Close);
}
