using GlpiPilot.Core;
using Microsoft.Data.Sqlite;
using System.Text.Json;

// This host also serves the resident engine, the real one and the fake one of the checks.
if (RelaisLlamaWorker.TryRunBundled(args, out var engineCode)) { Environment.ExitCode = engineCode; return; }
if (args is [RelaisLlamaChecks.FakeSwitch, var fakeMode])
{
    Environment.ExitCode = RelaisLlamaWorker.ServeOwned(() => fakeMode == "deaf" ? RelaisLlamaChecks.Deaf() : new RelaisLlamaChecks.FakeEngine(fakeMode));
    return;
}
if (args is ["--cuda-reception", .. var options])
{
    if (options is not [] and not ["--sans-carte", _]) throw new ArgumentException("Option de réception CUDA inconnue.");
    await RelaisCudaChecks.DownloadAsync(options is ["--sans-carte", var cpuId] ? cpuId : null);
    return;
}
if (args is ["--cuda-composant", var archives, .. var mode])
{
    if (mode.Length > 0 && mode is not ["--sans-carte"] and not ["--modele", _]) throw new ArgumentException("Option de qualification CUDA inconnue.");
    await RelaisCudaChecks.RunAsync(archives, mode is ["--sans-carte"], mode is ["--modele", var id] ? id : null);
    return;
}
if (RelaisHarnessFakes.TryRun(args, out var harnessCode)) { Environment.ExitCode = harnessCode; return; }
if (args is ["--harnais-reel", var harnessFolder, var harnessTools, var harnessEngine, var harnessWeights, var harnessComponent, .. var harnessArguments])
{
    using var generation = harnessEngine == "factice" ? null : RelaisGenerationSettings.Use(RelaisGenerationSettings.Create(), "balanced");
    if (harnessEngine != "factice")
    {
        var model = RelaisModelCatalog.LanguageForWeights(harnessWeights) ?? throw new InvalidOperationException("Poids du catalogue requis pour qualifier le profil de production.");
        Console.WriteLine("HARNESS_PROFILE " + JsonSerializer.Serialize(new { modelId = model.Id, profile = RelaisGenerationSettings.Capture(model) },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
    }
    Environment.ExitCode = await RelaisHarnessChecks.RealAsync(harnessFolder, harnessTools, harnessEngine, harnessWeights, harnessComponent, harnessArguments) ? 0 : 1;
    return;
}
if (args is ["--relais-llama-abi", var abiPack]) { RelaisLlamaChecks.Abi(abiPack); return; }
var root = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-ResolutionChecks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var passed = 0; var total = 0;
try
{
    if (args is ["--correction-manuelle"])
    {
        await Check("Mémoire · correction manuelle, redémarrage et périmètre", () => RelaisMemoryChecks.ManualCorrectionAsync(Path.Combine(root, "memoire-manuelle")));
        Environment.ExitCode = passed == total ? 0 : 1;
        return;
    }
    if (args is ["--volume", var volume] && int.TryParse(volume, out var volumeTickets) && volumeTickets is >= 1000 and <= 200000)
    {
        await Check("Recherche sur une grande bibliothèque · tous les tickets résolus regardés, durée mesurée", () => RelaisVolumeChecks.RunAsync(Path.Combine(root, "volume"), volumeTickets));
        Environment.ExitCode = passed == total ? 0 : 1;
        return;
    }
    if (args is ["--examen-seul"])
    {
        await Check("Examen · questions tirées de vrais tickets, tickets cachés à chaque porte, notes et bilan sans texte", () => RelaisExamChecks.RunAsync(Path.Combine(root, "examen")));
        Environment.ExitCode = passed == total ? 0 : 1;
        return;
    }
    if (args is ["--attribution-seule"])
    {
        await Check("Assistant · dossier nommé, abstention du rédacteur et reprise après refus", () => RelaisTicketRoutingChecks.RunAsync(Path.Combine(root, "dossier-nomme")));
        await Check("Attribution · objet, geste, référence et passage au-delà des premiers rangs", () => RelaisAttributionChecks.RunAsync(Path.Combine(root, "attribution")));
        await Check("Attribution · régressions du parcours de réponse, des citations et des cartes", () => RelaisAnswerChecks.RunAsync(root));
        await Check("Attribution · audience publique et assistant sans modèle", () => RelaisAnswerChecks.OtherwiseAsync(Path.Combine(root, "audiences")));
        return;
    }
    if (args is ["--documents-real", var documentsPack, var documentsModel])
    {
        using var generation = RelaisGenerationSettings.Use(RelaisGenerationSettings.Create(), "balanced");
        Console.WriteLine("DOCUMENT_PROFILE " + JsonSerializer.Serialize(new { modelId = documentsModel,
            profile = RelaisGenerationSettings.Capture(RelaisModelCatalog.Language(documentsModel)) },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        await RelaisDocumentRealChecks.RealAsync(documentsPack, documentsModel);
        return;
    }
    if (args is ["--relais-import-check", var importPack, var archive])
    {
        if (AppPaths.TestDataRoot is null) throw new InvalidOperationException("Profil de test isolé requis.");
        var imported = await RelaisModelCatalog.ImportPackAsync(importPack, archive, default);
        if (RelaisModelCatalog.WeightsPath(importPack, RelaisModelCatalog.Get(imported)) is null)
            throw new InvalidOperationException("Les poids importés ne sont pas reconnus.");
        Console.WriteLine("Import ZIP et poids vérifiés " + imported + " · sélection automatique " + RelaisModelCatalog.SelectedId(importPack));
        return;
    }
    if (args is ["--relais-install-check", var installPack, var installId])
    {
        if (AppPaths.TestDataRoot is null) throw new InvalidOperationException("Profil de test isolé requis.");
        var downloading = RelaisModelCatalog.Get(installId);
        Console.WriteLine($"MODEL_DOWNLOAD model={downloading.Id} expected_bytes={downloading.DownloadBytes} started");
        await RelaisModelCatalog.InstallAsync(installPack, installId, default, new ModelDownloadProgress(downloading));
        Console.WriteLine("Téléchargement vérifié " + RelaisModelCatalog.Get(installId).Name);
        return;
    }
    // The component as the application installs it, from its published archive.
    if (args is ["--harnais-installer"])
    {
        if (AppPaths.TestDataRoot is null) throw new InvalidOperationException("Profil de test isolé requis.");
        await RelaisHarnessComponent.InstallAsync(default);
        Console.WriteLine("Composant vérifié " + await RelaisHarnessComponent.VerifiedAsync(default));
        return;
    }
    // An optional last argument names the application published as the pack publishes it, to host the resident engine.
    if (args is ["--relais-model-agent", var agentPack, var agentId, var reasoning, .. var published] && published.Length <= 1)
    {
        await RelaisModelChecks.RealAsync(agentPack, agentId, reasoning, published.FirstOrDefault());
        return;
    }
    // The texts of the assistant and the vectors of the search by meaning, with real weights.
    if (args is ["--relais-writing", var writingPack, var writingId]) { await RelaisWritingChecks.RealAsync(writingPack, writingId); return; }
    // Reranking is qualified separately: no language model or retrieval path is needed for these fixed pairs.
    if (args is ["--relais-rank-real", var rankingPack]) { await RelaisRankRealChecks.RealAsync(rankingPack); return; }
    // Every way to look for tickets, measured on the invented library with the vectors of a pack.
    if (args is ["--relais-search", var searchPack, .. var searchFiles] && searchFiles.Length <= 2)
    {
        await RelaisQualityChecks.MeaningAsync(Path.Combine(root, "search"), searchPack, searchFiles.ElementAtOrDefault(0), searchFiles.ElementAtOrDefault(1));
        return;
    }
    // Messages of the invented library answered with real weights: a dozen printed, or a file of them, one line per answer.
    if (args is ["--relais-answers", var answersPack, var answersId, .. var answersKept] && answersKept.Length <= 1)
    {
        await RelaisQualityChecks.AnswersAsync(Path.Combine(root, "answers"), null, null, answersPack, answersId, answersKept.FirstOrDefault(), null);
        return;
    }
    if (args is ["--relais-quality", var qualityFile, var qualityOutput, var qualityPack, var qualityId, .. var qualityMore] && qualityMore.Length <= 2)
    {
        static string? Given(string? value) => value is null or "-" ? null : value;
        await RelaisQualityChecks.AnswersAsync(Path.Combine(root, "quality"), Given(qualityFile), qualityOutput, qualityPack, qualityId, Given(qualityMore.ElementAtOrDefault(0)), Given(qualityMore.ElementAtOrDefault(1)));
        return;
    }
    if (args is ["--relais-downloads-only"])
    {
        await Check("Relais local · adoption hors ligne et réparation de la paire Qwen4", () => RelaisModelChecks.AdoptionAsync(root));
        await Check("Relais local · inventaire GGUF, reprise, empreinte, réparation et fichiers conservés", () => RelaisModelChecks.StorageAsync(root));
        await Check("Relais local · catalogue et conseil selon la mémoire", () => RelaisModelChecks.Advice(root));
        await Check("Relais local · progression, interruption et annulation reprenables", () => RelaisModelChecks.DownloadFeedbackAsync(root));
        Console.WriteLine($"{passed}/{total} model download checks passed."); Environment.ExitCode = passed == total ? 0 : 1; return;
    }
    if (args is ["--real-draft"])
    {
        await RelaisRealDraftChecks.RealDraftAsync(root);
        return;
    }
    if (args is ["--redaction"])
    {
        await Check("Texte et contrôles de rédaction", RelaisHarnessChecks.Texts);
        await Check("Correction dans la même session ACP", () => RelaisHarnessChecks.DraftValidationAsync(Path.Combine(root, "redaction")));
        await Check("Clarification après référence invalide", () => RelaisHarnessChecks.ClarificationAsync(Path.Combine(root, "clarification")));
        Console.WriteLine($"{passed}/{total} contrôles de rédaction réussis."); Environment.ExitCode = passed == total ? 0 : 1; return;
    }
    if (args is ["--harnais-metrics-only"])
    {
        await Check("Assistant approfondi · mesures du moteur strictement numériques et bornées", RelaisHarnessEngineDiagnosticsChecks.RunAsync);
        Console.WriteLine($"{passed}/{total} engine diagnostic checks passed."); Environment.ExitCode = passed == total ? 0 : 1; return;
    }
    if (args is ["--user-harness"])
    {
        await Check("Utilisateur · catalogue MCP et refus des appels non annoncés", RelaisMcpChecks.ProtocolAsync);
        await Check("Utilisateur · lecture d’aide obligatoire, droits et sources distinctes", RelaisUserToolsChecks.BoundariesAsync);
        await Check("Utilisateur · hôte OpenCode, profils, capacités et révocation", () => RelaisHarnessChecks.UserAsync(Path.Combine(root, "harnais-utilisateur")));
        Console.WriteLine($"{passed}/{total} user harness checks passed."); Environment.ExitCode = passed == total ? 0 : 1; return;
    }
    await Check("Documents locaux · extraction, stockage et index vérifiables", () => RelaisDocumentChecks.RunAsync(Path.Combine(root, "documents-core")));
    await Check("Documents locaux · analyse LLM vérifiée et bornée", RelaisRagPreparationChecks.Run);
    await Check("Documents locaux · recherche, citations, OpenCode, droits et rapport sans contenu privé", () => RelaisDocumentAnswerChecks.RunAsync(Path.Combine(root, "documents-answer")));
    if (args is ["--documents-only"]) { Console.WriteLine($"{passed}/{total} document checks passed."); Environment.ExitCode = passed == total ? 0 : 1; return; }
    await Check("Assistant approfondi · configuration, environnement, dossier et message du composant", () => RelaisHarnessChecks.ConfigurationAsync(Path.Combine(root, "harnais-configuration")));
    await Check("Assistant approfondi · texte affiché : états inventés, numéros inventés, valeurs à vérifier", RelaisHarnessChecks.Texts);
    await Check("Assistant approfondi · lignes du protocole, entières, coupées ou trop longues", RelaisHarnessChecks.LinesAsync);
    await Check("Assistant approfondi · mesures du moteur strictement numériques et bornées", RelaisHarnessEngineDiagnosticsChecks.RunAsync);
    await Check("Assistant approfondi · outils : protocole, bornes, appel interrompu", RelaisMcpChecks.ProtocolAsync);
    await Check("Assistant approfondi · outils : tube privé, jeton, session, relais perdu", RelaisMcpChecks.PipeAsync);
    await Check("Assistant approfondi · outils : paramètres contrôlés, périodes calculées par l’application", RelaisMcpChecks.Arguments);
    await Check("Assistant approfondi · outils : aperçus sans enregistrement, sorties bornées, étapes visibles", RelaisMcpChecks.ToolboxAsync);
    await Check("Utilisateur · lecture d’aide obligatoire, droits et sources distinctes", RelaisUserToolsChecks.BoundariesAsync);
    await Check("Utilisateur · hôte OpenCode, profils, capacités et révocation", () => RelaisHarnessChecks.UserAsync(Path.Combine(root, "harnais-utilisateur")));
    await Check("Assistant approfondi · outils sur la bibliothèque inventée : chercher, lire, compter, autre installation", () => RelaisMcpChecks.LibraryAsync(Path.Combine(root, "harnais-bibliotheque")));
    await Check("Assistant approfondi · composant épinglé : téléchargement, empreinte, reprise, archive importée, retrait", () => RelaisHarnessComponentChecks.InstallAsync(root));
    await Check("Assistant approfondi · réponses, outils, reprise et arrêt complet", () => RelaisHarnessChecks.AnswersAsync(Path.Combine(root, "harnais-reponses")));
    await Check("Assistant approfondi · tout ce que le composant demande de plus est refusé", () => RelaisHarnessChecks.RefusesAsync(Path.Combine(root, "harnais-refus")));
    await Check("Assistant approfondi · chaque panne mesurée arrête la question et la suivante répond", () => RelaisHarnessChecks.StopsAsync(Path.Combine(root, "harnais-pannes")));
    await Check("Assistant approfondi · démarrages manqués du composant et du moteur", () => RelaisHarnessChecks.StartsAsync(Path.Combine(root, "harnais-demarrages")));
    await Check("Assistant approfondi · une seule copie du modèle : moteur prêté, repris, refusé pendant une installation", () => RelaisHarnessChecks.ExclusiveAsync(Path.Combine(root, "harnais-exclusif")));
    await Check("Assistant approfondi · bouton Arrêter, repos, préchauffage, fin de l’application", () => RelaisHarnessChecks.CancelsAsync(Path.Combine(root, "harnais-arrets")));
    if (args is ["--harnais"]) { Console.WriteLine($"{passed}/{total} harness checks passed."); Environment.ExitCode = passed == total ? 0 : 1; return; }
    await Check("Relais local · adoption hors ligne et réparation de la paire Qwen4", () => RelaisModelChecks.AdoptionAsync(root));
    await Check("Relais local · catalogue, reprise, empreinte, conservation des fichiers et sortie JSON", () => RelaisModelChecks.StorageAsync(root));
    await Check("Relais local · modèle conseillé selon la mémoire du poste, génération Qwen, délai des modèles lents et Bonsaï épinglé", () => RelaisModelChecks.Advice(root));
    await Check("Relais local · progression du téléchargement, connexion figée reprenable et annulation", () => RelaisModelChecks.DownloadFeedbackAsync(root));
    await Check("Banc d’essai · format des questions, jugement des réponses et rapport sans texte lu dans GLPI", RelaisBenchChecks.Run);
    await Check("Banc d’essai · questions tirées de l’historique : éligibilité, répartition, déterminisme et rapport sans titre ni numéro", () => RelaisBenchChecks.HistoryAsync(root));
    await Check("Assistant · demandes vagues et recherches d’incidents ouverts", () => RelaisIncidentIntentChecks.RunAsync(root));
    await Check("Assistant · mots joints et état présent", () => RelaisPresentChecks.RunAsync(root));
    await Check("Assistant · un ticket nommé par son numéro, quel que soit son état", () => RelaisNamedTicketsChecks.RunAsync(Path.Combine(root, "tickets-nommes")));
    await Check("Assistant · passages du dossier nommé, cité ou montré", () => RelaisTicketRecordChecks.RunAsync(Path.Combine(root, "passages-ticket")));
    await Check("Journal d’essai · étapes notées sans changer la réponse, une question à la fois", () => RelaisJournalChecks.RecorderAsync(Path.Combine(root, "journal-essai")));
    await Check("Journal d’essai · références longues entièrement masquées", RelaisJournalChecks.LongNumbers);
    await Check("Journal d’essai · dernier avis valide conservé", RelaisJournalChecks.ValidMarks);
    await Check("Journal d’essai · ligne Unicode illisible isolée", RelaisJournalChecks.UnicodeLines);
    await Check("Journal d’essai · constats, étape perdue, rapport sans texte ni numéro, questions à rejouer", RelaisJournalChecks.Reviews);
    await Check("Assistant · clôture administrative et procédure documentée", () => RelaisAdministrativeClosureChecks.RunAsync(Path.Combine(root, "clotures-administratives")));
    await Check("Assistant · lecture du message : genres rectifiés, suites, textes illisibles", RelaisAnswerChecks.Reading);
    await Check("Assistant · texte de la réponse : tri consommé, renvois renumérotés, texte qui s’écrit, valeurs à vérifier", RelaisAnswerChecks.Text);
    await Check("Assistant · dossier nommé, abstention du rédacteur et reprise après refus", () => RelaisTicketRoutingChecks.RunAsync(Path.Combine(root, "dossier-nomme")));
    await Check("Attribution · objet, geste, référence et passage au-delà des premiers rangs", () => RelaisAttributionChecks.RunAsync(Path.Combine(root, "attribution")));
    await Check("Assistant · réponse rédigée : dossier, sources exactes, fiches, conseil général, suites, pannes et tickets modifiés", () => RelaisAnswerChecks.RunAsync(root));
    await Check("Assistant · solutions publiées seules, et sans modèle de langage", () => RelaisAnswerChecks.OtherwiseAsync(root));
    await Check("Mémoire · secrets refusés, phrases qui en parlent acceptées", RelaisMemoryChecks.Secrets);
    await Check("Mémoire · « retiens que », « chez nous, X veut dire Y », « oublie » reconnus sans modèle", RelaisMemoryChecks.Commands);
    await Check("Mémoire · les mots de la personne, jamais ceux d’un ticket ni d’une réponse", RelaisMemoryChecks.Words);
    await Check("Mémoire · source, date, version courante seule, espaces séparés, fichier chiffré sans index", () => RelaisMemoryChecks.ContractAsync(Path.Combine(root, "memoire-contrat")));
    await Check("Mémoire · oubli en deux temps, aucun octet restant, aucun retour, remise à zéro", () => RelaisMemoryChecks.ForgetAsync(Path.Combine(root, "memoire-oubli")));
    await Check("Mémoire · effets sur la recherche, consignes affichées, portée, injection, parcours identique sans souvenir", () => RelaisMemoryChecks.RecallAsync(Path.Combine(root, "memoire-rappel")));
    await Check("Mémoire · correction manuelle, redémarrage et périmètre", () => RelaisMemoryChecks.ManualCorrectionAsync(Path.Combine(root, "memoire-manuelle")));
    await Check("Mémoire · hors des sauvegardes et de la bibliothèque", () => RelaisMemoryChecks.ApartAsync(Path.Combine(root, "memoire-part")));
    await Check("Relais local · sélection FTS de solutions confirmées par installation et repli documentaire", async () =>
    {
        var store = Store("relais-local"); var solved = Seed("300", "Imprimante Delta E42", 6);
        await Save(store, solved, "Remplacer le galet de l’imprimante Delta.");
        await Save(store, Seed("301", "Imprimante Delta E42", 2));
        var other = Seed("302", "Imprimante Delta E42", 6); other.Ticket = new("302", "https://ailleurs.example/front/ticket.form.php?id=302");
        await Save(store, other);
        var installation = ObjectIdentity.Installation(solved.Ticket.Url);
        var result = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Comment réparer l’imprimante Delta E42 ?", "", default);
        Require(result.Mode == "sources" && result.Sources.Count == 1 && result.Sources[0].Ticket.Id == "300");
        var absent = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Satellite Orion", "", default);
        Require(absent.Mode == "empty");
    });
    await Check("Relais local · tous les candidats FTS sont évalués avant de garder les trois plus pertinents", () => RelaisSearchChecks.RankingAsync(root));
    await Check("Lectures GLPI observées · une copie datée à la minute sert tant que GLPI ne montre pas d’autre changement", () => RelaisObservationChecks.MinuteAsync(Path.Combine(root, "lectures-a-la-minute")));
    await Check("Lectures GLPI observées · textes d’une ancienne règle de lecture effacés une seule fois, titres gardés", () => RelaisObservationChecks.EarlierReaderAsync(Path.Combine(root, "lectures-observees")));
    await Check("Recherche par le sens · octets signés, proximité gardée, fusion des rangs et de leurs poids", RelaisVectorChecks.Numbers);
    await Check("Recherche par le sens · table créée dans une bibliothèque existante, vecteurs périmés, solutions publiées, ticket supprimé, hors des exports", () => RelaisVectorChecks.KeptAsync(Path.Combine(root, "sens-vecteurs")));
    await Check("Recherche par le sens · lecture en arrière-plan interrompue par une question, reprise ensuite, sans poids ni moteur", () => RelaisVectorChecks.BackgroundAsync(Path.Combine(root, "sens-fond")));
    await Check("Reclassement · tickets reclassés par score, ce que le message nomme exactement en tête, repli exact et annulation de l’appelant", () => RelaisVectorChecks.RerankedAsync(Path.Combine(root, "sens-reclassement")));
    await Check("Reclassement · compte de la question : en cours, utilisé, repli motivé, indisponible sans effacer ce qui a été fait", () => { RelaisVectorChecks.RankRun(); return Task.CompletedTask; });
    await Check("Recherche par le sens · usage réel par question, outils OpenCode, index partiel, replis et annulation", () => RelaisVectorChecks.ExecutionAsync(Path.Combine(root, "sens-execution")));
    await Check("Fiches intégrées · retrouvées par les mots et par le sens, jamais mêlées aux tickets", () => RelaisVectorChecks.SheetsAsync(Path.Combine(root, "sens-fiches")));
    await Check("Recherche · plein texte seul sur la bibliothèque inventée : 288 tickets, 192 questions", () => RelaisQualityChecks.WordsAsync(Path.Combine(root, "qualite-mots")));
    await Check("Recherche par les mots · une ligne par ticket résolu, bibliothèque existante remplie en fond, sortie immédiate, texte privé et effacement", () => RelaisWordsChecks.RunAsync(Path.Combine(root, "mots-par-ticket")));
    await Check("Examen · questions tirées de vrais tickets, tickets cachés à chaque porte, notes et bilan sans texte", () => RelaisExamChecks.RunAsync(Path.Combine(root, "examen")));
    await Check("Assistant · clôture apprise des données : texte répété sur des sujets différents ou sans action, correctif d’une famille gardé", RelaisAssistantChecks.ClosuresAsync);
    await Check("Assistant · « problème de vpn » cite les deux vraies solutions, jamais la clôture générique, et liste les tickets sans solution", () => RelaisAssistantChecks.GenericClosureAsync(Path.Combine(root, "assistant-generique")));
    await Check("Assistant · clôture seule : aucune solution documentée, tickets listés, recherche plus large proposée", () => RelaisAssistantChecks.UndocumentedAsync(Path.Combine(root, "assistant-sans-solution")));
    await Check("Assistant · question vague : sujets tirés des catégories, puis relance qui affine la recherche", () => RelaisAssistantChecks.ClarifyAndFollowUpAsync(Path.Combine(root, "assistant-precision")));
    await Check("Relais local · extrait du cache dans la fenêtre lue en direct, espaces reformattés et texte disparu", () => RelaisSearchChecks.CorroborationAsync(root));
    await Check("Assistant · salut, bonjour, merci, ça va, ok, tu fais quoi : conversation sans recherche ni source ; demande vide, rien de proche et question sur la réponse, sans modèle", () => RelaisConversationChecks.RunAsync(root));
    await Check("Assistant · mots répétés par presque tous les tickets appris des données, jamais cherchés", () => RelaisConversationChecks.CommonWordsAsync(root));
    await Check("Assistant · la solution, puis le passage, qui nomme le sujet est citée quand le titre ne le nomme pas", () => RelaisConversationChecks.PassageAsync(root));
    await Check("Relais local · visibilité du fragment et séparation des audiences", async () =>
    {
        var store = Store("relais-audiences");
        var installation = ObjectIdentity.Installation(Seed("310", "Test", 6).Ticket.Url);
        async Task Record(string id, string audience, string footer)
        {
            var seed = Seed(id, "Titre interne Neptune", 6);
            var detail = Detail(seed);
            var data = detail.Sections[0].Data;
            data.Headers.AddRange(["Informations", "Visibilité"]);
            data.Rows = [new[] { "Solution", "", "", "Remplacer le galet de l’imprimante Atlas.", footer, audience }];
            await store.SaveDetailAsync(seed, detail, new() { Complete = true }, "audience-test");
        }
        await Record("310", "Publique", ""); await Record("311", "Privée", "");
        await Record("312", "Publique", "Privé"); await Record("313", "", "Public");
        await Save(store, Seed("314", "Titre interne ancien", 6), "Public : remplacer le galet de l’imprimante Atlas.");
        var published = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Imprimante Atlas", "", default, publicOnly: true);
        Require(published.Sources.Count == 1 && published.Sources[0].Ticket.Id == "310" && published.Sources[0].Title == "Solution publiée");
        var hiddenTitle = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Titre interne Neptune", "", default, publicOnly: true);
        Require(hiddenTitle.Mode == "empty");
        var technical = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Imprimante Atlas", "", default);
        Require(technical.Sources.Any(s => s.Ticket.Id != "310"));
    });
    await Check("Tickets d’un GLPI ordinaire · solution et suivi sans marque lus par un technicien, privé jamais, date de résolution réelle", () => RelaisOrdinaryGlpiChecks.RunAsync(Path.Combine(root, "glpi-ordinaire")));
    await Check("Relais local · paraphrase française, sujet demandé et code de diagnostic", async () =>
    {
        var store = Store("relais-sujets");
        var seed = Seed("320", "Imprimante atelier", 6);
        var installation = ObjectIdentity.Installation(seed.Ticket.Url);
        await Save(store, seed, "Le remplacement du galet a rétabli le service.");
        await Save(store, Seed("321", "Connexion au réseau", 6), "L’accès au réseau a été rétabli.");
        var printing = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Comment rétablir les impressions en réseau ?", "", default);
        Require(printing.Sources.FirstOrDefault()?.Ticket.Id == "320" && printing.Sources.All(s => s.Ticket.Id != "321"));
        var absent = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Mon réseau VPN ne se connecte plus", "", default);
        Require(absent.Mode == "empty");
        var code = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Imprimante atelier code ZQ908", "", default);
        Require(code.Mode == "empty");
    });
    await Check("Relais local · citations exactes, espaces reformattés, citations ambiguës ou inventées", () =>
    {
        const string kept = "Remplacer le galet.\nRelancer l’impression.";
        Require(TicketLibraryRelaisAssistant.ResolveQuote(kept, "le galet. Relancer") == "le galet.\nRelancer");
        Require(TicketLibraryRelaisAssistant.ResolveQuote(kept, "Supprimer le port") is null);
        Require(TicketLibraryRelaisAssistant.ResolveQuote("galet galet", "galet") is null);
        Require(TicketLibraryRelaisAssistant.ResolveQuote("a a a", "a\na") is null);
        return Task.CompletedTask;
    });
    await Check("Agent Relais · citation à espaces près, tranche exacte affichée, citations ambiguës ou inventées refusées", RelaisAgentQuoteChecks.Run);
    await Check("Harnais Relais · budgets, observations, reprises uniques, boucle, échecs récupérables ou non et annulation", RelaisAgentHarnessChecks.Run);
    await Check("Moteur Relais · une sortie au-delà de 64 Kio est signalée comme trop longue", () => RelaisModelOutputChecks.RunAsync(root));
    await Check("Moteur Relais · le banc lit seulement les nombres des lignes de mesure de llama.cpp, et seulement pendant sa question", () => RelaisEngineMeasureChecks.RunAsync(root));
    await Check("Moteur Relais · réglage d’essai -t, -tb, -b, -ub borné, limité au passage du banc, ligne de commande inchangée sans lui", () => RelaisEngineMeasureChecks.TuningAsync(root));
    await Check("Moteur résident · grammaires synchronisées avec les schémas, suffixes des gabarits et structures llama.cpp", () => { RelaisLlamaChecks.Static(); return Task.CompletedTask; });
    await Check("Moteur résident · le processus termine un déchargement normal de 600 ms", () => RelaisLlamaChecks.UnloadAsync(root));
    await Check("Moteur résident · processus privé, modèle gardé, rien d’une demande dans la suivante, canaux réservés au compte, demande jamais lue arrêtée par l’annulation", RelaisLlamaChecks.ProtocolAsync);
    await Check("Moteur résident · réponses et mesures, annulation coopérative ou arrêt forcé, arrêt après inactivité, une seule relance, repli sur le processus court", () => RelaisLlamaChecks.ResidentAsync(root));
    await Check("Puce graphique · le processeur reprend la même demande, un texte commencé n’est donné qu’une fois, trois essais au plus, réglages toujours et jamais", () => RelaisGraphicsChecks.RunAsync(root));
    await Check("Moteur résident · textes de l’assistant : texte qui s’écrit, annulation en cours, données sans jeton spécial, tête lue d’avance, vecteurs, repli sur le processus court", () => RelaisLlamaChecks.WritingAsync(root));
    await Check("Relais local · retrait des preuves devenues obsolètes pendant la recherche", async () =>
    {
        var store = Store("relais-revision"); var seed = Seed("300", "Imprimante Delta E42", 6);
        await Save(store, seed, "Remplacer le galet bleu.");
        var result = await TicketLibraryRelaisAssistant.AskAsync(store, ObjectIdentity.Installation(seed.Ticket.Url), "Imprimante Delta E42", "", default, progress: step =>
        {
            if (step != "Vérification des citations") return;
            seed.LastModifiedAt = At(11); seed.LastModifiedRaw = "2026-10-20 11:00:00";
            store.ObserveSeedAsync(seed, default).GetAwaiter().GetResult();
        });
        Require(result.Mode == "changed" && result.Points.Count == 0 && result.Sources.Count == 0);
    });
    await Check("Shared title terms lead the ranking and category-only or one-word automatic suggestions are refused", async () =>
    {
        var store = Store("ranking"); var source = Seed("1", "Erreur imprimante laser", 2); source.Category = "Imprimante laser";
        await store.ObserveSeedAsync(source);
        var best = Seed("2", "Imprimante laser", 5); best.Category = source.Category; await Save(store, best);
        var second = Seed("3", "Imprimante laser", 5); second.Category = "Autre"; await Save(store, second);
        var category = Seed("4", "Écran noir", 5); category.Category = source.Category; await Save(store, category);
        var single = Seed("5", "Imprimante bourrage", 5); single.Category = source.Category; await Save(store, single);
        var result = await Find(store, source);
        Require(result.Matches.Select(row => row.Ticket.Id).SequenceEqual(["2", "3"]));
        Require(result.Matches[0].SameCategory && result.Matches[0].TitleTerms.Count == 2 && !result.Matches[1].SameCategory);
    });
    await Check("Resolved complete confirmed predecessors stay in the source installation and exclude the source ticket", async () =>
    {
        var store = Store("eligibility"); var source = Seed("1", "Connexion VPN bloquée", 5); await Save(store, source);
        await Save(store, Seed("2", "Connexion VPN bloquée", 6));
        var otherHost = Seed("3", "Connexion VPN bloquée", 5); otherHost.Ticket = new("3", "https://other.example/glpi/front/ticket.form.php?id=3"); await Save(store, otherHost);
        var otherPath = Seed("4", "Connexion VPN bloquée", 5); otherPath.Ticket = new("4", "https://resolution.example/other/front/ticket.form.php?id=4"); await Save(store, otherPath);
        await Save(store, Seed("5", "Connexion VPN bloquée", 2));
        var partial = Seed("6", "Connexion VPN bloquée", 5); await store.SaveDetailAsync(partial, Detail(partial), new() { Complete = false }, "fixture-v1");
        var stale = Seed("7", "Connexion VPN bloquée", 5); await Save(store, stale); stale.LastModifiedRaw = "2026-10-20 10:00:00"; stale.LastModifiedAt = At(10); await store.ObserveSeedAsync(stale);
        var legacy = Seed("8", "Connexion VPN bloquée", 5); await Save(store, legacy);
        using (var connection = new SqliteConnection(store.ConnectionString))
        {
            await connection.OpenAsync(); using var command = connection.CreateCommand();
            command.CommandText = "UPDATE ticket_library_tickets SET document_json=json_remove(document_json,'$.confirmationId','$.confirmedContentHash','$.confirmationPending') WHERE ticket_key=$key";
            command.Parameters.AddWithValue("$key", TicketLibraryRules.Key(legacy.Ticket)); await command.ExecuteNonQueryAsync();
        }
        var result = await Find(store, source);
        Require(result.Matches.Select(row => row.Ticket.Id).SequenceEqual(["2"]));
    });
    await Check("Distinctive alphanumeric error codes survive token selection without becoming ticket identifiers", async () =>
    {
        var store = Store("codes"); var source = Seed("1", "Erreur E-1234", 2); await store.ObserveSeedAsync(source);
        await Save(store, Seed("2", "Résoudre E-1234", 5)); await Save(store, Seed("1234", "Erreur E-9999", 5));
        var result = await Find(store, source);
        Require(result.Available && result.Terms.Contains("E-1234") && result.Matches.Select(row => row.Ticket.Id).SequenceEqual(["2"]));
        var hex = Seed("9", "Erreur 0x80070005", 2); await store.ObserveSeedAsync(hex);
        await Save(store, Seed("10", "0x80070005", 5));
        Require((await Find(store, hex)).Matches.Single().Ticket.Id == "10");
    });
    await Check("A stale source uses only its conserved index title and cannot reuse old detail symptoms", async () =>
    {
        var store = Store("stale-source"); var source = Seed("1", "Imprimante laser", 2); await Save(store, source, "Imprimante laser ancienne");
        source.Title = "Connexion VPN bloquée"; source.LastModifiedRaw = "2026-10-20 10:00:00"; source.LastModifiedAt = At(10);
        await store.ObserveSeedAsync(source);
        await Save(store, Seed("2", "Connexion VPN bloquée", 5)); await Save(store, Seed("3", "Imprimante laser", 5));
        var result = await Find(store, source);
        Require(!result.SourceContentConfirmed && result.SourceTitle == source.Title && result.Matches.Select(row => row.Ticket.Id).SequenceEqual(["2"]));
    });
    await Check("An insufficient title explains the limitation while an explicit one-term search remains local and useful", async () =>
    {
        var store = Store("manual"); var source = Seed("1", "Demande de ticket", 2); await store.ObserveSeedAsync(source);
        await Save(store, Seed("2", "Imprimante réseau", 5));
        var automatic = await Find(store, source); Require(!automatic.Available && automatic.CandidatesExamined == 0 && automatic.Message.Length > 0);
        var manual = await TicketLibraryResolutionService.FindAsync(store, TicketLibraryRules.Key(source.Ticket), "imprimante");
        Require(manual.Available && manual.Manual && manual.Matches.Single().Ticket.Id == "2");
        Require(!(await TicketLibraryResolutionService.FindAsync(store, TicketLibraryRules.Key(source.Ticket), "le et pour")).Available);
    });
    await Check("Solution citations retain their exact text, C1, hash, section and original validated URL", async () =>
    {
        var store = Store("evidence"); var source = Seed("1", "Imprimante laser", 2); await store.ObserveSeedAsync(source);
        var candidate = Seed("2", "Imprimante laser", 5); const string original = "<b>Réparer</b>\u0092\nTexte exactement recueilli.";
        var saved = await Save(store, candidate, original);
        var match = (await Find(store, source)).Matches.Single(); var citation = match.Citations.Single(item => item.IsSolution);
        Require(citation.Excerpt == original && citation.Current && citation.ContentHash == saved.Document.ContentHash
            && citation.SectionKey == "timeline" && citation.Url == candidate.Ticket.Url && citation.Ticket == candidate.Ticket);
    });
    await Check("Resolved-only search keeps the original solution visible ahead of repeated index and detail titles", async () =>
    {
        var store = Store("resolved-search-citations");
        const string original = "Réinitialiser le pilote <b>LOCAL</b>\nPuis tester l’imprimante. null";
        TicketLibrarySeed Indexed(string id, string title, int status)
        {
            var seed = Seed(id, title, status); seed.Ticket = new(id, "https://library-fixture.invalid/front/ticket.form.php?id=" + id); seed.Category = "Impression";
            seed.Fields = new() { ["Priorité"] = "Moyenne", ["Attribué à - Technicien"] = "Technicien synthétique" };
            seed.IndexHeaders = ["ID", "Titre", "Statut", "Dernière modification", "Priorité", "Attribué à - Technicien"];
            seed.IndexValues = [id, title, seed.Status, seed.LastModifiedRaw, "Moyenne", "Technicien synthétique"];
            return seed;
        }
        Task<TicketLibraryWriteResult> SaveIndexed(TicketLibrarySeed seed, string text)
        {
            var detail = Detail(seed, text); detail.Sections[0].Name = "Historique synthétique";
            return store.SaveDetailAsync(seed, detail, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
        }
        var solved = Indexed("7000001", "Imprimante : solution appliquée", 5); var saved = await SaveIndexed(solved, original);
        await store.ObserveSeedAsync(Indexed("7000002", "Imprimante : incident en cours", 2));
        var conflicting = Indexed("7000003", "Imprimante : versions concurrentes", 2);
        await SaveIndexed(conflicting, "Première observation synthétique"); await SaveIndexed(conflicting, "Autre observation au même date_mod");
        var results = await store.SearchAsync(new() { Text = "imprimante", ResolvedOnly = true });
        Require(results.Total == 1 && results.Rows.Single().Ticket == solved.Ticket);
        var row = results.Rows.Single();
        Console.WriteLine("TRACE resolved citations: " + string.Join(" | ", row.Citations.Select(citation => citation.Section + ": solution=" + citation.IsSolution)));
        var solution = row.Citations.Take(3).SingleOrDefault(citation => citation.IsSolution);
        Require(solution is not null && solution.Excerpt == original && solution.Section == "Historique synthétique"
            && solution.ObservedAt == saved.Document.ReadAt && solution.Url == solved.Ticket.Url
            && solution.ContentHash == saved.Document.ContentHash && solution.Current);
        var titleOnly = await store.SearchAsync(new() { Text = "appliquée", ResolvedOnly = true });
        Require(titleOnly.Rows.Single().Ticket == solved.Ticket && titleOnly.Rows.Single().Citations.All(citation => !citation.IsSolution));
    });
    await Check("Evidence within collected content can justify a match and is distinguished from title overlap", async () =>
    {
        var store = Store("content"); var source = Seed("1", "Imprimante laser", 2); await store.ObserveSeedAsync(source);
        await Save(store, Seed("2", "Intervention technique", 5), "Réinitialiser l’imprimante laser puis relancer.");
        var result = await Find(store, source); var match = result.Matches.Single();
        Require(match.TitleTerms.Count == 0 && match.ContentTerms.Count == 2 && match.Citations.Any(item => item.Excerpt.Contains("imprimante laser")));
    });
    await Check("Large result sets are explicitly bounded and the resolution read cannot mutate tickets or outbox", async () =>
    {
        var store = Store("bounds"); var source = Seed("1", "Imprimante laser", 2); await store.ObserveSeedAsync(source);
        for (var index = 100; index < 205; index++) await Save(store, Seed(index.ToString(), "Imprimante laser", 5), new string('x', 7000));
        var before = await store.GetStateAsync(); var result = await Find(store, source); var after = await store.GetStateAsync();
        Require(result.CandidatesFound == 105 && result.CandidatesExamined == 100 && result.DocumentsRechecked <= 16
            && result.Matches.Count == 8 && result.Limited && result.Matches.All(row => row.Citations.Count <= 4 && row.Citations.All(citation => citation.Excerpt.Length <= 3000))
            && before.TicketCount == after.TicketCount && before.PendingCount == after.PendingCount && before.ConflictCount == after.ConflictCount);
    });
    await Check("Cancellation and oversized manual queries stop before any search output is produced", async () =>
    {
        var store = Store("cancel"); var source = Seed("1", "Imprimante laser", 2); await store.ObserveSeedAsync(source);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        try { await TicketLibraryResolutionService.FindAsync(store, TicketLibraryRules.Key(source.Ticket), ct: cancel.Token); throw new Exception("Cancellation ignored."); }
        catch (OperationCanceledException) { }
        try { await TicketLibraryResolutionService.FindAsync(store, TicketLibraryRules.Key(source.Ticket), new string('a', 301)); throw new Exception("Bound ignored."); }
        catch (InvalidDataException) { }
    });
}
finally { Directory.Delete(root, true); }
Console.WriteLine($"{passed}/{total} ticket resolution checks passed.");
Environment.ExitCode = passed == total ? 0 : 1;

async Task Check(string name, Func<Task> action)
{ total++; try { await action(); passed++; Console.WriteLine("PASS " + name); } catch (Exception error) { Console.Error.WriteLine("FAIL " + name + ": " + error); } }
static void Require(bool value) { if (!value) throw new InvalidOperationException("Assertion failed."); }
TicketLibraryStore Store(string name) => new(Path.Combine(root, name + ".db"));
static DateTimeOffset At(int hour) => new(2026, 10, 20, hour, 0, 0, TimeSpan.Zero);
static TicketLibrarySeed Seed(string id, string title, int status) => new()
{
    Ticket = new(id, "https://resolution.example/glpi/front/ticket.form.php?id=" + id), Title = title, StatusCode = status,
    Status = status == 5 ? "Résolu" : status == 6 ? "Clos" : "En cours", Category = "Technique",
    LastModifiedRaw = "2026-10-20 09:00:00", LastModifiedAt = At(9), LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = At(12)
};
static TicketDetailResult Detail(TicketLibrarySeed seed, string solution = "Intervention effectuée") => new()
{
    Ticket = seed.Ticket, Title = seed.Title, ReadAt = At(12), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
    Sections = [new() { Name = "Traitement recueilli", Kind = "timeline", TabKey = "timeline", Data = new()
    { Headers = ["Type", "Date", "Auteur", "Contenu"], Rows = [new[] { "Solution", "2026-10-20 09:00", "Technicien synthétique", solution }], Complete = true } }]
};
static Task<TicketLibraryWriteResult> Save(TicketLibraryStore store, TicketLibrarySeed seed, string solution = "Intervention effectuée")
    => store.SaveDetailAsync(seed, Detail(seed, solution), new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
static Task<TicketLibraryResolutionResult> Find(TicketLibraryStore store, TicketLibrarySeed seed)
    => TicketLibraryResolutionService.FindAsync(store, TicketLibraryRules.Key(seed.Ticket));

// Diagnostic CLI only: report progress without file contents, URLs or process credentials.
internal sealed class ModelDownloadProgress(RelaisModelFile model) : IProgress<long>
{
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private int shown;
    public void Report(long bytes)
    {
        int percent = Math.Clamp((int)(bytes * 100 / model.DownloadBytes), 0, 100);
        if (percent < shown + 5 && percent != 100 || percent <= shown) return;
        shown = percent;
        Console.WriteLine(FormattableString.Invariant($"MODEL_DOWNLOAD model={model.Id} received_bytes={bytes} expected_bytes={model.DownloadBytes} percent={percent} elapsed_s={clock.Elapsed.TotalSeconds:F1}"));
    }
}
