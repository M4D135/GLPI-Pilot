using System.IO;
using System.Text.Json;
using GlpiPilot.Core;
using Microsoft.Playwright;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private List<PageChoice> _pages = new();
    private List<TableChoice> _tables = new();
    private TableChoice? _selectedTable;
    private TableChoice? _selectedTableToRemember;
    private long _collectionRevision;
    private bool _collectionRequestReserved;
    private string _inspectedPageUrl = "";
    // Reserve a collection before it waits for the execution gate. Repeated
    // clicks must not become additional runs after the first run's cleanup.
    private static bool IsCollectionRequest(string operation) => operation is
        "collect.run" or "collect.manual" or "collect.campaign" or "collect.captureDownload" or "collect.connect"
        or "collect.startup" or "automation.recipe" or "library.capture";
    partial void SettingsContextChanged()
    {
        _collectionRevision++; _pages.Clear(); _tables.Clear(); _selectedTable = null; _selectedTableToRemember = null; _inspectedPageUrl = "";
    }
    private void CheckCollectionRevision(JsonElement args)
    {
        if (!args.TryGetProperty("revision", out var value) || !value.TryGetInt64(out var revision) || revision != _collectionRevision)
            throw new InvalidOperationException("La sélection du navigateur a changé. Actualisez les onglets et inspectez de nouveau le tableau.");
    }
    private void RegisterCollectionOperations()
    {
        Register("collect.connect", async (_, ct) => { await Browser.OpenAsync(Settings.Copy(), ct, background: false).ConfigureAwait(false); return await PagesAsync().ConfigureAwait(false); });
        Register("collect.show", async (_, ct) => { await Browser.ShowBrowserAsync(Browser.ActivePage, ct).ConfigureAwait(false); return new { visible = true }; });
        Register("collect.hide", async (_, ct) => { await Browser.HideBrowserAsync(ct).ConfigureAwait(false); return new { visible = false }; });
        Register("collect.pages", async (_, _) => await PagesAsync().ConfigureAwait(false));
        Register("collect.inspect", async (a, ct) =>
        {
            CheckCollectionRevision(a); if (_pages.Count == 0) throw new InvalidOperationException("Ouvrez d’abord la connexion GLPI.");
            var choice = _pages[Number(a, "page", 0, 0, _pages.Count - 1)];
            if (choice.Page.IsClosed || SnapshotStore.SourceKey(choice.Page.Url) != SnapshotStore.SourceKey(choice.Url)) throw new InvalidOperationException("Cet onglet a changé de recherche. Actualisez la liste des onglets.");
            var tables = await Browser.InspectAsync(choice.Page, ct).ConfigureAwait(false); ct.ThrowIfCancellationRequested();
            _tables = tables; _selectedTable = null; _selectedTableToRemember = null; _inspectedPageUrl = choice.Page.Url; _collectionRevision++;
            return _tables.Select((t, i) => new { index = i, revision = _collectionRevision, t.Label, t.Headers, t.RowCount, t.ColumnCount }).ToArray();
        });
        Register("collect.table", async (a, ct) =>
        {
            CheckCollectionRevision(a); if (_tables.Count == 0) throw new InvalidOperationException("Inspectez les tableaux de l’onglet.");
            var table = _tables[Number(a, "index", 0, 0, _tables.Count - 1)]; var tables = _tables.ToList(); var url = _inspectedPageUrl;
            if (table.Page is null || table.Page.IsClosed || SnapshotStore.SourceKey(table.Page.Url) != SnapshotStore.SourceKey(url)) throw new InvalidOperationException("Le tableau a changé de recherche ; inspectez de nouveau l’onglet.");
            var next = Settings.Copy(); next.RememberTable(table); next.Sources.SingleOrDefault(s => s.Id == next.ActiveSourceId)?.Capture(next); CommitSettings(next);
            _tables = tables; _selectedTable = table; _selectedTableToRemember = AutomaticExtractionService.SnapshotTableSelection(table); _inspectedPageUrl = url; _collectionRevision++;
            if (Flag(a, "highlight", true)) await Browser.HighlightAsync(table, ct).ConfigureAwait(false);
            return new { selected = true, revision = _collectionRevision, table.Label };
        });
        Register("collect.pick", async (a, ct) => { var page = Browser.ActivePage ?? throw new InvalidOperationException("Ouvrez d’abord le navigateur."); var kind = Text(a, "kind", 20); if (kind is not ("ready" or "next" or "table")) throw new InvalidDataException("Repère non pris en charge."); await Browser.ShowBrowserAsync(page, ct).ConfigureAwait(false); var picked = await Browser.PickAsync(page, kind, _selectedTable?.Frame, ct).ConfigureAwait(false); if (!picked.Pick.Cancelled) { if (kind == "ready") { Settings.ReadySelector = picked.Pick.Selector; Settings.SelectorOrigin = picked.Origin; } else if (kind == "next") { Settings.NextSelector = picked.Pick.Selector; Settings.SelectorOrigin = picked.Origin; } else { Settings.TableSelector = picked.Pick.Selector; Settings.TableFrameOrigin = picked.Origin; Settings.TableTargetUrl = Settings.PortalUrl; } CaptureCurrentSource(); SaveSettings(); } return picked.Pick; });
        Register("collect.run", async (args, ct) =>
        {
            var settings = Settings.Copy();
            var ticketSource = TargetUrlPolicy.IsPortalRoot(settings.PortalUrl) || TargetUrlPolicy.IsTicketList(settings.PortalUrl, settings.PortalUrl);
            // An unqualified refresh must never expand a filtered view to the entire installation.
            var fullHistory = Flag(args, "fullHistory") && !Flag(args, "displayedSearch");
            return !IsSimulationInstance && ticketSource && fullHistory
                ? await RefreshTicketHistoryAsync(settings, ct).ConfigureAwait(false)
                : await RunCollectionAsync(settings, true, ct,
                    previousLiveRows: ticketSource && !Flag(args, "explicitExport") ? Result?.Rows.Count : null).ConfigureAwait(false);
        });
        Register("collect.selection", (a, ct) =>
        {
            CheckRevision(a);
            var requested = Read<string[]>(a.GetProperty("ids"));
            if (requested.Length > 100 || requested.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 80)
                || requested.Distinct(StringComparer.Ordinal).Count() != requested.Length)
                throw new InvalidDataException("La sélection de recherches n’est pas valide. Rouvrez la collecte groupée.");
            var ids = requested.ToHashSet(StringComparer.Ordinal);
            if (ids.Any(id => !Settings.Sources.Any(source => source.Id == id)))
                throw new InvalidDataException("Une recherche sélectionnée n’existe plus. Rouvrez la collecte groupée.");
            // Update only this choice against the current settings. Interface
            // preferences may change without changing the data/session revision.
            var next = Settings.Copy();
            foreach (var source in next.Sources) source.IncludedInCampaign = ids.Contains(source.Id);
            CommitSettings(next);
            return Task.FromResult<object?>(new { settings = Settings, revision = Revision });
        });
        Register("collect.manual", async (a, ct) =>
        {
            CheckCollectionRevision(a);
            var table = _selectedTable ?? throw new InvalidOperationException("Inspectez et choisissez un tableau.");
            if (table.Page is null || table.Page.IsClosed || SnapshotStore.SourceKey(table.Page.Url) != SnapshotStore.SourceKey(_inspectedPageUrl))
                throw new InvalidOperationException("Le tableau a changé de recherche ; inspectez de nouveau l’onglet.");
            var settings = Settings.Copy();
            // Native reloads update the live table while its original selection
            // remains the recipe for a later navigation or a second manual run.
            var tableToRemember = _selectedTableToRemember ??= AutomaticExtractionService.SnapshotTableSelection(table);
            Task<ColumnRestorationResult>? cleanup = null;
            Task<ColumnRestorationResult> RestoreOnce() => cleanup ??= Browser.CompleteTemporaryColumnCollectionAsync(settings, Progress());
            try
            {
                var preparation = await Browser.PrepareColumnsAsync(table, settings, Progress(), ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                table = preparation.Table; settings.RememberTable(table);
                // Keep the same logical selection during a retry. Updating its
                // native table reference does not invalidate the UI revision; the
                // persisted recipe and revision advance only after extraction.
                _selectedTable = table; _inspectedPageUrl = table.Page!.Url;
                var data = await Browser.ExtractAsync(table, Flag(a, "followingPages", true), settings, Progress(), ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                ColumnPreparationPolicy.ApplyReceipt(data, preparation.Receipt);
                ColumnRestorationReceipt.Apply(data, await RestoreOnce().ConfigureAwait(false));
                settings.RememberTable(tableToRemember);
                ct.ThrowIfCancellationRequested();
                foreach (var diagnostic in CityDetectionService.DescribeSourceAvailability(data, settings.Cities, settings.Dashboard, ct))
                    Log("VILLES SOURCES · " + diagnostic);
                var locations = CityDetectionService.Enrich(data, settings.Cities, settings.Dashboard, ct, CityOverrideStore.Load(DataPath("city-overrides.json")).Overrides);
                await RememberSourceAsync(locations.Data, settings, locations, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                Settings.RememberTable(tableToRemember); CaptureCurrentSource(); SaveSettings();
                _selectedTable = table; _selectedTableToRemember = tableToRemember; _inspectedPageUrl = table.Page!.Url; _collectionRevision++;
                SetResult(locations.Data, locations, context: settings);
                await ArchiveActiveAsync(ct).ConfigureAwait(false); return SessionState();
            }
            finally
            {
                try { await RestoreOnce().ConfigureAwait(false); }
                finally { settings.RememberTable(tableToRemember); }
            }
        });
        Register("collect.campaign", async (a, ct) => { if (a.TryGetProperty("revision", out _)) CheckRevision(a); return await RunCampaignAsync(ct).ConfigureAwait(false); });
        Register("collect.captureDownload", async (_, ct) =>
        {
            var page = Browser.ActivePage ?? throw new InvalidOperationException("Ouvrez le navigateur GLPI.");
            var settings = Settings.Copy();
            await Browser.ShowBrowserAsync(page, ct).ConfigureAwait(false);
            var observedSource = AppPaths.SafeUrl(page.Url);
            var path = await Browser.CaptureDownloadAsync(page, settings.ExportFolder, ct).ConfigureAwait(false);
            // The native controller may replace the list URL during download.
            // Manual capture still carries no automatic search/scope certification.
            var data = NativeCsvImportService.Read(path, observedSource, settings.ExpectedTotal, settings.MaxRows, false, ct, diagnostics: Log);
            var locations = CityDetectionService.Enrich(data, settings.Cities, settings.Dashboard, ct, CityOverrideStore.Load(DataPath("city-overrides.json")).Overrides);
            await RememberSourceAsync(locations.Data, settings, locations, ct).ConfigureAwait(false);
            SetResult(locations.Data, locations, context: settings);
            return new { path, session = SessionState() };
        });
    }
    private IProgress<ExtractionProgress> Progress() => new InlineProgress<ExtractionProgress>(p => Publish("operation.progress", new { p.Pages, p.Rows, p.Expected, p.Message }));
    private async Task<object> PagesAsync()
    {
        _pages = await Browser.GetPagesAsync().ConfigureAwait(false);
        _tables.Clear(); _selectedTable = null; _selectedTableToRemember = null; _inspectedPageUrl = ""; _collectionRevision++;
        return new { pages = _pages.Select((p, i) => new { index = i, revision = _collectionRevision, p.Title, url = AppPaths.SafeUrl(p.Url) }).ToArray(), status = await Browser.SessionAsync(Browser.ActivePage, Settings).ConfigureAwait(false) };
    }
    private async Task<object?> RunCollectionAsync(AppSettings settings, bool archive, CancellationToken ct, int? previousLiveRows = null)
    {
        if (IsSimulationInstance) return await SimulationCollectAsync(archive, ct).ConfigureAwait(false);
        var entry = _journal.Start("Collecte GLPI", settings.PortalUrl); var service = new AutomaticExtractionService(Browser) { PreviousLiveRows = previousLiveRows };
        service.Log += Log; service.PhaseChanged += phase => Publish("operation.phase", new { phase = phase.ToString() });
        try
        {
            var run = await service.RunAsync(settings, Progress(), ct, CityOverrideStore.Load(DataPath("city-overrides.json")).Overrides).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested(); Settings.RememberTable(run.TableToRemember ?? run.Table); CaptureCurrentSource(); SaveSettings();
            await RememberSourceAsync(run.Data, settings, run.Cities, ct).ConfigureAwait(false);
            SetResult(run.Data, run.Cities, context: settings); _selectedTable = run.Table;
            _selectedTableToRemember = run.TableToRemember ?? AutomaticExtractionService.SnapshotTableSelection(run.Table);
            _inspectedPageUrl = run.Table.Page?.Url ?? ""; _collectionRevision++;
            var received = run.Data.Complete || run.Data.Quality is { ReceptionComplete: true, ScopeStable: true, SampleIdentityVerified: not false };
            _health.Record(settings.ActiveSourceId, settings.Sources.FirstOrDefault(s => s.Id == settings.ActiveSourceId)?.Name ?? "Source courante", received, run.Data.Status, DateTimeOffset.Now);
            if (archive) await ArchiveActiveAsync(ct).ConfigureAwait(false);
            if (archive) EvaluateAlerts(ct);
            _journal.Finish(entry, received ? "Terminé" : "À vérifier", "COLLECTED", run.Data.Status);
            return new { session = SessionState(), path = run.PrimaryPath, nativePath = run.NativePath, excelPath = run.ExcelPath };
        }
        catch (Exception error)
        {
            _journal.Finish(entry, error is OperationCanceledException ? "Annulé" : "Échec", OperationJournal.ErrorCode(error), AppPaths.SafeError(error));
            if (error is not OperationCanceledException) _health.Record(settings.ActiveSourceId, settings.Sources.FirstOrDefault(s => s.Id == settings.ActiveSourceId)?.Name ?? "Source courante", false, AppPaths.SafeError(error), DateTimeOffset.Now);
            throw;
        }
    }
    private Task ArchiveActiveAsync(CancellationToken ct)
    {
        if (IsSimulationInstance) return SimulationArchiveAsync(ct);
        if (Result is null || !Settings.History.Enabled || Result.Provenance.SourceKind == "demo" || IsHistorical || IsTestMode) return Task.CompletedTask;
        try
        {
            var populations = new AnalyticsPopulationStore().LoadOrEmpty(out var warning); if (warning.Length > 0) Log(warning);
            var saved = Snapshots.Save(Result, EffectiveSettings, ct, Locations, populations); Publish("history.changed", new { saved.Id, saved.Rows });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { Log("Archivage impossible ; le relevé reste disponible : " + AppPaths.SafeError(error)); }
        return Task.CompletedTask;
    }
    private async Task<object?> RunCampaignAsync(CancellationToken ct)
    {
        var profiles = Settings.Sources.Where(s => s.IncludedInCampaign).Select(s => s.Copy()).ToArray();
        if (profiles.Length == 0) throw new InvalidDataException("Aucune recherche n’est sélectionnée pour la collecte groupée. Ouvrez Recherches mémorisées pour en mémoriser une, puis choisissez les recherches à collecter.");
        var began = DateTimeOffset.Now; var rows = profiles.Select(p => new CampaignSourceResult { Id = p.Id, Name = p.Name }).ToList(); string path;
        try
        {
            for (var i = 0; i < profiles.Length; i++)
            {
                ct.ThrowIfCancellationRequested(); var row = rows[i]; row.StartedAt = DateTimeOffset.Now; row.State = "En cours";
                var next = Settings.Copy(); profiles[i].ApplyTo(next); CommitSettings(next); Publish("campaign.progress", rows);
                try { var result = await RunCollectionAsync(Settings.Copy(), true, ct).ConfigureAwait(false); row.State = Result!.Complete ? "Terminé" : "À vérifier"; row.Rows = Result.Rows.Count; row.Detail = Result.Status; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { row.State = "Annulé"; throw; }
                catch (Exception error) { row.State = "Échec"; row.Detail = AppPaths.SafeError(error); }
                finally { row.FinishedAt = DateTimeOffset.Now; Publish("campaign.progress", rows); }
            }
        }
        finally { path = CampaignReport.Save(Settings.ExportFolder, rows, began); Log("Bilan de collecte groupée enregistré : " + Path.GetFileName(path)); }
        return new { sources = rows, path };
    }
    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}
