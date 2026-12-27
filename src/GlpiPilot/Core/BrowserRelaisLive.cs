using System.Globalization;
using System.IO;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed record RelaisLiveQuery(string Text = "", int? StatusCode = null, string TicketId = "", string DateFrom = "",
    string DateTo = "", int? Priority = null, string Technician = "", string Group = "", string Entity = "", string Category = "", string StatusGroup = "", bool Description = false,
    string Location = "", string Equipment = "", bool PreferRecent = false)
{
    /// <summary>The words may stand in the title or any available text field, including follow-ups and tasks. Only a status goes with them.</summary>
    [JsonIgnore] internal bool Anywhere { get; init; }
    /// <summary>A second word that the same ticket must hold, with <see cref="Anywhere"/>.</summary>
    [JsonIgnore] internal string Also { get; init; } = "";
}
public sealed record RelaisLiveHit(string Id, string Title, string Status, string Url)
{
    public string Location { get; init; } = "";
    public string Equipment { get; init; } = "";
    public string Created { get; init; } = "";
    public string LastModifiedRaw { get; init; } = "";
    public DateTimeOffset? LastModifiedAt { get; init; }
    /// <summary>What the list itself shows of the description and of the solution, when the search went through them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Told { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Settled { get; init; }
}
public sealed record RelaisLivePage(int Total, int Start, IReadOnlyList<RelaisLiveHit> Rows, string NextCursor,
    string Scope, string SourceUrl, DateTimeOffset ObservedAt)
{
    public int? PreviousTotal { get; init; }
    public int AlreadyShown { get; init; }
    [JsonIgnore] internal DateTimeOffset? CursorExpires { get; init; }
    [JsonIgnore] public string StableScope { get; init; } = "";
    /// <summary>A default filter of GLPI, that this account may not lift, hides tickets from this list.</summary>
    [JsonIgnore] internal bool Narrowed { get; init; }
    /// <summary>The native description criterion was confirmed, possibly as one branch of a disjunction.</summary>
    [JsonIgnore] internal bool SearchedDescription { get; init; }
    /// <summary>A native follow-up or task text field was searched. This says nothing about which field matched.</summary>
    [JsonIgnore] internal bool SearchedHistory { get; init; }
}
public sealed record RelaisLiveEvidence(string Label, string Text, bool IsSolution = false, bool PublicSolution = false)
{
    // Keep the native event for an explicit history lookup. Its GLPI type alone
    // does not establish a remedy, even when the ticket is marked as solved.
    [JsonIgnore] internal bool AdministrativeClosure { get; init; }
    /// <summary>A follow-up or a task that whoever sees the ticket also sees: neither private nor ambiguous. For technicians only.</summary>
    [JsonIgnore] internal bool SessionHistory { get; init; }
    [JsonIgnore] internal bool HistoryResolution { get; init; }
    [JsonIgnore] internal bool VerifiedRemedy => IsSolution || HistoryResolution;
    [JsonIgnore] internal RelaisHistoryConfirmation? Confirmation { get; init; }
    public string Event { get; init; } = "";
    public string Date { get; init; } = "";
    public string Author { get; init; } = "";
    public string Body { get; init; } = "";
    public string Visibility { get; init; } = "";
    public string Reserve { get; init; } = "";
}
public sealed record RelaisLiveDetail(string Id, string Url, string Scope, IReadOnlyList<RelaisLiveEvidence> Evidence, DateTimeOffset ObservedAt)
{
    [JsonIgnore] public RelaisLiveHit? Hit { get; init; }
    [JsonIgnore] public TicketDetailResult? Document { get; init; }
    [JsonIgnore] public string StableScope { get; init; } = "";
    [JsonIgnore] public bool Reused { get; init; }
    /// <summary>The problem as its requester described it, empty when the ticket shows no description.</summary>
    public string Problem { get; init; } = "";
    public string Location { get; init; } = "";
    public string Equipment { get; init; } = "";
    public string Environment { get; init; } = "";
    public string Reserve { get; init; } = "";
}

public sealed partial class BrowserService
{
    internal const int RelaisPageRows = 25, RelaisNativePageCap = 1000, RelaisMaximumPages = 10, RelaisEvidenceCharacters = 800;
    // The criteria of one group stand together inside one criterion of the list: any of them is enough.
    private sealed record LiveCriterion(string Field, string Operator, string Value, string Link = "AND", string Label = "", int Group = 0, string History = "");
    private sealed record LiveContinuation(RelaisLiveQuery Query, IBrowserContext Context, string Scope, int Total, int Start,
        int NativeStart, int PageSize, int PageNumber, HashSet<string> Seen, DateTimeOffset Expires, string[] TextFields);
    private sealed record LiveRows(int Total, int Size, List<RelaisLiveHit> Rows, bool Narrowed);
#if GLPI_PILOT_RUST
    private sealed record RowSelection(int[] Keep, int Fill, int? Next, int NativeStart);
#endif
    // Enough titles to choose from, and few enough texts: GLPI writes every description and every solution of the page whole.
    private const int AnywhereRows = 50;
    private readonly Dictionary<string, LiveContinuation> _relaisContinuations = new(StringComparer.Ordinal);
    private IBrowserContext? _relaisScopeContext;
    private string _relaisScopeNonce = "";

    private static string LiveInput(string? value, int maximum)
    {
        value = value?.Trim() ?? "";
        if (value.Length > maximum || value.Any(char.IsControl)) throw new InvalidDataException("La valeur du filtre GLPI est invalide.");
        return value;
    }

