using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // Called inside the same paced, cancellable worker as title indexing. Preserve
    // individual browser reads across interruptions without publishing a partial
    // ticket as a solution. Only the final GLPI check makes staged content visible.
    private async Task<HashSet<string>> SyncHistoryDetailsAsync(TicketLibraryStore store, AppSettings settings,
        IReadOnlyList<TicketLibrarySeed> seeds, HistorySync state, CancellationToken ct)
    {
        var scope = state.Scope;
        if (seeds.Count > 25) throw new ArgumentOutOfRangeException(nameof(seeds));
        var accepted = new HashSet<string>(StringComparer.Ordinal);
        if (seeds.Count == 0) return accepted;
        var installation = ObjectIdentity.Installation(settings.PortalUrl);
        if (scope.Length != 64 || seeds.Any(row => ObjectIdentity.Installation(row.Ticket.Url) != installation))
            throw new TicketSyncScopeException("Le lot de fiches ne correspond pas à l’installation GLPI de l’index.");
        var preferences = LibrarySettings.Copy();
        var reader = settings.Copy();
        // The configured source may be the portal root or a filtered view.
        // The final ID-only query must use the native ticket list itself.
        reader.PortalUrl = installation + "/front/ticket.php";
        reader.ExpectedTotal = null;
        TicketLibraryAcquisition.SetFullInventoryCapacity(reader);
        var staged = new Dictionary<string, (TicketLibrarySeed Seed, string Stamp, long Revision, string Proof,
            string Form, TicketLibraryStore.HistoryTarget? Reuse)>(StringComparer.Ordinal);
        var failures = 0;
        var errorLimit = new LibraryCollectionOptions().ConsecutiveErrorLimit;
        TicketReference? lastRead = null;
        await using var pages = new BrowserService.HistoryDetailBatch(Browser, scope);

        async Task<(TicketLibraryDocument? Document, bool Verified, string Form)> Fetch(TicketLibrarySeed seed,
            bool allTabs, bool checkForm, string previousForm = "")
        {
            var (read, verified, form) = await LibraryCollectionPacer.ReadDetailAsync(() =>
                Browser.ReadHistoryDetailAsync(seed.Ticket, reader, pages, allTabs, checkForm, previousForm, ct));
            lastRead = seed.Ticket;
            return (read == null ? null : TicketLibraryRules.FromDetail(seed, read.Detail, read.Coverage, read.ReaderSignature), verified, form);
        }

        foreach (var row in seeds)
        {
            ct.ThrowIfCancellationRequested();
            var seed = TicketLibraryRules.Copy(row);
            NormalizeLibraryDate(seed, preferences);
            seed.StatusCode ??= LibraryCollectionScopePlanner.ParseStatusCode(seed.Status);
            var key = TicketLibraryRules.Key(seed.Ticket);
            var stamp = TicketLibraryStore.HistoryStamp(row);
            long revision = 0;
            try
            {
                var target = await store.HistoryTargetAsync(state, seed, key, stamp, ct);
                if (!target.Pending) continue;
                revision = target.Revision;
                var document = target.Stage;
                var checkForm = !BrowserService.ReadLibraryModification(seed.LastModifiedRaw, true, preferences.SourceDateOrder).Reliable;
                var verified = false;
                var form = "";
                if (document is not { ConfirmationPending: true, DetailComplete: true } || document.Key != key
                    || !TicketLibraryRules.SameSeed(document.Seed, seed))
                {
                    // A proven date can wait for the targeted version check. In
                    // its absence the browser must also match a fresh timeline.
                    if (target.Confirmation.Length == 0 || target.Form.Length != 0)
                        (document, verified, form) = await Fetch(seed, target.AllTabs, checkForm, target.Form);
                    if (document == null)
                    {
                        if (target.Confirmation.Length > 0 && target.Form == form)
                        {
                            staged.Add(key, (seed, stamp, revision, target.Confirmation, form, target));
                            failures = 0;
                        }
                        continue;
                    }
                    // A partial body cannot pass the final check. Leave the key
                    // queued for retry without writing or re-querying it now.
                    if (!document.DetailComplete) continue;
                    await store.StageHistoryDetailAsync(scope, document, revision, ct);
                }
                // A GLPI date without a configured time zone is still an opaque
                // version token, never a workstation timestamp. Without even a
                // native date, confirm through two independent content reads.
                if (document.DetailComplete && checkForm && !verified)
                {
                    var (second, _, _) = await Fetch(seed, document.ReaderSignature == TicketLibraryAcquisition.AllTabsReader, false);
                    if (second is not { DetailComplete: true } || second.ContentHash != document.ContentHash)
                    {
                        await store.FinishHistoryDetailAsync(state, key, stamp, revision, document.ConfirmationId, null, ct);
                        continue;
                    }
                }
                staged.Add(key, (seed, stamp, revision, document.ConfirmationId, form, null));
                failures = 0;
            }
            catch (TicketReadDeniedException)
            {
                await store.RejectHistoryTargetAsync(state, key, stamp, revision, ct);
            }
            catch (Exception error) when (error is not (TicketSyncScopeException or LibraryCollectorLeaseException)
                && error is InvalidDataException or InvalidOperationException or JsonException or TimeoutException)
            {
                ct.ThrowIfCancellationRequested();
                if (++failures >= errorLimit)
                {
                    // Distinguish an unavailable session from a few malformed
                    // tickets. Only the latter should enter per-ticket backoff.
                    if (await Browser.ReadTicketSearchIndexScopeAsync(reader, ct, history: true) != scope)
                        throw new TicketSyncScopeException("La session GLPI des lectures en arrière-plan a changé.");
                    failures = 0;
                }
            }
        }
        if (staged.Count == 0) return accepted;
        if (lastRead is not null)
        {
            try { await pages.RestoreFormAsync(lastRead, ct); }
            catch (Exception error) when (error is Microsoft.Playwright.PlaywrightException or TimeoutException or InvalidOperationException)
            { ct.ThrowIfCancellationRequested(); }
        }

        var batch = staged.Values.Select(item => item.Seed).ToArray();
        TicketLibraryIndex final;
        try
        {
            final = await Browser.ReadTicketLibrarySubsetIndexAsync(reader, batch.Select(seed => seed.Ticket).ToArray(),
                null, ct, preferences.SourceDateOrder, expectedSearchScope: scope);
            ValidateCollectionWindowIndex(final, batch, installation);
        }
        catch (GlpiLibraryIndexException error) when (error.Category == "index-scope")
        { throw new TicketSyncScopeException("Le périmètre de la vérification des fiches a changé."); }
        if (!final.Complete)
            throw new InvalidOperationException("Vérification GLPI incomplète. Les fiches reçues restent en attente de confirmation.");

        var byKey = final.Tickets.ToDictionary(seed => TicketLibraryRules.Key(seed.Ticket), StringComparer.Ordinal);
        foreach (var (key, item) in staged)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!byKey.TryGetValue(key, out var latest))
                {
                    await store.RejectHistoryTargetAsync(state, key, item.Stamp, item.Revision, ct);
                    continue;
                }
                NormalizeLibraryDate(latest, preferences);
                latest.StatusCode ??= LibraryCollectionScopePlanner.ParseStatusCode(latest.Status);
                if (!TicketLibraryStore.HistorySeedMatches(item.Seed, latest))
                {
                    await store.RejectHistoryTargetAsync(state, key, item.Stamp, item.Revision, ct);
                    continue;
                }
                if (item.Reuse != null)
                {
                    if (await store.ConfirmHistoryReuseAsync(state, key, item.Stamp, item.Reuse, latest, ct))
                        accepted.Add(key);
                    continue;
                }
                var body = await store.ReadHistoryStageAsync(scope, key, item.Revision, ct);
                if (body is not { ConfirmationPending: true, DetailComplete: true }
                    || body.Key != key || body.ConfirmationId != item.Proof) continue;
                body.Seed = latest;
                body.DetailsCurrent = true;
                body.ConfirmationPending = false;
                body.ConfirmedContentHash = body.ContentHash = TicketLibraryRules.Hash(body);
                if (await store.FinishHistoryDetailAsync(state, key, item.Stamp, item.Revision,
                    item.Proof, body, ct, item.Form)) accepted.Add(key);
            }
            catch (Exception error) when (error is JsonException or InvalidDataException)
            {
                // Individual retry with backoff. Preserve the other verified
                // tickets and never acknowledge a malformed body.
                ct.ThrowIfCancellationRequested();
            }
        }
        if (accepted.Count > 0) WakeRelaisIndex();
        return accepted;
    }
}
