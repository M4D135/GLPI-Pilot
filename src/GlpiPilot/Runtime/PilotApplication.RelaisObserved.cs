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
    }

    private RelaisObservation? Observation => !SessionLocked && !RelaisPublic && !ConversationOnly &&
        !IsSimulationInstance && OpenCodeControlsChat && _relaisExecution.Value?.Observed is { CanRead: true } scope ? scope : null;

    private static bool OptionalIndexFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or SqliteException or Npgsql.NpgsqlException or InvalidDataException;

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
