using System.Globalization;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

// The scheduler must not treat a changed account as an ordinary pagination retry.
public sealed class TicketSyncScopeException(string message) : InvalidOperationException(message);
public sealed class TicketSyncDriftException(string message) : InvalidOperationException(message);
public sealed class TicketSyncFilterException(string message) : InvalidOperationException(message);

public sealed partial class BrowserService
{
    // Only the immediate in-process successor can avoid reading the preceding page.
    // The browser session nonce changes on restart. Never cache ticket bodies here.
    private sealed record SyncBoundary(string RunId, string Session, string PageHash, int Start);
    private SyncBoundary? _syncBoundary; // guarded by _ticketReadGate

    /// <summary>
    /// Read one native all-status page. The full pass checks its boundaries again
    /// on resume and at completion. The incremental pass is an overlapping stream
    /// of updates, not a second complete inventory. Its date is inclusive in GLPI.
    /// </summary>
    public Task<TicketSearchIndexPage> ReadTicketSyncPageAsync(AppSettings settings, TicketSearchIndexState checkpoint,
        DateOnly? modifiedSince, bool verifyOnly, CancellationToken ct, string sourceDateOrder = "")
    {
        if (checkpoint.Filter.Normalize() != new TicketSearchIndexFilter())
            throw new TicketSyncScopeException("La synchronisation du portail exige une recherche tous statuts sans filtre hérité.");
        if (checkpoint.Installation != ObjectIdentity.Installation(settings.PortalUrl) || checkpoint.Pages > 0 && checkpoint.Scope.Length == 0)
            throw new TicketSyncScopeException("Le point de reprise ne correspond pas à cette installation GLPI ou son périmètre est absent.");
        return ReadSearchIndexPageCoreAsync(settings, checkpoint, verifyOnly, sourceDateOrder, ct, automatic: true, modifiedSince: modifiedSince);
    }

    private static void ValidateSyncPage(TicketSearchIndexPage page, TicketSearchIndexState checkpoint, bool delta)
    {
        if (page.PageSize is < 1 or > RelaisNativePageCap || page.Start > page.Total
            || page.Rows.Count != Math.Min(page.PageSize, page.Total - page.Start)
            || checkpoint.Pages > 0 && page.PageSize != checkpoint.PageSize)
            throw new TicketSyncDriftException("La plage GLPI ne correspond plus à la pagination de la synchronisation.");
        // A newly modified older ticket can push a previously visited ID onto the
        // next delta page. Upsert that overlap. The next sweep begins no later than
        // the start of this one, so changes behind the cursor are read then too.
        ulong previous = 0;
        if (!delta && checkpoint.Pages > 0 && checkpoint.NextStart > 0 && page.Start == checkpoint.NextStart
            && !ulong.TryParse(checkpoint.LastTicketId, NumberStyles.None, CultureInfo.InvariantCulture, out previous))
            throw new TicketSyncDriftException("La dernière limite de l’inventaire GLPI n’est plus vérifiable.");
        foreach (var row in page.Rows)
        {
            if (!ulong.TryParse(row.Ticket.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var current) || current <= previous)
                throw new TicketSyncDriftException("La liste des tickets GLPI ne progresse plus par identifiants croissants.");
            previous = current;
        }
    }

    // Reuse the collection activity tracker: an in-flight reply to a slow native
    // request isn't an idle browser. Cancellation still interrupts the wait.
    private async Task NavigateTicketSyncAsync(IPage page, Uri source, string url, AppSettings settings, bool delta, CancellationToken ct)
    {
        using var activity = new LibraryIndexActivity(page, source, settings.ListTimeoutSeconds, _ => { });
        activity.BeginPhase("page");
        if (delta) activity.ObserveNativeField("19");
        var response = await activity.AwaitDocumentAsync(() => page.GotoAsync(url,
            new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 0 }), ct);
        if (response is { Status: 401 or 403 } || !TargetUrlPolicy.SamePage(page.Url, source.AbsoluteUri))
            throw new TicketSyncScopeException("La session GLPI de l’index n’est plus confirmée.");
        if (response is { Status: >= 400 })
            throw new InvalidOperationException("La réponse GLPI ne permet pas de confirmer la lecture du tableau.");
        Reached(ObjectIdentity.Installation(settings.PortalUrl), GlpiReach.Answered);
    }
}
