using System.Text.Json;
using GlpiPilot.Core;

internal static class RelaisBenchChecks
{
    private const string Format = "\"format\":\"glpi-aipilot-banc-questions/1\"";
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    internal static Task Run()
    {
        var starter = RelaisBench.ParseQuestions(RelaisBench.StarterQuestions);
        Require(starter.Count == 15 && starter.Select(q => q.Id).Distinct().Count() == 15 && starter.Where(q => q.SameConversation).Select(q => q.Id).SequenceEqual(["titre-clos-suite", "parle-suite"])
            && starter.All(q => q.Expected is not null && !q.Confidential), "Les questions de démarrage doivent être quinze questions jugées et publiques.");
        // What GLPI itself is asked is out of reach of the kept tickets; a problem to solve and what is told the assistant are not.
        Require(starter.Where(q => !RelaisBench.AsksGlpi(q)).Select(q => q.Id).SequenceEqual(["solution-imprimante", "solution-absente", "salut", "parle", "parle-suite", "reformulee", "fiche"]),
            "La bibliothèque locale ne rejoue que les problèmes et la conversation : " + string.Join(", ", starter.Where(q => !RelaisBench.AsksGlpi(q)).Select(q => q.Id)));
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
            ("""{"format":"glpi-aipilot-banc-questions/1","questions":[{"id":"a","question":"q","attendu":{"citationsExactes":true}}]}""", "ticketsCites"),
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
            [new("modele", new RelaisAgentMove("search", Text: "imprimante aster", StatusCode: 6, WithSolutions: true)),
             new("modele", new RelaisAgentMove("read", TicketId: "4521", Technician: "Camille Martin"))],
            "Remplacer le galet bleu de l’Aster P14.\n\n« Le remplacement du galet bleu a rétabli l’impression le 2026-11-30. » [S1]", sources, true, true, false, false, false, "solutions", .91, "CPU · .NET")
        {
            Components = new Dictionary<string, RelaisComponent>
            {
                ["opencode"] = new("used", "Je lis le ticket 4521 de Camille Martin.", Calls: 2),
                ["meaning"] = new("used", "Comparaison privée Aster P14 et galet bleu.", Texts: 1, Tickets: 7, Sheets: 2, Memory: 1)
            }
        };
        var criteria = RelaisBench.Evaluate(question, seen);
        Require(criteria.Count == 13 && criteria.All(c => c.Ok) && RelaisBench.Verdict(question, seen, criteria) == "reussie" && RelaisBench.Nature(seen) == "modele",
            "Une réponse conforme doit réussir ses treize critères : " + string.Join(", ", criteria.Where(c => !c.Ok).Select(c => c.Name)));
        var poor = seen with { Seconds = 45, Plans = [new("modele", new RelaisAgentMove("modules"))], Answer = "Redémarrer le serveur.", Sources = [], SynthesisVerified = false };
        var failures = RelaisBench.Evaluate(question, poor);
        Require(failures.Count == 13 && failures.All(c => !c.Ok) && RelaisBench.Verdict(question, poor, failures) == "echouee" && RelaisBench.Nature(poor) == "aucune",
            "Une réponse hors sujet doit échouer chaque critère : " + string.Join(", ", failures.Where(c => c.Ok).Select(c => c.Name)));

