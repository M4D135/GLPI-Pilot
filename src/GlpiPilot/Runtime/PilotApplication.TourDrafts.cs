using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

/// <summary>A tour being prepared is an hour of work. It survives closing the application, a crash or an update.</summary>
public sealed partial class PilotApplication
{
    private sealed record TourDraftFile(int Version, string? Baseline, DateTimeOffset SavedAt, ScheduledTour Tour);
    private bool _terrainTourDraftRead;
    private DateTimeOffset? _terrainTourRecoveredAt;

    private void KeepTourDraft()
    {
        _terrainTourDraftRead = true;
        if (IsTestMode) return;
        var path = DataPath("tour-drafts.json");
        try
        {
            if (_terrainTourDirty && _terrainTourDraft is { } draft)
                DeploymentConfigurationService.AtomicWrite(path, JsonSerializer.SerializeToUtf8Bytes(new TourDraftFile(1, _terrainTourBaseline, DateTimeOffset.Now, draft), Json));
            else { _terrainTourRecoveredAt = null; File.Delete(path); }
        }
        // The edit itself is done: a full or locked disk must not undo it.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Log("TOURNÉE · le brouillon n’a pas pu être gardé sur ce poste : " + AppPaths.SafeError(error)); }
    }
    private void RestoreTourDraft()
    {
        if (_terrainTourDraftRead || !IsTestMode) return;
        _terrainTourDraftRead = true;
        var path = DataPath("tour-drafts.json");
        if (_terrainTourDraft is not null || !File.Exists(path)) return;
        try
        {
            if (new FileInfo(path).Length > 16 * 1024 * 1024 || JsonSerializer.Deserialize<TourDraftFile>(File.ReadAllBytes(path), Json) is not { Version: 1, Tour: { } tour } kept) return;
            tour.Validate(); _terrainTourDraft = tour; _terrainTourBaseline = kept.Baseline; _terrainTourDirty = true; _terrainTourDraftVersion++; _terrainTourRecoveredAt = kept.SavedAt;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { Log("TOURNÉE · le brouillon gardé n’a pas pu être relu : " + AppPaths.SafeError(error)); }
    }
}