    private static RelaisLiveQuery NormalizeLiveQuery(RelaisLiveQuery q)
    {
        var id = LiveInput(q.TicketId, 20);
        if (q.Anywhere && q != new RelaisLiveQuery(q.Text, q.StatusCode, StatusGroup: q.StatusGroup, PreferRecent: q.PreferRecent) { Anywhere = true, Also = q.Also })
            throw new InvalidDataException("Une recherche dans tout le ticket ne prend que des mots et un statut.");
        var normalized = q with { Text = LiveInput(q.Text, 200), Also = LiveInput(q.Also, 200), TicketId = id.Length == 0 ? "" : TicketReferenceResolver.ReadId(id),
            Location = LiveInput(q.Location, 100), Equipment = LiveInput(q.Equipment, 100), Group = LiveInput(q.Group, 200), Entity = LiveInput(q.Entity, 200), Category = LiveInput(q.Category, 200), Technician = LiveInput(q.Technician, 200),
            StatusGroup = LiveInput(q.StatusGroup, 16), DateFrom = LiveInput(q.DateFrom, 10), DateTo = LiveInput(q.DateTo, 10) };
        if (normalized.Priority is < 1 or > 6 || normalized.StatusCode is < 1 or > 6 || normalized.StatusGroup is not ("" or "active" or "closed")
            || normalized.StatusGroup.Length != 0 && normalized.StatusCode.HasValue)
            throw new InvalidDataException("Le statut, le groupe de statuts ou la priorité GLPI est invalide.");
        foreach (var date in new[] { normalized.DateFrom, normalized.DateTo }.Where(x => x.Length != 0))
            if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                || day == DateOnly.MaxValue)
                throw new InvalidDataException("Utilisez des dates GLPI au format AAAA-MM-JJ.");
        if (normalized.DateFrom.Length != 0 && normalized.DateTo.Length != 0 && string.CompareOrdinal(normalized.DateFrom, normalized.DateTo) > 0)
            throw new InvalidDataException("La fin de période précède son début.");
        return normalized;
    }

    private async Task<string> LiveScopeAsync(IPage page, Uri source, CancellationToken ct, bool createForm = false)
    {
        var scope = await page.EvaluateAsync<string>(LiveScopeScript, new { origin = source.GetLeftPart(UriPartial.Authority), createForm,
            prefix = source.AbsolutePath[..^"ticket.php".Length] }).WaitAsync(ct);
        if (string.IsNullOrEmpty(scope) || scope.Length > 64000)
        {
            if (string.IsNullOrEmpty(scope) && await AsksWhoAsync(page, source, ct)) Reached(ObjectIdentity.Installation(source.AbsoluteUri), GlpiReach.Closed);
            throw new InvalidOperationException("La session, son profil ou ses entités GLPI ne sont pas vérifiables.");
        }
        if (_context is null) throw new InvalidOperationException("Session GLPI fermée.");
        if (!ReferenceEquals(_relaisScopeContext, _context))
        {
            _relaisScopeContext = _context; _relaisScopeNonce = Guid.NewGuid().ToString("N"); _relaisContinuations.Clear();
        }
        return TicketActionService.Hash(_relaisScopeNonce + "|" + source.AbsoluteUri + "|" + scope);
    }

    private async Task CheckLiveScopeAsync(IPage page, Uri source, string scope, CancellationToken ct)
    {
        if (await LiveScopeAsync(page, source, ct) != scope) throw new InvalidOperationException("Le profil ou le périmètre GLPI a changé.");
    }

    private Task<IPage> LiveNewPageAsync(IBrowserContext context, CancellationToken ct) =>
        NewWorkPageAsync(context, ct);

    private async Task LiveGotoAsync(IPage page, string address, AppSettings settings, CancellationToken ct)
    {
        var response = await AskGlpiAsync(page, address, GlpiTransport.Begin("search", settings.ListTimeoutSeconds).TimeoutMs, settings, ct);
        EnsureServed(response);
        if (response is { Status: >= 400 }) throw new InvalidOperationException("GLPI a refusé la lecture ou la ressource est absente.");
    }

    public Task<RelaisLivePage> SearchRelaisLiveAsync(AppSettings settings, RelaisLiveQuery query, string? cursor, CancellationToken ct) =>
        ReadRelaisPageAsync(settings, query, cursor, false, ct);

    // Read a native page for ranking. Do not serialize a thousand tickets into the prompt.
    internal Task<RelaisLivePage> SearchRelaisCandidatesAsync(AppSettings settings, RelaisLiveQuery query, CancellationToken ct, string? cursor = null) =>
        ReadRelaisPageAsync(settings, query, cursor, true, ct);

    private Task<RelaisLivePage> ReadRelaisPageAsync(AppSettings settings, RelaisLiveQuery query, string? cursor, bool native, CancellationToken ct) =>
        ObservedPageAsync(query, () => SearchRelaisCoreAsync(settings, query, cursor, null, ct, native), ct);

    private static async Task<RelaisLivePage> ObservedPageAsync(RelaisLiveQuery query, Func<Task<RelaisLivePage>> read, CancellationToken ct)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        RelaisLivePage page;
        try
        {
            page = await read();
            // An examination question: what GLPI returned is kept in GLPI's own order, without the tickets the question may not see.
            if (RelaisExamVeil.Active) page = page with { Rows = page.Rows.Where(row => !RelaisExamVeil.Hides(row.Id)).ToList() };
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            RelaisTurnFacts.Current?.RecordPhase("search", watch.ElapsedMilliseconds);
            if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
            throw;
        }
        RelaisTurnFacts.Current?.RecordPhase("search", watch.ElapsedMilliseconds);
        RelaisTurnFacts.Current?.ObservePage(query, page.Rows);
        RelaisTurnFacts.Current?.Search(query.TicketId.Length > 0, page.Total, query, page.Rows.Count, page.NextCursor.Length > 0);
        if (query.TicketId.Length == 0) RelaisTurnFacts.Current?.CandidateTickets(page.Rows.Take(10).Select(row => row.Id));
        RelaisJournal.Note("glpi-recherche", () => new { demande = query, partout = query.Anywhere, aussi = query.Also, total = page.Total, duree = watch.ElapsedMilliseconds, tickets = page.Rows.Take(RelaisJournal.Listed).Select(hit => new { numero = hit.Id, titre = hit.Title, statut = hit.Status }) });
        return page;
    }

    public async Task ShowRelaisQueryAsync(AppSettings settings, RelaisLiveQuery query, string expectedScope, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(expectedScope)) throw new InvalidOperationException("La citation ne possède pas de périmètre GLPI vérifié.");
        await SearchRelaisCoreAsync(settings, query, null, expectedScope, ct);
    }

    public async Task VerifyRelaisScopeAsync(AppSettings settings, string expectedScope, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(expectedScope)) throw new InvalidOperationException("Le périmètre de la recherche est absent.");
        var source = new Uri(ObjectIdentity.Installation(settings.PortalUrl) + "/front/ticket.php");
        await _ticketReadGate.WaitAsync(ct);
        var readWatch = System.Diagnostics.Stopwatch.StartNew();
        IPage? page = null;
        try
        {
            if (!HasMatchingBrowserContext(settings) || _context is null) throw new InvalidOperationException("La session GLPI a changé.");
            page = await LiveNewPageAsync(_context, ct); OwnTicketPage(page);
            // A plain list GET asks GLPI for the current server-side session.
            // Replaying the displayed page's query could itself restore stale filters.
            await LiveGotoAsync(page, source.AbsoluteUri, settings, ct);
            await CheckLiveScopeAsync(page, source, expectedScope, ct);
        }
        finally { try { if (page != null) await CloseTicketFamilyAsync(page); } finally { _ticketReadGate.Release(); } }
    }

    // Build probes and result pages from the requested criteria alone. The visible
    // table's URL is kept separately for restoration, never as the base of a query.
    private static List<string> LiveSearchPairs(IReadOnlyList<LiveCriterion> criteria, int nativeStart, bool preferRecent = false)
