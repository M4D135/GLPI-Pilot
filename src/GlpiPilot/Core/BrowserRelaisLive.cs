using System.Globalization;
using System.IO;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed record RelaisLiveQuery(string Text = "", int? StatusCode = null, string TicketId = "", string DateFrom = "",
    string DateTo = "", int? Priority = null, string Technician = "", string Group = "", string Entity = "", string Category = "", string StatusGroup = "", bool Description = false);
public sealed record RelaisLiveHit(string Id, string Title, string Status, string Url);
public sealed record RelaisLivePage(int Total, int Start, IReadOnlyList<RelaisLiveHit> Rows, string NextCursor,
    string Scope, string SourceUrl, DateTimeOffset ObservedAt)
{
    public int? PreviousTotal { get; init; }
    public int AlreadyShown { get; init; }
}
public sealed record RelaisLiveEvidence(string Label, string Text, bool IsSolution = false, bool PublicSolution = false);
public sealed record RelaisLiveDetail(string Id, string Url, string Scope, IReadOnlyList<RelaisLiveEvidence> Evidence, DateTimeOffset ObservedAt)
{
    /// <summary>The problem as its requester described it, empty when the ticket shows no description.</summary>
    public string Problem { get; init; } = "";
}

public sealed partial class BrowserService
{
    internal const int RelaisPageRows = 25, RelaisNativePageCap = 1000, RelaisMaximumPages = 10, RelaisEvidenceCharacters = 800;
    private sealed record LiveCriterion(string Field, string Operator, string Value, string Link = "AND", string Label = "");
    private sealed record LiveContinuation(RelaisLiveQuery Query, IBrowserContext Context, string Scope, int Total, int Start,
        int NativeStart, int PageSize, int PageNumber, HashSet<string> Seen, DateTimeOffset Expires);
    private sealed record LiveRows(int Total, int Size, List<RelaisLiveHit> Rows);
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
        var normalized = q with { Text = LiveInput(q.Text, 200), TicketId = id.Length == 0 ? "" : TicketReferenceResolver.NormalizeId(id),
            Group = LiveInput(q.Group, 200), Entity = LiveInput(q.Entity, 200), Category = LiveInput(q.Category, 200), Technician = LiveInput(q.Technician, 200),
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
            throw new InvalidOperationException("La session, son profil ou ses entités GLPI ne sont pas vérifiables.");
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

    private async Task<IPage> LiveNewPageAsync(IBrowserContext context, CancellationToken ct)
    {
        var pending = context.NewPageAsync();
        try { return await pending.WaitAsync(ct); }
        catch (OperationCanceledException) { _ = CloseLateTicketPageAsync(pending); throw; }
    }

    private static async Task LiveGotoAsync(IPage page, string address, AppSettings settings, CancellationToken ct)
    {
        var response = await page.GotoAsync(address, new() { WaitUntil = WaitUntilState.DOMContentLoaded,
            Timeout = Math.Clamp(settings.ListTimeoutSeconds, 5, 120) * 1000 }).WaitAsync(ct);
        if (response is { Status: >= 400 }) throw new InvalidOperationException("GLPI a refusé la lecture ou la ressource est absente.");
    }

    public async Task<RelaisLivePage> SearchRelaisLiveAsync(AppSettings settings, RelaisLiveQuery query, string? cursor, CancellationToken ct)
    {
        RelaisLivePage page;
        try { page = await SearchRelaisCoreAsync(settings, query, cursor, null, ct); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
            throw;
        }
        RelaisTurnFacts.Current?.Search(query.TicketId.Length > 0, page.Total);
        RelaisJournal.Note("glpi-recherche", () => new { demande = query, total = page.Total, tickets = page.Rows.Take(RelaisJournal.Listed).Select(hit => new { numero = hit.Id, titre = hit.Title, statut = hit.Status }) });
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

    private async Task<RelaisLivePage> SearchRelaisCoreAsync(AppSettings settings, RelaisLiveQuery query, string? cursor, string? showScope, CancellationToken ct)
    {
        var q = NormalizeLiveQuery(query);
        var source = new Uri(ObjectIdentity.Installation(settings.PortalUrl) + "/front/ticket.php");
        await _ticketReadGate.WaitAsync(ct);
        IPage? page = null; string restore = "", originalScope = ""; bool searched = false, presented = false;
        try
        {
            if (!HasMatchingBrowserContext(settings)) await EnsureBrowserContextAsync(settings, ct, background: true);
            var context = _context ?? throw new InvalidOperationException("Ouvrez une session GLPI.");
            LiveContinuation? next = null;
            if (!string.IsNullOrEmpty(cursor) && (!_relaisContinuations.TryGetValue(cursor, out next) || next.Expires < DateTimeOffset.UtcNow
                || next.Query != q || !ReferenceEquals(next.Context, context))) throw new InvalidOperationException("La page suivante a expiré ou appartient à une autre recherche.");
            var active = ActivePage ?? context.Pages.FirstOrDefault(p => CanUseCollectionPage(p) && TargetUrlPolicy.SamePage(p.Url, source.AbsoluteUri));
            page = await LiveNewPageAsync(context, ct); OwnTicketPage(page);
            var initial = active != null && TargetUrlPolicy.SamePage(active.Url, source.AbsoluteUri) ? active : page;
            if (initial == page) await LiveGotoAsync(page, source.AbsoluteUri, settings, ct);
            originalScope = await LiveScopeAsync(initial, source, ct);
            if (showScope != null && showScope != originalScope || next != null && next.Scope != originalScope) throw new InvalidOperationException("Le périmètre de la recherche GLPI a changé.");
            var previous = await ReadLibraryIndexDomAsync(initial, source, "reset", ct);
            if (!previous.Ready || previous.RestoreUrl.Length == 0)
                throw new InvalidOperationException("Le filtre natif précédent ne peut pas être conservé. Ouvrez la liste des tickets dans GLPI.");
            restore = previous.RestoreUrl;
            if (await initial.EvaluateAsync<bool>(LiveOversizedPager).WaitAsync(ct))
                throw new InvalidOperationException("La page GLPI dépasse 1 000 lignes. Réduisez la taille de page dans GLPI.");
            var criteria = await ResolveLiveCriteriaAsync(q, initial, page, source, settings, originalScope, () => searched = true, ct);
            var nativeStart = next?.NativeStart ?? 0; var start = next?.Start ?? 0;
            var pairs = new List<string> { "reset=reset", "is_deleted=0", "as_map=0", "browse=0", "start=" + nativeStart.ToString(CultureInfo.InvariantCulture) };
            for (int i = 0; i < criteria.Count; i++)
            {
                var prefix = "criteria[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                var c = criteria[i];
                pairs.Add(QueryPair(prefix + "[field]", c.Field)); pairs.Add(QueryPair(prefix + "[searchtype]", c.Operator));
                pairs.Add(QueryPair(prefix + "[value]", c.Value)); if (i > 0) pairs.Add(QueryPair(prefix + "[link]", c.Link));
            }
            var url = source.AbsoluteUri + "?" + string.Join('&', pairs);
            searched = true; await LiveGotoAsync(page, url, settings, ct);
            await CheckLiveScopeAsync(page, source, originalScope, ct);
            var data = await LiveResultsAsync(page, source, criteria, nativeStart, start, RelaisPageRows, ct);
            if (next != null && next.PageSize > RelaisPageRows && data.Rows.Count < RelaisPageRows && start + data.Rows.Count < data.Total)
            {
                // A native page may contain e.g. 30 rows while a Relais answer shows 25.
                // Complete the second slice with one additional native page, without skipping IDs.
                var additionalStart = start + data.Rows.Count;
                var followingPairs = pairs.Select(p => p.StartsWith("start=", StringComparison.Ordinal)
                    ? "start=" + additionalStart.ToString(CultureInfo.InvariantCulture) : p);
                await LiveGotoAsync(page, source.AbsoluteUri + "?" + string.Join('&', followingPairs), settings, ct);
                await CheckLiveScopeAsync(page, source, originalScope, ct);
                var more = await LiveResultsAsync(page, source, criteria, additionalStart, additionalStart, RelaisPageRows - data.Rows.Count, ct);
                if (more.Total != data.Total || more.Size != data.Size || more.Rows.Select(r => r.Id).Intersect(data.Rows.Select(r => r.Id)).Any())
                    throw new InvalidOperationException("Les résultats GLPI ont changé entre les deux pages. Relancez la recherche.");
                data.Rows.AddRange(more.Rows);
            }
            if (next != null && data.Size != next.PageSize)
                throw new InvalidOperationException("La taille des pages GLPI a changé. Relancez la recherche.");
            // The native cursor advances by the raw page size. Never duplicate a ticket after a new arrival.
            var fresh = next is null ? data.Rows : data.Rows.Where(row => !next.Seen.Contains(row.Id)).ToList();
            var token = "";
            var pageNumber = next?.PageNumber ?? 1;
            if (showScope == null && pageNumber < RelaisMaximumPages && start + data.Rows.Count < data.Total)
            {
                foreach (var old in _relaisContinuations.Where(p => p.Value.Expires < DateTimeOffset.UtcNow).Select(p => p.Key).ToArray()) _relaisContinuations.Remove(old);
                if (_relaisContinuations.Count >= 16) _relaisContinuations.Remove(_relaisContinuations.Keys.First());
                token = Guid.NewGuid().ToString("N"); var following = start + data.Rows.Count;
                var seen = next != null ? new HashSet<string>(next.Seen, StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
                seen.UnionWith(data.Rows.Select(r => r.Id));
                _relaisContinuations[token] = new(q, context, originalScope, data.Total, following, following / data.Size * data.Size,
                    data.Size, pageNumber + 1, seen, next?.Expires ?? DateTimeOffset.UtcNow.AddMinutes(10));
            }
            if (cursor != null) _relaisContinuations.Remove(cursor);
            if (showScope != null)
            {
                await ShowBrowserAsync(page, ct); presented = true;
            }
            return new(data.Total, start, fresh, token, originalScope, url, DateTimeOffset.UtcNow)
            { PreviousTotal = next?.Total, AlreadyShown = data.Rows.Count - fresh.Count };
        }
        finally
        {
            try
            {
                if (searched && !presented && page is { IsClosed: false } && restore.Length > 0 && TargetUrlPolicy.SamePage(page.Url, source.AbsoluteUri))
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    if (await LiveScopeAsync(page, source, cleanup.Token) == originalScope)
                        await RestoreLibrarySearchAsync(restore, source, settings, _ => { }, cleanup.Token);
                }
            }
            catch (Exception ex) when (ex is PlaywrightException or InvalidOperationException or OperationCanceledException or TimeoutException)
            { Log?.Invoke("RELAIS · restauration du filtre GLPI non confirmée."); }
            finally { try { if (page != null && !presented) await CloseTicketFamilyAsync(page); } finally { _ticketReadGate.Release(); } }
        }
    }

    public async Task<RelaisLiveDetail> ReadRelaisLiveTicketAsync(AppSettings settings, string id, string scope, CancellationToken ct)
    {
        try { return await ReadVerifiedTicketAsync(settings, id, scope, ct); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
            throw;
        }
    }

    private async Task<RelaisLiveDetail> ReadVerifiedTicketAsync(AppSettings settings, string id, string scope, CancellationToken ct)
    {
        id = TicketReferenceResolver.NormalizeId(id);
        var result = await SearchRelaisLiveAsync(settings, new(TicketId: id), null, ct);
        if (scope.Length != 0 && scope != result.Scope) throw new InvalidOperationException("Le périmètre du ticket GLPI a changé.");
        if (result.Total != 1 || result.Rows.Count != 1 || result.Rows[0].Id != id)
            throw new InvalidOperationException("Ticket absent du périmètre GLPI actif.");
        var uri = new Uri(ObjectIdentity.Installation(settings.PortalUrl) + "/front/ticket.php");
        var ticket = new TicketReference(id, result.Rows[0].Url);
        await _ticketReadGate.WaitAsync(ct);
        IPage? page = null;
        try
        {
            if (!HasMatchingBrowserContext(settings) || _context is null) throw new InvalidOperationException("La session GLPI a changé.");
            page = await LiveNewPageAsync(_context, ct); OwnTicketPage(page);
            await LiveGotoAsync(page, ticket.Url, settings, ct); EnsureTicketPageIdentity(page, ticket);
            await CheckLiveScopeAsync(page, uri, result.Scope, ct);
            var limited = settings.Copy(); limited.TimeoutSeconds = Math.Clamp(settings.DetailTimeoutSeconds, 5, 45);
            _ticketDetailTimeoutMilliseconds = limited.TimeoutSeconds * 1000;
            var loaded = await WaitForTicketAsync(page, ticket, limited, new TicketDetailSettings(), null, ct, openOwnForm: false);
            var evidence = new List<RelaisLiveEvidence>(); var problem = "";
            var read = new TicketDetailResult { Ticket = ticket };
            foreach (var item in loaded.Inspections.Where(i => i.Inspection.Ready))
            {
                if (item.Inspection.Title.Length > 0 && evidence.Count == 0) evidence.Add(new("Titre", item.Inspection.Title));
                foreach (var sec in item.Inspection.Sections.Take(10 - read.Sections.Count))
                    await AddTicketSectionAsync(loaded.Page, ticket, read, item.Frame, new() { Name = sec.Name, Selector = sec.Selector, Kind = sec.Kind }, 12, null, ct);
            }
            foreach (var section in read.Sections)
            foreach (var row in section.Data.Rows)
            {
                if (problem.Length == 0) problem = RelaisTicketView.Described(section.Kind, row);
                var headers = section.Data.Headers;
                var type = headers.IndexOf("Type"); var body = headers.IndexOf("Contenu");
                var solution = section.Kind == "timeline" && type >= 0 && type < row.Length && DashboardService.Normalize(row[type]) == "solution"
                    && body >= 0 && body < row.Length;
                var text = solution ? row[body] : string.Join(" · ", row.Where(v => !string.IsNullOrWhiteSpace(v)));
                if (text.Length != 0 && evidence.Count < 40)
                    evidence.Add(new(solution ? "Solution" : section.Name, text[..Math.Min(text.Length, RelaisEvidenceCharacters)],solution,
                        solution && TicketLibrarySearch.IsExplicitlyPublicSolution(headers,row)));
            }
            EnsureTicketPageIdentity(loaded.Page, ticket); await CheckLiveScopeAsync(loaded.Page, uri, result.Scope, ct);
            if (evidence.Count == 0) throw new InvalidOperationException("Aucune donnée de fiche visible pour ce ticket GLPI.");
            // A reopened case is useful context but cannot certify success on its own.
            var disputed = evidence.Any(e => !e.IsSolution && System.Text.RegularExpressions.Regex.IsMatch(
                DashboardService.Normalize(e.Text), @"\b(?:ticket rouvert|ticket reouvert|solution refusee|solution rejetee|reouverture du ticket|probleme non resolu)\b"));
            if (disputed)
                for (int i = 0; i < evidence.Count; i++)
                    if (evidence[i].IsSolution) evidence[i] = evidence[i] with { Label = "Solution contestée · issue à vérifier", IsSolution = false, PublicSolution = false };
            RelaisTurnFacts.Current?.Read(id);
            RelaisJournal.Note("glpi-fiche", () => new { numero = id, rubriques = evidence.Count, solution = evidence.Any(item => item.IsSolution) });
            return new(id, ticket.Url, result.Scope, evidence, DateTimeOffset.UtcNow) { Problem = problem };
        }
        finally { try { if (page != null) await CloseTicketFamilyAsync(page); } finally { _ticketReadGate.Release(); } }
    }
}
