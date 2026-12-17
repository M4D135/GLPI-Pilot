namespace GlpiPilot.Core;

/// <summary>Safe index diagnostics: phase codes and application messages only, never page content or URLs.</summary>
public sealed record LibraryIndexProgress(string Phase, string Category, string Message)
{
    // Only completed native page navigations contribute to this estimate.
    internal double? RemainingMinutes { get; init; }
    public string PhaseLabel => LabelFor(Phase);
    internal static string LabelFor(string phase) => phase switch
    {
        "session" => "Vérification de la session GLPI",
        "open-list" => "Ouverture de la liste des tickets",
        "status" => "Préparation du critère Statut",
        "ticket-id" => "Préparation du critère Identifiant",
        "targeted" => "Recherche des tickets sélectionnés",
        "scope" => "Vérification du périmètre GLPI",
        "reset" => "Réinitialisation des filtres GLPI",
        "all-status" => "Recherche de tous les statuts",
        "page-limit" => "Réglage du nombre de tickets par page",
        "page" => "Lecture de la pagination des tickets",
        "restore" => "Restauration du filtre précédent",
        _ => "Index de la bibliothèque"
    };
}

// The UI follows every heartbeat. A journal entry describes a transition, not a timer tick.
// One instance belongs to one index read, including restoration of the previous filter.
internal sealed class LibraryIndexDisplay(TimeProvider? time = null)
{
    private readonly TimeProvider _clock = time ?? TimeProvider.System;
    private long _started;
    private bool _waiting;

    private long _firstPageAt;
    private int _estimatedPages;
    private string _remaining = "";

    internal LibraryIndexProgress AcceptedPage(bool targeted, int pages, int rows, int total, int limit)
    {
        // Page one is already loaded when reading starts. Estimate from subsequent navigations.
        if (pages == 1) _firstPageAt = _clock.GetTimestamp();
        var left = (int)Math.Ceiling((double)Math.Max(0, total - rows) / limit);
        _estimatedPages = pages + left;
        _remaining = "";
        double? estimate = null;
        if (pages >= 3 && left > 0)
        {
            var minutes = _clock.GetElapsedTime(_firstPageAt).TotalMinutes * left / (pages - 1);
            estimate = minutes;
            if (minutes >= 1) _remaining = $" · environ {Math.Ceiling(minutes):N0} min restantes";
        }
        var scope = targeted ? "Sélection" : "Tous statuts";
        return new("page", "page-read", $"{scope} · page {pages:N0}/{_estimatedPages:N0} lue · {rows:N0}/{total:N0} tickets lus{_remaining}")
            { RemainingMinutes = estimate };
    }

    public (LibraryIndexProgress Notice, bool Record) Present(LibraryIndexProgress notice, int pages, int rows, int? total)
    {
        if (notice.Category == "phase-start")
        {
            _started = _clock.GetTimestamp();
            _waiting = false;
        }
        var pending = notice.Category == "request-pending";
        var record = !pending || !_waiting;
        if (pending) _waiting = true;
        if (notice.Phase == "page" && (pending || notice.Category == "phase-start"))
        {
            var pageCount = _estimatedPages > pages ? $"/{_estimatedPages:N0}" : "";
            var step = $"Page {pages + 1:N0}{pageCount} · " + (total is int count ? $"{rows:N0}/{count:N0} tickets lus · " : "");
            var detail = pending
                ? $"attente GLPI depuis {(long)_clock.GetElapsedTime(_started).TotalSeconds:N0} s · Annuler pour arrêter"
                : "lecture en cours…";
            return (notice with { Message = step + detail + _remaining }, pending && record);
        }
        return (notice, record);
    }
}

/// <summary>A failed index operation, distinct from reading an individual ticket. Messages are supplied by the reader.</summary>
public sealed class GlpiLibraryIndexException(string phase, string category, string message) : InvalidOperationException(message)
{
    public string Phase { get; } = phase;
    public string PhaseLabel => LibraryIndexProgress.LabelFor(Phase);
    public string Category { get; } = category;
}