        var exact = RelaisBench.ParseQuestions("""
            {"format":"glpi-aipilot-banc-questions/1","questions":[{"id":"preuve","question":"Deux tickets ?",
              "attendu":{"ticketsCites":["240","999"],"citationsExactes":true}}]}
            """).Single();
        var second = sources[0] with { TicketId = "999" };
        var unrelated = sources[0] with { TicketId = "10012" };
        RelaisBenchCriterion Cite(params RelaisAgentCitation[] citations) =>
            RelaisBench.Evaluate(exact, seen with { Sources = citations }).Single();
        Require(Cite(second, sources[0], sources[0], sources[1]).Ok
            && !Cite(sources[0]).Ok && !Cite(sources[0], second, unrelated).Ok
            && !Cite(sources[0], unrelated).Ok && !Cite().Ok,
            "Les citations exactes doivent reconnaître deux tickets distincts et refuser tout ticket manquant ou en trop.");
        // An answer that lists incidents cites them by showing them.
        var listing = exact with { Expected = exact.Expected! with { ExactTicketCitations = false } };
        var incidents = seen with { Mode = "incidents", Sources = [], Listed = ["10012", "999"] };
        Require(RelaisBench.Evaluate(listing, incidents).Single().Ok && !RelaisBench.Evaluate(listing, incidents with { Listed = ["10012"] }).Single().Ok
            && (bool)RelaisBench.ShareableRow(listing, incidents, [], false)["ticketAttendu"]!, "Un ticket attendu et montré dans une liste d’incidents est trouvé.");
        var incidentCriteria = RelaisBench.Evaluate(listing, incidents);
        var incidentJournal = JsonSerializer.SerializeToElement(RelaisBench.PrivateRow(listing, incidents, incidentCriteria), RelaisBench.Compact);
        Require(incidentJournal.GetProperty("sourcesCompletes").GetArrayLength() == 0
            && incidentJournal.GetProperty("listed").EnumerateArray().Select(x => x.GetString()).SequenceEqual(incidents.Listed)
            && JsonSerializer.SerializeToElement(RelaisBench.PrivateRow(question, seen, criteria), RelaisBench.Compact).GetProperty("listed").GetArrayLength() == 0,
            "Le journal privé doit conserver les incidents dans l’ordre affiché, indépendamment des sources, même si la liste est vide.");
        var neighbour = seen with { Local = true, Mode = "written", Sources = [],
            SimilarCards = [new("999", "Carte voisine", [new("Suivi", "Passage réservé au journal")])] };
        var neighbourCriteria = RelaisBench.Evaluate(listing, neighbour);
        var nearJournal = JsonSerializer.SerializeToElement(RelaisBench.PrivateRow(listing, neighbour, neighbourCriteria), RelaisBench.Compact);
        var nearCard = nearJournal.GetProperty("cartesProches")[0];
        Require(!neighbourCriteria.Single().Ok && nearCard.GetProperty("ticket").GetString() == "999"
            && nearCard.GetProperty("passages")[0].GetProperty("texte").GetString() == "Passage réservé au journal",
            "Une carte proche doit être relue dans le journal privé sans valider le critère de citation.");
        foreach (var texts in new[] { false, true })
        {
            var incidentReport = JsonSerializer.Serialize(RelaisBench.ShareableRow(listing, incidents, incidentCriteria, texts), RelaisBench.Compact);
            var nearReport = JsonSerializer.Serialize(RelaisBench.ShareableRow(listing, neighbour, neighbourCriteria, texts), RelaisBench.Compact);
            Require(!nearReport.Contains("cartesProches", StringComparison.Ordinal) && !nearReport.Contains("999", StringComparison.Ordinal)
                && !nearReport.Contains("Passage réservé", StringComparison.Ordinal), "Une carte proche a quitté le journal privé.");
            Require(!incidentReport.Contains("\"listed\"", StringComparison.Ordinal) && !incidentReport.Contains("10012", StringComparison.Ordinal)
                && !incidentReport.Contains("999", StringComparison.Ordinal), "Le rapport à transmettre ne doit pas inclure la liste privée des incidents.");
        }
        var observed = seen with { Sources = [sources[0], unrelated] };
        var share = JsonSerializer.Serialize(RelaisBench.ShareableRow(exact, observed, RelaisBench.Evaluate(exact, observed), false));
        Require(!share.Contains("10012", StringComparison.Ordinal) && !share.Contains("999", StringComparison.Ordinal)
            && share.Contains("1 manquant(s), 1 inattendu(s)", StringComparison.Ordinal), "Le rapport doit partager les écarts sans les identifiants.");

