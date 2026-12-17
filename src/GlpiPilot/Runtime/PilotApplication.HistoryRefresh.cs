using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // The full-history dashboard command remains usable even on older GLPI
    // themes without a verifiable account menu. Never seed the chat from the
    // weaker dashboard-only entity fingerprint.
    private async Task<string> ManualHistoryScopeAsync(AppSettings list, string source, CancellationToken ct)
    {
        try
        {
            if (!HistoryLive() || TicketSearchIndexSourceKey() != source
                || !await TicketLibrary.HistoryEnabledAsync(source, ct).ConfigureAwait(false)) return "";
            return await Browser.ReadTicketSearchIndexScopeAsync(list, ct, history: true).ConfigureAwait(false);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is not OutOfMemoryException)
        {
            Log("HISTORIQUE · Identité de l’index non vérifiable. La collecte du tableau reste disponible.");
            return "";
        }
    }

    private static IReadOnlyList<TicketLibrarySeed>? ManualHistoryRows(TicketLibraryIndex index, string installation, CancellationToken ct)
    {
        if (index.SourceUrl != installation + "/front/ticket.php" || index.PagesRead == 0
            || index.Limitations.Count != 0 || !index.Complete || index.IsTargeted || !index.AllStatuses
            || index.Tickets.Count != index.ExpectedTotal) return null;
        var rows = new List<TicketLibrarySeed>(index.Tickets.Count);
        ulong previous = 0;
        foreach (var seed in index.Tickets)
        {
            ct.ThrowIfCancellationRequested();
            // The native reader already checks the ID in the URL. Match the
            // automatic index's canonical URL regardless of the visible tab.
            TicketLibraryRules.ValidateSeed(seed);
            var ticket = seed.Ticket;
            if (ObjectIdentity.Installation(ticket.Url) != installation || ticket.Id[0] == '0'
                || !ulong.TryParse(ticket.Id, out var current) || current <= previous) return null;
            previous = current;
            var canonical = installation + "/front/ticket.form.php?id=" + ticket.Id;
            if (ticket.Url == canonical) rows.Add(seed);
            else
            {
                var copy = TicketLibraryRules.Copy(seed);
                copy.Ticket = new(ticket.Id, canonical);
                rows.Add(copy);
            }
        }
        return rows;
    }

    private async Task<object?> RefreshTicketHistoryAsync(AppSettings settings, CancellationToken ct)
    {
        var entry = _journal.Start("Actualisation de l’historique GLPI", settings.PortalUrl);
        try
        {
            using var paused = await PauseTicketSearchIndexAsync(ct).ConfigureAwait(false);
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
            var store = TicketLibrary;
            var context = LibraryCaptureContext(settings, LibrarySettings);
            var before = await ManualHistoryScopeAsync(list, context.Fingerprint, ct).ConfigureAwait(false);
            var started = DateTimeOffset.UtcNow;
            var index = await Browser.ReadTicketLibraryIndexAsync(list, Progress(), ct, LibrarySettings.SourceDateOrder,
                historyProof: before.Length == 64).ConfigureAwait(false);
            index.RequireFullInventory();
            var reuse = before.Length == 64 && before == index.SearchIndexScope
                && before == await ManualHistoryScopeAsync(list, context.Fingerprint, ct).ConfigureAwait(false);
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
            if (reuse && HistoryLive() && ReferenceEquals(store, TicketLibrary) && TicketSearchIndexSourceKey() == context.Fingerprint)
            {
                try
                {
                    if (ManualHistoryRows(index, context.Installation, ct) is { } rows)
                    {
                        LibraryProgress($"Indexation pour l’Assistant de {rows.Count:N0} références déjà reçues…");
                        await SeedHistoryFromManualAsync(settings, before, rows, started, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception error) when (!ct.IsCancellationRequested && error is not OutOfMemoryException)
                {
                    Log("HISTORIQUE · Tableau conservé. La synchronisation de l’Assistant reprendra au prochain passage.");
                }
            }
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
