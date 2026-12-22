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
    private volatile RelaisJournalRun? _relaisJournal;
    private string _relaisJournalNotice = "";
    private static string RelaisJournalRoot => Path.Combine(AppPaths.DataRoot, "Relais", "journaux");

    private object RelaisJournalView(bool status = false, string last = "")
    {
        var run = _relaisJournal;
        if (status && run is null)
        {
            try { last = RelaisJournalRun.Last(RelaisJournalRoot).Folder; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (_relaisJournalNotice.Length == 0) _relaisJournalNotice = "Impossible de lire les journaux d’essai sur ce poste.";
            }
        }
        return new { recording = run is not null, id = run?.Id ?? "", name = run?.Name ?? "", started = run?.Started, questions = run?.Questions ?? 0,
            judged = run?.Judged ?? 0, last = last.Length == 0 ? null : new { id = Path.GetFileName(last), folder = last, page = Path.Combine(last, RelaisJournalRun.Page) }, notice = _relaisJournalNotice };
    }

    // An error may have taken away even the right to list the directory.
    private void RelaisJournalStopped(RelaisJournalRun run, string notice)
    {
        if (!ReferenceEquals(_relaisJournal, run)) return;
        _relaisJournalNotice = notice;
        _relaisJournal = null;
        Publish("relais.journal.changed", RelaisJournalView(last: notice == RelaisJournalRun.Failed ? "" : run.Folder));
    }

    private void RequireRelaisJournal()
    {
        if (SessionLocked || IsTestMode) throw new InvalidOperationException("Déverrouillez le poste et fermez la simulation pour tenir un journal d’essai.");
        if (ConversationOnly) throw new InvalidOperationException("Le journal d’essai nécessite le profil Technicien ou Administrateur.");
    }
    private string RequireRelaisTrial(JsonElement args)
    {
        RequireRelaisJournal();
        if (_relaisJournal is not null) throw new InvalidOperationException("Arrêtez d’abord l’enregistrement en cours.");
        var id = args.TryGetProperty("essai", out var trial) && trial.ValueKind == JsonValueKind.String ? trial.GetString() : null;
        var folder = string.IsNullOrEmpty(id) ? "" : RelaisJournalRun.Last(RelaisJournalRoot, id).Folder;
        if (folder.Length == 0) throw new InvalidOperationException("Aucun journal d’essai ne correspond à cette demande.");
        UpdateService.EnsureNoLinks(folder);
        return folder;
    }

    private void RegisterRelaisJournalOperations()
    {
        Register("relais.journal.status", (_, _) => Task.FromResult<object?>(ConversationOnly || SessionLocked || IsTestMode ? new { recording = false, unavailable = true } : RelaisJournalView(status: true)));
        Register("relais.journal.start", async (a, ct) =>
        {
            RequireRelaisJournal();
            if (_relaisJournal is not null) return RelaisJournalView();
            var name = Text(a, "name", 80).Trim();
            var folder = Path.Combine(RelaisJournalRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6]);
            var run = new RelaisJournalRun(folder, name, DateTimeOffset.Now, RelaisJournalStopped, ReviewRelaisJournalAsync);
            try
            {
                UpdateService.EnsureNoLinks(folder);
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, RelaisJournalRun.Notice), RelaisJournalNotice, new UTF8Encoding(false), ct);
                var model = RelaisModel();
                await run.StartAsync(new { nom = name, application = AppPaths.ApplicationVersion, commit = RelaisBenchCommit(),
                    profil = OperatorView().Active, poste = DecisionStatus().Summary, modele = model.Installed ? model.Name : "aucun modèle installé" }, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                _relaisJournalNotice = RelaisJournalRun.Failed;
                Publish("relais.journal.changed", RelaisJournalView());
                throw new InvalidOperationException(_relaisJournalNotice);
            }
            _relaisJournalNotice = "";
            _relaisJournal = run;
            run.Arm(_lifetime.Token);
            Publish("relais.journal.changed", RelaisJournalView());
            return RelaisJournalView();
        });
        Register("relais.journal.mark", async (a, ct) =>
        {
            RequireRelaisJournal();
            var run = _relaisJournal;
            RelaisJournalRun.CheckTrial(a, run?.Id);
            if (run is null) throw new InvalidOperationException("Aucun essai n’est en cours d’enregistrement.");
            var number = Number(a, "number");
            var installation = run.Installation(number);
            var verdict = Text(a, "verdict", 16);
            if (verdict is not ("bonne" or "incomplete" or "fausse")) throw new InvalidDataException("Avis inconnu.");
            var expected = Text(a, "expected", 24).Trim().TrimStart('#');
            if (expected.Length > 0 && (expected.Length > 9 || !expected.All(char.IsAsciiDigit))) throw new InvalidDataException("Le ticket attendu s’écrit avec son numéro seul, par exemple 12345.");
            // An awaited ticket that was never collected is no failure of the search.
            bool? known = expected.Length == 0 || installation.Length == 0 ? null : await TicketLibrary.GetAsync(ObjectIdentity.Key(installation, "Ticket", expected), ct) is not null;
            ct.ThrowIfCancellationRequested();
            await run.MarkAsync(number, new { type = "avis", n = number, avis = verdict, attendu = expected, connu = known, commentaire = Text(a, "comment", 500).Trim(), heure = DateTimeOffset.Now });
            if (ReferenceEquals(_relaisJournal, run)) Publish("relais.journal.changed", RelaisJournalView());
            return new { number, verdict, known };
        });
        Register("relais.journal.stop", async (_, _) =>
        {
            RequireRelaisJournal();
            if (_relaisJournal is not { } run) throw new InvalidOperationException("Aucun essai n’est en cours d’enregistrement.");
            return await run.StopAsync();
        });
        // The review is made again from the journal: a newer application may see more in an older one.
        Register("relais.journal.review", async (a, _) => await ReviewRelaisJournalAsync(RequireRelaisTrial(a)));
        Register("relais.journal.save", async (a, ct) =>
        {
            var review = RelaisJournalReview.Read(await File.ReadAllLinesAsync(Path.Combine(RequireRelaisTrial(a), RelaisJournalRun.FileName), ct));
            var path = await Host.SaveFileAsync("Enregistrer le rapport de l’essai", "Rapport de l’essai (*.json)|*.json", RelaisJournalRun.Report);
            if (path is null) return new { cancelled = true, path = "" };
            await File.WriteAllTextAsync(path, RelaisJournalReview.Report(review, texts: false).ToJsonString(RelaisBench.Indented), new UTF8Encoding(false), ct);
            return new { cancelled = false, path };
        });
        // The same questions on another version, with the tickets the operator expects.
        Register("relais.journal.replay", async (a, ct) =>
        {
            var review = RelaisJournalReview.Read(await File.ReadAllLinesAsync(Path.Combine(RequireRelaisTrial(a), RelaisJournalRun.FileName), ct));
            _relaisBenchQuestions = RelaisBench.ParseQuestions(RelaisJournalReview.Questions(review));
            _relaisBenchSet = "Journal d’essai";
            return RelaisBenchSetView();
        });
        Register("relais.journal.delete", (a, _) =>
        {
            RelaisJournalRun.Delete(RequireRelaisTrial(a));
            _relaisJournalNotice = "";
            return Task.FromResult<object?>(RelaisJournalView(status: true));
        });
    }

    private static async Task<object?> ReviewRelaisJournalAsync(string folder)
    {
        var review = RelaisJournalReview.Read(await File.ReadAllLinesAsync(Path.Combine(folder, RelaisJournalRun.FileName)));
        var report = RelaisJournalReview.Report(review, texts: false);
        var json = report.ToJsonString(RelaisBench.Indented); var markdown = RelaisJournalReview.Markdown(report);
        foreach (var (name, text) in new[] { (RelaisJournalRun.Report, json), (RelaisJournalRun.Markdown, markdown), (RelaisJournalRun.Page, RelaisJournalReview.Html(review)), (RelaisJournalRun.Replay, RelaisJournalReview.Questions(review)) })
            await File.WriteAllTextAsync(Path.Combine(folder, name), text, new UTF8Encoding(false));
        return new { recording = false, id = Path.GetFileName(folder), folder, page = Path.Combine(folder, RelaisJournalRun.Page), report = json, markdown, totals = report["totaux"],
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
        catch (Exception error) { KeepInRelaisJournal(run, journal, args, live, null, error, stopped: ct.IsCancellationRequested); throw; }
        KeepInRelaisJournal(run, journal, args, live, answer as JsonObject, null);
        return answer;
    }

    // A request for a change reads no ticket to answer it: what was understood of it is kept all the same, never the right to apply it.
    private async Task<object?> PrepareRecordedActionAsync(JsonElement args, CancellationToken ct)
    {
        if (_relaisJournal is not { } run || ConversationOnly || IsTestMode) return await RelaisPrepareActionAsync(args, ct).ConfigureAwait(false);
        var journal = new RelaisJournal();
        object? answer;
        try { answer = await RelaisPrepareActionAsync(args, ct).ConfigureAwait(false); }
        catch (Exception error) { KeepInRelaisJournal(run, journal, args, live: true, null, error, stopped: ct.IsCancellationRequested); throw; }
        try
        {
            if (JsonSerializer.SerializeToNode(answer, RelaisJson) is JsonObject node && RelaisJournal.ActionSummary(node) is { } action)
            {
                KeepInRelaisJournal(run, journal, args, live: true, node, null, action);
                return node;
            }
        }
        catch (Exception) { run.Fail(); }
        return answer;
    }

    private static readonly string[] RelaisJournalSettings = ["modelId", "useModel", "reasoning", "thinking", "temperature", "sheets", "documents", "rerank", "memory", "history", "broad", "search", "decisionMode"];

    private void KeepInRelaisJournal(RelaisJournalRun run, RelaisJournal journal, JsonElement args, bool live, JsonObject? answer, Exception? error, JsonObject? action = null, bool stopped = false)
    {
        if (!ReferenceEquals(_relaisJournal, run)) return;
        try
        {
            var elapsed = journal.ElapsedMs;
            var told = action ?? answer?.DeepClone().AsObject();
            // The exchange given back to the page repeats the question and the answer.
            foreach (var name in new[] { "thread", "learning", "generation", "chat", "view" }) told?.Remove(name);
            var installation = live ? RelaisJournalInstallation() : Said("installation");
            run.Question(installation, new JsonObject
            {
                ["type"] = "question", ["heure"] = DateTimeOffset.Now, ["source"] = live ? "live" : "cache", ["question"] = Said("question"),
                ["conversation"] = Said("historyConversationId") is { Length: > 0 } conversation ? conversation : Said("conversationId"),
                ["reglages"] = new JsonObject(RelaisJournalSettings.Where(name => args.TryGetProperty(name, out _)).Select(name => KeyValuePair.Create(name, JsonSerializer.SerializeToNode(args.GetProperty(name))))),
                ["etapes"] = journal.Steps(), ["omises"] = journal.Omitted, ["reponse"] = told,
                ["erreur"] = error is null ? null : new JsonObject { ["type"] = error.GetType().Name, ["arret"] = stopped,
                    ["message"] = stopped ? "Question arrêtée." : error is OperationCanceledException ? "Délai dépassé." : error.Message }, ["ms"] = elapsed
            }, answer);
            if (ReferenceEquals(_relaisJournal, run)) Publish("relais.journal.changed", RelaisJournalView());
        }
        catch (Exception) { run.Fail(); }

        // A request refused for its form is kept as it came.
        string Said(string name) => args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? RelaisJournal.Cut(value.GetString()) : "";
    }
    private string RelaisJournalInstallation() { try { return ObjectIdentity.Installation(Settings.PortalUrl); } catch (InvalidDataException) { return ""; } }
}
