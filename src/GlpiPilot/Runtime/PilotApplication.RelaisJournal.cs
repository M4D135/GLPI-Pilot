using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

// The operator records a trial: each question asked on the Assistant page is kept with everything it went through. The journal stays
// on this workstation. Its review says what does not hold, and at which step an answer judged wrong was lost.
public sealed partial class PilotApplication
{
    private sealed class RelaisJournalRun
    {
        public required string Folder { get; init; }
        public required string Name { get; init; }
        public DateTimeOffset Started { get; } = DateTimeOffset.Now;
        public SemaphoreSlim Gate { get; } = new(1, 1);
        // The installation each question was asked about, to look the awaited ticket up in the right library.
        public List<string> Installations { get; } = [];
        public HashSet<int> Judged { get; } = [];
        public long Characters { get; set; }
    }
    private const string RelaisJournalFile = "journal-PRIVE.jsonl", RelaisJournalPage = "journal-PRIVE.html", RelaisJournalReport = "rapport-a-transmettre.json",
        RelaisJournalText = "rapport-a-transmettre.md", RelaisJournalReplay = "questions-PRIVE.json";
    // A recording left on by mistake ends by itself.
    private const int RelaisJournalQuestions = 300, RelaisJournalCharacters = 96 * 1024 * 1024;
    private static readonly TimeSpan RelaisJournalTime = TimeSpan.FromHours(12);
    private const string RelaisJournalNotice = """
        Journal d’essai de l’assistant

        rapport-a-transmettre.json et rapport-a-transmettre.md
          Ce qui a été contrôlé, en chiffres : constats, durées, étape où une réponse jugée mauvaise a été perdue.
          Les tickets y portent un alias (T1, T2…). Aucun texte de GLPI ni de vos questions.

        journal-PRIVE.html
          Le même essai, lisible question par question, avec les textes. Il reste sur ce poste.

        journal-PRIVE.jsonl
          Tout ce que l’assistant a compris, cherché, trouvé, écarté, lu et répondu. Il reste sur ce poste.

        questions-PRIVE.json
          Vos questions et les tickets attendus, à recharger dans le banc d’essai après une mise à jour.
        """;
    private RelaisJournalRun? _relaisJournal;
    private static string RelaisJournalRoot => Path.Combine(AppPaths.DataRoot, "Relais", "journaux");
    // The last journal finished on this workstation, found again after a restart. The interface never names a folder.
    private static string RelaisLastJournal() => !Directory.Exists(RelaisJournalRoot) ? ""
        : Directory.EnumerateDirectories(RelaisJournalRoot).Where(folder => File.Exists(Path.Combine(folder, RelaisJournalFile))).OrderDescending(StringComparer.Ordinal).FirstOrDefault() ?? "";

    private object RelaisJournalView(string notice = "")
    {
        var last = _relaisJournal is null ? RelaisLastJournal() : "";
        return new { recording = _relaisJournal is not null, name = _relaisJournal?.Name ?? "", started = _relaisJournal?.Started, questions = _relaisJournal?.Installations.Count ?? 0,
            judged = _relaisJournal?.Judged.Count ?? 0, last = last.Length == 0 ? null : new { folder = last, page = Path.Combine(last, RelaisJournalPage) }, notice };
    }
    private void RequireRelaisJournal()
    {
        if (SessionLocked || IsTestMode) throw new InvalidOperationException("Déverrouillez le poste et fermez la simulation pour tenir un journal d’essai.");
        if (ConversationOnly) throw new InvalidOperationException("Le journal d’essai nécessite le profil Technicien ou Administrateur.");
    }
    private string RequireRelaisLastJournal()
    {
        RequireRelaisJournal();
        if (_relaisJournal is not null) throw new InvalidOperationException("Arrêtez d’abord l’enregistrement en cours.");
        var folder = RelaisLastJournal();
        if (folder.Length == 0) throw new InvalidOperationException("Aucun journal d’essai sur ce poste.");
        UpdateService.EnsureNoLinks(folder);
        return folder;
    }

