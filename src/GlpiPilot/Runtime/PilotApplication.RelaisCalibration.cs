using System.Diagnostics;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // Fixed inputs to the production rank fusion. No GLPI, memory, local file or actual ticket is queried.
    // The last case puts the only documented resolution at rank eight in both lists.
    private sealed record BenchExample(string Category, string Question, string[] Actions, int[] Targets, int[] Words, int[] Meaning);
    private static readonly BenchExample[] Calibration =
    [
        new("codes", "L’impression se bloque avec MX-713. Quelle action a réussi pour ce code précis ?",
            ["MX-713. Réinitialiser la file locale.", "MX-731. Nettoyer les rouleaux.", "MX-173. Remplacer le toner."], [1], [1,2,3], [2,1,3]),
        new("synonymes", "Le moniteur reste noir à la sortie de veille. Quelle solution a été confirmée ?",
            ["Le moniteur est trop lumineux. Modifier le contraste.", "Écran éteint au réveil. Remplacer le câble vidéo.", "Le moniteur reste noir à la sortie de veille. En cours, aucune solution."],
            [2], [3,1,2], [2,1,3]),
        new("multi-source", "Le badge ne fonctionne plus à l’entrée du site Lune depuis la migration. Quel lecteur et quelle action sont documentés ?",
            ["Site Soleil. Réinitialiser le lecteur vert.", "Site Lune. L’entrée utilise le lecteur bleu.", "Migration. Réassocier le lecteur bleu au serveur."],
            [2,3], [2,1,3], [3,2,1]),
        new("ambiguite", "Le périphérique ne répond plus. Quelle solution précise est confirmée pour mon appareil ?",
            ["Imprimante. Redémarrage sans effet.", "Scanner. Diagnostic en cours.", "Clavier. Réparation à confirmer."], [], [1,2,3], [2,1,3]),
        new("suivi", "Contexte précédent fictif — le site Lune utilise le lecteur bleu. Et quelle action y a fonctionné ?",
            ["Lecteur rouge. Modifier le port.", "Lecteur bleu. Réassocier le lecteur au serveur.", "Lecteur vert. Remplacer son câble."],
            [2], [1,2,3], [2,3,1]),
        new("profondeur", "Quel geste validé rétablit la numérisation recto verso sur le scanner Opale ?",
            ["Scanner Opale. Essai sans succès.", "Opale. Analyse en attente.", "Scanner Opale. Relance sans effet.",
            "Scanner Opale. Reste à vérifier.", "Opale. Aucune action confirmée.", "Scanner Opale. Sans suite.",
            "Opale. Constat seul.", "Opale. Recto verso rétabli après recalibrage du chargeur.", "Scanner Opale. Appel en attente.", "Opale. Dossier transféré."],
            [8], [1,2,3,4,5,6,7,8,9,10], [1,2,3,4,5,6,7,8,9,10])
    ];

    private static IReadOnlyList<RelaisBenchQuestion> CalibrationQuestions() => Calibration.Select((item, index) =>
    {
        var ids = item.Targets.Select(n => n.ToString()).ToArray();
        return new RelaisBenchQuestion($"CAL-{index+1}", item.Question, item.Category, false, false,
            new([], new Dictionary<string, string>(), ids.Length == 0 ? ["aucune"] : [], [], [], ids, null, null, null, true, null, true));
    }).ToArray();

    private static async Task<RelaisBenchObservation> CalibrateAsync(RelaisBenchRun run, RelaisBenchQuestion question, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var example = Calibration[int.Parse(question.Id.AsSpan(4)) - 1];
        var generations = new List<RelaisGenerationMeasure>();
        using var sample = RelaisLocalModel.Observe(m => { lock (generations) generations.Add(m); });
        using var tuned = RelaisLocalModel.Tune(run.Tuning);
        using var engine = RelaisLocalModel.UseShortProcess(run.ShortProcess);
        var order = RelaisSearch.Fuse(example.Words.Select(n => n.ToString()).ToList(),
            example.Meaning.Select(n => n.ToString()).ToList(), query: question.Question).Take(RelaisTurnFacts.Candidates).ToArray();
        var facts = RelaisTurnFacts.Current;
        facts?.CandidateTickets(order, true);
        facts?.Instrument("solutions", order.Length);
        var passages = order.Select(id => "[" + id + "] " + example.Actions[int.Parse(id)-1]).ToArray();
        long search = clock.ElapsedMilliseconds;
        string answer = "", errorType = "", error = "";
        var cited = new List<RelaisAgentCitation>();
        bool valid = false;
        try
        {
            var model = new RelaisLocalModel(RelaisModelCatalog.PackDirectory, run.ModelId);
            var prompt = new RelaisWriting("Parmi ces extraits fictifs, sélectionne uniquement ceux qui établissent ensemble la réponse exacte. Écris seulement leurs numéros entre crochets, par exemple [2] ou [1][3]. Si la solution reste incertaine ou ambiguë, écris seulement AUCUNE.", null, 256);
            answer = (await model.WriteAsync(prompt, question.Question + "\n" + string.Join("\n", passages), ct)).Trim();
            var ids = Regex.Matches(answer, @"\[(\d{1,2})\]").Select(m => m.Groups[1].Value).Distinct().ToArray();
            valid = answer.Equals("aucune", StringComparison.OrdinalIgnoreCase) ||
                (Regex.IsMatch(answer, @"^(?:\[\d{1,2}\]\s*)+$") && ids.All(order.Contains));
            if (valid) foreach (var id in ids)
                cited.Add(new("S" + id, "Exemple " + id, example.Actions[int.Parse(id)-1], id, ""));
            facts?.Instrument("write", answer.Length > 0 ? 1 : 0);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { errorType = ex.GetType().Name; error = ex.Message; }
        return new(clock.Elapsed.TotalSeconds, [new("solutions", search), new("write", clock.ElapsedMilliseconds - search)], [],
            answer, cited, true, valid, false, false, false, "", 0, "calibration", errorType, error, Generations: generations.ToArray())
            { Mode = "written", Local = true };
    }
}
