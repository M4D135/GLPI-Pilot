using GlpiPilot.Core;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private sealed record PackDecision(string Source, string Scope, string Digest);
    private volatile PackDecision? _packDecision;

    private static async Task<string> HashHistoryFileAsync(Stream stream, CancellationToken ct) =>
        Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));

    private async Task<(int TitleCount, int CacheCount, int PassageCount)> ExportHistoryPackAsync(string staging, CancellationToken ct)
    {
        if (!HistoryLive()) throw new InvalidOperationException("Ouvrez une session technique GLPI pour partager le cache.");
        using var pause = await PauseTicketSearchIndexAsync(ct);
        var settings = Settings.Copy();
        var store = TicketLibrary;
        var source = TicketSearchIndexSourceKey();
        var scope = await Browser.ReadTicketSearchIndexScopeAsync(settings, ct, history: true);
        var state = await store.OpenHistoryAsync(source, ObjectIdentity.Installation(settings.PortalUrl), scope, ct);
        if (state.Indexed == 0 || state.Package.Length != 0 && !state.ImportComplete)
            throw new InvalidOperationException("Attendez la première page vérifiée ou la fin de la reprise du pack.");
        var folder = UpdateService.Combine(staging, "distribution");
        Directory.CreateDirectory(folder);
        UpdateService.EnsureNoLinks(folder);
        var file = UpdateService.Combine(folder, "history.sqlite");
        var info = await store.ExportPrivateHistoryAsync(file, state, ct);
        await using var opened = OpenSealedCache(file);
        var digest = await HashHistoryFileAsync(opened, ct);
        if (!HistoryLive() || TicketSearchIndexSourceKey() != source || !ReferenceEquals(TicketLibrary, store) ||
            await Browser.ReadTicketSearchIndexScopeAsync(settings, ct, history: true) != scope)
            throw new TicketSyncScopeException("La session a changé pendant la préparation du cache privé.");
        await File.WriteAllTextAsync(UpdateService.Combine(folder, "history.sha256"), digest, ct);
        return (info.Titles, info.Bodies, info.PassageCount);
    }

    private static FileStream OpenSealedCache(string path)
    {
        UpdateService.EnsureNoLinks(path);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            if (File.Exists(path + suffix)) throw new InvalidDataException("Le cache de diffusion n’est pas fermé.");
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024,
            FileOptions.SequentialScan | FileOptions.Asynchronous);
    }

    private string? PackDigest()
    {
        var file = UpdateService.Combine(_deploymentDirectory, "distribution/history.sha256");
        if (!File.Exists(file)) return null;
        UpdateService.EnsureNoLinks(file);
        if (new FileInfo(file).Length > 80) throw new InvalidDataException("Empreinte invalide.");
        var digest = File.ReadAllText(file).Trim().ToUpperInvariant();
        return UpdateService.IsHash(digest) ? digest : throw new InvalidDataException("Empreinte de cache invalide.");
    }

    private async Task<object?> DecideHistoryPackageAsync(JsonElement args, CancellationToken ct)
    {
        if (_packDecision is not { } choice || !args.TryGetProperty("accept", out var accept) ||
            accept.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || !HistoryLive() ||
            choice.Source != TicketSearchIndexSourceKey() || PackDigest() != choice.Digest)
            throw new InvalidOperationException("Rouvrez l’accueil pour vérifier le pack et la session.");
        await StopHistoryAsync();
        using var pause = await PauseTicketSearchIndexAsync(ct);
        var settings = Settings.Copy();
        var scope = await Browser.ReadTicketSearchIndexScopeAsync(settings, ct, history: true);
        var store = TicketLibrary;
        var state = await store.OpenHistoryAsync(choice.Source, ObjectIdentity.Installation(settings.PortalUrl), scope, ct);
        if (scope != choice.Scope || state.Indexed != 0 || !HistoryLive()) throw new InvalidOperationException("Le périmètre a changé.");
        await store.RememberHistoryPackageAsync(state, choice.Digest, accept.GetBoolean(), ct);
        _packDecision = null;
        SetHistoryStatus(choice.Source, "waiting", accept.GetBoolean() ? "Préparation du cache fourni." : "Démarrage à partir de GLPI.");
        return await HistoryStatusAsync(ct);
    }

    private async Task<bool> RestoreHistoryPackAsync(TicketSearchIndexJob job, HistorySync state, CancellationToken ct)
    {
        if (state.ImportComplete || state.Package.Length == 0 && (state.Indexed != 0 || state.LastScanAt != null)) return true;
        var digest = PackDigest();
        if (digest == null && state.Package.Length == 0) return true;
        if (digest == null || state.Package.Length > 0 && state.Package != digest)
            throw new InvalidDataException("Le pack en cours d’import a changé.");
        HistoryProgress(job, "waiting", "Vérification de l’empreinte du cache privé fourni avec cette version.");
        var file = UpdateService.Combine(_deploymentDirectory, "distribution/history.sqlite");
        await using var opened = OpenSealedCache(file);
        if (await HashHistoryFileAsync(opened, ct) != digest) throw new InvalidDataException("Empreinte de cache incorrecte.");
        var info = TicketLibraryStore.ReadHistoryPackInfo(file);
        if (info.Installation != state.Installation) return true;
        if (state.Package.Length == 0)
        {
            // Different accounts must not silently adopt the issuer's local records. The pack
            // is an offline disclosure to named recipients, never a GLPI session or permission.
            if (state.Scope != info.Scope)
            {
                _packDecision = new(state.Source, state.Scope, digest);
                HistoryProgress(job, "package", $"Cache privé fourni avec le pack · {info.Titles:N0} titres, {info.Bodies:N0} fiches et {info.PassageCount:N0} passages BGE. Confirmez votre autorisation ou choisissez GLPI.",
                    wake: DateTimeOffset.MaxValue);
                return false;
            }
            await job.Store.RememberHistoryPackageAsync(state, digest, true, ct);
        }
        var update = DateTimeOffset.MinValue;
        var turn = new LibraryWriterTurn();
        while (!state.ImportComplete)
        {
            ct.ThrowIfCancellationRequested();
            await TicketSearchIndexStepAsync(job, async step =>
            {
                // A chat can preempt this step and roll back its transaction. Do not
                // advance the in-memory checkpoint until that transaction commits.
                var batch = state with { };
                await job.Store.ImportPrivateHistoryBatchAsync(file, info, batch, step);
                state.Imported = batch.Imported; state.Indexed = batch.Indexed; state.Ordinal = batch.Ordinal;
                state.ImportComplete = batch.ImportComplete; state.LastFull = batch.LastFull;
                state.Total = batch.Total; state.LastScanAt = batch.LastScanAt;
                state.Watermark = batch.Watermark; state.NextAt = batch.NextAt;
                return true;
            });
            if (DateTimeOffset.UtcNow > update || state.ImportComplete)
            {
                update = DateTimeOffset.UtcNow.AddSeconds(3);
                HistoryProgress(job, "index", $"Reprise du pack privé · {state.Imported:N0} / {info.Titles:N0} titres.",
                    await job.Store.RecordHistoryBatchAsync(state, [], [], ct));
            }
            await turn.LeaveAsync(ct);
        }
        WakeRelaisIndex();
        return true;
    }
}