// Time is a bound on inactivity, never on the duration of a native request.
// The browser adapter serializes calls to this state under its event lock.
internal sealed class LibraryIndexActivityState
{
    private readonly TimeProvider _clock;
    private readonly TimeSpan _inactivity;
    private readonly HashSet<object> _pending = new(ReferenceEqualityComparer.Instance);
    private long _progressAt;
    private long _noticeAt;
    private string _signature = "";
    private bool _documentLoading;

    public LibraryIndexActivityState(int inactivitySeconds, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _inactivity = TimeSpan.FromSeconds(Math.Clamp(inactivitySeconds, 5, 600));
        BeginPhase();
    }

    public bool HasPendingRequest => _pending.Count > 0;
    public bool DocumentLoading => _documentLoading;
    public bool CanWait => HasPendingRequest || DocumentLoading || _clock.GetElapsedTime(_progressAt) < _inactivity;
    public void BeginPhase() { _signature = ""; _progressAt = _noticeAt = _clock.GetTimestamp(); }
    // This marker belongs to Playwright's real DOMContentLoaded waiter. It is
    // not inferred from readyState=interactive or from unrelated asset traffic.
    public void BeginDocument() { _documentLoading = true; _progressAt = _noticeAt = _clock.GetTimestamp(); }
    public void DocumentLoaded() { _documentLoading = false; _progressAt = _clock.GetTimestamp(); }
    public void RequestStarted(object request) { if (_pending.Add(request)) _progressAt = _clock.GetTimestamp(); }
    public void ResponseReceived(object request) { if (_pending.Contains(request)) _progressAt = _clock.GetTimestamp(); }
    public void RequestEnded(object request) { if (_pending.Remove(request)) _progressAt = _clock.GetTimestamp(); }
    public void Observe(string signature)
    {
        if (_signature == signature) return;
        _signature = signature; _progressAt = _clock.GetTimestamp();
    }
    public bool TakePendingNotice()
    {
        if ((!HasPendingRequest && !DocumentLoading) || _clock.GetElapsedTime(_noticeAt) < TimeSpan.FromSeconds(5)) return false;
        _noticeAt = _clock.GetTimestamp(); return true;
    }
}

internal static class LibraryIndexRequestPolicy
{
    // GLPI 9.5/10 ajax/search.php and Search::displaySearchoption. Only the
    // observed native request is classified; no endpoint is called here.
    public static bool IsNative(Uri source, string url, string method, string resourceType, bool navigation, string? postData, string nativeField = "12")
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || target.UserInfo.Length != 0
            || target.Scheme is not ("https" or "http")
            || !string.Equals(target.GetLeftPart(UriPartial.Authority), source.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)) return false;
        if (resourceType == "document") return navigation && method == "GET" && target.AbsolutePath == source.AbsolutePath;
        if (resourceType is not ("xhr" or "fetch") || method is not ("GET" or "POST")
            || target.AbsolutePath != source.AbsolutePath.Replace("/front/ticket.php", "/ajax/search.php", StringComparison.Ordinal)) return false;
        var fields = target.Query.TrimStart('?') + (method == "POST" && !string.IsNullOrEmpty(postData) ? "&" + postData : "");
        if (fields.Length > 262144) return false;
        string? action = null, itemtype = null, field = null;
        var actions = 0; var itemtypes = 0; var fieldsSeen = 0;
        foreach (var part in fields.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            var key = Uri.UnescapeDataString(pair[0].Replace('+', ' '));
            if (key is not ("action" or "itemtype" or "field")) continue;
            var value = Uri.UnescapeDataString((pair.Length == 2 ? pair[1] : "").Replace('+', ' '));
            if (key == "action") { action = value; actions++; }
            else if (key == "itemtype") { itemtype = value; itemtypes++; }
            else { field = value; fieldsSeen++; }
        }
        return actions == 1 && itemtypes == 1 && itemtype == "Ticket"
            && (action == "display_results" || action is "display_searchoption" or "display_searchoption_value" && fieldsSeen == 1 && field == nativeField);
    }
}
