using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

/// <summary>The browser receives review data, never transaction paths, health nonces or arbitrary updater commands.</summary>
public sealed partial class PilotApplication
{
    private string? _terrainUpdateArchive;
    private PreparedUpdate? _terrainPreparedUpdate;
    private string _terrainPreparedPolicy = "";
    private static string TerrainUpdatesRoot => Path.Combine(AppPaths.DataRoot, "Updates");
    private static string TerrainInstallRoot => Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);

    private void RegisterTerrainUpdateOperations()
    {
        RegisterSharedUpdateOperations();
        TerrainRegister("update.state", (a, ct) => TerrainUpdateState());
        TerrainRegister("update.policy", (a, ct) =>
        {
            var policy = TerrainRead<UpdatePolicy>(a, "policy", 2000); policy.Validate(); ct.ThrowIfCancellationRequested();
            policy.Save(DataPath("update-policy.json")); _terrainPreparedUpdate = null; _terrainPreparedPolicy = "";
            return TerrainUpdateState();
        });
        Register("update.selectArchive", TerrainSelectUpdateAsync);
        Register("update.prepareLocal", TerrainPrepareLocalUpdateAsync);
        Register("update.prepareRollback", TerrainPrepareRollbackAsync);
        Register("update.install", TerrainInstallUpdateAsync);
    }
    private object TerrainUpdateState()
    {
        var policy = UpdatePolicy.Load(DataPath("update-policy.json"));
        return new { version = AppPaths.ApplicationVersion, installRoot = TerrainInstallRoot, installedEdition = UpdateService.InstalledEdition(TerrainInstallRoot), policy, sharedFolder = SharedUpdateFolder(), administration = AdministrationCapabilities.Enabled, windows = OperatingSystem.IsWindows(),
            archive = _terrainUpdateArchive is null ? null : new { name = Path.GetFileName(_terrainUpdateArchive) },
            prepared = _terrainPreparedUpdate is null ? null : TerrainPreparedReview(_terrainPreparedUpdate),
            outcome = UpdateService.ReadLastOutcome(TerrainUpdatesRoot), automatic = false };
    }
    private static object TerrainPreparedReview(PreparedUpdate value) => new
    {
        token = value.Id, version = value.Package.Version, edition = value.Package.Edition, commit = value.Package.SourceCommit,
        archiveSha256 = value.ArchiveSha256, files = value.Files.Count, reused = value.Reused.Count, value.IsRollback, value.OriginProven,
        signature = new { value.Signature.Status, value.Signature.Publisher, value.Signature.CertificateSha256, value.Signature.Description },
        backup = value.BackupRoot,
        impact = UpdateService.InspectImpact(value),
        preservedModels = RelaisModelCatalog.ChatIds.Append(RelaisModelCatalog.MeaningId).Append(RelaisModelCatalog.RankingId)
            .Select(RelaisModelCatalog.Get).Where(model => RelaisModelCatalog.WeightsPath(RelaisModelCatalog.PackDirectory, model) is { } path
                && !UpdateService.Within(path, Path.Combine(value.InstallRoot, "wad"))).Select(model => model.Name).ToArray()
    };
    private async Task<object?> TerrainSelectUpdateAsync(JsonElement args, CancellationToken ct)
    {
        var path = await Host.OpenFileAsync("Choisir le correctif ou le pack à installer", "Correctif ou pack (*.zip)|*.zip;*.zip.001;*.zip.002;*.zip.003"); if (path is null) return new { cancelled = true };
        ct.ThrowIfCancellationRequested(); UpdateService.EnsureUpdateArchive(path); var info = new FileInfo(path);
        _terrainUpdateArchive = path; _terrainPreparedUpdate = null; return new { name = info.Name, bytes = info.Length };
    }
    private async Task<object?> TerrainPrepareLocalUpdateAsync(JsonElement args, CancellationToken ct)
    {
        var path = _terrainUpdateArchive ?? throw new InvalidOperationException("Choisissez l’archive depuis le sélecteur de fichiers.");
        var hash = Text(args, "sha256", 64).Trim(); var commit = Text(args, "commit", 40).Trim();
        var policy = UpdatePolicy.Load(DataPath("update-policy.json")); _terrainPreparedUpdate = null;
        Publish("update.progress", new { message = "Vérification du ZIP et du programme installé. Cela peut prendre quelques minutes…" });
        var prepared = await UpdateService.PrepareAsync(path, hash, commit, TerrainInstallRoot, TerrainUpdatesRoot, AppPaths.ApplicationVersion, policy, ct: ct);
        prepared.OriginProven = true; // The person typed the hash, read in the publication.
        ct.ThrowIfCancellationRequested(); _terrainPreparedUpdate = prepared; _terrainPreparedPolicy = TerrainDigest(policy);
        return TerrainPreparedReview(prepared);
    }
    private async Task<object?> TerrainPrepareRollbackAsync(JsonElement args, CancellationToken ct)
    {
        if (!Flag(args, "confirmed")) throw new InvalidDataException("Confirmez la préparation de la version antérieure conservée.");
        _terrainPreparedUpdate = null; Publish("update.progress", new { message = "Vérification de la sauvegarde des binaires de cette installation…" });
        // Reading and copying a whole public pack takes minutes: the window stays usable meanwhile.
        var prepared = await Task.Run(() => UpdateService.PrepareRollback(UpdateService.FindRollback(TerrainUpdatesRoot, TerrainInstallRoot)
            ?? throw new InvalidOperationException("Aucune version antérieure vérifiée n’est conservée pour cette installation."), TerrainUpdatesRoot, ct), ct);
        ct.ThrowIfCancellationRequested(); prepared.OriginProven = true;
        _terrainPreparedUpdate = prepared; _terrainPreparedPolicy = TerrainDigest(UpdatePolicy.Load(DataPath("update-policy.json")));
        return TerrainPreparedReview(prepared);
    }
    private async Task<object?> TerrainInstallUpdateAsync(JsonElement args, CancellationToken ct)
    {
        var prepared = _terrainPreparedUpdate ?? throw new InvalidOperationException("Vérifiez un pack avant de lancer son installation.");
        if (!Flag(args, "confirmed") || Text(args, "token", 40) != prepared.Id || Text(args, "version", 32) != prepared.Package.Version)
            throw new InvalidDataException("Confirmez la fermeture et l’installation de la version vérifiée affichée.");
        if (!prepared.OriginProven && !Flag(args, "unprovenOrigin"))
            throw new InvalidOperationException("L’origine de ce pack n’est pas prouvée : son empreinte vient du même dossier que lui. Confirmez que vous l’avez comparée à la publication officielle.");
        if (_terrainPreparedPolicy != TerrainDigest(UpdatePolicy.Load(DataPath("update-policy.json"))))
            throw new InvalidOperationException("La politique de confiance a changé. Vérifiez de nouveau le pack avant installation.");
        if (_terrainTourDirty || _terrainCityDraft is not null && TerrainDigest(_terrainCityDraft) != _terrainCityBaseline)
            throw new InvalidOperationException("Enregistrer ou abandonner les brouillons de référentiel et de tournée avant de fermer l’application pour sa mise à jour.");
        var impact = await Task.Run(() => UpdateService.InspectImpact(prepared), ct);
        if (impact.Insufficient) throw new InvalidOperationException("Espace insuffisant pour le remplacement et sa sauvegarde. Libérez de la place puis vérifiez de nouveau le pack.");
        ct.ThrowIfCancellationRequested(); SaveSettings();
        Publish("update.progress", new { message = "Dernier contrôle des fichiers, puis fermeture de GLPI Pilot…" });
        // The updater replaces this executable and the pack, both held by the resident engine of the local model and by the component.
        await StopRelaisHarnessAsync(ct);
        await RelaisLocalModel.UnloadAsync(ct);
        UpdateService.LaunchUpdater(prepared); _terrainPreparedUpdate = null;
        Log("MISE À JOUR · pack " + prepared.Package.Version + " vérifié ; fermeture pour installation avec sauvegarde.");
        await Host.CloseAsync(); return new { closing = true, version = prepared.Package.Version };
    }
}