#if GLPI_PILOT_RUST
        => RustSearchPairs(criteria, nativeStart, preferRecent ? "recent" : "live");

    private static List<string> RustSearchPairs(IReadOnlyList<LiveCriterion> criteria, int start, string mode) =>
        RustInterop.Call<List<string>>(new
        {
            kind = "glpiSearch", mode, start,
            criteria = criteria.Select(c => new { c.Field, c.Operator, c.Value, c.Link, c.Group })
        });
#else
        => LiveSearchPairsReference(criteria, nativeStart, preferRecent);
#endif

    // Keep the independent form decoder (LiveNames) on the browser side.
    private static List<string> LiveSearchPairsReference(IReadOnlyList<LiveCriterion> criteria, int nativeStart, bool preferRecent)
    {
        var pairs = new List<string> { "reset=reset", "is_deleted=0", "as_map=0", "browse=0", "start=" + nativeStart.ToString(CultureInfo.InvariantCulture) };
        // GLPI ticket option 19 is the native modification date. It
        // selects candidates only; an opened event supplies the evidence date.
        if (preferRecent) { pairs.Add("sort=19"); pairs.Add("order=DESC"); }
        var names = LiveNames(criteria);
        for (int i = 0; i < criteria.Count; i++)
        {
            var (prefix, group) = names[i];
            var c = criteria[i];
            // The group itself, then what it holds.
            if (group.Length > 0 && (i == 0 || names[i - 1].Group != group)) pairs.Add(QueryPair(group + "[link]", "AND"));
            pairs.Add(QueryPair(prefix + "[field]", c.Field)); pairs.Add(QueryPair(prefix + "[searchtype]", c.Operator));
            pairs.Add(QueryPair(prefix + "[value]", c.Value)); if (i > 0) pairs.Add(QueryPair(prefix + "[link]", c.Link));
        }
        return pairs;
    }

    /// <summary>The name of each criterion in the form of GLPI, and that of the group that holds it when there is one.</summary>
    private static List<(string Name, string Group)> LiveNames(IReadOnlyList<LiveCriterion> criteria)
    {
        var names = new List<(string, string)>();
        int place = -1, inside = 0, group = 0;
        foreach (var criterion in criteria)
        {
            if (criterion.Group == 0 || criterion.Group != group) { place++; inside = 0; }
            group = criterion.Group;
            var name = "criteria[" + place.ToString(CultureInfo.InvariantCulture) + "]";
            names.Add(group == 0 ? (name, "") : (name + "[criteria][" + inside++.ToString(CultureInfo.InvariantCulture) + "]", name));
        }
        return names;
    }

    /// <summary>What the person was searching for in GLPI, and the page that searches in their stead. However many lists it asks for, one visit puts the
    /// search of the person back once, at its end: on a large GLPI, that costs as much as a list.</summary>
    private sealed class LiveVisit(IBrowserContext context, IPage page, IPage initial, string scope, LibraryIndexDom previous)
    {
        internal IBrowserContext Context => context;
        internal IPage Page => page;
        /// <summary>The list that the person looks at, or the page of the visit when no list is open.</summary>
        internal IPage Initial => initial;
        internal string Scope => scope;
        internal LibraryIndexDom Previous => previous;
        internal string Restore { get; set; } = previous.RestoreUrl;
        internal bool Searched { get; set; }
        internal bool Presented { get; set; }
    }

    private async Task<T> VisitTicketListAsync<T>(AppSettings settings, Uri source, Func<LiveVisit, Task<T>> read, CancellationToken ct, Action<IBrowserContext>? first = null)
    {
        await _ticketReadGate.WaitAsync(ct);
        IPage? page = null; LiveVisit? visit = null;
        try
        {
            if (!HasMatchingBrowserContext(settings)) await EnsureBrowserContextAsync(settings, ct, background: true);
            var context = _context ?? throw new InvalidOperationException("Ouvrez une session GLPI.");
            first?.Invoke(context);
            var active = ActivePage ?? context.Pages.FirstOrDefault(p => CanUseCollectionPage(p) && TargetUrlPolicy.SamePage(p.Url, source.AbsoluteUri));
            page = await LiveNewPageAsync(context, ct); OwnTicketPage(page);
            var initial = active != null && TargetUrlPolicy.SamePage(active.Url, source.AbsoluteUri) ? active : page;
            if (initial == page) await LiveGotoAsync(page, source.AbsoluteUri, settings, ct);
            var scope = await LiveScopeAsync(initial, source, ct);
            var previous = await ReadLibraryIndexDomAsync(initial, source, "reset", ct);
            if (!previous.Ready || previous.RestoreUrl.Length == 0)
                throw new InvalidOperationException("Le filtre natif précédent ne peut pas être conservé. Ouvrez la liste des tickets dans GLPI.");
            if (await initial.EvaluateAsync<bool>(LiveOversizedPager).WaitAsync(ct))
                throw new InvalidOperationException("La page GLPI dépasse 1 000 lignes. Réduisez la taille de page dans GLPI.");
            visit = new(context, page, initial, scope, previous);
            return await read(visit);
        }
        finally
        {
            try
            {
                if (visit is { Searched: true, Presented: false, Page.IsClosed: false } && TargetUrlPolicy.SamePage(visit.Page.Url, source.AbsoluteUri))
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    if (await LiveScopeAsync(visit.Page, source, cleanup.Token) == visit.Scope)
                        await RestoreLibrarySearchAsync(visit.Restore, source, settings, _ => { }, cleanup.Token);
                }
            }
            catch (Exception ex) when (ex is PlaywrightException or InvalidOperationException or OperationCanceledException or TimeoutException)
            { Log?.Invoke("RELAIS · restauration du filtre GLPI non confirmée."); }
            finally { try { if (page != null && visit is not { Presented: true }) await CloseTicketFamilyAsync(page); } finally { _ticketReadGate.Release(); } }
        }
    }

    private Task<RelaisLivePage> SearchRelaisCoreAsync(AppSettings settings, RelaisLiveQuery query, string? cursor, string? showScope, CancellationToken ct, bool native = false)
    {
        var q = NormalizeLiveQuery(query);
        var source = new Uri(ObjectIdentity.Installation(settings.PortalUrl) + "/front/ticket.php");
        LiveContinuation? next = null;
        return VisitTicketListAsync(settings, source, async visit =>
        {
            if (showScope != null && showScope != visit.Scope || next != null && next.Scope != visit.Scope) throw new InvalidOperationException("Le périmètre de la recherche GLPI a changé.");
            var page = await ReadLiveListAsync(visit, settings, source, q, next, showScope is null, showScope is null, native, ct);
            if (cursor != null) _relaisContinuations.Remove(cursor);
            if (showScope != null)
            {
                await ShowBrowserAsync(visit.Page, ct); visit.Presented = true;
            }
            return page;
        }, ct, context =>
        {
            if (!string.IsNullOrEmpty(cursor) && (!_relaisContinuations.TryGetValue(cursor, out next) || next.Expires < DateTimeOffset.UtcNow
                || next.Query != q || !ReferenceEquals(next.Context, context))) throw new InvalidOperationException("La page suivante a expiré ou appartient à une autre recherche.");
        });
    }

    /// <summary>Several lists for one question, in turn, for as long as it asks for another one. Nobody continues them: a following page is
    /// remembered only for the searches that a person goes through.</summary>
    internal Task SearchRelaisListsAsync(AppSettings settings, IEnumerable<RelaisLiveQuery> queries, Action<RelaisLivePage> found, CancellationToken ct)
    {
        var source = new Uri(ObjectIdentity.Installation(settings.PortalUrl) + "/front/ticket.php");
        return VisitTicketListAsync(settings, source, async visit =>
        {
            foreach (var query in queries)
                found(await ObservedPageAsync(query, () => ReadLiveListAsync(visit, settings, source, NormalizeLiveQuery(query), null, false, true, true, ct), ct));
            return true;
        }, ct);
    }

    private async Task<RelaisLivePage> ReadLiveListAsync(LiveVisit visit, AppSettings settings, Uri source, RelaisLiveQuery q, LiveContinuation? next, bool continues, bool scoped, bool native, CancellationToken ct)
    {
        var page = visit.Page;
        var criteria = await ResolveLiveCriteriaAsync(q, visit.Initial, page, source, settings, visit.Scope, () => visit.Searched = true, ct);
        // A continuation must not silently lose a field or switch from a follow-up to a task.
        var textFields = criteria.Where(c => c.Group > 0).Select(c => c.Field + ":" + c.History).ToArray();
        if (next is not null && !textFields.SequenceEqual(next.TextFields))
            throw new InvalidOperationException("Les champs de recherche ont changé. Relancez la recherche.");
        var nativeStart = next?.NativeStart ?? 0; var start = next?.Start ?? 0;
        var view = visit.Previous.DefaultFilter ? "&nodefault=1" : "";
        string Address(int from) => source.AbsoluteUri + "?" + string.Join('&', LiveSearchPairs(criteria, from, q.PreferRecent)) + view;
        var url = Address(nativeStart);
        // GLPI keeps the size of its lists for the whole session. After a collection, one search would bring back a thousand tickets with their texts.
        if (q.Anywhere && visit.Previous.Limit > 0)
        {
            static string Size(int rows) => "&glpilist_limit=" + rows.ToString(CultureInfo.InvariantCulture);
            view += Size(AnywhereRows);
            var target = new UriBuilder(visit.Restore);
            target.Query = string.Join('&', TicketReferenceResolver.ParseQuery(target.Uri).Where(pair => pair.Key is not ("list_limit" or "glpilist_limit")).Select(pair => QueryPair(pair.Key, pair.Value))) + Size(visit.Previous.Limit);
            visit.Restore = target.Uri.AbsoluteUri;
        }
        visit.Searched = true; await LiveGotoAsync(page, Address(nativeStart), settings, ct);
        await CheckLiveScopeAsync(page, source, visit.Scope, ct);
        var data = await LiveResultsAsync(page, source, criteria, nativeStart, start, native ? RelaisNativePageCap : RelaisPageRows, ct);
        // Preserve the explicit retry message. Never request a second page after a resize.
        if (next != null && data.Size != next.PageSize)
            throw new InvalidOperationException("La taille des pages GLPI a changé. Relancez la recherche.");
        var pageNumber = next?.PageNumber ?? 1;
#if GLPI_PILOT_RUST
        RowSelection SelectRows() => RustInterop.Call<RowSelection>(new
        {
            kind = "glpiWindow", facts = new
            {
                start, page = pageNumber, data.Size, previousSize = next?.PageSize, data.Total,
                rows = data.Rows.Select(row => row.Id), seen = next?.Seen ?? [], native, continues
            }
        });
        var selection = SelectRows();
        var fill = selection.Fill;
#else
        var fill = !native && next != null && next.PageSize > RelaisPageRows && start + data.Rows.Count < data.Total
            ? RelaisPageRows - data.Rows.Count : 0;
#endif
        if (fill > 0)
        {
            // A native page may contain e.g. 30 rows while a Relais answer shows 25.
            // Complete the second slice with one additional native page, without skipping IDs.
            var additionalStart = start + data.Rows.Count;
            await LiveGotoAsync(page, Address(additionalStart), settings, ct);
            await CheckLiveScopeAsync(page, source, visit.Scope, ct);
            var more = await LiveResultsAsync(page, source, criteria, additionalStart, additionalStart, fill, ct);
            if (more.Total != data.Total || more.Size != data.Size || more.Rows.Select(r => r.Id).Intersect(data.Rows.Select(r => r.Id)).Any())
                throw new InvalidOperationException("Les résultats GLPI ont changé entre les deux pages. Relancez la recherche.");
            data.Rows.AddRange(more.Rows);
#if GLPI_PILOT_RUST
            selection = SelectRows();
            if (selection.Fill != 0) throw new InvalidOperationException("La deuxième page GLPI est incomplète.");
#endif
        }
#if GLPI_PILOT_RUST
        var fresh = selection.Keep.Select(i => data.Rows[i]).ToList();
        var resume = selection.Next;
        var resumeNative = selection.NativeStart;
#else
        // The native cursor advances by the raw page size. Never duplicate a ticket after a new arrival.
        var fresh = next is null ? data.Rows : data.Rows.Where(row => !next.Seen.Contains(row.Id)).ToList();
        int? resume = continues && pageNumber < RelaisMaximumPages && start + data.Rows.Count < data.Total ? start + data.Rows.Count : null;
        var resumeNative = resume.GetValueOrDefault() / data.Size * data.Size;
#endif
        var token = "";
        DateTimeOffset? cursorExpires = null;
        if (resume is int following)
        {
            foreach (var old in _relaisContinuations.Where(p => p.Value.Expires < DateTimeOffset.UtcNow).Select(p => p.Key).ToArray()) _relaisContinuations.Remove(old);
            if (_relaisContinuations.Count >= 16) _relaisContinuations.Remove(_relaisContinuations.Keys.First());
            token = Guid.NewGuid().ToString("N");
            var seen = next != null ? new HashSet<string>(next.Seen, StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
            seen.UnionWith(data.Rows.Select(r => r.Id));
            cursorExpires = next?.Expires ?? DateTimeOffset.UtcNow.AddMinutes(10);
            _relaisContinuations[token] = new(q, visit.Context, visit.Scope, data.Total, following, resumeNative,
                data.Size, pageNumber + 1, seen, cursorExpires.Value, textFields);
        }
        var stableScope = scoped ? await VerifiedObservedScopeAsync(page, source, visit.Scope, ct) : "";
        // Before the detailed lookup only an explicit UTC offset is unambiguous.
        for (var i = 0; i < fresh.Count; i++)
            fresh[i] = WithRelaisVersion(fresh[i], "", "");
        return new(data.Total, start, fresh, token, visit.Scope, url, DateTimeOffset.UtcNow)
        { PreviousTotal = next?.Total, AlreadyShown = data.Rows.Count - fresh.Count, StableScope = stableScope, CursorExpires = cursorExpires,
            Narrowed = data.Narrowed, SearchedDescription = criteria.Any(c => c.Field == "21"),
            SearchedHistory = criteria.Any(c => c.History.Length > 0) };
    }

    public Task<RelaisLiveDetail> ReadRelaisLiveTicketAsync(AppSettings settings, string id, string scope, CancellationToken ct) =>
        ReadRelaisLiveTicketAsync(settings, id, scope, ct, null);

    public async Task<RelaisLiveDetail> ReadRelaisLiveTicketAsync(AppSettings settings, string id, string scope, CancellationToken ct,
        Func<RelaisLiveHit, string, CancellationToken, Task<TicketDetailResult?>>? reuse,
        string sourceTimeZone = "", string sourceDateOrder = "")
    {
        try { return await ReadVerifiedTicketAsync(settings, id, scope, ct, reuse, sourceTimeZone, sourceDateOrder); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
            throw;
        }
    }

    /// <summary>Reads a ticket that a list has just shown, without searching for it again: the list told that this session sees it, and the page of
    /// the ticket proves that the session is still the same.</summary>
    internal async Task<RelaisLiveDetail> ReadRelaisListedTicketAsync(AppSettings settings, RelaisLivePage list, RelaisLiveHit hit, CancellationToken ct,
        Func<RelaisLiveHit, string, CancellationToken, Task<TicketDetailResult?>>? reuse, string sourceTimeZone, string sourceDateOrder)
    {
        try { return await ReadVerifiedTicketAsync(settings, hit.Id, list.Scope, ct, reuse, sourceTimeZone, sourceDateOrder, list with { Total = 1, Rows = [hit] }); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
            throw;
        }
    }

    // Whitespace may change across inline tags. Keep a character-to-node map for a native Range.
    // Require one original block, in one frame of this ticket, then recheck it immediately before selection.
    internal static async Task<bool> HighlightRelaisAsync(IPage page, RelaisAgentCitation source, string passage, CancellationToken ct)
    {
        const string script = """
            ({id,kind,author,date,anchor,quote,paint}) => {
              const ids = new URL(location.href).searchParams.getAll('id');
              if (ids.length!==1 || ids[0]!==id) return 0;
              const flat = x => x.replace(/\s+/g,' ').trim();
              const item = '.h_item,.timeline-item,[data-timeline-item]';
              const roots = [...document.querySelectorAll(item)].filter(e=>!e.parentElement.closest(item));
              const candidates = [];
              for (const root of roots) {
                const container=root.querySelector('.h_content,.timeline-content,.timeline-item-content')||root;
                const signature=[container.className,root.className,root.dataset.itemtype,root.dataset.type].join(' ');
                if (kind==='Solution'&&!/solution/i.test(signature) || kind==='Suivi'&&!/followup/i.test(signature) ||
                    kind==='Tâche'&&!/task/i.test(signature) || kind==='Description initiale'&&!/ITILContent|original-description/i.test(signature)) continue;
                if (date && flat(root.querySelector('.h_date,time,.timeline-date,[data-timeline-date]')?.innerText||'')!==flat(date)) continue;
                if (author && flat((root.querySelector('.h_user_name,.timeline-author,[data-timeline-author]')||root.querySelector('.h_user'))?.innerText||'').replace(/^Picture\s*/i,'')!==flat(author)) continue;
                candidates.push(container.querySelector('.rich_text_container,.timeline-item-content,.item_content,.timeline-content-body')||container);
              }
              if (!kind) candidates.push(...document.querySelectorAll('h1,td:not(.h_content),.form-field'));
              let chosen=null;
              for (const root of candidates) {
                if (!root.getClientRects().length || (!kind && root.closest(item) && !root.matches('.rich_text_container,.timeline-item-content,.item_content,.timeline-content-body'))) continue;
                let text='', pending=false;
                const map=[];
                function walk(n) {
                  if(n.nodeType===3){
                    for(let i=0;i<n.data.length;i++){
                      if(/\s/.test(n.data[i])) { pending=true; continue; }
                      if(pending&&text){text+=' ';map.push(null);}
                      pending=false; text+=n.data[i];map.push([n,i]);
                    }
                    return;
                  }
                  if(n.nodeType!==1||n.matches('script,style,input,select,textarea,button,[contenteditable=true],[hidden],[aria-hidden=true],.h_controls,.read_more,.edit_item_content,.timeline_form'))return;
                  const style=getComputedStyle(n);
                  if(style.display==='none'||style.visibility==='hidden')return;
                  const block=/^(?:BR|P|DIV|SECTION|ARTICLE|LI|DT|DD|TR|H[1-6])$/.test(n.tagName);
                  if(block)pending=true;
                  for(const child of n.childNodes)walk(child);
                  if(block)pending=true;
                }
                walk(root);
                const full=flat(anchor), wanted=flat(quote), at=text.indexOf(wanted);
                if(!wanted||!full||!text.includes(full)||at<0||!full.includes(wanted))continue;
                if(kind&&text!==full&&!(anchor.length>=800&&text.startsWith(full)))continue;
                if(chosen||text.indexOf(wanted,at+1)>=0)return 2;
                const start=map[at],end=map[at+wanted.length-1];
                if(!start||!end)return 0;
                chosen=document.createRange();
                chosen.setStart(start[0],start[1]);chosen.setEnd(end[0],end[1]+1);
              }
              if(!chosen||!chosen.getClientRects().length)return 0;
              if(paint){
                const selection=window.getSelection();
                selection.removeAllRanges();selection.addRange(chosen);
                chosen.startContainer.parentElement.scrollIntoView({block:'center'});
                const rect=chosen.getBoundingClientRect();
                if(rect.top<0||rect.top>innerHeight)window.scrollBy(0,rect.top-innerHeight/3);
              }
              return 1;
            }
            """;
        var snapshot = source.Context;
        var anchor = snapshot is { Anchor.Length: > 0 } ? snapshot.Anchor : source.Text;
        if (!anchor.Contains(passage, StringComparison.Ordinal)) return false;
        Task<int> Find(IFrame frame, bool paint) => frame.EvaluateAsync<int>(script, new
        {
            id = source.TicketId, kind = snapshot?.Event ?? (source.VerifiedSolution ? "Solution" : ""),
            author = snapshot?.Author ?? "", date = snapshot?.Date ?? "", anchor, quote = passage, paint
        }).WaitAsync(ct);
        IFrame? selected = null;
        try
        {
            foreach (var frame in page.Frames.Where(frame => TargetUrlPolicy.IncludesSearch(frame.Url, source.Url)))
            {
                var count = await Find(frame, false);
                if (count > 1 || count > 0 && selected is not null) return false;
                if (count == 1) selected = frame;
            }
            return selected is not null && TargetUrlPolicy.IncludesSearch(selected.Url, source.Url) && await Find(selected, true) == 1;
        }
        catch (PlaywrightException) { return false; }
    }

    internal static string Dispute(string kind, string text, string info)
    {
        if (kind is not ("Solution" or "Suivi" or "Validation" or "Événement" or "Tâche")) return "";
        if (kind is "Suivi" or "Tâche") text = RelaisAdministrativeClosure.WithoutReopenInvitation(text);
        // The text of a solution can itself describe the original fault. Use its explicit
        // rejection or status, not generic failure words from the incident description.
        var normalized = DashboardService.Normalize(text + " " + info);
        if (kind == "Solution" && !Regex.IsMatch(normalized, @"\b(?:solution (?:refusee|rejetee|invalidee|inefficace)|(?:refus|rejet) de la solution)\b"))
            normalized = DashboardService.Normalize(info);
        if (Regex.IsMatch(normalized, @"\b(?:(?:ticket |incident )(?:reouvert|rouvert)|reouverture|reouvrir le ticket|rouvrir le ticket|reopened)\b"))
            return "Réouverture signalée";
        if (kind is "Suivi" or "Tâche" && RelaisHistoryProof.ReportsFailure(text))
            return "Panne toujours signalée";
        if (Regex.IsMatch(normalized, @"\b(?:(?:probleme|incident|panne|dysfonctionnement|erreur|blocage) (?:est )?(?:(?:toujours|encore|a nouveau|de nouveau) )?(?:present\w*|la|revenu\w*|d actualite|persiste\w*|subsiste\w*|reappar\w*|perdure\w*)|toujours (?:ko|hs|impossible|la meme panne)|(?:ca|cela) (?:ne )?(?:va|marche|fonctionne) (?:toujours )?pas|(?:test|connexion|acces) (?:toujours )?ko)\b"))
            return "Panne toujours signalée";
        if (Regex.IsMatch(normalized, @"\b(?:solution (?:refusee|rejetee|invalidee|inefficace)|(?:refus|rejet) de la solution|(?:probleme|incident) (?:non resolu|persiste|revient)|(?:toujours|encore) (?:en panne|bloque|la meme erreur)|(?:ne )?(?:fonctionne|marche) (?:toujours )?(?:pas|plus)|aucune amelioration|recidive|rechute|non corrige|echec du correctif|not resolved|still fails)\b")
            || kind == "Solution" && Regex.IsMatch(DashboardService.Normalize(info), @"\b(?:refusee?|rejetee?|rejected|refused)\b"))
            return "Résolution contestée";
        return "";
    }

    internal static void ResolveObjections(List<RelaisLiveEvidence> timeline, bool partial)
    {
#if GLPI_PILOT_RUST
        var matches = RustInterop.Objections(timeline.Select(e => new
        {
            solution = e.IsSolution, objection = e.Reserve.Length > 0,
            ticks = TicketReadingService.TryDate(e.Date, out var date) ? date.Ticks : (long?)null
        }));
        if (matches.Length != timeline.Count) throw new InvalidDataException("Chronologie GLPI incohérente.");
        RelaisLiveEvidence? Objection(int i) => matches[i] == 0 ? null : timeline[matches[i] - 1];
#else
        var objections = timeline.Where(e => e.Reserve.Length > 0 && !e.IsSolution).ToList();
        RelaisLiveEvidence? Objection(int i)
        {
            var dated = TicketReadingService.TryDate(timeline[i].Date, out var done);
            return objections.FirstOrDefault(e => !dated || !TicketReadingService.TryDate(e.Date, out var reported) || reported >= done);
        }
#endif
        for (var i = 0; i < timeline.Count; i++)
        {
            var fix = timeline[i];
            if (!fix.IsSolution) continue;
            var reason = fix.Reserve;
            if (Objection(i) is { } other)
            {
                var dated = TicketReadingService.TryDate(fix.Date, out var done);
                var compared = TicketReadingService.TryDate(other.Date, out var reported);
                reason = other.Reserve + (dated && compared && reported > done
                    ? " · suivi du " + other.Date + " après la solution du " + fix.Date
                    : " · ordre des événements incertain");
            }
            if (partial && reason.Length == 0) reason = "Chronologie tronquée · issue à vérifier";
            if (reason.Length > 0) timeline[i] = fix with
            {
                Label = "Solution contestée · " + reason, Reserve = reason, IsSolution = false, PublicSolution = false
            };
        }
    }

    internal static IEnumerable<RelaisLiveEvidence> TimelineExcerpts(List<RelaisLiveEvidence> timeline)
    {
#if GLPI_PILOT_RUST
        var position = RustInterop.Call<int[]>(new
        {
            kind = "glpiExcerpts", events = timeline.Select(e => new
            {
                remedy = e.VerifiedRemedy, ticks = RelaisPrecedentEvidence.EvidenceDate(e).Ticks,
                history = e.HistoryResolution, disputed = e.Reserve.Length > 0
            })
        });
        return position.Select(i => timeline[i]);
#else
        return timeline.OrderByDescending(e => e.VerifiedRemedy)
            .ThenByDescending(RelaisPrecedentEvidence.EvidenceDate)
            .ThenByDescending(e => e.HistoryResolution)
            .ThenByDescending(e => e.Reserve.Length > 0).Take(40);
#endif
    }

    private async Task<RelaisLiveDetail> ReadVerifiedTicketAsync(AppSettings settings, string id, string scope, CancellationToken ct,
        Func<RelaisLiveHit, string, CancellationToken, Task<TicketDetailResult?>>? reuse, string sourceTimeZone, string sourceDateOrder, RelaisLivePage? listed = null)
    {
        id = TicketReferenceResolver.ReadId(id);
        var result = listed ?? await SearchRelaisLiveAsync(settings, new(TicketId: id), null, ct);
        if (scope.Length != 0 && scope != result.Scope) throw new InvalidOperationException("Le périmètre du ticket GLPI a changé.");
        if (result.Total != 1 || result.Rows.Count != 1 || result.Rows[0].Id != id)
            throw new InvalidOperationException("Ticket absent du périmètre GLPI actif.");
        var uri = new Uri(ObjectIdentity.Installation(settings.PortalUrl) + "/front/ticket.php");
        var hit = WithRelaisVersion(result.Rows[0], sourceTimeZone, sourceDateOrder);
        var ticket = new TicketReference(id, hit.Url);
        await _ticketReadGate.WaitAsync(ct);
        var readWatch = System.Diagnostics.Stopwatch.StartNew();
        IPage? page = null;
        try
        {
            if (!HasMatchingBrowserContext(settings) || _context is null) throw new InvalidOperationException("La session GLPI a changé.");
            page = await LiveNewPageAsync(_context, ct); OwnTicketPage(page);
            await QuietAsync(page, ticket.Url, ct);
            await LiveGotoAsync(page, FormTabUrl(ticket.Url), settings, ct); EnsureTicketPageIdentity(page, ticket);
            await CheckLiveScopeAsync(page, uri, result.Scope, ct);
            var limited = settings.Copy(); limited.TimeoutSeconds = Math.Clamp(settings.DetailTimeoutSeconds, 5, 45);
            _ticketDetailTimeoutMilliseconds = limited.TimeoutSeconds * 1000;
            var options = new TicketDetailSettings { MaxRowsPerSection = Math.Clamp(settings.TicketDetails.MaxRowsPerSection, 1, 100000) };
            var loaded = await WaitForTicketAsync(page, ticket, limited, options, null, ct, openOwnForm: true);
            EnsureTicketPageIdentity(loaded.Page, ticket);
            await CheckLiveScopeAsync(loaded.Page, uri, result.Scope, ct);
            var inventory = await ReadLibraryTabInventoryAsync(loaded.Page, ticket, ct);
            var tabs = inventory.Any(i => i.Discovered > 0) ? await DiscoverTicketTabsAsync(loaded.Page, ticket, ct) : new List<TicketDetailTab>();
            if (FormTab(tabs) is { IsActive: false } home)
            {
                if ((await OpenTicketReadTabAsync(loaded.Page, ticket, home.Selector, ct)).Length != 0)
                    throw new InvalidOperationException("La fiche principale de ce ticket est inaccessible.");
                loaded = await WaitForTicketAsync(loaded.Page, ticket, limited, options, null, ct);
                EnsureTicketPageIdentity(loaded.Page, ticket);
                await CheckLiveScopeAsync(loaded.Page, uri, result.Scope, ct);
                inventory = await ReadLibraryTabInventoryAsync(loaded.Page, ticket, ct);
                tabs = await DiscoverTicketTabsAsync(loaded.Page, ticket, ct);
            }
            var verifiedTabs = RelaisInventoryMatches(inventory, tabs) && FormTab(tabs) is not { IsActive: false };
            var stable = result.StableScope;
            if (!loaded.Inspections.Any(i => i.Inspection.Ready && i.Inspection.IdentityConfirmed)
                || stable.Length == 0 || await VerifiedObservedScopeAsync(loaded.Page, uri, result.Scope, ct) != stable)
                stable = "";
            var title = loaded.Inspections.Where(i => i.Inspection.Ready).Select(i => i.Inspection.Title).FirstOrDefault(t => t.Length > 0) ?? "";
            TicketDetailResult? read = null;
            if (reuse != null && verifiedTabs && stable.Length > 0 && hit.LastModifiedAt is { } version && version < result.ObservedAt)
            {
                var previous = await reuse(hit, stable, ct);
                if (previous != null && ReusableRelaisDetail(previous, ticket, title, version, tabs, loaded.Inspections))
                    read = previous;
            }
            var reused = read != null;
            read ??= await ReadRelaisContentsAsync(loaded, ticket, title, tabs, uri, result.Scope, settings, options, ct);
            if (!verifiedTabs) read.Warnings.Add("Inventaire initial des onglets non confirmé.");
            var evidence = new List<RelaisLiveEvidence>(); var problem = "";
            if (read.Title.Length > 0) evidence.Add(new("Titre", read.Title));
            // Look at every visible event before bounding the extracts. A rejection can precede
            // the fix in DOM order or sit beyond the first twelve rows. Never infer time from position.
            var timeline = new List<RelaisLiveEvidence>();
            string location = "", equipment = "", environment = "";
            foreach (var section in read.Sections)
            foreach (var row in section.Data.Rows)
            {
                if (problem.Length == 0) problem = RelaisTicketView.Described(section.Kind, row);
                string Get(string name) => section.Data.Headers.IndexOf(name) is var i && i >= 0 && i < row.Length ? row[i].Trim() : "";
                var kind = section.Kind == "timeline" ? Get("Type") : "";
                var solution = kind == "Solution";
                var body = Get("Contenu");
                var text = solution ? body : string.Join(" · ", row.Where(v => !string.IsNullOrWhiteSpace(v)));
                if (text.Length == 0) continue;
                if (section.Kind == "fields" && row.Length >= 2 && row[1].Length is > 0 and <= 100)
                {
                    switch (DashboardService.Normalize(row[0]))
                    {
                        case "lieu": case "localisation": case "site": case "location": location = row[1]; break;
                        case "materiel": case "element associe": case "equipement": equipment = row[1]; break;
                        case "environnement": case "version": case "systeme d exploitation": environment = row[1]; break;
                    }
                }
                // Classify the entire body before clipping it for display.
                var administrative = solution && RelaisAdministrativeClosure.Only(body);
                var remedy = solution && !administrative;
                var visibility = Get("Visibilité");
                var infos = Get("Informations");
                // The private mark may only be among the information: it counts as much as in its own column.
                if (visibility.Length == 0 && TicketLibrarySearch.IsWithheld(row)) visibility = "Privée";
                var item = new RelaisLiveEvidence(administrative ? "Clôture administrative" : solution ? "Solution" : section.Name,
                    text[..Math.Min(text.Length, RelaisEvidenceCharacters)], remedy,
                    remedy && TicketLibrarySearch.IsExplicitlyPublicSolution(section.Data.Headers, row))
                {
                    AdministrativeClosure = administrative,
                    SessionHistory = body.Length is > 0 and <= RelaisEvidenceCharacters && TicketLibrarySearch.IsSharedHistory(section.Data.Headers, row),
                    Event = kind, Date = Get("Date"), Author = Get("Auteur"), Visibility = visibility,
                    Body = body[..Math.Min(body.Length, RelaisEvidenceCharacters)],
                    Reserve = administrative ? "" : Dispute(kind, body, infos)
                };
                if (kind.Length > 0) timeline.Add(item);
                else if (evidence.Count < 40) evidence.Add(item);
            }
            EnsureTicketPageIdentity(loaded.Page, ticket); await CheckLiveScopeAsync(loaded.Page, uri, result.Scope, ct);
            if (stable.Length > 0 && await VerifiedObservedScopeAsync(loaded.Page, uri, result.Scope, ct) != stable)
                throw new InvalidOperationException("L’identité ou les droits GLPI ont changé pendant la lecture.");
            var partial = read.Warnings.Count > 0 || read.Tabs.Any(t => !t.Loaded) || read.Sections.Any(s => s.Kind == "timeline" && (!s.Data.Complete || s.Data.Warnings.Any(w =>
                w.Contains("masqu", StringComparison.OrdinalIgnoreCase) || w.Contains("limite", StringComparison.OrdinalIgnoreCase))));
            ResolveObjections(timeline, partial);
            // Evaluate the complete timeline, including objections outside the displayed excerpts.
            if (!partial && LibraryCollectionScopePlanner.ParseStatusCode(hit.Status) is 5 or 6)
                IdentifyHistoryResolutions(timeline);
            // Bound display only after classifying the complete timeline.
            // A confirmed follow-up is as strong as a Solution and should not
            // disappear under the display cap just because of its GLPI type.
            var ordered = TimelineExcerpts(timeline);
            evidence = evidence.Where(e => e.Label == "Titre").Concat(ordered).Concat(evidence.Where(e => e.Label != "Titre")).Take(40).ToList();
            if (evidence.Count == 0) throw new InvalidOperationException("Aucune donnée de fiche visible pour ce ticket GLPI.");
            var reserve = timeline.Any(e => e.VerifiedRemedy) ? "" : timeline.FirstOrDefault(e => e.Event == "Solution" && e.Reserve.Length > 0)?.Reserve ?? "";
            var solutionRead = evidence.Any(item => item.VerifiedRemedy && item.Reserve.Length == 0);
            var administrativeOnly = !solutionRead && timeline.Any(item => item.AdministrativeClosure);
            RelaisTurnFacts.Current?.RecordPhase("read", readWatch.ElapsedMilliseconds);
            RelaisTurnFacts.Current?.Read(id, solutionRead, administrativeOnly, evidence.Any(item => item.HistoryResolution));
            if (solutionRead) RelaisTurnFacts.Current?.MarkFirstUseful();
            RelaisJournal.Note("glpi-fiche", () => new { numero = id, rubriques = evidence.Count, solution = solutionRead, clotureAdministrative = administrativeOnly, duree = readWatch.ElapsedMilliseconds });
            return new(id, ticket.Url, result.Scope, evidence, DateTimeOffset.UtcNow)
            { Problem = problem, Location = location, Equipment = equipment, Environment = environment, Reserve = reserve,
                Hit = hit, StableScope = stable, Document = read, Reused = reused };
        }
        finally { try { if (page != null) await CloseTicketFamilyAsync(page); } finally { _ticketReadGate.Release(); } }
    }
}