        // The report to hand over carries verdicts and counters. Nothing read from GLPI leaves without the explicit option.
        var shared = JsonSerializer.Serialize(RelaisBench.ShareableRow(question, seen, criteria, texts: false), RelaisBench.Compact);
        Require(!shared.Contains("galet bleu", StringComparison.Ordinal) && !shared.Contains("Aster P14", StringComparison.Ordinal) && !shared.Contains("jean.dupont", StringComparison.Ordinal)
            && !shared.Contains("glpi.interne", StringComparison.Ordinal) && !shared.Contains("\"240\"", StringComparison.Ordinal)
            && !shared.Contains("4521", StringComparison.Ordinal) && !shared.Contains("Camille", StringComparison.Ordinal)
            && shared.Contains("\"text\":\"imprimante aster\"", StringComparison.Ordinal) && shared.Contains("\"ticketId\":\"masqué\",\"technician\":\"masqué\"", StringComparison.Ordinal)
            && shared.Contains("\"question\":\"Cherche une solution pour l’imprimante Aster\"", StringComparison.Ordinal) && shared.Contains("\"verdict\":\"reussie\"", StringComparison.Ordinal)
            && shared.Contains("\"outil\":\"plan\",\"ms\":4000", StringComparison.Ordinal) && shared.Contains("\"nature\":\"modele\"", StringComparison.Ordinal),
            "Le rapport à transmettre contient un texte lu dans GLPI ou perd ses mesures : " + shared);
        Require(shared.Contains("\"opencode\":{\"etat\":\"used\",\"appels\":2", StringComparison.Ordinal)
            && shared.Contains("\"tickets\":7,\"fiches\":2,\"souvenirs\":1", StringComparison.Ordinal)
            && !shared.Contains("Comparaison privée", StringComparison.Ordinal), "Les composants partagent leurs états et compteurs, jamais leurs libellés de lecture.");
        var open = JsonSerializer.Serialize(RelaisBench.ShareableRow(question, seen, criteria, texts: true), RelaisBench.Compact);
        Require(open.Contains("galet bleu", StringComparison.Ordinal) && open.Contains("2026-11-30", StringComparison.Ordinal) && open.Contains("Ticket #240", StringComparison.Ordinal)
            && !open.Contains("jean.dupont", StringComparison.Ordinal) && !open.Contains("glpi.interne", StringComparison.Ordinal) && !open.Contains("04 91", StringComparison.Ordinal)
            && !open.Contains("10.20.30.40", StringComparison.Ordinal) && open.Contains("[adresse]", StringComparison.Ordinal) && open.Contains("[lien]", StringComparison.Ordinal)
            && open.Contains("[numéro]", StringComparison.Ordinal) && open.Contains("[ip]", StringComparison.Ordinal),
            "Les textes transmis sur demande doivent masquer adresses, liens, numéros et IP : " + open);
        Require(open.Contains("\"ticketId\":\"4521\"", StringComparison.Ordinal), "L’option des textes transmet aussi les valeurs choisies par l’agent.");
        // A chained question starts from what the previous answer read in GLPI: none of its free values is shown.
        var chained = JsonSerializer.Serialize(RelaisBench.ShareableRow(question with { SameConversation = true }, seen, criteria, texts: false), RelaisBench.Compact);
        Require(!chained.Contains("imprimante aster", StringComparison.Ordinal) && chained.Contains("\"nom\":\"filtre text\",\"attendu\":\"ASTER\",\"obtenu\":\"conforme\"", StringComparison.Ordinal)
            && chained.Contains("\"nom\":\"filtre statusCode\",\"attendu\":\"6\",\"obtenu\":\"6\"", StringComparison.Ordinal),
            "Une question enchaînée ne doit pas transmettre les valeurs libres choisies par l’agent : " + chained);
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

        var answerRequired = others[0] with { Expected = others[0].Expected! with { Abstention = false } };
        foreach (var blank in new[] { "", " \t\r\n" })
        foreach (var expected in new[] { others[0], answerRequired })
        foreach (var observation in new[] { none, seen })
        {
            var blankAnswer = observation with { Answer = blank };
            var blankCriteria = RelaisBench.Evaluate(expected, blankAnswer);
            var abstentionCriterion = blankCriteria.Single();
            Require(!abstentionCriterion.Ok && abstentionCriterion.Obtained == "aucune réponse"
                && RelaisBench.Verdict(expected, blankAnswer, blankCriteria) == "echouee",
                "Le silence ne démontre ni une abstention formulée ni une réponse à la question.");
        }

