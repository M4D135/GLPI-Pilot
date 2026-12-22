using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

// Replays a question file through the live agent, or over the kept tickets, on this workstation and judges each answer locally.
// The run folder stays under the local application data: it holds the complete private journal and the
// report meant to be handed over. The interface copies or saves that report on request.
public sealed partial class PilotApplication
{
    private sealed class RelaisBenchRun
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public required string Folder { get; init; }
        public required IReadOnlyList<RelaisBenchQuestion> Questions { get; init; }
        public ExampleLibrary? Examples { get; init; }
        public TicketLibraryStore? ExerciseStore { get; init; }
        // The examination on solved tickets: what each question hides, and what solved it.
        public IReadOnlyDictionary<string, RelaisExamCase>? Exam { get; init; }
        // The search alone, without the model: what it finds, in seconds.
        public bool SearchOnly { get; init; }
        // The examination judges what the technician gets: it asks at the door of the Assistant page. The other sets keep the measuring turn
        // they were calibrated with, which never reaches the final writing.
        public bool AtPage => Exam is not null && !SearchOnly;
        public Dictionary<string,RelaisThread?> Contexts { get; } = [];
        public RelaisBenchCriterion? ExerciseVerdict { get; set; }
        public bool CalibrationRun { get; init; }
        public bool MeasureRelease { get; init; }
        public string Stamp { get; set; } = "";
        public string Profile { get; init; } = "";
        public long Version { get; init; }
        public string Audience { get; init; } = "";
        public HashSet<string> Chats { get; } = [];
        public string Trial { get; init; } = "standard";
        public string Level { get; init; } = "inconnu";
        public required string SetName { get; init; }
        public required string ModelId { get; init; }
        public required string ModelName { get; init; }
        public required string Reasoning { get; init; }
        public RelaisGenerationChoice Generation { get; init; } = new();
        public RelaisChatSnapshot? ChatPolicy { get; init; }
        public required bool Texts { get; init; }
        // A trial engine setting for this run only. Null runs the engine as every other request does.
        public RelaisEngineTuning? Tuning { get; init; }
        // Every generation of this run by the short process, to pass the same questions on both engines.
        public bool ShortProcess { get; init; }
        // A local run can have only documents, with no installation or call to GLPI.
        public string Installation { get; init; } = "";
        public bool Local { get; init; }
        public bool Sheets { get; init; }
        public bool Documents { get; init; }
        // The reranker asked for every question of the run, to measure it against a run without it.
        public bool Rerank { get; init; }
        public RelaisThread? Thread { get; set; }
        public DateTimeOffset Started { get; } = DateTimeOffset.Now;
        public int Next { get; set; }
        public string Conversation { get; set; } = "";
        public List<Dictionary<string, object?>> Rows { get; } = [];
        public string Journal => Path.Combine(Folder, "journal-complet-PRIVE.jsonl");
    }
    private const string RelaisBenchNotice = """
        Banc d’essai de l’assistant

        rapport-a-transmettre.json et rapport-a-transmettre.md
          Rapport à transmettre pour analyse : verdicts, durées, parcours de chaque réponse en chiffres, outils choisis et compteurs.
          Sans l’option « Inclure les textes », il ne contient aucun texte lu dans GLPI ou dans les documents locaux.
          Il reprend le texte des questions non marquées "confidentiel".

        journal-complet-PRIVE.jsonl
          Journal complet : réponses, sources et textes lus dans GLPI et dans les documents locaux.
          Il reste sur ce poste. Ne le transmettez pas.
        """;
    private IReadOnlyList<RelaisBenchQuestion>? _relaisBenchQuestions;
    private IReadOnlyDictionary<string, RelaisExamCase>? _relaisExam;
    private string _relaisBenchSet = "";
    private RelaisBenchRun? _relaisBench;
    // The last report written by this application. The interface never names a file to copy.
    private string _relaisBenchReport = "";
    // The runtime checks replace the live agent.
    private Func<JsonElement, CancellationToken, Task<object?>>? RelaisBenchAgent { get; set; }
    private static string RelaisBenchRoot => Path.Combine(AppPaths.DataRoot, "Relais", "banc");

    private object RelaisBenchSetView() => new
    {
        cancelled = false, isolated = _examples is not null, name = _relaisBenchSet, count = _relaisBenchQuestions!.Count,
        questions = _relaisBenchQuestions.Select(q => new { id = q.Id, categorie = q.Category, question = q.Confidential ? null : q.Question,
            confidentielle = q.Confidential, enchaine = q.SameConversation, attendu = q.Expected is not null })
    };
    private RelaisBenchRun RequireRelaisBench(JsonElement args) => _relaisBench is { } run && run.Id == Text(args, "runId", 64) ? run
        : throw new InvalidOperationException("Ce passage du banc d’essai n’est plus actif. Relancez-le.");

    private async Task<string> BenchStampAsync(RelaisBenchRun run, CancellationToken ct)
    {
        static string Hash(object value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
        if (run.Examples is not null) return ExampleDigest;
        if (run.CalibrationRun) return Hash(Calibration);
        if (!run.Local) return ""; // A live portal cannot be frozen by the bench.
        var library = run.Installation.Length > 0 ? await TicketLibrary.BenchSourceStampAsync(run.Installation, ct) : "";
        var docs = run.Documents ? Hash((await RelaisDocuments.ListAsync(ct)).OrderBy(d => d.Id)) : "";
        return Hash(new { library, docs, run.Sheets, meaning = RelaisBenchMeaning() });
    }

    private void RegisterRelaisBenchOperations()
    {
        Register("relais.bench.load", async (_, ct) =>
        {
            RequireRelaisPreferences();
            var path = await Host.OpenFileAsync("Questions du banc d’essai", "Questions du banc (*.json) ou exercices fictifs (*.zip)|*.json;*.zip");
            if (path is null) return new { cancelled = true };
            var file = new FileInfo(path);
            if (file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)) return await LoadExampleLibraryAsync(file, ct);
            if (!file.Exists || file.Length > 1024 * 1024) throw new InvalidDataException("Le fichier de questions est introuvable ou dépasse 1 Mio.");
            _relaisBenchQuestions = RelaisBench.ParseQuestions(await File.ReadAllTextAsync(file.FullName, Encoding.UTF8, ct));
            _examples = null; _relaisExam = null; _relaisBenchSet = file.Name;
            return RelaisBenchSetView();
        });
        Register("relais.bench.starter", (_, _) =>
        {
            RequireRelaisPreferences();
            _relaisBenchQuestions = RelaisBench.ParseQuestions(RelaisBench.StarterQuestions);
            _examples = null; _relaisExam = null; _relaisBenchSet = "Questions de démarrage";
            return Task.FromResult<object?>(RelaisBenchSetView());
        });
        Register("relais.bench.generate", async (_, ct) =>
        {
            RequireRelaisPreferences();
            string installation;
            try { installation = ObjectIdentity.Installation(Settings.PortalUrl); }
            catch (InvalidDataException) { throw new InvalidOperationException("Choisissez une installation GLPI reconnue avant de générer des questions."); }
            // Read-only: titles and numbers of the tickets the agent could cite on this installation.
            var questions = RelaisBench.HistoryQuestions(await TicketLibrary.RelaisBenchHistoryAsync(installation, ct));
            if (questions.Count == 0)
                throw new InvalidOperationException("La bibliothèque locale de cette installation ne contient aucun ticket résolu ou clos avec une solution confirmée. Collectez d’abord les fiches détaillées.");
            _relaisBenchQuestions = questions;
            _examples = null; _relaisExam = null; _relaisBenchSet = "Historique de la bibliothèque";
            return RelaisBenchSetView();
        });
        Register("relais.bench.exam", async (a, ct) =>
        {
            RequireRelaisPreferences();
            var installation = "";
            try { installation = ObjectIdentity.Installation(Settings.PortalUrl); }
            catch (InvalidDataException) { throw new InvalidOperationException("Choisissez une installation GLPI reconnue avant de préparer l’examen."); }
            int Whole(string name, int usual, int most) => !a.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null ? usual
                : value.TryGetInt32(out var number) && number >= 1 && number <= most ? number : throw new InvalidDataException("Réglage de l’examen illisible.");
            var number = Whole("numero", 1, 9999);
            // Read-only: the solved tickets of the kept library. Nothing is asked to GLPI, and nothing is written.
            var library = await TicketLibrary.RelaisExamLibraryAsync(installation, ct);
            var paper = await RelaisExam.PaperAsync(library, Whole("questions", 20, RelaisExam.Most), number, TicketLibrary.RelaisExamTextsAsync, RelaisExamAnswerable, ct);
            if (paper.Count == 0)
                throw new InvalidOperationException("La bibliothèque locale ne contient pas encore de ticket résolu avec une solution assez détaillée pour préparer un examen. Collectez d’abord les fiches détaillées.");
            _relaisExam = paper.ToDictionary(asked => asked.Id, StringComparer.Ordinal);
            _relaisBenchQuestions = paper.Select(asked => new RelaisBenchQuestion(asked.Id, asked.Question, RelaisExam.Category, Confidential: true, SameConversation: false,
                new([], new Dictionary<string, string>(StringComparer.Ordinal), [], [], [], [], null, null, null, null, null))).ToArray();
            _examples = null; _relaisBenchSet = "Examen " + number.ToString(CultureInfo.InvariantCulture) + " sur des tickets résolus";
            return RelaisBenchSetView();
        });
        Register("relais.bench.template", async (_, ct) =>
        {
            RequireRelaisPreferences();
            var path = await Host.SaveFileAsync("Enregistrer un modèle de fichier de questions", "Questions du banc (*.json)|*.json", "banc-questions.json");
            if (path is null) return new { cancelled = true, path = "" };
            await File.WriteAllTextAsync(path, RelaisBench.StarterQuestions + Environment.NewLine, new UTF8Encoding(false), ct);
            return new { cancelled = false, path };
        });
        Register("relais.bench.start", async (a, ct) =>
        {
            RequireRelaisPreferences();
            bool calibration = Flag(a, "calibration");
            var questions = calibration ? CalibrationQuestions() : _relaisBenchQuestions ?? throw new InvalidOperationException("Chargez d’abord des questions.");
            if (_relaisBench is not null) throw new InvalidOperationException("Un passage du banc est déjà ouvert.");
            if (a.TryGetProperty("caseIndex", out var selected))
            {
                if (!selected.TryGetInt32(out int index) || index < 0 || index >= questions.Count || questions[index].SameConversation)
                    throw new InvalidDataException("Choisissez une question autonome. Les suites conservent leur contexte dans le jeu complet.");
                questions = [questions[index]];
            }
            var examples = calibration ? null : _examples;
            var source = calibration || examples is not null ? "cache" : Text(a, "source", 8, "live");
            if (source is not ("live" or "cache")) throw new InvalidDataException("Source du banc d’essai inconnue.");
            var installation = !calibration && examples is null && source == "cache" ? await RelaisBenchInstallationAsync(a, ct) : "";
            if (source == "live" && RelaisBenchAgent is null && !RelaisOnline) throw new InvalidOperationException("Passez en direct sur GLPI avant de lancer le banc d’essai.");
            var reasoning = Text(a, "reasoning", 16, "balanced");
            if (reasoning is not ("fast" or "balanced" or "deep")) throw new InvalidDataException("Mode de raisonnement inconnu.");
            var root = RelaisModelCatalog.PackDirectory;
            var modelId = Text(a, "modelId", 80, RelaisModelCatalog.SelectedId(root));
            var model = new RelaisLocalModel(root, modelId);
            if ((calibration || Flag(a, "paired")) && !model.Installed) return new { unavailable = true, model = model.Name };
            bool measure = Flag(a, "measureRelease");
            if (measure) await RelaisLocalModel.UnloadAsync(ct);
            var tuning = RelaisBenchTuning(a);
            // The page refuses the model until KBZA is ready: an examination started too early would judge the search alone.
            if (!calibration && _relaisExam is not null && !Flag(a, "searchOnly")) await WaitForKbzaAsync("", ct);
            // The suffix keeps two runs started within the same second in separate journals.
            var folder = Path.Combine(RelaisBenchRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6]);
            UpdateService.EnsureNoLinks(folder);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "LISEZ-MOI.txt"), RelaisBenchNotice, new UTF8Encoding(false));
            TicketLibraryStore? fixture = null;
            if (examples is not null)
            {
                fixture = await OpenExercisesAsync(folder, examples, ct);
                try { installation = (await fixture.ReadSourcesAsync(ct)).Single(); }
                catch { CloseExercises(fixture); throw; }
            }
            var upcoming = new RelaisBenchRun()
            {
                Trial = Text(a, "varianteRecherche", 16) switch { "wide" => "wide", "adaptive" => "adaptive", _ => "standard" },
                Level = Text(a, "niveau", 16) switch { "inedit" => "inedit", "reglage" => "reglage", "terrain" => "terrain", _ => "inconnu" },
                Folder = folder, Questions = questions, SetName = calibration ? "Calibration fictive" : _relaisBenchSet, ModelId = modelId,
                Examples = examples, ExerciseStore = fixture, Exam = calibration ? null : _relaisExam, SearchOnly = source == "cache" && Flag(a, "searchOnly"),
                CalibrationRun = calibration, MeasureRelease = measure, Profile = Settings.ActiveSourceId, Version = Revision, Audience = OperatorView().Active,
                ModelName = model.Installed ? model.Name : "aucun modèle installé", Reasoning = reasoning, Texts = Flag(a, "includeTexts"),
                Generation = RelaisGenerationOf(a), ChatPolicy = CurrentRelaisChat(),
                Tuning = tuning, ShortProcess = Flag(a, "shortProcess"), Installation = installation, Local = source == "cache",
                Sheets = !calibration && examples is null && Flag(a, "sheets", true), Documents = !calibration && examples is null && Flag(a, "documents", true), Rerank = !calibration && Flag(a, "rerank")
            };
            upcoming.Stamp = await BenchStampAsync(upcoming, ct);
            _relaisBench = upcoming;
            return new { runId = _relaisBench.Id, total = questions.Count, folder, model = _relaisBench.ModelName, tuning = tuning?.ToString() ?? "",
                shortProcess = _relaisBench.ShortProcess, source, rerank = _relaisBench.Rerank };
        });
        Register("relais.bench.next", async (a, ct) =>
        {
            var run = RequireRelaisBench(a);
            if (run.Next >= run.Questions.Count) return new { done = true, index = run.Next, total = run.Questions.Count, row = (object?)null };
            RequireRelaisPreferences();
            if (SessionLocked || run.Version != Revision || run.Audience != OperatorView().Active || run.Profile != Settings.ActiveSourceId)
                throw new InvalidOperationException("La session ou le profil a changé. Relancez le passage dans le périmètre voulu.");
            var question = run.Questions[run.Next];
            using var watch = run.AtPage ? new RelaisTurnWatch() : null;
            using var measured = run.AtPage ? null : new RelaisTurnFacts(run.Reasoning) { Trial = run.Trial, Measuring = true };
            using var resources = new RelaisBenchResources();
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var before = process.WorkingSet64;
            run.ExerciseVerdict = null;
            var exercise = run.Examples?.Items[question.Id];
            if (exercise is { After.Length: > 0 })
            {
                run.Thread = run.Contexts.GetValueOrDefault(exercise.After);
                run.Conversation = run.Thread is null ? "" : run.Id;
            }
            var examined = run.Exam?.GetValueOrDefault(question.Id);
            RelaisBenchObservation seen;
            // The veil flows with this question only: nothing else on the workstation loses sight of a ticket.
            var veil = examined?.Hide();
            // What was searched, read and checked for this answer: for the private journal only.
            var path = examined is null ? null : new RelaisJournal();
            try { using var noted = path is null ? null : RelaisJournal.Use(path); seen = await RelaisBenchAskAsync(run, question, ct); }
            finally { veil?.Dispose(); }
            // A question refused at the door opened no turn: its figures are all zero.
            using var none = measured is null && watch?.Turn is null ? new RelaisTurnFacts(run.Reasoning) : null;
            var facts = measured ?? watch?.Turn ?? none!;
            facts.Instrument("finish", seen.Sources.Count);
            var mark = examined is null || seen.Skipped.Length > 0 ? null : RelaisExamMarkOf(run, examined, seen, facts);
            var consumption = resources.Finish(facts.LoadFailures);
            if (!run.Local && run.Conversation.Length > 0) run.Chats.Add(run.Conversation);
            IReadOnlyList<RelaisBenchCriterion> criteria = mark is not null ? [new("examen", "solution retrouvée ou absence dite", mark.Verdict, RelaisExam.Points(mark.Verdict) == 1)]
                : run.ExerciseVerdict is { } verdict ? [verdict] : RelaisBench.Evaluate(question, seen);
            if (exercise is not null) run.Contexts[question.Id] = seen.ErrorType.Length == 0 && seen.Skipped.Length == 0 ? run.Thread : null;
            var journal = RelaisBench.PrivateRow(question, seen, criteria);
            if (exercise is not null) journal["critereRelecture"] = exercise.Criterion;
            if (path is not null) journal["chemin"] = path.Steps();
            if (examined is not null)
                journal["examen"] = new { ticket = examined.Ticket.Id, titre = examined.Ticket.Title, solutionAttendue = examined.Solution, precedents = examined.Precedents, copies = examined.Copies, bilan = mark };
            await File.AppendAllTextAsync(run.Journal, JsonSerializer.Serialize(journal, RelaisBench.Compact) + "\n", new UTF8Encoding(false), ct);
            var row = RelaisBench.ShareableRow(question, seen, criteria, run.Texts);
            process.Refresh();
            if (mark is not null) row["examen"] = RelaisExam.Row(examined!, mark, veil!.Met);
            row["lectureGlpi"] = question.Direct;
            row["bilanGlpi"] = run.Local ? "hors-ligne" : facts.Evaluate(question.Direct);
            row["consultation"] = facts.Summary();
            row["chaine"] = consumption;
            row["ordreAppels"] = facts.Calls;
            row["recherche"] = facts.Recall(seen.Skipped.Length == 0 ? question.Expected?.CitedTickets : null);
            var family = DashboardService.Normalize(question.Category).ToLowerInvariant();
            row["familleRecherche"] = run.CalibrationRun ? question.Category : question.SameConversation ? "suivi" :
                family.Contains("ambigu") ? "ambiguite" : family.Contains("multi") || family.Contains("diagnostic") ? "multi-source" :
                family.Contains("simple") ? "simple" :
                RelaisMessage.Distinctive(question.Question).Any(t => t.Code) ? "codes" :
                family.Contains("synonym") ? "synonymes" : "description";
            row["memoireApplication"] = new { avant = before, apres = process.WorkingSet64, picProcessus = process.PeakWorkingSet64, picResident = RelaisLocalModel.ResidentPeakMemory };
            run.Rows.Add(row); run.Next++;
            return new { done = run.Next >= run.Questions.Count, index = run.Next, total = run.Questions.Count, row = (object?)row };
        });
        Register("relais.bench.finish", async (a, ct) =>
        {
            var run = RequireRelaisBench(a);
            _relaisBench = null;
            if (run.ExerciseStore is not null) CloseExercises(run.ExerciseStore);
            foreach (var chat in run.Chats) _relaisChats.Remove(chat);
            bool stable = run.Local && run.Version == Revision && run.Profile == Settings.ActiveSourceId && run.Audience == OperatorView().Active
                && run.Stamp == await BenchStampAsync(run, ct);
            object? stopped = null;
            if (run.MeasureRelease)
            {
                await RelaisLocalModel.UnloadAsync(ct);
                using var sampler = new RelaisBenchResources();
                stopped = sampler.Finish(0);
            }
            var hardware = DecisionStatus();
            var header = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["numeroEssai"] = run.Id, ["sourcesStables"] = stable, ["empreinteSources"] = stable ? run.Stamp : null,
                ["poidsDisque"] = RelaisBenchResources.Disk(run.ModelId), ["apresArret"] = stopped, ["departFroid"] = run.MeasureRelease,
                ["profilEffectif"] = RelaisGenerationSettings.Resolve(RelaisModelCatalog.Language(run.ModelId), run.Generation, run.Reasoning),
                ["lectureTickets"] = RelaisGenerationSettings.Describe(run.ModelId, run.Generation, run.Reasoning).Tickets,
                ["format"] = RelaisBench.ReportFormat, ["application"] = AppPaths.ApplicationVersion, ["commit"] = RelaisBenchCommit(),
                ["empreinteJeu"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    JsonSerializer.SerializeToUtf8Bytes(run.Questions))).ToLowerInvariant(),
                ["varianteRecherche"] = run.Trial, ["niveau"] = run.Level, ["nombreQuestions"] = run.Questions.Count, ["documents"] = run.Documents,
                ["generation"] = run.Generation, ["reglesChat"] = run.ChatPolicy?.Fingerprint,
                ["jeu"] = run.SetName, ["debut"] = run.Started.ToString("O", CultureInfo.InvariantCulture), ["fin"] = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
                ["source"] = run.Examples is not null ? "Bibliothèque fictive" : run.CalibrationRun ? "Exemples fictifs" : run.Local ? "Bibliothèque locale" : "GLPI en direct", ["fichesIntegrees"] = run.Sheets, ["rechercheParLeSens"] = run.Examples is not null ? (RelaisMeaningInstalled ? "BGE · exercices" : "BGE absent") : RelaisBenchMeaning(),
                ["reclassement"] = !run.Rerank ? "non demandé" : KbzaRerankEnabled(true) ? "demandé" : "demandé, indisponible sur ce poste",
                ["modeleInstalle"] = run.ModelName != "aucun modèle installé", ["modele"] = run.ModelName, ["modeleId"] = run.ModelId, ["raisonnement"] = run.Reasoning, ["profil"] = run.Audience,
                ["installation"] = run.CalibrationRun || run.Examples is not null ? "fictif" : ObjectIdentity.InstallationKey(Settings.PortalUrl), ["poste"] = string.Join(" · ", new[] { hardware.Summary }.Concat(hardware.Devices)),
                ["reglageMoteur"] = (run.Tuning is null ? "actuel : " : "essai : ") + (run.Tuning ?? RelaisEngineTuning.Current),
                ["moteurDemande"] = run.ShortProcess ? "processus court (réglage d’essai)" : "résident, processus court en repli",
                ["rechercheSeule"] = run.SearchOnly, ["textesInclus"] = run.Texts, ["complet"] = run.Next >= run.Questions.Count
            };
            var totals = RelaisBench.Totals(run.Rows);
            if (run.Exam is not null) totals["examen"] = RelaisExam.Totals(run.Rows.Select(row => row.GetValueOrDefault("examen")).OfType<Dictionary<string, object?>>().ToList());
            var report = new Dictionary<string, object?>(header, StringComparer.Ordinal) { ["totaux"] = totals, ["questions"] = run.Rows };
            var json = JsonSerializer.Serialize(report, RelaisBench.Indented);
            var markdown = RelaisBench.Markdown(header, totals, run.Rows);
            await File.WriteAllTextAsync(Path.Combine(run.Folder, "rapport-a-transmettre.json"), json, new UTF8Encoding(false), ct);
            await File.WriteAllTextAsync(Path.Combine(run.Folder, "rapport-a-transmettre.md"), markdown, new UTF8Encoding(false), ct);
            _relaisBenchReport = Path.Combine(run.Folder, "rapport-a-transmettre.json");
            return new { folder = run.Folder, report = json, markdown, totals };
        });
        Register("relais.bench.save", async (_, ct) =>
        {
            RequireRelaisPreferences();
            var source = _relaisBenchReport;
            if (source.Length == 0 || !File.Exists(source)) throw new InvalidOperationException("Aucun rapport du banc d’essai n’est disponible. Lancez un passage.");
            UpdateService.EnsureNoLinks(source);
            var path = await Host.SaveFileAsync("Enregistrer le rapport à transmettre", "Rapport du banc (*.json)|*.json", "rapport-a-transmettre.json");
            if (path is null) return new { cancelled = true, path = "" };
            await File.WriteAllBytesAsync(path, await File.ReadAllBytesAsync(source, ct), ct);
            return new { cancelled = false, path };
        });
    }

    // The four llama.cpp numbers of the bench panel. Every one may stay empty; all empty keeps the current setting.
    private static RelaisEngineTuning? RelaisBenchTuning(JsonElement args)
    {
        if (!args.TryGetProperty("tuning", out var tuning) || tuning.ValueKind == JsonValueKind.Null) return null;
        string[] names = ["threads", "batchThreads", "batch", "microBatch"];
        if (tuning.ValueKind != JsonValueKind.Object || tuning.EnumerateObject().Any(p => !names.Contains(p.Name)))
            throw new InvalidDataException("Réglage du moteur illisible.");
        var values = names.Select(name => !tuning.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null ? (int?)null
            : value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number
            : throw new InvalidDataException("Réglage du moteur : chaque valeur est un nombre entier ou reste vide.")).ToArray();
        return values.All(value => value is null) ? null : RelaisEngineTuning.Create(values[0], values[1], values[2], values[3]);
    }

    // The kept tickets that answer are those the questions of the history come from.
    private async Task<string> RelaisBenchInstallationAsync(JsonElement args, CancellationToken ct)
    {
        var installation = "";
        try { installation = ObjectIdentity.Installation(Settings.PortalUrl); } catch (InvalidDataException) { }
        if (installation.Length > 0 && (await RelaisInstallationsAsync(ct)).Contains(installation, StringComparer.Ordinal)) return installation;
        if (RelaisDocumentsForTalk(args, "cache") is { } documents && await documents.AnyAsync(ct)) return "";
        throw new InvalidOperationException("La bibliothèque locale ne contient aucun ticket de l’installation GLPI en cours ni document actif. Collectez ses fiches ou importez des documents.");
    }

    private string RelaisBenchMeaning() => !RelaisMeaningInstalled ? "non installée"
        : string.Create(CultureInfo.InvariantCulture, $"{RelaisModelCatalog.MeaningId}, {_relaisIndex?.Ready ?? 0} tickets prêts sur {_relaisIndex?.Total ?? 0}");

    private static string RelaisBenchCommit()
    {
        try
        {
            var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, "wad", "version.json"));
            if (!file.Exists || file.Length > 65536) return "";
            using var version = JsonDocument.Parse(File.ReadAllText(file.FullName));
            return version.RootElement.TryGetProperty("source_commit", out var commit) && commit.ValueKind == JsonValueKind.String ? commit.GetString()! : "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return ""; }
    }

    // A question that reads as an order to change something is never replayed by the bench: it makes no question of an examination either.
    private bool RelaisExamAnswerable(string question) =>
        question.Length <= 600 && SplitRelaisRequest(question).Action.Length == 0 && ParseRelaisCommand(question).Kind is "search" or "clarify";

    private static RelaisExamMark RelaisExamMarkOf(RelaisBenchRun run, RelaisExamCase asked, RelaisBenchObservation seen, RelaisTurnFacts facts)
    {
        var (candidates, read, late) = facts.Met();
        // The kept tickets are read as they are found. Live, GLPI opens them one by one.
        return RelaisExam.Mark(asked, new(seen.Answer, candidates, run.Local ? candidates : read, seen.Sources.Select(source => source.TicketId).Concat(seen.Listed).ToArray(),
            seen.Sources.Any(source => source.VerifiedSolution)) { Refused = seen.SynthesisTried && !seen.SynthesisVerified, TimedOut = late, Failed = seen.ErrorType.Length > 0 });
    }

    private async Task<RelaisBenchObservation> RelaisBenchAskAsync(RelaisBenchRun run, RelaisBenchQuestion question, CancellationToken ct)
    {
        using var policy = RelaisChatPolicy.Use(run.ChatPolicy ?? CurrentRelaisChat());
        using var sampling = RelaisGenerationSettings.Use(run.Generation, run.Reasoning);
        if (run.CalibrationRun) return await CalibrateAsync(run, question, ct);
        using var indexing = await PauseTicketSearchIndexAsync(ct).ConfigureAwait(false);
        // The bench observes. A request for a change is never replayed, not even up to its preview.
        var (_, action) = SplitRelaisRequest(question.Question);
        RelaisBenchObservation Skip(string reason) { run.Conversation = ""; return new(0, [], [], "", [], false, false, false, false, false, "", 0, "", Skipped: reason); }
        if (action.Length > 0 || ParseRelaisCommand(question.Question).Kind is not ("search" or "clarify"))
            return Skip("Demande de modification : le banc d’essai ne prépare aucune écriture dans GLPI.");
        if (run.Local && run.Examples is null && RelaisBench.AsksGlpi(question)) return Skip("Question posée à GLPI lui-même : elle se rejoue avec GLPI en direct.");
        if (run.Local && question.Question.Length > 600) return Skip("Question de plus de 600 caractères : la bibliothèque locale ne la lit pas.");
        // A follow-up replayed without its conversation would be judged on another question.
        if (question.SameConversation && run.Conversation.Length == 0)
            return Skip("La question précédente n’a pas laissé de conversation : cette question enchaînée n’est pas rejouée.");
        var probe = new RelaisBenchProbe();
        _relaisProbe = probe;
        // Each engine process of this question reports its timings. The observer flows with this question only.
        var generations = new List<RelaisGenerationMeasure>();
        var measuring = RelaisLocalModel.Observe(measure => { lock (generations) generations.Add(measure); });
        var tuned = RelaisLocalModel.Tune(run.Tuning);
        var engine = RelaisLocalModel.UseShortProcess(run.ShortProcess);
        string answer = "", mode = "", errorType = "", errorMessage = ""; var sources = new List<RelaisAgentCitation>(); IReadOnlyList<string> listed = [];
        bool draft = false, workspace = false, more = false;
        var requestId = "banc-" + run.Id[..8] + "-" + run.Next.ToString(CultureInfo.InvariantCulture);
        IReadOnlyDictionary<string, RelaisComponent> components = new Dictionary<string, RelaisComponent>();
        try
        {
            if (run.AtPage) await AskAtPageAsync().ConfigureAwait(false);
            else await RunRelaisComponentsAsync(requestId, async () =>
            {
                if (run.Local)
                {
                    var thread = question.SameConversation ? run.Thread : null;
                    var found = await AskRelaisLibraryAsync(JsonSerializer.SerializeToElement(new { installation = run.Installation, question = question.Question, requestId,
                        modelId = run.ModelId, reasoning = run.Reasoning, useModel = true, searchOnly = run.SearchOnly, memory = false, learn = false, history = false, sheets = run.Sheets, documents = run.Documents, rerank = run.Rerank, thread }, RelaisJson), ct, run.ExerciseStore);
                    if (run.Examples is { } suite) run.ExerciseVerdict = JudgeExercise(suite.Items[question.Id], found);
                    // As on the page, courtesy leaves the exchange as it was.
                    run.Thread = found.Thread ?? thread; run.Conversation = run.Id;
                    mode = found.Mode;
                    // Where nothing was written, the passages quoted are the answer.
                    answer = mode == "written" ? found.Message : string.Join('\n', found.Points.Select(point => point.Quote).Prepend(found.Message));
                    sources = found.Sources.Select(s => new RelaisAgentCitation(s.Key, RelaisTitle(s.Ticket.Id, s.Title), s.Excerpt, s.Ticket.Id, s.Ticket.Url, true))
                        .Concat(found.Points.Select(point => point.Document).OfType<RelaisDocumentSource>()
                            .Select(source => new RelaisAgentCitation(source.Key, source.Label, source.Excerpt, "", "") { Document = source })).ToList();
                    if (run.Examples is not null || mode == "incidents") listed = found.Similar.Select(mention => mention.Ticket.Id).ToArray();
                }
                else
                {
                    var args = JsonSerializer.SerializeToElement(new
                    {
                        question = question.Question, requestId, memory = false, history = false, learn = false, conversationId = question.SameConversation ? run.Conversation : "", reasoning = run.Reasoning, modelId = run.ModelId,
                        audience = OperatorView().Active, decisionMode = "auto", sheets = run.Sheets, documents = run.Documents, rerank = run.Rerank
                    }, RelaisJson);
                    var result = JsonSerializer.SerializeToElement(await (RelaisBenchAgent ?? AskRelaisAgentAsync)(args, ct), RelaisJson);
                    static bool Present(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
                    string Said(string name) => result.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                    run.Conversation = Said("conversationId"); answer = Said("answer");
                    mode = Said("mode") is { Length: > 0 } written ? written : Said("talk") is { Length: > 0 } talk ? talk == "describe" ? talk : "chat" : "";
                    if (result.TryGetProperty("sources", out var cited) && cited.ValueKind == JsonValueKind.Array)
                        sources = cited.Deserialize<List<RelaisAgentCitation>>(RelaisJson) ?? [];
                    if (mode == "incidents" && result.TryGetProperty("similar", out var shown) && shown.ValueKind == JsonValueKind.Array)
                        listed = shown.EnumerateArray().Select(item => item.TryGetProperty("ticket", out var ticket) && ticket.TryGetProperty("id", out var id) ? id.ToString() : "").Where(id => id.Length > 0).ToArray();
                    draft = Present(result, "ticketDraft"); workspace = Present(result, "workspace");
                    more = result.TryGetProperty("hasMore", out var next) && next.ValueKind == JsonValueKind.True;
                }
                return true;
            }, observed => components = observed, rerank: run.Rerank).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Whatever stopped this question, a refusal or a failure is a result of the bench. The run goes on with the next one.
            errorType = error.GetType().Name; errorMessage = error.Message; run.Conversation = "";
        }
        finally { _relaisProbe = null; engine.Dispose(); tuned.Dispose(); measuring.Dispose(); }
        long total = probe.Clock.ElapsedMilliseconds;
        if (!run.AtPage && run.Local && components.GetValueOrDefault("opencode")?.State != "used" && probe.Figures is { } figures)
            (probe.SynthesisTried, probe.SynthesisVerified) = (figures.Kind is RelaisReading.Question or RelaisReading.FollowUp, figures.Kept > 0);
        var steps = run.Local ? RelaisBench.Steps(probe.Figures) : probe.Marks.Select((mark, index) => new RelaisBenchStep(mark.Tool, (index + 1 < probe.Marks.Count ? probe.Marks[index + 1].At : total) - mark.At)).ToArray();
        return new(total / 1000d, steps, probe.Plans.ToArray(), answer, sources, probe.SynthesisTried, probe.SynthesisVerified, draft, workspace, more,
            probe.Intent, probe.Confidence, probe.Backend, errorType, errorMessage, Generations: generations.ToArray(),
            StopReason: probe.StopReason, PlanRetries: probe.PlanRetries, AnswerRetries: probe.AnswerRetries)
        { Mode = mode, Figures = probe.Figures, Local = run.Local, Components = components, Listed = listed };

        // What the page shows for this question, from the same door: preparation, search, writing, checks and final pass. The memory is left out.
        async Task AskAtPageAsync()
        {
            var args = JsonSerializer.SerializeToElement(new
            {
                question = question.Question, requestId, installation = run.Installation, audience = OperatorView().Active, modelId = run.ModelId, reasoning = run.Reasoning,
                thinking = run.Generation.Thinking, temperature = run.Generation.Temperature, useModel = true, decisionMode = "auto",
                sheets = run.Sheets, documents = run.Documents, rerank = true, memory = false, history = false, learn = false
            }, RelaisJson);
            var told = JsonSerializer.SerializeToElement(run.Local
                ? await AnswerWithChatPolicyAsync(args, live: false, async (asked, token) => await AskRelaisLibraryAsync(asked, token, run.ExerciseStore).ConfigureAwait(false), ct).ConfigureAwait(false)
                : await AnswerWithChatPolicyAsync(args, live: true, RelaisBenchAgent ?? AskRelaisAgentAsync, ct).ConfigureAwait(false), RelaisJson);
            static string Said(JsonElement node, string name) =>
                node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
            static JsonElement[] Items(JsonElement node, string name) =>
                node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [];
            static JsonElement Part(JsonElement node, string name) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) ? value : default;

            if (Part(told, "components") is { ValueKind: JsonValueKind.Object } used) components = used.Deserialize<Dictionary<string, RelaisComponent>>(RelaisJson) ?? [];
            var written = Part(told, "modelDraft").ValueKind == JsonValueKind.True;
            var refused = Said(told, "draftIssue").Length > 0;
            if (written || refused) (probe.SynthesisTried, probe.SynthesisVerified) = (true, !refused);
            mode = Said(told, "mode");
            run.Conversation = run.Local ? run.Id : Said(told, "conversationId");
            // After a writing that failed, the page leaves the passages read again live, and nothing over the kept tickets.
            if (refused && (run.Local || Part(told, "readingsVerified").ValueKind != JsonValueKind.True)) return;
            if (run.Local)
            {
                // Where the model wrote nothing, the page shows the passages: they are the answer.
                var message = Said(told, "message");
                answer = written || mode == "written" && message.Length > 0 ? message : string.Join('\n', Items(told, "points").Select(point => Said(point, "quote")).Prepend(message));
                sources = Items(told, "sources").Select(source => (Source: source, Ticket: Part(source, "ticket"))).Select(item => new RelaisAgentCitation(Said(item.Source, "key"),
                        RelaisTitle(Said(item.Ticket, "id"), Said(item.Source, "title")), Said(item.Source, "excerpt"), Said(item.Ticket, "id"), Said(item.Ticket, "url"), true))
                    .Concat(Items(told, "points").Select(point => Part(point, "document")).Where(document => document.ValueKind == JsonValueKind.Object)
                        .Select(document => document.Deserialize<RelaisDocumentSource>(RelaisJson)).OfType<RelaisDocumentSource>()
                        .Select(source => new RelaisAgentCitation(source.Key, source.Label, source.Excerpt, "", "") { Document = source })).ToList();
            }
            else
            {
                if (mode.Length == 0 && Said(told, "talk") is { Length: > 0 } talk) mode = talk == "describe" ? talk : "chat";
                if (Part(told, "sources") is { ValueKind: JsonValueKind.Array } cited) sources = cited.Deserialize<List<RelaisAgentCitation>>(RelaisJson) ?? [];
                answer = Said(told, "answer") is { Length: > 0 } text ? text : string.Join('\n', sources.Select(source => source.Text));
                draft = Part(told, "ticketDraft").ValueKind == JsonValueKind.Object; workspace = Part(told, "workspace").ValueKind == JsonValueKind.Object;
                more = Part(told, "hasMore").ValueKind == JsonValueKind.True;
            }
            if (mode == "incidents") listed = Items(told, "similar").Select(item => Said(Part(item, "ticket"), "id")).Where(id => id.Length > 0).ToArray();
        }
    }
}
