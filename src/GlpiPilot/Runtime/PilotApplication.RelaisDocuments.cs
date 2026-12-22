using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private readonly object _relaisDocumentsGate = new();
    private RelaisDocumentStore? _relaisDocuments;
    private RelaisDocumentJob? _relaisDocumentsJob;
    private CancellationTokenSource? _relaisDocumentStep;
    private int _relaisDocumentPauses;
    private Func<string, CancellationToken, Task<string>>? RelaisDocumentTestAnalysis { get; set; }
    private bool RelaisDocumentsPreparing { get { lock (_relaisDocumentsGate) return _relaisDocumentsJob is { } job && !job.Completion.IsCompleted; } }
    private RelaisDocumentStore RelaisDocuments
    {
        get { lock (_relaisDocumentsGate) return _relaisDocuments ??= new(Path.Combine(AppPaths.DataRoot, "Documents", RelaisDocumentStore.FileName)); }
    }

    private sealed class RelaisDocumentJob(CancellationToken lifetime)
    {
        internal string Priority = "";
        internal List<string> Waiting = [];
        internal CancellationTokenSource Cancellation { get; } = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        internal Task Completion = Task.CompletedTask;
        internal string State = "working", Phase = "import", DocumentId = "", Message = "Préparation des documents.";
        internal int Completed, Total;
        // When the progress last changed, to tell a stalled preparation from a slow one.
        internal long ChangedAt = Environment.TickCount64;
        internal readonly List<object> Issues = [];
    }

    private const int DocumentsPerBatch = 40;
    private sealed record DocumentCandidate(string Path, string Hash, long Bytes, int Passages);
    private sealed record DocumentSelection(string Id, long Revision, DateTimeOffset Expires, DocumentCandidate[] Files);
    private DocumentSelection? _relaisSelection;
    private void RegisterRelaisDocumentOperations()
    {
        RegisterDocumentOcr();
        Register("relais.documents.status", async (_, ct) =>
        {
            RequireRelaisDocuments();
            var items = await RelaisDocuments.ListAsync(ct);
            return new
            {
                formats = new[] { "pdf", "docx", "md", "txt", "xlsx" },
                documents = items.Select(DocumentView).ToArray(), job = RelaisDocumentProgress(),
                usage = await RelaisDocuments.UsageAsync(ct),
                modelAvailable = RelaisDocumentTestAnalysis is not null || RelaisModel().Installed,
                meaningAvailable = RelaisTestVectors is not null || RelaisModelCatalog.MeaningOption(RelaisModelCatalog.PackDirectory) is { Installed: true, EngineInstalled: true }
            };
        });
        Register("relais.documents.import", async (_, ct) =>
        {
            RequireRelaisDocuments(); EnsureNoDocumentJob();
            var revision = Revision;
            var paths = await Host.OpenFilesAsync("Ajouter des documents à l’assistant", "Documents (*.pdf;*.docx;*.md;*.txt;*.xlsx)|*.pdf;*.docx;*.md;*.markdown;*.txt;*.xlsx");
            ct.ThrowIfCancellationRequested();
            if (paths.Length == 0) return new { started = false, cancelled = true };
            void CheckSelection()
            {
                ct.ThrowIfCancellationRequested();
                RequireRelaisDocuments();
                if (revision != Revision) throw new InvalidOperationException("La session a changé. Sélectionnez de nouveau les fichiers.");
            }
            CheckSelection();
            var existing = await RelaisDocuments.ListAsync(ct);
            var known = existing.Select(item => item.ContentHash + item.Format).ToHashSet(StringComparer.Ordinal);
            var remaining = RelaisDocumentLimits.StoredBytes - existing.Sum(item => item.Bytes);
            var slots = RelaisDocumentLimits.Documents - existing.Count;
            var passages = RelaisDocumentLimits.TotalPassages - existing.Sum(item => item.PassageCount);
            var files = new List<DocumentCandidate>();
            var failures = new List<string>();
            foreach (var path in paths.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
            {
                CheckSelection();
                var name = Path.GetFileName(path);
                try
                {
                    var source = await RelaisDocumentStore.ReadSourceAsync(path, ct);
                    if (!known.Add(source.Hash + source.Format)) { failures.Add(name + " · doublon"); continue; }
                    if (source.Bytes.LongLength > remaining || slots <= 0) { failures.Add(name + " · capacité insuffisante"); continue; }
                    var extracted = await Task.Run(() => RelaisDocumentTextReader.Extract(source.Bytes, name, ct), ct);
                    if (extracted.Passages.Count > passages) { failures.Add(name + " · quota de passages dépassé"); continue; }
                    files.Add(new(path, source.Hash, source.Bytes.LongLength, extracted.Passages.Count));
                    slots--; remaining -= source.Bytes.LongLength; passages -= extracted.Passages.Count;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or TimeoutException)
                { failures.Add(name + " · " + DocumentError(ex)); }
            }
            CheckSelection();
            var selection = new DocumentSelection(Guid.NewGuid().ToString("N"), revision, DateTimeOffset.UtcNow.AddMinutes(5), files.ToArray());
            lock (_relaisDocumentsGate) _relaisSelection = selection;
            return new { started = false, cancelled = false, selection = selection.Id, eligible = files.Count, remaining, slots,
                passages, rejected = failures, refused = failures.Count,
                batches = files.Chunk(DocumentsPerBatch).Select((batch, index) => new
                {
                    number = index + 1, bytes = batch.Sum(row => row.Bytes), passages = batch.Sum(row => row.Passages),
                    files = batch.Select(row => new { name = Path.GetFileName(row.Path), bytes = row.Bytes, passages = row.Passages }).ToArray()
                }).ToArray() };
        });
        Register("relais.documents.commit", (args, ct) =>
        {
            RequireRelaisDocuments(); EnsureNoDocumentJob(); ct.ThrowIfCancellationRequested();
            lock (_relaisDocumentsGate)
            {
                if (_relaisSelection is not { } batch || batch.Expires < DateTimeOffset.UtcNow || batch.Revision != Revision
                    || batch.Id != Text(args, "selection", 32)) throw new InvalidOperationException("Sélection expirée. Choisissez à nouveau les fichiers.");
                _relaisSelection = null;
                if (Flag(args, "confirmed") && batch.Files.Length > 0) StartDocumentJob(batch.Files, []);
            }
            return Task.FromResult<object?>(new { started = Flag(args, "confirmed") });
        });
        Register("relais.documents.priority", (args, ct) =>
        {
            RequireRelaisDocuments(); ct.ThrowIfCancellationRequested();
            lock (_relaisDocumentsGate)
            {
                var id = Text(args, "id", 32);
                if (_relaisDocumentsJob is not { } job || !job.Waiting.Contains(id)) throw new InvalidOperationException("Ce guide n’est plus dans la file.");
                job.Priority = id;
            }
            PublishDocumentProgress();
            return Task.FromResult<object?>(new { queued = true });
        });
        Register("relais.documents.describe", async (args, ct) =>
        {
            RequireRelaisDocuments();
            var authority = Text(args, "authority", 40);
            if (authority is not ("" or "Procédure officielle" or "Pratique locale" or "Brouillon")) throw new InvalidDataException("Origine inconnue.");
            var date = Text(args, "reviewed", 10);
            if (date.Length > 0 && !DateOnly.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _)) throw new InvalidDataException("Date de révision invalide.");
            var item = await RelaisDocuments.DescribeAsync(Text(args, "id", 32), authority, Text(args, "owner", 80), Text(args, "edition", 40), date, ct);
            return DocumentView(item);
        });
        Register("relais.documents.versions", async (args, ct) =>
        {
            RequireRelaisDocuments(); EnsureNoDocumentJob();
            var old = Text(args, "previous", 32); var id = Text(args, "id", 32);
            if (Flag(args, "confirmed"))
            {
                await RelaisDocuments.ReplaceAsync(old, id, ct);
                PublishDocumentProgress(); return new { replaced = true };
            }
            var before = await RelaisDocuments.PassagesAsync(old, ct);
            var after = await RelaisDocuments.PassagesAsync(id, ct);
            RequireRelaisDocuments();
            var changed = after.ExceptBy(before.Select(p => p.ContentHash), p => p.ContentHash).ToArray();
            return new { added = changed.Length, removed = before.ExceptBy(after.Select(p => p.ContentHash), p => p.ContentHash).Count(),
                preview = changed.Take(3).Select(p => p.Location + " · " + RelaisVectors.Cut(p.Text, 240)) };
        });
        Register("relais.documents.process", async (args, ct) =>
        {
            RequireRelaisDocuments(); EnsureNoDocumentJob();
            var id = Text(args, "id", 32);
            var items = id.Length == 0 ? await RelaisDocuments.ListAsync(ct)
                : new[] { await RelaisDocuments.GetAsync(id, ct) ?? throw new InvalidDataException("Document introuvable.") };
            var selected = items.Where(item => item.Enabled).Select(item => item.Id).ToArray();
            if (selected.Length == 0) throw new InvalidOperationException("Activez au moins un document à préparer.");
            StartDocumentJob([], selected);
            return new { started = true };
        });
        Register("relais.documents.cancel", async (_, _) =>
        {
            RequireRelaisDocuments();
            await StopDocumentJobAsync();
            return new { cancelled = true };
        });
        Register("relais.documents.enable", async (args, ct) =>
        {
            RequireRelaisDocuments();
            var id = Text(args, "id", 32); var enabled = Flag(args, "enabled");
            if (!enabled) await StopDocumentJobAsync();
            var item = await RelaisDocuments.EnabledAsync(id, enabled, ct);
            PublishDocumentProgress();
            return new { document = DocumentView(item) };
        });
        Register("relais.documents.remove", async (args, ct) =>
        {
            RequireRelaisDocuments();
            var id = Text(args, "id", 32);
            await StopDocumentJobAsync();
            var removed = await RelaisDocuments.RemoveAsync(id, ct);
            PublishDocumentProgress();
            return new { removed };
        });
        Register("relais.documents.query", async (args, ct) =>
        {
            RequireRelaisDocuments();
            var words = Text(args, "question", 2000).Trim();
            if (words.Length == 0) throw new InvalidDataException("Saisissez quelques mots.");
            var lookup = new RelaisDocumentRecall(RelaisDocuments, () => !ConversationOnly && !SessionLocked && !IsTestMode);
            var hits = await lookup.SearchAsync(words, null, ct);
            var sources = hits.Select(h => h.Source).ToArray();
            RequireRelaisDocuments();
            if (!await lookup.CurrentAsync(sources, ct)) throw new InvalidOperationException("Documents modifiés. Relancez la recherche.");
            await TrackGuidesAsync(words, sources.Select(s => s.DocumentId).ToArray(), sources.Length == 0, ct);
            return new { sources };
        });
        Register("relais.documents.read", async (args, ct) =>
        {
            RequireRelaisDocuments();
            var id = Text(args, "id", 32);
            var item = await RelaisDocuments.GetAsync(id, ct) ?? throw new InvalidDataException("Ce document a été retiré de la bibliothèque.");
            var passageId = Text(args, "passageId", 80);
            var passages = await RelaisDocuments.PassagesAsync(id, ct);
            int offset = 0;
            if (args.TryGetProperty("offset", out var value) && (!value.TryGetInt32(out offset) || offset < 0 || offset > RelaisDocumentLimits.Passages))
                throw new InvalidDataException("Position de lecture invalide.");
            IReadOnlyList<RelaisDocumentPassage> selection;
            if (passageId.Length > 0)
                selection = new[] { passages.FirstOrDefault(p => p.Id == passageId) ?? throw new InvalidDataException("Ce passage ne fait plus partie du document.") };
            else selection = passages.Skip(offset).Take(40).ToArray();
            return new
            {
                document = DocumentView(item), summary = item.Analysis,
                passages = selection.Select(p => new { id = p.Id, location = p.Location, text = p.Text }).ToArray(),
                total = passages.Count, offset, more = passageId.Length == 0 && offset + selection.Count < passages.Count
            };
        });
    }

    private async Task TrackAnswerGuidesAsync(JsonElement args, JsonObject answer, CancellationToken ct)
    {
        if (ConversationOnly || SessionLocked || IsTestMode || IsSimulationInstance || !Flag(args, "documents")
            || answer["mode"]?.GetValue<string>() is "memory" or "chat" or "describe" || answer["talk"]?.ToString() is { Length: > 0 } and not "false"
            || answer["ticketDraft"] is JsonObject || answer["action"] is JsonObject) return;
        var evidence = (answer["sources"] as JsonArray ?? []).Concat(answer["points"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var documents = evidence.Select(row => (row["document"] as JsonObject)?["documentId"]?.GetValue<string>() ?? "")
            .Where(id => id.Length > 0).ToArray();
        var proof = documents.Length > 0 || answer["sheet"] is JsonObject || evidence.Any(row =>
            row["sheet"] is JsonObject || row["help"] is JsonObject || row["verifiedSolution"]?.GetValueKind() == JsonValueKind.True
            || row["ticket"] is JsonObject && row["excerpt"]?.ToString() is { Length: > 0 }
            || row["quote"]?.ToString() is { Length: > 0 } && row["conversation"] is null);
        await TrackGuidesAsync(RelaisVectors.Cut(Text(args, "question", 128 * 1024), 2000), documents, !proof, ct);
    }

    private async Task TrackGuidesAsync(string question, string[] ids, bool missing, CancellationToken ct)
    {
        // The questions of an examination are nobody's: counted here, they would tell which guides the team lacks.
        if (ConversationOnly || SessionLocked || IsTestMode || IsSimulationInstance || RelaisExamVeil.Active || !missing && ids.Length == 0) return;
        try { await RelaisDocuments.CountUsageAsync(question, ids, missing, ct).ConfigureAwait(false); }
        catch (Exception error) when (RelaisRecall.Unreadable(error)) { ct.ThrowIfCancellationRequested(); }
    }

    private void RequireRelaisDocuments()
    {
        if (ConversationOnly) throw new InvalidOperationException("La bibliothèque de documents du poste nécessite le profil Technicien ou Administrateur.");
        if (SessionLocked || IsTestMode) throw new InvalidOperationException("Déverrouillez le poste et fermez la démonstration pour gérer les documents.");
    }

    private object DocumentView(RelaisDocumentItem item) => new
    {
        authority = item.Authority, owner = item.Owner, edition = item.Edition, reviewed = item.Reviewed, supersededBy = item.SupersededBy,
        id = item.Id, name = item.Name, format = item.Format, bytes = item.Bytes, importedAt = item.ImportedAt,
        enabled = item.Enabled, passages = item.PassageCount, indexed = item.EmbeddedPassages, analyzed = item.AnalyzedPassages,
        analysisState = item.AnalysisState, analysisDetail = item.AnalysisDetail,
        indexState = item.IndexState, indexDetail = item.IndexDetail,
        summary = RelaisVectors.Cut(item.Analysis, 1000), modelId = item.AnalysisModel, warnings = item.Warnings,
        state = item.State, detail = item.Detail, pages = item.Pages
    };

    private object RelaisDocumentProgress()
    {
        lock (_relaisDocumentsGate)
        {
            var job = _relaisDocumentsJob;
            return new { waiting = job?.Waiting.ToArray() ?? [], priority = job?.Priority ?? "", state = job?.State ?? "idle", phase = job?.Phase ?? "", documentId = job?.DocumentId ?? "",
                completed = job?.Completed ?? 0, total = job?.Total ?? 0, message = job?.Message ?? "", issues = job?.Issues.ToArray() ?? [] };
        }
    }

    private void PublishDocumentProgress() => Publish("relais.documents.progress", RelaisDocumentProgress());

    private void DocumentProgress(RelaisDocumentJob job, string state, string phase, string id, int completed, int total, string message)
    {
        lock (_relaisDocumentsGate)
        {
            if (job.State == state && job.Phase == phase && job.DocumentId == id && job.Completed == completed && job.Total == total && job.Message == message) return;
            (job.State, job.Phase, job.DocumentId, job.Completed, job.Total, job.Message) = (state, phase, id, completed, total, message);
            job.ChangedAt = Environment.TickCount64;
        }
        PublishDocumentProgress();
    }

    private void EnsureNoDocumentJob()
    {
        lock (_relaisDocumentsGate)
            if (_relaisDocumentsJob is { } job && !job.Completion.IsCompleted)
                throw new InvalidOperationException("Une préparation de documents est déjà en cours. Attendez sa fin ou arrêtez-la.");
    }

    private void StartDocumentJob(DocumentCandidate[] files, string[] ids)
    {
        lock (_relaisDocumentsGate)
        {
            EnsureNoDocumentJob();
            var job = new RelaisDocumentJob(_lifetime.Token);
            _relaisDocumentsJob = job;
            job.Completion = Task.Run(() => PrepareDocumentsAsync(job, files, ids));
        }
        PublishDocumentProgress();
    }

    private async Task PrepareDocumentsAsync(RelaisDocumentJob job, DocumentCandidate[] files, string[] ids)
    {
        var ct = job.Cancellation.Token;
        var selected = ids.ToList();
        try
        {
            for (int i = 0; i < files.Length; i++)
            {
                var name = Path.GetFileName(files[i].Path);
                try
                {
                    var number = i / DocumentsPerBatch + 1;
                    var batches = (files.Length + DocumentsPerBatch - 1) / DocumentsPerBatch;
                    DocumentProgress(job, "working", "import", "", i, files.Length, $"Lot {number}/{batches} · Lecture de « {name} ».");
                    var imported = await DocumentStepAsync(job, step => RelaisDocuments.ImportAsync(files[i].Path, step, files[i].Hash));
                    if (imported.Item.Enabled && !selected.Contains(imported.Item.Id, StringComparer.Ordinal)) selected.Add(imported.Item.Id);
                    DocumentProgress(job, "working", "import", imported.Item.Id, i + 1, files.Length,
                        imported.AlreadyKnown ? "Document déjà présent ; sa préparation sera reprise si nécessaire." : "Texte original importé et disponible pour la recherche.");
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    lock (_relaisDocumentsGate) job.Issues.Add(new { name, message = DocumentError(error) });
                    PublishDocumentProgress();
                }
            }
            lock (_relaisDocumentsGate) job.Waiting = selected.ToList();
            while (true)
            {
                string id;
                lock (_relaisDocumentsGate)
                {
                    if (job.Waiting.Count == 0) break;
                    id = job.Waiting.Contains(job.Priority) ? job.Priority : job.Waiting[0];
                    job.Waiting.Remove(id); job.Priority = "";
                }
                ct.ThrowIfCancellationRequested();
                var item = await RelaisDocuments.GetAsync(id, ct);
                if (item is null || !item.Enabled) continue;
                try { await PrepareDocumentAsync(job, item); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    lock (_relaisDocumentsGate) job.Issues.Add(new { name = item.Name, message = DocumentError(error) });
                    await RelaisDocuments.StateAsync(id, item.ContentHash, "partial", "La préparation s’est interrompue ; les passages déjà importés restent disponibles.", ct);
                }
            }
            DocumentProgress(job, "done", "", "", selected.Count, selected.Count,
                job.Issues.Count == 0 ? "Préparation terminée. Consultez l’état d’analyse et d’indexation de chaque document."
                    : "Préparation terminée avec des éléments à vérifier ; les autres documents restent disponibles.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await MarkDocumentInterruptedAsync(job.DocumentId);
            DocumentProgress(job, "cancelled", job.Phase, job.DocumentId, job.Completed, job.Total,
                "Préparation arrêtée. Les passages et les lots terminés sont conservés ; vous pouvez reprendre.");
        }
        catch (Exception)
        {
            await MarkDocumentInterruptedAsync(job.DocumentId);
            DocumentProgress(job, "failed", job.Phase, job.DocumentId, job.Completed, job.Total,
                "La préparation a échoué. Les documents déjà importés restent conservés ; vous pouvez reprendre.");
        }
        finally { job.Cancellation.Dispose(); }
    }

    // A background document batch has no user question or conversation to recall.
    // Check the private runtime and the local scope without sending document text
    // into KBZA. This request is read-only and has no GLPI, web or disk tools.
    private async Task<string> ReadWithOpenCodeAsync(string modelId, RelaisWriting writing, string prompt, CancellationToken ct)
    {
        RequireRelaisDocuments();
        if (!await WaitForKbzaAsync("", ct) || !RelaisHarnessReady(modelId) ||
            !RelaisMeaningInstalled || RelaisRankingIssue() is not null)
            throw new InvalidDataException("La préparation nécessite OpenCode, KBZA, BGE et le reclasseur. Le texte reste consultable.");
        var owner = RelaisMemoryOwner();
        var revision = Revision;
        var scope = RelaisKbzaScope.Of(RelaisKbzaScope.LocalInstallation, false, owner);
        var status = await KbzaCallAsync(scope, "glpi-status", new { }, false, new("", ""), ct, background: true);
        if (status["erasurePending"]?.GetValue<bool>() == true || !KbzaReadyForUse() || revision != Revision || owner != RelaisMemoryOwner())
            throw new InvalidDataException("L’espace KBZA n’est pas disponible pour ce document.");
        await VerifyRelaisHarnessAsync(modelId, ct);
        RequireRelaisDocuments();
        var result = await RelaisHarnessHost().AskAsync(writing.Instructions + "\n"
            + RelaisLocalModel.Sealed(prompt), "", new RelaisReviewTools(), _ => { }, null, ct, "balanced");
        ct.ThrowIfCancellationRequested();
        RequireRelaisDocuments();
        if (owner != RelaisMemoryOwner() || revision != Revision || !result.Answered || result.Refused != 0 || result.Claimed)
            throw new InvalidDataException("OpenCode n’a pas proposé d’analyse vérifiable pour ce lot.");
        return result.Text;
    }

    private async Task PrepareDocumentAsync(RelaisDocumentJob job, RelaisDocumentItem item)
    {
        var ct = job.Cancellation.Token;
        var passages = await RelaisDocuments.PassagesAsync(item.Id, ct);
        var model = RelaisModel();
        var modelId = RelaisDocumentTestAnalysis is not null ? "test-document" : RelaisModelCatalog.SelectedId(RelaisModelCatalog.PackDirectory);
        bool canAnalyze = RelaisDocumentTestAnalysis is not null || model.Installed;
        int analyzed = item.AnalysisModel == modelId ? item.AnalyzedPassages : 0;
        string summary = analyzed == 0 ? "" : item.Analysis;
        if (!canAnalyze)
            await RelaisDocuments.AnalysisStateAsync(item.Id, item.ContentHash, "unavailable", "Installez un modèle local pour analyser ce document. Son texte reste recherchable.", item.AnalyzedPassages, ct);
        else if (item.AnalysisState != "ready" || analyzed < passages.Count)
        {
            try
            {
                // Each batch gets the generation limit of its model, like every other generation. Two minutes made a 9B on a modest
                // processor fail the same batch at every resume (qwen3.8-9b-distill on a Windows runner, run 48811441803).
                var batchLimit = RelaisDocumentTestAnalysis is not null ? TimeSpan.FromMinutes(2) : RelaisModelCatalog.Language(modelId).GenerationLimit;
                while (analyzed < passages.Count)
                {
                    var batch = RelaisRagPreparation.Next(passages, analyzed);
                    await RelaisDocuments.AnalysisStateAsync(item.Id, item.ContentHash, "working", "Le modèle local relève les informations et leurs extraits d’origine.", analyzed, ct);
                    DocumentProgress(job, "working", "analysis", item.Id, analyzed, passages.Count, "Analyse locale de « " + item.Name + " ».");
                    var notes = await DocumentStepAsync(job, step => RelaisRagPreparation.AnalyzeAsync(item.Name, batch, async (writing, prompt) =>
                    {
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(step);
                        deadline.CancelAfter(batchLimit);
                        try
                        {
                            return RelaisDocumentTestAnalysis is { } scripted ? await scripted(prompt, deadline.Token)
                                : await ReadWithOpenCodeAsync(modelId, writing, prompt, deadline.Token);
                        }
                        catch (OperationCanceledException) when (!step.IsCancellationRequested)
                        { throw new TimeoutException($"L’analyse d’un lot a dépassé {batchLimit.TotalMinutes:0} minutes. Les lots terminés sont conservés ; vous pouvez reprendre."); }
                    }));
                    analyzed += batch.Count;
                    summary = RelaisRagPreparation.Append(summary, notes, out var bounded);
                    await RelaisDocuments.AnalysisAsync(item.Id, item.ContentHash, modelId, summary, ct, analyzed,
                        analyzed == passages.Count ? "ready" : "partial",
                        bounded ? "Tous les passages traités sont conservés ; la synthèse affichée est limitée en taille."
                            : analyzed == passages.Count ? "Analyse locale terminée ; les extraits cités ont été vérifiés dans les passages originaux." : "Analyse partielle conservée ; préparation en cours.");
                    DocumentProgress(job, "working", "analysis", item.Id, analyzed, passages.Count, "Informations du lot conservées avec leurs extraits d’origine.");
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                await RelaisDocuments.AnalysisStateAsync(item.Id, item.ContentHash, "failed", DocumentError(error), analyzed, ct);
            }
        }

        var meaningAvailable = RelaisTestVectors is not null || RelaisModelCatalog.MeaningOption(RelaisModelCatalog.PackDirectory) is { Installed: true, EngineInstalled: true };
        if (!meaningAvailable)
            await RelaisDocuments.IndexStateAsync(item.Id, item.ContentHash, "unavailable", "Installez BGE et son moteur pour la recherche par le sens. La recherche par les mots reste disponible.", ct);
        else
        {
            try
            {
                while (true)
                {
                    var batch = await RelaisDocuments.MissingVectorsAsync(item.Id, RelaisVectors.Model, ct);
                    if (batch.Count == 0) break;
                    var current = await RelaisDocuments.GetAsync(item.Id, ct) ?? throw new InvalidOperationException("Document retiré.");
                    await RelaisDocuments.IndexStateAsync(item.Id, item.ContentHash, "working", "BGE indexe les passages d’origine par lots.", ct);
                    DocumentProgress(job, "working", "embedding", item.Id, current.EmbeddedPassages, passages.Count, "BGE prépare « " + item.Name + " ».");
                    var vectors = await DocumentStepAsync(job, step => RelaisTestVectors is { } scripted ? scripted(batch.Select(p => p.Text).ToArray(), step)
                        : RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, batch.Select(p => p.Text).ToArray(), step, background: true));
                    if (vectors is null || vectors.Length != batch.Count || vectors.Any(vector => vector.Length == 0 || vector.Length != vectors[0].Length || !vector.Any(value => value != 0)))
                        throw new InvalidDataException("BGE n’a pas rendu des vecteurs exploitables. Les passages déjà indexés et la recherche par les mots restent disponibles.");
                    await RelaisDocuments.SaveVectorsAsync(item.Id, item.ContentHash, RelaisVectors.Model,
                        batch.Select((passage, i) => new RelaisDocumentVector(passage.Id, passage.ContentHash, vectors[i])).ToArray(), ct);
                }
                await RelaisDocuments.IndexStateAsync(item.Id, item.ContentHash, "ready", "Tous les passages sont indexés avec BGE.", ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            { await RelaisDocuments.IndexStateAsync(item.Id, item.ContentHash, "failed", DocumentError(error), ct); }
        }
        var finished = await RelaisDocuments.GetAsync(item.Id, ct) ?? throw new InvalidOperationException("Document retiré.");
        await RelaisDocuments.StateAsync(item.Id, item.ContentHash,
            finished.AnalysisState == "ready" && finished.IndexState == "ready" ? "ready" : "partial",
            "Passages originaux disponibles. L’analyse du modèle et la recherche BGE ont chacune leur état.", ct);
        PublishDocumentProgress();
    }

    private async Task<T> DocumentStepAsync<T>(RelaisDocumentJob job, Func<CancellationToken, Task<T>> work)
    {
        var ct = job.Cancellation.Token;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            CancellationTokenSource? step = null;
            string message; string phase; string id; int completed; int total;
            lock (_relaisDocumentsGate)
            {
                (message, phase, id, completed, total) = (job.Message, job.Phase, job.DocumentId, job.Completed, job.Total);
                if (_relaisDocumentPauses == 0 && !SessionLocked && !ConversationOnly && !IsTestMode && !IsBusy)
                    _relaisDocumentStep = step = CancellationTokenSource.CreateLinkedTokenSource(ct);
            }
            if (step is null)
            {
                DocumentProgress(job, "paused", phase, id, completed, total, "Préparation en pause pendant la question ou l’activité du poste ; reprise automatique ensuite.");
                await Task.Delay(200, ct).ConfigureAwait(false); continue;
            }
            DocumentProgress(job, "working", phase, id, completed, total,
                message.StartsWith("Préparation en pause", StringComparison.Ordinal) ? "Reprise de la préparation des documents." : message);
            try { return await work(step.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            finally
            {
                lock (_relaisDocumentsGate) if (ReferenceEquals(_relaisDocumentStep, step)) _relaisDocumentStep = null;
                step.Dispose();
            }
        }
    }

    private IDisposable QuietRelaisDocuments(IDisposable tickets)
    {
        CancellationTokenSource? step;
        lock (_relaisDocumentsGate) { _relaisDocumentPauses++; step = _relaisDocumentStep; }
        CancelDocumentStep(step);
        return new RelaisDocumentPause(() => { lock (_relaisDocumentsGate) _relaisDocumentPauses = Math.Max(0, _relaisDocumentPauses - 1); tickets.Dispose(); });
    }

    private void ReconsiderRelaisDocumentWork()
    {
        CancellationTokenSource? step;
        lock (_relaisDocumentsGate) step = _relaisDocumentStep;
        if (SessionLocked || ConversationOnly) CancelDocumentStep(step);
    }

    private static void CancelDocumentStep(CancellationTokenSource? step)
    {
        try { step?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private sealed class RelaisDocumentPause(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    private async Task StopDocumentJobAsync()
    {
        RelaisDocumentJob? job;
        lock (_relaisDocumentsGate) job = _relaisDocumentsJob;
        if (job is null || job.Completion.IsCompleted) return;
        CancelDocumentStep(job.Cancellation);
        await job.Completion.ConfigureAwait(false);
    }

    private async Task MarkDocumentInterruptedAsync(string id)
    {
        if (id.Length == 0) return;
        try
        {
            using var finish = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (await RelaisDocuments.GetAsync(id, finish.Token) is not { } item) return;
            if (item.AnalysisState == "working") await RelaisDocuments.AnalysisStateAsync(id, item.ContentHash, "partial", "Analyse interrompue ; les lots terminés sont conservés.", item.AnalyzedPassages, finish.Token);
            if (item.IndexState == "working") await RelaisDocuments.IndexStateAsync(id, item.ContentHash, "partial", "Indexation interrompue ; les passages déjà prêts restent utilisables.", finish.Token);
            await RelaisDocuments.StateAsync(id, item.ContentHash, "partial", "Préparation interrompue ; reprise disponible.", finish.Token);
        }
        catch (Exception) { }
    }

    private static string DocumentError(Exception error) => error switch
    {
        InvalidDataException or TimeoutException => AppPaths.SafeError(error),
        UnauthorizedAccessException => "Le document ou le dossier de stockage n’est pas accessible à ce compte Windows.",
        IOException => "La lecture ou l’enregistrement du document a échoué. Vérifiez le fichier et l’espace disponible.",
        _ => "Ce document n’a pas pu être préparé. Ses passages déjà importés restent conservés ; vous pouvez reprendre."
    };
}