        // Only messages written by the application leave in the report. Anything else stays in the private journal.
        var locked = none with { ErrorType = "IOException", ErrorMessage = "Le ticket « Poste de Camille Martin » est verrouillé dans C:\\Users\\cmartin\\cache." };
        var known = JsonSerializer.Serialize(RelaisBench.ShareableRow(others[0], broken, [], false), RelaisBench.Compact);
        var unknown = JsonSerializer.Serialize(RelaisBench.ShareableRow(others[0], locked, [], false), RelaisBench.Compact);
        Require(known.Contains("\"message\":\"Le temps de réponse du moteur a été dépassé.\"", StringComparison.Ordinal) && !unknown.Contains("Camille", StringComparison.Ordinal)
            && !unknown.Contains("cmartin", StringComparison.Ordinal) && unknown.Contains("Message conservé dans le journal privé (code ", StringComparison.Ordinal)
            && RelaisBench.ShareableError("Le moteur a signalé un échec (code 0xC0000005).") == "Le moteur a signalé un échec (code 0xC0000005)."
            && RelaisBench.ShareableError("Le moteur a signalé un échec (code 0x00000001). Titre : Poste de Camille").StartsWith("Message conservé", StringComparison.Ordinal)
            && JsonSerializer.Serialize(RelaisBench.PrivateRow(others[0], locked, []), RelaisBench.Compact).Contains("Poste de Camille Martin", StringComparison.Ordinal),
            "Un message d’erreur inconnu ne doit pas sortir dans le rapport à transmettre : " + unknown);
        // A list of tickets is an answer, not an abstention. An empty expectation judges nothing.
        var listed = none with { Draft = false, Sources = [new("S1", "Ticket #7", "Texte", "7", "")] };
        var empty = RelaisBench.ParseQuestions("{" + Format + ",\"questions\":[{\"id\":\"vide\",\"question\":\"q\",\"attendu\":{}}]}").Single();
        Require(RelaisBench.Verdict(others[0], listed, RelaisBench.Evaluate(others[0], listed)) == "echouee" && RelaisBench.Verdict(empty, none, RelaisBench.Evaluate(empty, none)) == "observee",
            "Une liste de tickets ne vaut pas abstention, et une attente vide ne vaut pas réussite.");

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
            && markdown.Contains("| imprimante | utilisé | 2 | utilisé | 7 | 2 | 1 |", StringComparison.Ordinal)
            && !markdown.Contains("galet bleu", StringComparison.Ordinal) && !markdown.Contains("Camille", StringComparison.Ordinal) && !markdown.Contains("## Parcours", StringComparison.Ordinal), "Résumé lisible du banc incorrect :\n" + markdown);

        // The kept tickets: no tool and no filter to judge. How the answer was reached is told in figures and words of closed lists.
        var figures = new RelaisFigures
        {
            Kind = RelaisReading.FollowUp, Failed = true, Vectors = true, Closest = .71234, Ticket = .68, Sheet = .4449, Reached = true, Certain = true, Tickets = 3, Sheets = 1,
            UnderstandMs = 900, SearchMs = 40, ReadMs = 0, WriteMs = 5200
        };
        figures.Wrote(2, 0, true);
        var local = seen with { Plans = [], Steps = RelaisBench.Steps(figures), Mode = "written", Figures = figures, Local = true };
        var judged = RelaisBench.Evaluate(question, local);
        Require(judged.Count == 9 && judged.All(c => c.Ok) && !judged.Any(c => c.Name == "outil" || c.Name.StartsWith("filtre", StringComparison.Ordinal)) && RelaisBench.Nature(local) == "modele"
            && string.Join(",", local.Steps.Select(s => s.Tool + " " + s.Milliseconds)) == "understand 900,search 40,answer 5200",
            "La bibliothèque locale n’a ni outil ni filtre à juger : " + string.Join(", ", judged.Select(c => c.Name)));
        var row = RelaisBench.ShareableRow(question, local, judged, texts: false);
        var journey = JsonSerializer.Serialize(row["parcours"], RelaisBench.Compact);
        Require(journey == """{"mode":"written","genre":"suite","echec":true,"vecteurs":true,"meilleurTicket":0.712,"plancherAtteint":true,"meilleurTicketLu":0.68,"premiereFiche":0.445,"jetonPrecis":false,"certain":true,"ticketsMontres":3,"fichesMontrees":1,"documentsMontres":0,"retenus":2,"provenance":"tickets","comprehensionMs":900,"rechercheMs":40,"lectureMs":0,"ecritureMs":5200}"""
            && RelaisBench.ShareableRow(question, seen, criteria, texts: false)["parcours"] is null, "Parcours d’une réponse en chiffres : " + journey);
        // Passages shown before the model wrote: told in the row and in the totals, only where there were some.
        figures.EarlyMs = 700;
        var earlyRow = RelaisBench.ShareableRow(question, local, judged, texts: false);
        var early = JsonSerializer.Serialize(earlyRow["parcours"], RelaisBench.Compact);
        var earlyTotals = JsonSerializer.Serialize(RelaisBench.Totals([earlyRow])["parcours"], RelaisBench.Compact);
        Require(early == journey[..^1] + ",\"passagesMs\":700}" && earlyTotals.EndsWith(",\"passagesMedianeMs\":700}", StringComparison.Ordinal),
            "Passages montrés avant la rédaction, en chiffres : " + early + " · " + earlyTotals);
        figures.EarlyMs = null;
        var talked = new RelaisBenchObservation(.1, [], [], "Bonjour.", [], false, false, false, false, false, "", 0, "") { Mode = "chat", Figures = new(), Local = true };
        var vague = talked with { Mode = "describe", Figures = new() { Kind = RelaisReading.Vague, UnderstandMs = 700 } };
        var advice = new RelaisFigures { Kind = RelaisReading.Question, UnderstandMs = 800, SearchMs = 60, WriteMs = 3000 };
        advice.Wrote(0, 0, true);
        var silent = new RelaisFigures { Kind = RelaisReading.Question };
        silent.Wrote(0, 0, false);
        var advised = talked with { Mode = "advice", Figures = advice };
        var unanswered = talked with { Mode = "advice", Figures = silent };
        var orchestrated = talked with { Mode = "advice", Figures = null, Components = seen.Components };
        Require(RelaisBench.Nature(orchestrated) == "conseil" && !orchestrated.SynthesisVerified,
            "Une réponse OpenCode sans ticket reste un conseil non vérifié, même sans les mesures du parcours habituel.");
        foreach (var (answered, nature, undocumented) in new[] { (talked, "conversation", false), (vague, "clarification", false), (advised, "conseil", true), (unanswered, "aucune", true) })
            Require(RelaisBench.Nature(answered) == nature && RelaisBench.Undocumented(answered) == undocumented && RelaisBench.Verdict(others[0], answered, RelaisBench.Evaluate(others[0], answered)) == "reussie",
                "Nature d’une réponse sans ticket : " + RelaisBench.Nature(answered) + " au lieu de " + nature);
        // A sheet of the application is a written answer, not an abstention, and cites no documented ticket.
        var sheet = new RelaisFigures { Kind = RelaisReading.Question };
        sheet.Wrote(0, 1, true);
        var told = talked with { Mode = "written", Figures = sheet, SynthesisTried = true, SynthesisVerified = true };
        Require(RelaisBench.Nature(told) == "modele" && RelaisBench.Undocumented(told) && RelaisBench.Verdict(others[0], told, RelaisBench.Evaluate(others[0], told)) == "echouee", "Une fiche intégrée n’est ni une abstention ni une solution documentée.");
        rows = [row, .. new[] { talked, vague, advised, told }.Select((o, i) => RelaisBench.ShareableRow(others[1] with { Id = "q" + i }, o, [], false)), RelaisBench.ShareableRow(others[1] with { Id = "ecrite" }, talked with { Skipped = "Demande de modification." }, [], false)];
        totals = RelaisBench.Totals(rows);
        var journeys = JsonSerializer.Serialize(totals["parcours"], RelaisBench.Compact);
        Require(journeys == """{"questions":5,"parGenre":{"recherche":2,"suite":1,"vague":1},"parProvenance":{"conseil général":1,"fiche":1,"tickets":1},"avecVecteurs":1,"plancherAtteint":1,"certain":1,"meilleurTicketMedian":0.712,"premiereFicheMediane":0.445,"comprehensionMedianeMs":800,"rechercheMedianeMs":40,"lectureMedianeMs":null,"ecritureMedianeMs":3000}""",
            "Totaux du parcours incorrects : " + journeys);
        markdown = RelaisBench.Markdown(new() { ["source"] = "Bibliothèque locale" }, totals, rows);
        Require(markdown.Contains("| imprimante | suite après échec | 0.71 | oui | 0.68 | 0.45 | oui | 3 + 1 | 2 | tickets | 900 ms | 40 ms | 0 ms | 5200 ms |", StringComparison.Ordinal)
            && markdown.Contains("| q2 | recherche |  | non |  |  | non | 0 + 0 | 0 | conseil général | 800 ms | 60 ms | 0 ms | 3000 ms |", StringComparison.Ordinal)
            && !markdown.Contains("galet bleu", StringComparison.Ordinal), "Résumé lisible du parcours incorrect :\n" + markdown);
        return Task.CompletedTask;
    }

    private static TicketLibrarySeed HistorySeed(string id, string title, int status, string category, DateTimeOffset date, string site = "https://histoire.example/glpi") => new()
    {
        Ticket = new(id, site + "/front/ticket.form.php?id=" + id), Title = title, StatusCode = status, Status = status == 6 ? "Clos" : status == 5 ? "Résolu" : "En cours",
        Category = category, LastModifiedRaw = date.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), LastModifiedAt = date,
        LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddDays(1)
    };

    private static Task<TicketLibraryWriteResult> HistorySave(TicketLibraryStore store, TicketLibrarySeed seed, string kind = "Solution", bool complete = true, string? text = null) =>
        store.SaveDetailAsync(seed, new TicketDetailResult
        {
            Ticket = seed.Ticket, Title = seed.Title, ReadAt = seed.ObservedAt, Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
            Sections = [new() { Name = "Traitement recueilli", Kind = "timeline", TabKey = "timeline", Data = new()
            { Headers = ["Type", "Date", "Auteur", "Contenu"], Rows = [new[] { kind, "2026-10-20 09:00", "Technicien synthétique", text ?? "Remplacer la pièce Zéphyrin " + seed.Ticket.Id + "." }], Complete = true } }]
        }, new() { Complete = complete, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");

    // Questions drawn from the solved tickets of a synthetic library: eligibility, spread, determinism and confidentiality.
    internal static async Task HistoryAsync(string root)
    {
        var store = new TicketLibraryStore(Path.Combine(root, "relais-bench-history.db"));
        var start = new DateTimeOffset(2024, 1, 1, 8, 0, 0, TimeSpan.Zero);
        // Four GLPI categories of very different sizes, about one solved ticket every three days. Numbers and titles are recognisable in any output.
        var sizes = new (string Category, int Count)[] { ("Réseau > Wi-Fi", 120), ("Imprimantes", 80), ("Messagerie", 40), ("Téléphonie", 10) };
        var eligible = new Dictionary<string, (string Category, DateTimeOffset Date)>(StringComparer.Ordinal);
        var number = 987000;
        foreach (var (category, count) in sizes)
            for (var i = 0; i < count; i++)
            {
                var id = (number++).ToString(System.Globalization.CultureInfo.InvariantCulture); var date = start.AddDays(i * 3 + (id[^1] - '0') % 3);
                await HistorySave(store, HistorySeed(id, "Panne Zéphyrin " + category + " poste " + i, i % 2 == 0 ? 6 : 5, category, date));
                eligible[id] = (category, date);
            }
        // Excluded: still open, closed without a solution, incomplete reading, another installation.
        await HistorySave(store, HistorySeed("986001", "Panne Zéphyrin ouverte", 2, "Imprimantes", start));
        await HistorySave(store, HistorySeed("986002", "Panne Zéphyrin sans solution", 6, "Imprimantes", start), kind: "Suivi");
        await HistorySave(store, HistorySeed("986003", "Panne Zéphyrin lecture partielle", 6, "Imprimantes", start), complete: false);
        await HistorySave(store, HistorySeed("986004", "Panne Zéphyrin ailleurs", 6, "Imprimantes", start, "https://ailleurs.example/glpi"));
        // Excluded too: a closing text repeated across unrelated tickets documents no fix, nor does a solution stating no action.
        string[] unrelated = ["Badge refusé", "Écran figé", "Clavier muet", "Souris lente", "Imprimante absente"];
        for (var i = 0; i < unrelated.Length; i++)
            await HistorySave(store, HistorySeed("98601" + i, unrelated[i], 6, "Divers", start.AddDays(i)), text: "Problème résolu, ticket clôturé.");
        await HistorySave(store, HistorySeed("986020", "Casque Zéphyrin muet", 6, "Divers", start), text: "Résolu.");
        var installation = ObjectIdentity.Installation("https://histoire.example/glpi/front/ticket.form.php?id=1");
        var found = await store.RelaisBenchHistoryAsync(installation, default);
        Require(found.Count == eligible.Count && found.All(t => eligible.ContainsKey(t.Id) && t.Title.StartsWith("Panne Zéphyrin", StringComparison.Ordinal) && t.Date == eligible[t.Id].Date
            && t.Category == eligible[t.Id].Category), $"Seuls les tickets résolus ou clos de l’installation avec une solution confirmée sont retenus : {found.Count} sur {eligible.Count}, en trop "
            + string.Join(", ", found.Select(t => t.Id).Where(id => !eligible.ContainsKey(id))));

        var questions = RelaisBench.HistoryQuestions(found);
        Require(questions.Count == RelaisBench.MaxQuestions && questions.Select((q, i) => q.Id == "hist-" + (i + 1).ToString("0000", System.Globalization.CultureInfo.InvariantCulture)).All(ok => ok)
            && questions.All(q => q.Confidential && !q.SameConversation && q.Category == "historique" && q.Question.StartsWith("Cherche une solution pour Panne Zéphyrin", StringComparison.Ordinal)
                && q.Expected is { CitedTickets.Count: 1, Tools.Count: 0, Filters.Count: 0 } && eligible.ContainsKey(q.Expected.CitedTickets[0]))
            && questions.Select(q => q.Expected!.CitedTickets[0]).Distinct().Count() == questions.Count, "Les questions de l’historique ont un mauvais format.");
        // One per category and per round: the 10 tickets of the smallest category are all taken, the 190 others are shared evenly.
        var perCategory = questions.GroupBy(q => eligible[q.Expected!.CitedTickets[0]].Category).ToDictionary(g => g.Key, g => g.ToList());
        Require(perCategory["Téléphonie"].Count == 10 && perCategory["Messagerie"].Count == 40 && perCategory["Imprimantes"].Count == 75 && perCategory["Réseau > Wi-Fi"].Count == 75,
            "Répartition par catégorie incorrecte : " + string.Join(", ", perCategory.Select(p => p.Key + "=" + p.Value.Count)));
        // Within a category the picks follow its whole chronology, from the first months to the last ones.
        var dates = perCategory["Réseau > Wi-Fi"].Select(q => eligible[q.Expected!.CitedTickets[0]].Date).Order().ToArray();
        var span = sizes[0].Count * 3;
        Require(dates[0] < start.AddDays(span / 10) && dates[^1] > start.AddDays(span * 9 / 10) && dates.Zip(dates.Skip(1), (a, b) => (b - a).TotalDays).Max() < 10,
            "Les questions d’une catégorie doivent couvrir toutes ses dates.");
        Require(questions.Zip(questions.Skip(1), (a, b) => eligible[a.Expected!.CitedTickets[0]].Date <= eligible[b.Expected!.CitedTickets[0]].Date).All(ok => ok),
            "Les questions de l’historique suivent l’ordre chronologique.");
        static string Signature(IEnumerable<RelaisBenchQuestion> set) => string.Join("\n", set.Select(q => q.Id + "|" + q.Question + "|" + q.Expected!.CitedTickets[0]));
        Require(Signature(RelaisBench.HistoryQuestions(found.AsEnumerable().Reverse())) == Signature(questions)
            && Signature(RelaisBench.HistoryQuestions(found.OrderBy(t => t.Title, StringComparer.Ordinal))) == Signature(questions)
            && Signature(RelaisBench.HistoryQuestions(await store.RelaisBenchHistoryAsync(installation, default))) == Signature(questions),
            "Le même historique doit donner les mêmes questions, quel que soit l’ordre de lecture.");
        Require(RelaisBench.HistoryQuestions(found, 7).Select(q => eligible[q.Expected!.CitedTickets[0]].Category).Distinct().Count() == 4 && RelaisBench.HistoryQuestions([]).Count == 0,
            "Un petit échantillon couvre déjà chaque catégorie.");
        var cleaned = RelaisBench.HistoryTitle("Ticket #4521 :  Imprimante\tAster\u0007 bloquée (voir n° 12) ");
        Require(cleaned == "Imprimante Aster bloquée (voir )" && RelaisBench.HistoryTitle(new string('a', 90) + " " + new string('b', 100)).Length == 90
            && RelaisBench.HistoryTitle(" #12 ") == "", "Nettoyage des titres incorrect : " + cleaned);

        // Nothing of this set leaves in the report to hand over, even with the texts option: no title, no expected number.
        var rows = questions.Select((q, i) =>
        {
            var ticket = q.Expected!.CitedTickets[0];
            RelaisAgentCitation[] sources = i % 3 == 0 ? [] : [new("S1", "Ticket #" + ticket + " · Panne Zéphyrin", "Remplacer la pièce Zéphyrin " + ticket + ".",
                i % 3 == 1 ? ticket : "1", "https://histoire.example/glpi/front/ticket.form.php?id=" + ticket, true)];
            var seen = new RelaisBenchObservation(4, [new("solutions", 4000)], [new("assistance", new RelaisAgentMove("solutions", Text: q.Question["Cherche une solution pour ".Length..]))],
                "Remplacer la pièce Zéphyrin " + ticket + ".", sources, true, i % 3 == 1, false, false, false, "solutions", .9, "CPU");
            return RelaisBench.ShareableRow(q, seen, RelaisBench.Evaluate(q, seen), texts: true);
        }).ToArray();
        var totals = RelaisBench.Totals(rows);
        var shared = JsonSerializer.Serialize(new { totals, rows }, RelaisBench.Compact) + RelaisBench.Markdown(new() { ["jeu"] = "Historique de la bibliothèque" }, totals, rows);
        Require(!shared.Contains("Zéphyrin", StringComparison.Ordinal) && !shared.Contains("987", StringComparison.Ordinal) && !shared.Contains("histoire.example", StringComparison.Ordinal)
            && !shared.Contains("Wi-Fi", StringComparison.Ordinal) && !shared.Contains("Imprimantes", StringComparison.Ordinal),
            "Le rapport à transmettre d’un jeu tiré de l’historique contient un texte lu dans GLPI : " + shared);
        Require((int)totals["ticketsAttendus"]! == 200 && (int)totals["ticketsAttendusTrouves"]! == 67 && (double)totals["tauxTicketAttendu"]! == .335
            && shared.Contains("Ticket attendu parmi les sources : 67 sur 200 (33.5%).", StringComparison.Ordinal)
            && rows.Count(row => row["ticketAttendu"] is true) == 67 && rows.All(row => (string)row["verdict"]! is "reussie" or "echouee"),
            "Le taux de tickets attendus trouvés parmi les sources est faux : " + JsonSerializer.Serialize(totals, RelaisBench.Compact));
        // A third of the answers searched solutions and cited none: they are counted apart, without any text.
        Require((int)totals["sansSolutionDocumentee"]! == 67 && rows.Count(row => ((Dictionary<string, object?>)row["reponse"]!)["sansSolutionDocumentee"] is true) == 67
            && shared.Contains("Réponses sans solution documentée : 67 sur 200.", StringComparison.Ordinal),
            "Le rapport doit compter les réponses sans solution documentée : " + JsonSerializer.Serialize(totals, RelaisBench.Compact));
        // A question without expected ticket, or an ignored one, stays out of the rate; an error counts as not found.
        var nothing = new RelaisBenchObservation(1, [], [], "", [], false, false, false, false, false, "", 0, "");
        Require(RelaisBench.ShareableRow(questions[0] with { Expected = null }, nothing, [], false)["ticketAttendu"] is null
            && RelaisBench.ShareableRow(questions[0], nothing with { Skipped = "Demande de modification." }, [], false)["ticketAttendu"] is null
            && RelaisBench.ShareableRow(questions[0], nothing with { ErrorType = "TimeoutException" }, [], false)["ticketAttendu"] is false,
            "Une question sans ticket attendu ou ignorée n’entre pas dans le taux ; une erreur compte comme ticket absent.");
    }
}
