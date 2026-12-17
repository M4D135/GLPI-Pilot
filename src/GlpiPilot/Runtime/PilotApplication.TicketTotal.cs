using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private sealed record TicketTotalView(int? Total, DateTimeOffset? ObservedAt, int? Indexed, bool Complete, bool CanRefresh, string Message);
    private sealed record TicketTotalObservation(string Context, string Scope, [property: JsonRequired] int Total,
        DateTimeOffset ObservedAt, string SourceScope);
    private readonly object _ticketTotalGate = new();
    private string TicketTotalSourceScope => Result?.Provenance is { ScopeVerified: true } proof ? proof.ScopeFingerprint : "";

    // Neither the URL nor the account name is written to the receipt.
    private string TicketTotalKey(TicketLibraryCaptureContext context) =>
        TicketActionService.Hash(context.Installation + "\n" + context.Fingerprint + "\n" + CurrentAudience);
    private static string TicketTotalPath(string key) => DataPath("ticket-total-" + key + ".json");

    private static TicketTotalObservation? ReadTicketTotal(string key)
    {
        try
        {
            var file = new FileInfo(TicketTotalPath(key));
            if (!file.Exists || file.Length is <= 0 or > 4096) return null;
            var saved = JsonSerializer.Deserialize<TicketTotalObservation>(File.ReadAllBytes(file.FullName));
            return saved is { Total: >= 0, Scope.Length: > 0 } && saved.Context == key &&
                saved.ObservedAt != default && saved.ObservedAt <= DateTimeOffset.UtcNow ? saved : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private TicketTotalObservation? RememberTicketTotal(TicketLibraryCaptureContext context, TicketLibraryIndex index)
    {
        if (IsTestMode || SessionLocked || ConversationOnly || !index.AllStatuses || index.IsTargeted ||
            index.ExpectedTotal is not int total || total < 0 || index.ScopeFingerprint.Length == 0 ||
            ObjectIdentity.Installation(index.SourceUrl) != context.Installation) return null;
        var scope = index.SearchIndexScope.Length > 0 ? index.SearchIndexScope : "inventory:" + index.ScopeFingerprint;
        var observation = new TicketTotalObservation(TicketTotalKey(context), scope, total, index.ObservedAt, TicketTotalSourceScope);
        SaveTicketTotal(observation);
        return observation;
    }

    private void RememberTicketTotal(TicketSearchIndexState state)
    {
        if (IsTestMode || SessionLocked || ConversationOnly || IsHistorical || IsFileSource ||
            state.Filter != new TicketSearchIndexFilter() || state.Expected is not int total ||
            state.TotalObservedAt is not DateTimeOffset at || state.Scope.Length == 0) return;
        var context = LibraryCaptureContext(Settings, LibrarySettings);
        if (context.Installation == state.Installation && state.SourceKey == context.Fingerprint)
            SaveTicketTotal(new(TicketTotalKey(context), state.Scope, total, at, TicketTotalSourceScope));
    }

    private void SaveTicketTotal(TicketTotalObservation observation)
    {
        try
        {
            lock (_ticketTotalGate)
            {
                if (ReadTicketTotal(observation.Context)?.ObservedAt >= observation.ObservedAt) return;
                UpdateService.WriteJson(TicketTotalPath(observation.Context), observation);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { AppPaths.AppendLog("Le dernier total GLPI n’a pas pu être conservé sur ce poste."); }
    }

    private async Task<object?> TicketTotalAsync(JsonElement args, CancellationToken ct)
    {
        static TicketTotalView Unavailable(string message) => new(null, null, null, false, false, message);
        if (SessionLocked || IsTestMode || ConversationOnly || IsFileSource || IsHistorical && !IsCachedSource ||
            Result is { } data && IsLocalResult(data) || string.IsNullOrWhiteSpace(Settings.PortalUrl))
            return Unavailable("Le total nécessite une source GLPI et une session déverrouillée.");

        var settings = Settings.Copy();
        var context = LibraryCaptureContext(settings, LibrarySettings);
        var key = TicketTotalKey(context);
        var cached = IsCachedSource;
        if (!cached && Result is not null && SourceMappingPolicy.Resolve(Result, settings, false) != SourceMappingTarget.CurrentConfiguration)
            return Unavailable("Le contexte de la liste GLPI n’est pas confirmé.");
        if (cached)
        {
            // The offline receipt omits the query string. Its opaque source key still
            // identifies the original search and the scope in which it was observed.
            if (CachedCollectionInstallation() != context.Installation ||
                Result?.Provenance is not { SearchVerified: true, ScopeVerified: true } proof ||
                HistoricalDocument?.Metadata.SourceKey != SnapshotStore.SourceKey(new ExtractionResult
                {
                    Provenance = new() { SearchVerified = true, RequestedUrl = settings.PortalUrl, ScopeFingerprint = proof.ScopeFingerprint }
                }))
                return Unavailable("Ce relevé conservé ne correspond pas à la source GLPI sélectionnée.");
        }

        var canRefresh = !cached && ReadCollectionActivity().State is not ("running" or "pausing" or "stopping");
        var refresh = canRefresh && Flag(args, "refresh");
        var value = ReadTicketTotal(key);
        var scope = TicketTotalSourceScope;
        if (value is { SourceScope.Length: > 0 } && scope.Length > 0 && value.SourceScope != scope) value = null;
        // Only a verified full-history inventory can supply a pre-existing snapshot total.
        // The dashboard's row count and its active-search ExpectedTotal are never used.
        if (Result is { Complete: true, Provenance: { Method: "ticket-history-index", ScopeVerified: true, SearchVerified: true },
            Quality.FinalTotalVerified: true, ExpectedTotal: int history } full && history >= 0 &&
            full.Provenance.ScopeFingerprint.Length > 0 && TargetUrlPolicy.IsTicketList(full.SourceUrl, settings.PortalUrl) &&
            (value is null || value.ObservedAt < full.ExtractedAt))
            value = new(key, "inventory:" + full.Provenance.ScopeFingerprint, history, full.ExtractedAt, scope);

        TicketSearchIndexState? state = null;
        try
        {
            if (File.Exists(LibrarySettings.DatabasePath))
                state = await TicketLibrary.ReadTicketTotalIndexAsync(context.Fingerprint, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or Microsoft.Data.Sqlite.SqliteException)
        { ct.ThrowIfCancellationRequested(); }
        if (state is not { Pages: > 0, Scope.Length: > 0, Expected: >= 0 } || state.SourceKey != context.Fingerprint ||
            state.Installation != context.Installation || state.Indexed < 0 || state.Indexed > state.Expected) state = null;

        var indexed = state?.Filter == new TicketSearchIndexFilter() ? state : null;
        var observed = state?.TotalObservedAt ?? state?.StartedAt;
        if (state is not null && observed is DateTimeOffset at && (value is null || value.ObservedAt < at))
        {
            if (value?.Scope != state.Scope) value = null;
            if (indexed?.Expected is int expected)
            {
                value = new(key, indexed.Scope, expected, at, scope);
            }
        }

        var warning = "";
        if (refresh)
        {
            using var paused = await PauseTicketSearchIndexAsync(ct).ConfigureAwait(false);
            RequireTicketSearchIndex();
            settings.PortalUrl = context.Installation + "/front/ticket.php";
            TicketLibraryAcquisition.SetFullInventoryCapacity(settings);
            var count = await Browser.CountGlobalLibraryTicketsAsync(settings, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            RequireTicketSearchIndex();
            if (TicketTotalKey(LibraryCaptureContext(Settings, LibrarySettings)) != key)
                throw new InvalidOperationException("La source GLPI a changé pendant le comptage.");
            value = RememberTicketTotal(context, count) ?? throw new InvalidOperationException("GLPI n’a pas confirmé le total de ce périmètre.");
            warning = string.Join(" ", count.Limitations);
        }
        ct.ThrowIfCancellationRequested();
        if (SessionLocked || IsCachedSource != cached || TicketTotalKey(LibraryCaptureContext(Settings, LibrarySettings)) != key)
            return Unavailable("Le contexte de consultation a changé.");
        if (value?.Scope != indexed?.Scope || indexed?.Indexed > value?.Total) indexed = null;
        var message = value is null
            ? canRefresh ? "Vérifiez le total tous statuts dans GLPI." : "Aucun total tous statuts vérifié pour ce périmètre."
            : refresh ? "Tous statuts hors corbeille dans les entités actives." : "Dernier total vérifié dans GLPI, tous statuts hors corbeille.";
        return new TicketTotalView(value?.Total, value?.ObservedAt, indexed?.Indexed,
            indexed is { Complete: true } && indexed.Expected == value?.Total, canRefresh,
            warning.Length == 0 ? message : message + " " + warning);
    }
}