    private void RegisterRelaisJournalOperations()
    {
        Register("relais.journal.status", (_, _) => Task.FromResult<object?>(ConversationOnly || SessionLocked || IsTestMode ? new { recording = false, unavailable = true } : RelaisJournalView()));
        Register("relais.journal.start", async (a, ct) =>
        {
            RequireRelaisJournal();
            if (_relaisJournal is not null) return RelaisJournalView();
            var name = Text(a, "name", 80).Trim();
            var folder = Path.Combine(RelaisJournalRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6]);
            UpdateService.EnsureNoLinks(folder);
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "LISEZ-MOI.txt"), RelaisJournalNotice, new UTF8Encoding(false), ct);
            var run = new RelaisJournalRun { Folder = folder, Name = name };
            var model = RelaisModel();
            await AddToRelaisJournalAsync(run, new { type = "debut", format = RelaisJournalReview.JournalFormat, nom = name, application = AppPaths.ApplicationVersion, commit = RelaisBenchCommit(),
                debut = run.Started, profil = OperatorView().Active, poste = RelaisDecision.Status().Summary, modele = model.Installed ? model.Name : "aucun modèle installé" });
            _relaisJournal = run;
            Publish("relais.journal.changed", RelaisJournalView());
            return RelaisJournalView();
        });
        Register("relais.journal.mark", async (a, ct) =>
        {
            RequireRelaisJournal();
            if (_relaisJournal is not { } run) throw new InvalidOperationException("Aucun essai n’est en cours d’enregistrement.");
            var number = Number(a, "number");
            if (number < 1 || number > run.Installations.Count) throw new InvalidDataException("Cette réponse n’appartient pas à l’essai en cours.");
            var verdict = Text(a, "verdict", 16);
            if (verdict is not ("bonne" or "incomplete" or "fausse")) throw new InvalidDataException("Avis inconnu.");
            var expected = Text(a, "expected", 24).Trim().TrimStart('#');
            if (expected.Length > 0 && (expected.Length > 9 || !expected.All(char.IsAsciiDigit))) throw new InvalidDataException("Le ticket attendu s’écrit avec son numéro seul, par exemple 12345.");
            // An awaited ticket that was never collected is no failure of the search.
            var installation = run.Installations[number - 1];
            bool? known = expected.Length == 0 || installation.Length == 0 ? null : await TicketLibrary.GetAsync(ObjectIdentity.Key(installation, "Ticket", expected), ct) is not null;
            await run.Gate.WaitAsync(ct);
            try { await AddToRelaisJournalAsync(run, new { type = "avis", n = number, avis = verdict, attendu = expected, connu = known, commentaire = Text(a, "comment", 500).Trim(), heure = DateTimeOffset.Now }); run.Judged.Add(number); }
            finally { run.Gate.Release(); }
            Publish("relais.journal.changed", RelaisJournalView());
            return new { number, verdict, known };
        });
        Register("relais.journal.stop", async (_, _) =>
        {
            RequireRelaisJournal();
            if (_relaisJournal is not { } run) throw new InvalidOperationException("Aucun essai n’est en cours d’enregistrement.");
            await run.Gate.WaitAsync();
            try { return await CloseRelaisJournalAsync(run, "arrêt demandé"); }
            finally { run.Gate.Release(); }
        });
        // The review is made again from the journal: a newer application may see more in an older one.
        Register("relais.journal.review", async (_, _) => await ReviewRelaisJournalAsync(RequireRelaisLastJournal()));
        Register("relais.journal.save", async (a, ct) =>
        {
            var review = RelaisJournalReview.Read(await File.ReadAllLinesAsync(Path.Combine(RequireRelaisLastJournal(), RelaisJournalFile), ct));
            var path = await Host.SaveFileAsync("Enregistrer le rapport de l’essai", "Rapport de l’essai (*.json)|*.json", RelaisJournalReport);
            if (path is null) return new { cancelled = true, path = "" };
            await File.WriteAllTextAsync(path, RelaisJournalReview.Report(review, Flag(a, "texts")).ToJsonString(RelaisBench.Indented), new UTF8Encoding(false), ct);
            return new { cancelled = false, path };
        });
        // The same questions on another version, with the tickets the operator expects.
        Register("relais.journal.replay", async (_, ct) =>
        {
            var review = RelaisJournalReview.Read(await File.ReadAllLinesAsync(Path.Combine(RequireRelaisLastJournal(), RelaisJournalFile), ct));
            _relaisBenchQuestions = RelaisBench.ParseQuestions(RelaisJournalReview.Questions(review));
            _relaisBenchSet = "Journal d’essai";
            return RelaisBenchSetView();
        });
        Register("relais.journal.delete", (_, _) =>
        {
            Directory.Delete(RequireRelaisLastJournal(), recursive: true);
            return Task.FromResult<object?>(RelaisJournalView());
        });
    }

    private static async Task AddToRelaisJournalAsync(RelaisJournalRun run, object line)
    {
        var text = (line as JsonObject)?.ToJsonString(RelaisBench.Compact) ?? JsonSerializer.Serialize(line, RelaisBench.Compact);
        run.Characters += text.Length;
        await File.AppendAllTextAsync(Path.Combine(run.Folder, RelaisJournalFile), text + "\n", new UTF8Encoding(false));
    }

    // Held by the gate of the recording.
    private async Task<object?> CloseRelaisJournalAsync(RelaisJournalRun run, string reason)
    {
        if (!ReferenceEquals(_relaisJournal, run)) return RelaisJournalView();
        _relaisJournal = null;
        await AddToRelaisJournalAsync(run, new { type = "fin", fin = DateTimeOffset.Now, raison = reason });
        var view = await ReviewRelaisJournalAsync(run.Folder);
        Publish("relais.journal.changed", RelaisJournalView(reason == "arrêt demandé" ? "" : "L’enregistrement s’est arrêté : " + reason + "."));
        return view;
    }

    private static async Task<object?> ReviewRelaisJournalAsync(string folder)
    {
        var review = RelaisJournalReview.Read(await File.ReadAllLinesAsync(Path.Combine(folder, RelaisJournalFile)));
        var report = RelaisJournalReview.Report(review, texts: false);
        var json = report.ToJsonString(RelaisBench.Indented); var markdown = RelaisJournalReview.Markdown(report);
        foreach (var (name, text) in new[] { (RelaisJournalReport, json), (RelaisJournalText, markdown), (RelaisJournalPage, RelaisJournalReview.Html(review)), (RelaisJournalReplay, RelaisJournalReview.Questions(review)) })
            await File.WriteAllTextAsync(Path.Combine(folder, name), text, new UTF8Encoding(false));
        return new { recording = false, folder, page = Path.Combine(folder, RelaisJournalPage), report = json, markdown, totals = report["totaux"],
            findings = review.Entries.Where(entry => entry.Findings.Count > 0 || entry.Place.Length > 0).Select(entry => new { number = entry.Number, place = entry.Place,
                findings = entry.Findings.Select(finding => new { code = finding.Code, label = RelaisJournalReview.Label(finding.Code), gravity = finding.Gravity, detail = finding.Detail }) }) };
    }

    // An end user's questions are never recorded. A question already running when the recording starts is not part of it.
    private async Task<object?> AskWithChatPolicyAsync(JsonElement args, bool live, Func<JsonElement, CancellationToken, Task<object?>> ask, CancellationToken ct)
    {
        if (_relaisJournal is not { } run || ConversationOnly || IsTestMode) return await AnswerWithChatPolicyAsync(args, live, ask, ct).ConfigureAwait(false);
        var journal = new RelaisJournal();
        object? answer;
        try
        {
            using var noting = RelaisJournal.Use(journal);
            using var measuring = RelaisLocalModel.Observe(RelaisJournal.Measured);
            answer = await AnswerWithChatPolicyAsync(args, live, ask, ct).ConfigureAwait(false);
        }
        catch (Exception error) { await KeepInRelaisJournalAsync(run, journal, args, live, null, error).ConfigureAwait(false); throw; }
        var number = await KeepInRelaisJournalAsync(run, journal, args, live, answer, null).ConfigureAwait(false);
        if (number > 0 && answer is JsonObject node) node["journal"] = number;
        return answer;
    }

    // A request for a change reads no ticket to answer it: what was understood of it is kept all the same, never the right to apply it.
    private async Task<object?> PrepareRecordedActionAsync(JsonElement args, CancellationToken ct)
    {
        if (_relaisJournal is not { } run || ConversationOnly || IsTestMode) return await RelaisPrepareActionAsync(args, ct).ConfigureAwait(false);
        var journal = new RelaisJournal();
        object? answer;
        try { answer = await RelaisPrepareActionAsync(args, ct).ConfigureAwait(false); }
        catch (Exception error) { await KeepInRelaisJournalAsync(run, journal, args, live: true, null, error).ConfigureAwait(false); throw; }
        if (JsonSerializer.SerializeToElement(answer, RelaisJson) is { ValueKind: JsonValueKind.Object } told && told.TryGetProperty("state", out var state) && state.GetString() is { } said && said != "search")
            await KeepInRelaisJournalAsync(run, journal, args, live: true, new { mode = "action", state = said, message = told.TryGetProperty("message", out var message) ? message.ToString() : "",
                ticketId = told.TryGetProperty("ticketId", out var ticket) ? ticket.ToString() : "" }, null).ConfigureAwait(false);
        return answer;
    }

    private static readonly string[] RelaisJournalSettings = ["modelId", "useModel", "reasoning", "thinking", "temperature", "sheets", "documents", "rerank", "memory", "history", "broad", "search", "decisionMode"];

    // Returns the number of the question in the journal, or 0 when it is not kept. A full disk ends the recording, never the answer.
    private async Task<int> KeepInRelaisJournalAsync(RelaisJournalRun run, RelaisJournal journal, JsonElement args, bool live, object? answer, Exception? error)
    {
        var elapsed = journal.ElapsedMs;
        await run.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(_relaisJournal, run)) return 0;
            var told = answer is null ? null : JsonSerializer.SerializeToNode(answer, RelaisJson) as JsonObject;
            // The exchange given back to the page repeats the question and the answer.
            foreach (var name in new[] { "thread", "learning", "generation", "chat" }) told?.Remove(name);
            var installation = live ? RelaisJournalInstallation() : Said("installation");
            var number = run.Installations.Count + 1;
            await AddToRelaisJournalAsync(run, new JsonObject
            {
                ["type"] = "question", ["n"] = number, ["heure"] = DateTimeOffset.Now, ["source"] = live ? "live" : "cache", ["question"] = Said("question"),
                ["conversation"] = Said("historyConversationId") is { Length: > 0 } conversation ? conversation : Said("conversationId"),
                ["reglages"] = new JsonObject(RelaisJournalSettings.Where(name => args.TryGetProperty(name, out _)).Select(name => KeyValuePair.Create(name, JsonSerializer.SerializeToNode(args.GetProperty(name))))),
                ["etapes"] = journal.Steps(), ["omises"] = journal.Omitted, ["reponse"] = told,
                ["erreur"] = error is null ? null : new JsonObject { ["type"] = error.GetType().Name, ["message"] = error is OperationCanceledException ? "Question arrêtée." : error.Message }, ["ms"] = elapsed
            }).ConfigureAwait(false);
            run.Installations.Add(installation);
            Publish("relais.journal.changed", RelaisJournalView());
            var limit = number >= RelaisJournalQuestions ? "300 questions enregistrées" : run.Characters >= RelaisJournalCharacters ? "le journal a atteint sa taille maximale"
                : DateTimeOffset.Now - run.Started >= RelaisJournalTime ? "douze heures d’enregistrement" : "";
            if (limit.Length > 0) await CloseRelaisJournalAsync(run, limit).ConfigureAwait(false);
            return number;
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            if (ReferenceEquals(_relaisJournal, run)) _relaisJournal = null;
            Publish("relais.journal.changed", RelaisJournalView("L’enregistrement s’est arrêté : le journal n’a pas pu être écrit sur ce poste."));
            return 0;
        }
        finally { run.Gate.Release(); }

        // A request refused for its form is kept as it came.
        string Said(string name) => args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? RelaisJournal.Cut(value.GetString()) : "";
    }
    private string RelaisJournalInstallation() { try { return ObjectIdentity.Installation(Settings.PortalUrl); } catch (InvalidDataException) { return ""; } }
}
