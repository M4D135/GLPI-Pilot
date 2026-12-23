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
        // Same question only. Never transfer a symptom between cache revisions.
        internal readonly Dictionary<(string Key, string Chunk, string Hash), string> DiagnosticReports = [];
        internal readonly Dictionary<RelaisLiveQuery, RelaisLivePage> FirstPages = [];
        internal (string Installation, string Scope)? ContentScope;
        internal readonly Dictionary<int, Lazy<Task<IReadOnlyList<string>>>> Content = [];
    }

    // Integration fixtures can exercise the real index with a scripted text model.
    internal bool RelaisObservationFixture { get; set; }
    private RelaisObservation? Observation => !SessionLocked && !RelaisPublic && !ConversationOnly &&
        !IsSimulationInstance && (OpenCodeControlsChat || AppPaths.TestDataRoot is not null && RelaisObservationFixture) &&
        _relaisExecution.Value?.Observed is { CanRead: true } scope ? scope : null;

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

    // A native status filter narrows both index searches before ranking. An
    // unfiltered branch covers the whole inventory. Dates, groups and all other
    // criteria still require a native check before a detail can be used.
    private static int HistoryStatusMask(IEnumerable<RelaisLiveQuery> filters)
    {
        int mask = 0;
        foreach (var filter in filters)
        {
            if (filter.StatusCode is >= 1 and <= 6) mask |= 1 << filter.StatusCode.Value;
            else if (filter.StatusGroup == "active") mask |= 0b0011110;
            else if (filter.StatusGroup == "closed") mask |= 0b1100000;
            else return 0;
        }
        return mask;
    }

    // OpenCode refinements of this question share a scan only in the same
    // installation, authorization scope and status selection.
    private async Task<IReadOnlyList<string>> RelaisContentIdsAsync(RelaisConversation chat, RelaisTalk talk,
        string scope, string question, byte[]? vector, string[] terms, string diagnostic, int statuses, bool canCompare, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Length == 0 || chat.Audience == "user" || Observation is not { StorageFailed: false } run ||
            chat.Revision != Revision || RelaisDocumentsOnly(DashboardService.Normalize(question))) return [];
        Lazy<Task<IReadOnlyList<string>>> lookup;
        lock (run)
        {
            run.ContentScope ??= (chat.Installation, scope);
            if (run.ContentScope.Value != (chat.Installation, scope))
                throw new RelaisScopeChangedException("Le périmètre de l’historique GLPI a changé.");
            if (!run.Content.TryGetValue(statuses, out lookup!))
                run.Content[statuses] = lookup = new(ScanAsync);
        }
        var ids = await lookup.Value;
        CheckScope();
        return ids;

        void CheckScope()
        {
            ct.ThrowIfCancellationRequested();
            if (Observation != run || chat.Revision != Revision)
                throw new RelaisScopeChangedException("La session GLPI a changé pendant la recherche dans l’historique.");
        }

        async Task<IReadOnlyList<string>> ScanAsync()
        {
            var facts = RelaisTurnFacts.Current;
            var excluded = chat.CompletedReads.ToHashSet(StringComparer.Ordinal);
            IReadOnlyList<string> text = [];
            HistoryPassageHit[] valid = [];
            int compared = 0;
            if (terms.Length > 0)
            {
                try
                {
                    facts?.Progress?.Invoke("Recherche des mots dans les descriptions, suivis, tâches et solutions du cache.");
                    text = await TicketLibrary.HistoryIncidentLeadsAsync(chat.Installation, scope, terms, excluded, ct, statuses);
                    CheckScope();
                    // The product may occur only in GLPI's title, outside the
                    // indexed timeline. Keep the error, not the generic product,
                    // when relaxing the intersection. Live checks still apply.
                    if (text.Count == 0 && terms.Length > 1 && diagnostic.Length > 0)
                    {
                        text = await TicketLibrary.HistoryIncidentLeadsAsync(chat.Installation, scope, [diagnostic], excluded, ct, statuses);
                        CheckScope();
                    }
                }
                catch (Exception error) when (OptionalIndexFailure(error) || error is TimeoutException or InvalidCastException)
                {
                    CheckScope();
                    facts?.IndexFailed();
                    facts?.Progress?.Invoke("Index textuel indisponible. Poursuite de la recherche dans les autres sources.");
                }
            }
            if (canCompare)
            {
                try
                {
                    var query = vector ?? await RelaisAnswer.VectorAsync(talk, question, ct);
                    CheckScope();
                    if (query != null && PassageQueryReady(query))
                    {
                        facts?.Progress?.Invoke(excluded.Count == 0
                            ? "BGE compare la demande aux passages de l’historique GLPI indexés sur ce poste."
                            : $"BGE recherche d’autres pistes en écartant {excluded.Count:N0} fiches déjà lues.");
                        var result = await TicketLibrary.SearchHistoryPassagesAsync(chat.Installation, scope, query, 40, ct, excluded, statuses);
                        CheckScope();
                        compared = result.Compared;
                        valid = result.Items.Where(hit => hit.Id is { Length: > 0 and <= 20 } && hit.Id[0] != '0' &&
                            !excluded.Contains(hit.Id) && hit.Id.All(char.IsAsciiDigit) && hit.Key == RelaisTicketKey(hit.Id,
                                chat.Installation + "/front/ticket.form.php?id=" + hit.Id)).ToArray();
                        if (compared > 0) talk.Meaning.Tickets(valid.Select(hit => hit.Key));
                    }
                }
                catch (Exception error) when (OptionalIndexFailure(error) || error is TimeoutException or InvalidCastException)
                {
                    CheckScope();
                    facts?.IndexFailed();
                    facts?.Progress?.Invoke("Index BGE de l’historique indisponible. Poursuite avec les mots et GLPI.");
                }
            }
            var semantic = valid.Select(hit => hit.Id).Distinct(StringComparer.Ordinal).ToArray();
            facts?.ContentInventory(compared, valid, text);
            var merged = RelaisSearch.Fuse(text, semantic, query: question);
            if (compared > 0 || text.Count > 0)
                facts?.Progress?.Invoke($"Historique local · {text.Count:N0} pistes par les mots · {compared:N0} passages comparés par BGE · {merged.Count:N0} tickets distincts avant vérification GLPI.");
            // Preserve a place for a literal error code in an otherwise generic
            // discussion and for a semantically related ticket without that code.
            var first = diagnostic.Length > 0 && text.Count > 0 ? text : merged;
            return first.Take(1).Union(text.Take(1)).Union(semantic.Take(1)).Union(merged).ToArray();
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
        if (run is null)
        {
            var direct = await Browser.ReadRelaisLiveTicketAsync(settings, id, scope, ct);
            ct.ThrowIfCancellationRequested();
            if (direct.Id != id || scope.Length != 0 && direct.Scope != scope)
                throw new RelaisScopeChangedException("Le contexte de consultation du ticket a changé.");
            if (!RelaisPublic && !ConversationOnly && _relaisExecution.Value?.Observed is { } liveObserved)
                liveObserved.Checked[id] = direct;
            return direct;
        }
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
        if (chat.Audience == "user")
            return await Browser.ReadRelaisLiveTicketAsync(Settings.Copy(), id, chat.Scope, ct);
        if (Observation is not { } run)
        {
            var live = await ReadRememberedRelaisAsync(id, chat.Scope, ct);
            BindRelaisScope(chat, live.Scope);
            return live;
        }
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
