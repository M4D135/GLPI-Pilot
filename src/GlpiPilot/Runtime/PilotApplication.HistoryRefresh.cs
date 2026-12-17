using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private async Task<object?> RefreshTicketHistoryAsync(AppSettings settings, CancellationToken ct)
    {
        var entry = _journal.Start("Actualisation de l’historique GLPI", settings.PortalUrl);
        try
        {
            var requested = TargetUrlPolicy.PersistedTarget(settings.PortalUrl);
            var page = await Browser.OpenTargetAsync(settings, ct).ConfigureAwait(false);
            if (!TargetUrlPolicy.IsTicketList(page.Url, requested))
                throw new InvalidOperationException("Ouvrez la liste des tickets de l’installation GLPI pour actualiser l’historique.");
            var list = settings.Copy();
            list.PortalUrl = TargetUrlPolicy.PersistedTarget(page.Url);
            // The displayed-search export keeps its configured caps. The history
            // command has its own inventory capacity, including on existing profiles.
            TicketLibraryAcquisition.SetFullInventoryCapacity(list);
            list.ExpectedTotal = null;
            var index = await Browser.ReadTicketLibraryIndexAsync(list, Progress(), ct, LibrarySettings.SourceDateOrder).ConfigureAwait(false);
            index.RequireFullInventory();
            foreach (var seed in index.Tickets) NormalizeLibraryDate(seed, LibrarySettings);
            var data = ProjectLibrarySeeds(index.Tickets, ct);
            data.Title = "Historique GLPI";
            data.Scope = index.ScopeDescription;
            data.SourceUrl = index.SourceUrl;
            data.ExtractedAt = index.ObservedAt;
            data.Pages = index.PagesRead;
            data.ExpectedTotal = index.ExpectedTotal;
            data.Complete = true;
            data.Quality = new() { SourceRows = data.Rows.Count, ExpectedRows = index.ExpectedTotal,
                AllPagesRequested = true, RowCountVerified = true, FinalTotalVerified = true, ScopeStable = true };
            data.Status = $"Historique GLPI · {data.Rows.Count:N0} tickets tous statuts hors corbeille";
            data.Warnings.AddRange(index.Limitations);
            data.Provenance = new() { Method = "ticket-history-index", SourceKind = "browser", RequestedUrl = requested,
                SearchVerified = true, InitialScopeVerified = true, ScopeVerified = true, ScopeFingerprint = index.ScopeFingerprint,
                StartedAt = index.ObservedAt, FinishedAt = DateTimeOffset.UtcNow };
            LibraryProgress($"Mise en cache de {data.Rows.Count:N0} références tous statuts…");
            await TicketLibrary.ObserveInventoryAsync(index.Tickets, ct).ConfigureAwait(false);
            SetInventoryColumnMappings(settings.Dashboard);
            var locations = CityDetectionService.Enrich(data, settings.Cities, settings.Dashboard, ct, CityOverrideStore.Load(DataPath("city-overrides.json")).Overrides);
            await RememberSourceAsync(locations.Data, settings, locations, ct, requireCache: true).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            SetResult(locations.Data, locations, context: settings);
            RememberTicketTotal(LibraryCaptureContext(settings, LibrarySettings), index);
            SettingsContextChanged();
            await ArchiveActiveAsync(ct).ConfigureAwait(false);
            EvaluateAlerts(ct);
            _health.Record(settings.ActiveSourceId, "Historique GLPI", true, data.Status, DateTimeOffset.Now);
            _journal.Finish(entry, "Terminé", "COLLECTED", data.Status);
            return new { session = SessionState(), rows = data.Rows.Count };
        }
        catch (Exception error)
        {
            _journal.Finish(entry, error is OperationCanceledException ? "Annulé" : "Échec", OperationJournal.ErrorCode(error), AppPaths.SafeError(error));
            throw;
        }
    }
}
