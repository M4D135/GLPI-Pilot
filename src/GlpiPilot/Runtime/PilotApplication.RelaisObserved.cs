using System.IO;
using Microsoft.Data.Sqlite;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // This scope lives only for the current foreground request. No shared or
    // persistent answer cache. The library stores observations scoped by GLPI.
    private sealed class RelaisObservation
    {
        internal bool CanRead, CanWrite, StorageFailed;
        internal readonly Dictionary<string, RelaisLiveDetail> Checked = new(StringComparer.Ordinal);
        internal readonly Dictionary<RelaisLiveQuery, RelaisLivePage> FirstPages = [];
        internal (string Installation, string Scope, Lazy<Task<IReadOnlyList<string>>> Lookup)? Content;
    }

    private RelaisObservation? Observation => !SessionLocked && !RelaisPublic && !ConversationOnly &&
        !IsSimulationInstance && OpenCodeControlsChat && _relaisExecution.Value?.Observed is { CanRead: true } scope ? scope : null;

    private static bool OptionalIndexFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or SqliteException or Npgsql.NpgsqlException or InvalidDataException;

    // Not all GLPI themes expose the profile and entity selectors needed
    // for a durable index. Failure to obtain them forbids index reads but
    // need not prevent a native search with its own live authorization.
    private async Task<(string Titles, string History)> RelaisIndexScopesAsync(RelaisConversation chat,
        AppSettings settings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { return await Browser.ReadTicketSearchScopesAsync(settings, ct); }
        catch (TicketSyncScopeException) { throw new RelaisScopeChangedException("Le périmètre de l’historique GLPI a changé."); }
        catch (Exception error) when (error is not RelaisScopeChangedException && (OptionalIndexFailure(error) ||
            error is InvalidOperationException or TimeoutException or Microsoft.Playwright.PlaywrightException))
        {
            ct.ThrowIfCancellationRequested();
            if (chat.Revision != Revision || SessionLocked || chat.Scope.Length > 0 && !await RelaisTurnHoldsAsync(chat, ct))
                throw new RelaisScopeChangedException("La session GLPI ne peut plus être vérifiée.");
            RelaisTurnFacts.Current?.IndexFailed();
            return ("", "");
        }
    }

    private static bool PassageQueryReady(byte[]? query) =>
        query is { Length: 1024 } && query.AsSpan().ContainsAnyExcept((byte)0);

    // Let the incident lookup, OpenCode tools and any later direct search share
    // one scan of the original question during this request. A reformulation can
    // change the native searches but cannot broaden the history scope.
    private async Task<IReadOnlyList<string>> RelaisContentIdsAsync(RelaisConversation chat, RelaisTalk talk,
        string scope, string question, byte[]? vector, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Length == 0 || chat.Audience == "user" || Observation is not { StorageFailed: false } run ||
            chat.Revision != Revision || RelaisDocumentsOnly(DashboardService.Normalize(question))) return [];
        Lazy<Task<IReadOnlyList<string>>> lookup;
        lock (run)
        {
            run.Content ??= (chat.Installation, scope, new Lazy<Task<IReadOnlyList<string>>>(ScanAsync));
            var saved = run.Content.Value;
            if (saved.Installation != chat.Installation || saved.Scope != scope)
                throw new RelaisScopeChangedException("Le périmètre de l’historique GLPI a changé.");
            lookup = saved.Lookup;
        }
        var ids = await lookup.Value;
        ct.ThrowIfCancellationRequested();
        CheckScope();
        return ids;

        void CheckScope()
        {
            if (Observation != run || chat.Revision != Revision)
                throw new RelaisScopeChangedException("La session GLPI a changé pendant la recherche dans l’historique.");
        }

        async Task<IReadOnlyList<string>> ScanAsync()
        {
            var facts = RelaisTurnFacts.Current;
            try
            {
                var query = vector ?? await RelaisAnswer.VectorAsync(talk, question, ct);
                if (query is null || !PassageQueryReady(query)) return [];
                CheckScope();
                // Snapshot before the database worker starts. Filtering the
                // returned 40 alone would starve later turns of new tickets.
                var excluded = chat.CompletedReads.ToHashSet(StringComparer.Ordinal);
                facts?.Progress?.Invoke(excluded.Count == 0
                    ? "BGE compare la demande aux passages de l’historique GLPI indexés sur ce poste."
                    : $"BGE recherche d’autres pistes en écartant {excluded.Count:N0} fiches déjà lues.");
                var (items, compared) = await TicketLibrary.SearchHistoryPassagesAsync(chat.Installation, scope, query, 40, ct, excluded);
                ct.ThrowIfCancellationRequested();
                CheckScope();
                var valid = items.Where(hit => hit.Id is { Length: > 0 and <= 20 } && hit.Id[0] != '0' &&
                    !excluded.Contains(hit.Id) && hit.Id.All(char.IsAsciiDigit) && hit.Key == RelaisTicketKey(hit.Id,
                        chat.Installation + "/front/ticket.form.php?id=" + hit.Id)).ToArray();
                var distinct = valid.Select(hit => hit.Id).Distinct(StringComparer.Ordinal).ToArray();
                facts?.ContentInventory(compared, valid);
                if (compared > 0)
                {
                    talk.Meaning.Tickets(valid.Select(hit => hit.Key));
                    facts?.Progress?.Invoke($"BGE · {compared:N0} passages comparés · {distinct.Length} tickets candidats avant vérification dans GLPI.");
                }
                return distinct;
            }
            catch (Exception error) when (OptionalIndexFailure(error) || error is TimeoutException or InvalidCastException)
            {
                ct.ThrowIfCancellationRequested();
                CheckScope();
                facts?.IndexFailed();
                facts?.Progress?.Invoke("Index des passages indisponible. La recherche continue dans GLPI.");
                return [];
            }
        }
    }

    // Both the initial search and OpenCode's refinements can request the same
    // large native page. Reuse it only for this execution and exact GLPI query.
    // Never replay a cursor, a count, an ID check or a page from a different scope.
    private async Task<RelaisLivePage> RelaisCandidatePageAsync(RelaisConversation chat, AppSettings settings,
        RelaisLiveQuery query, string? cursor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var run = chat.Audience != "user" && query.TicketId.Length == 0 ? Observation : null;
        if (cursor != null && run != null)
        {
            run.FirstPages.Remove(query);
            run = null;
        }
        if (run is not null && chat.Scope.Length > 0 && run.FirstPages.TryGetValue(query, out var saved) &&
            saved.Scope == chat.Scope && chat.Revision == Revision &&
            (saved.NextCursor.Length == 0 || saved.CursorExpires > DateTimeOffset.UtcNow))
        {
            await Browser.VerifyRelaisScopeAsync(settings, saved.Scope, ct);
            if (Observation != run || chat.Revision != Revision || saved.Scope != chat.Scope)
                throw new RelaisScopeChangedException("Le contexte de recherche GLPI a changé.");
            RelaisTurnFacts.Current?.Progress?.Invoke("Page GLPI déjà reçue pour cette question · filtre identique, droits revérifiés.");
            return saved;
        }
        var page = await Browser.SearchRelaisCandidatesAsync(settings, query, ct, cursor);
        BindRelaisScope(chat, page.Scope);
        await ObserveRelaisPageAsync(chat, page, ct);
        if (run is not null && Observation == run && page.StableScope.Length > 0 && page.Scope == chat.Scope &&
            chat.Revision == Revision && page.Start == 0 && run.FirstPages.Count < 8)
            run.FirstPages[query] = page;
        return page;
    }

    private async Task ObserveRelaisPageAsync(RelaisConversation chat, RelaisLivePage page, CancellationToken ct)
    {
        if (chat.Audience == "user" || Observation is not { CanWrite: true, StorageFailed: false } run ||
            page.Rows.Count == 0 || page.StableScope.Length == 0 || page.Scope != chat.Scope) return;
        try
        {
            var n = await TicketLibrary.ObserveRelaisTitlesAsync(chat.Installation, page.StableScope, page.Rows, page.ObservedAt, ct);
            RelaisTurnFacts.Current?.Observed(n);
        }
        catch (Exception e) when (OptionalIndexFailure(e)) { run.StorageFailed = true; RelaisTurnFacts.Current?.IndexFailed(); }
    }

    // Only the browser can decide to reuse a body, after a fresh native lookup
    // of this exact ticket and a reliable modification token in the same scope.
    private async Task<RelaisLiveDetail> ReadRememberedRelaisAsync(string id, string scope, CancellationToken ct)
    {
        var settings = Settings.Copy();
        var run = Observation;
        if (run is null) return await Browser.ReadRelaisLiveTicketAsync(settings, id, scope, ct);
        if (scope.Length > 0 && run.Checked.TryGetValue(id, out var seen) && seen.Scope == scope)
        {
            await Browser.VerifyRelaisScopeAsync(settings, scope, ct);
            return seen;
        }
        var installation = ObjectIdentity.Installation(settings.PortalUrl);
        async Task<TicketDetailResult?> Previous(RelaisLiveHit hit, string stable, CancellationToken token)
        {
            if (stable.Length == 0 || run.StorageFailed || Observation != run || hit.Id != id) return null;
            try { return await TicketLibrary.ReadRelaisObservedAsync(installation, stable, hit, token); }
            catch (Exception e) when (OptionalIndexFailure(e)) { run.StorageFailed = true; RelaisTurnFacts.Current?.IndexFailed(); return null; }
        }
        var detail = await Browser.ReadRelaisLiveTicketAsync(settings, id, scope, ct, Previous, LibrarySettings.SourceTimeZone, LibrarySettings.SourceDateOrder);
        ct.ThrowIfCancellationRequested();
        if (detail.Id != id || scope.Length != 0 && detail.Scope != scope || Observation != run)
            throw new RelaisScopeChangedException("Le contexte de consultation du ticket a changé.");
        run.Checked[id] = detail;
        if (detail.Reused) RelaisTurnFacts.Current?.Observed(0, reused: true);
        return detail;
    }

    private async Task<RelaisLiveDetail> ReadAndIndexRelaisAsync(RelaisConversation chat, string id, CancellationToken ct)
    {
        if (chat.Audience == "user" || Observation is not { } run)
            return await Browser.ReadRelaisLiveTicketAsync(Settings.Copy(), id, chat.Scope, ct);
        var detail = await ReadRememberedRelaisAsync(id, chat.Scope, ct);
        BindRelaisScope(chat, detail.Scope);
        if (!run.CanWrite || Observation != run || chat.Revision != Revision) return detail;
        ObserveKbzaTicketRead(chat, detail);
        if (detail.Reused || run.StorageFailed || detail.StableScope.Length == 0 ||
            detail.Hit is not { } hit || detail.Document is not { } read || hit.Url != detail.Url || hit.Id != id) return detail;
        try
        {
            if (await TicketLibrary.ObserveRelaisDetailAsync(chat.Installation, detail.StableScope, hit, read, ct))
                RelaisTurnFacts.Current?.Observed(0, saved: true);
        }
        catch (Exception e) when (OptionalIndexFailure(e)) { run.StorageFailed = true; RelaisTurnFacts.Current?.IndexFailed(); }
        return detail;
    }

    private async Task<IReadOnlyList<TicketSearchIndexHit>> FindObservedRelaisAsync(RelaisTurn turn, string words, CancellationToken ct)
    {
        if (turn.User || Observation is not { StorageFailed: false } run || string.IsNullOrWhiteSpace(words)) return [];
        try
        {
            var stable = await Browser.RelaisObservedScopeAsync(Settings.Copy(), ct);
            if (stable.Length == 0 || Observation != run) return [];
            return await TicketLibrary.SearchRelaisObservedAsync(turn.Chat.Installation, stable, words, 40, ct);
        }
        catch (Exception e) when (OptionalIndexFailure(e)) { run.StorageFailed = true; RelaisTurnFacts.Current?.IndexFailed(); return []; }
    }
}
