using System.Text.Json;
using GlpiPilot.Core;

internal static class RelaisBenchChecks
{
    private const string Format = "\"format\":\"glpi-aipilot-banc-questions/1\"";
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    internal static Task Run()
    {
        var starter = RelaisBench.ParseQuestions(RelaisBench.StarterQuestions);
        Require(starter.Count == 10 && starter.Select(q => q.Id).Distinct().Count() == 10 && starter.Single(q => q.SameConversation).Id == "titre-clos-suite"
            && starter.All(q => q.Expected is not null && !q.Confidential), "Les questions de démarrage doivent être dix questions jugées et publiques.");
        foreach (var (json, fragment) in new[]
        {
            ("""{"format":"autre","questions":[{"id":"a","question":"q"}]}""", "\"format\""),
            ("{" + Format + ",\"questions\":[]}", "aucune question"),
            ("{" + Format + ",\"questions\":[{\"id\":\"A b\",\"question\":\"q\"}]}", "\"id\""),
            ("{" + Format + ",\"questions\":[{\"id\":\"a\",\"question\":\"q\"},{\"id\":\"a\",\"question\":\"q\"}]}", "unique"),
            ("{" + Format + ",\"questions\":[{\"id\":\"a\",\"question\":\"q\",\"attendus\":{}}]}", "clé inconnue"),
            ("{" + Format + ",\"questions\":[{\"id\":\"a\",\"question\":\"q\",\"attendu\":{\"outil\":\"supprimer\"}}]}", "\"outil\""),
            ("{" + Format + ",\"questions\":[{\"id\":\"a\",\"question\":\"q\",\"attendu\":{\"filtres\":{\"statut\":6}}}]}", "clé inconnue"),
            ("{" + Format + ",\"questions\":[{\"id\":\"a\",\"question\":\"q\",\"attendu\":{\"sourcesMin\":-1}}]}", "\"sourcesMin\""),
            ("{" + Format + ",\"questions\":[{\"id\":\"a\",\"question\":\"q\",\"enchaine\":true}]}", "première question"),
            ("pas du json", "JSON valide")
        })
        {
            try { RelaisBench.ParseQuestions(json); throw new Exception("Fichier de questions invalide accepté : " + json); }
            catch (InvalidDataException error) when (error.Message.Contains(fragment, StringComparison.Ordinal)) { }
        }

        var question = RelaisBench.ParseQuestions("{" + Format + """
            ,"questions":[{"id":"imprimante","categorie":"solutions","question":"Cherche une solution pour l’imprimante Aster",
              "attendu":{"outil":["solutions","search"],"filtres":{"text":"ASTER","statusCode":6,"withSolutions":true},"tousLesMots":["galet","Aster"],
                "unDesMots":["spouleur","GALET"],"motsInterdits":["redémarrer le serveur"],"ticketsCites":["240","999"],"sourcesMin":2,
                "solutionVerifiee":true,"abstention":false,"reponseModele":true,"dureeMaxSecondes":30}}]}
            """).Single();
        var sources = new RelaisAgentCitation[]
        {
            new("S1", "Ticket #240 · Imprimante Aster P14", "Le remplacement du galet bleu a rétabli l’impression le 2026-11-30. Contact : jean.dupont@exemple.fr, 04 91 00 00 00, poste 10.20.30.40, http://glpi.interne/ticket/240",
                "240", "https://glpi.interne/front/ticket.form.php?id=240", true),
            new("S2", "Recherche GLPI", "2 tickets", "", "")
        };
        var seen = new RelaisBenchObservation(12.5, [new("decision", 10), new("plan", 4000), new("search", 2500), new("answer", 5990)],
            [new("modele", new RelaisAgentMove("search", Text: "imprimante aster", StatusCode: 6, WithSolutions: true))],
            "Remplacer le galet bleu de l’Aster P14.\n\n« Le remplacement du galet bleu a rétabli l’impression le 2026-11-30. » [S1]", sources, true, true, false, false, false, "solutions", .91, "CPU · .NET");
        var criteria = RelaisBench.Evaluate(question, seen);
        Require(criteria.Count == 13 && criteria.All(c => c.Ok) && RelaisBench.Verdict(question, seen, criteria) == "reussie" && RelaisBench.Nature(seen) == "modele",
            "Une réponse conforme doit réussir ses treize critères : " + string.Join(", ", criteria.Where(c => !c.Ok).Select(c => c.Name)));
        var poor = seen with { Seconds = 45, Plans = [new("modele", new RelaisAgentMove("modules"))], Answer = "Redémarrer le serveur.", Sources = [], SynthesisVerified = false };
        var failures = RelaisBench.Evaluate(question, poor);
        Require(failures.Count == 13 && failures.All(c => !c.Ok) && RelaisBench.Verdict(question, poor, failures) == "echouee" && RelaisBench.Nature(poor) == "aucune",
            "Une réponse hors sujet doit échouer chaque critère : " + string.Join(", ", failures.Where(c => c.Ok).Select(c => c.Name)));

        // The report to hand over carries verdicts and counters. Nothing read from GLPI leaves without the explicit option.
        var shared = JsonSerializer.Serialize(RelaisBench.ShareableRow(question, seen, criteria, texts: false), RelaisBench.Compact);
        Require(!shared.Contains("galet bleu", StringComparison.Ordinal) && !shared.Contains("Aster P14", StringComparison.Ordinal) && !shared.Contains("jean.dupont", StringComparison.Ordinal)
            && !shared.Contains("glpi.interne", StringComparison.Ordinal) && !shared.Contains("\"240\"", StringComparison.Ordinal)
            && shared.Contains("\"question\":\"Cherche une solution pour l’imprimante Aster\"", StringComparison.Ordinal) && shared.Contains("\"verdict\":\"reussie\"", StringComparison.Ordinal)
            && shared.Contains("\"outil\":\"plan\",\"ms\":4000", StringComparison.Ordinal) && shared.Contains("\"nature\":\"modele\"", StringComparison.Ordinal),
            "Le rapport à transmettre contient un texte lu dans GLPI ou perd ses mesures : " + shared);
        var open = JsonSerializer.Serialize(RelaisBench.ShareableRow(question, seen, criteria, texts: true), RelaisBench.Compact);
        Require(open.Contains("galet bleu", StringComparison.Ordinal) && open.Contains("2026-11-30", StringComparison.Ordinal) && open.Contains("Ticket #240", StringComparison.Ordinal)
            && !open.Contains("jean.dupont", StringComparison.Ordinal) && !open.Contains("glpi.interne", StringComparison.Ordinal) && !open.Contains("04 91", StringComparison.Ordinal)
            && !open.Contains("10.20.30.40", StringComparison.Ordinal) && open.Contains("[adresse]", StringComparison.Ordinal) && open.Contains("[lien]", StringComparison.Ordinal)
            && open.Contains("[numéro]", StringComparison.Ordinal) && open.Contains("[ip]", StringComparison.Ordinal),
            "Les textes transmis sur demande doivent masquer adresses, liens, numéros et IP : " + open);
        var secret = question with { Confidential = true };
        var hidden = JsonSerializer.Serialize(RelaisBench.ShareableRow(secret, seen, RelaisBench.Evaluate(secret, seen), texts: true), RelaisBench.Compact);
        Require(!hidden.Contains("aster", StringComparison.OrdinalIgnoreCase) && !hidden.Contains("galet", StringComparison.OrdinalIgnoreCase) && hidden.Contains("\"question\":null", StringComparison.Ordinal)
            && hidden.Contains("\"text\":\"masqué\"", StringComparison.Ordinal) && hidden.Contains("\"statusCode\":\"6\"", StringComparison.Ordinal) && hidden.Contains("\"verdict\":\"reussie\"", StringComparison.Ordinal),
            "Une question confidentielle ne doit transmettre ni son texte, ni ses mots attendus, ni ses valeurs de filtre : " + hidden);
        var journal = JsonSerializer.Serialize(RelaisBench.PrivateRow(secret, seen, criteria), RelaisBench.Compact);
        Require(journal.Contains("jean.dupont@exemple.fr", StringComparison.Ordinal) && journal.Contains("\"question\":\"Cherche une solution", StringComparison.Ordinal)
            && journal.Contains("\"confidentielle\":true", StringComparison.Ordinal), "Le journal privé doit garder la question, la réponse et les sources complètes.");

        var others = RelaisBench.ParseQuestions("{" + Format + ",\"questions\":[{\"id\":\"absente\",\"categorie\":\"abstention\",\"question\":\"q\",\"attendu\":{\"abstention\":true}},{\"id\":\"libre\",\"question\":\"q\"}]}");
        var none = new RelaisBenchObservation(3, [], [new("assistance", new RelaisAgentMove("solutions", Text: "q"))], "Aucune solution vérifiable trouvée.", [], false, false, true, false, false, "", 0, "");
        var broken = none with { ErrorType = "TimeoutException", ErrorMessage = "Le temps de réponse du moteur a été dépassé." };
        var skipped = none with { Skipped = "Demande de modification." };
        Require(RelaisBench.Verdict(others[0], none, RelaisBench.Evaluate(others[0], none)) == "reussie" && RelaisBench.Nature(none) == "brouillon"
            && RelaisBench.Verdict(others[1], none, RelaisBench.Evaluate(others[1], none)) == "observee"
            && RelaisBench.Verdict(others[0], broken, RelaisBench.Evaluate(others[0], broken)) == "erreur" && RelaisBench.Evaluate(others[0], broken).Single().Name == "execution"
            && RelaisBench.Verdict(others[0], skipped, RelaisBench.Evaluate(others[0], skipped)) == "ignoree" && RelaisBench.Evaluate(others[0], skipped).Count == 0,
            "Abstention, observation, erreur et question ignorée doivent avoir chacune leur verdict.");

        var rows = new[]
        {
            RelaisBench.ShareableRow(question, seen, criteria, false), RelaisBench.ShareableRow(question with { Id = "lente" }, poor, failures, false),
            RelaisBench.ShareableRow(others[1], none, [], false), RelaisBench.ShareableRow(others[0], broken, RelaisBench.Evaluate(others[0], broken), false),
            RelaisBench.ShareableRow(others[0] with { Id = "ecriture" }, skipped, [], false)
        };
        var totals = RelaisBench.Totals(rows);
        Require((int)totals["questions"]! == 5 && (int)totals["reussies"]! == 1 && (int)totals["echouees"]! == 1 && (int)totals["observees"]! == 1 && (int)totals["erreurs"]! == 1
            && (int)totals["ignorees"]! == 1 && (double)totals["tauxReussite"]! == .5 && (double)totals["dureeMedianeS"]! == 12.5 && (double)totals["dureeP90S"]! == 45,
            "Totaux du banc incorrects : " + JsonSerializer.Serialize(totals, RelaisBench.Compact));
        var markdown = RelaisBench.Markdown(new() { ["application"] = "5.1.0", ["modele"] = "Modèle fictif" }, totals, rows);
        Require(markdown.Contains("| 5 | 1 | 1 | 1 | 1 | 1 | 12.5 s | 45 s |", StringComparison.Ordinal) && markdown.Contains("| imprimante | solutions | reussie | 12.5 s | modele | 2 |  |", StringComparison.Ordinal)
            && markdown.Contains("| lente | solutions | echouee | 45 s | aucune | 0 | outil (attendu solutions ou search, obtenu modules)", StringComparison.Ordinal)
            && !markdown.Contains("galet bleu", StringComparison.Ordinal), "Résumé lisible du banc incorrect :\n" + markdown);
        return Task.CompletedTask;
    }
}
