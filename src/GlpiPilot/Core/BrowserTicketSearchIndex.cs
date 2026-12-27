using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    private static List<string> IndexSearchPairs(IReadOnlyList<LiveCriterion> criteria, int start, bool noDefault)
#if GLPI_PILOT_RUST
        => RustSearchPairs(criteria, start, noDefault ? "indexNoDefault" : "index");
#else
        => IndexSearchPairsReference(criteria, start, noDefault);
#endif

    private static List<string> IndexSearchPairsReference(IReadOnlyList<LiveCriterion> criteria, int start, bool noDefault)
    {
        var pairs = new List<string> { "reset=reset", "is_deleted=0", "as_map=0", "browse=0", "sort=2", "order=ASC", "start=" + start.ToString(CultureInfo.InvariantCulture) };
        if (noDefault) pairs.Add("nodefault=1");
        for (int i = 0; i < criteria.Count; i++)
        {
            var prefix = "criteria[" + i.ToString(CultureInfo.InvariantCulture) + "]"; var criterion = criteria[i];
            pairs.Add(QueryPair(prefix + "[field]", criterion.Field)); pairs.Add(QueryPair(prefix + "[searchtype]", criterion.Operator));
            pairs.Add(QueryPair(prefix + "[value]", criterion.Value)); if (i > 0) pairs.Add(QueryPair(prefix + "[link]", criterion.Link));
        }
        return pairs;
    }

    /// <summary>A durable account/profile/entity fingerprint; unlike a live citation it survives a browser restart.</summary>
    public async Task<string> ReadTicketSearchIndexScopeAsync(AppSettings settings, CancellationToken ct, bool history = false)
    {
        var scopes = await ReadTicketSearchScopesAsync(settings, ct, history);
        if (history && scopes.History.Length == 0)
            throw new TicketSyncScopeException("GLPI ne confirme pas le compte, le profil et les entités pour la synchronisation.");
        return history ? scopes.History : scopes.Titles;
    }

    // Keep the manual title index compatible. Its legacy scope may be usable
    // when the account/profile/entity proof needed for full tickets is absent.
    public async Task<(string Titles, string History)> ReadTicketSearchScopesAsync(AppSettings settings,
        CancellationToken ct, bool includeHistory = true)
    {
        var source = new Uri(ObjectIdentity.Installation(settings.PortalUrl) + "/front/ticket.php");
        await _ticketReadGate.WaitAsync(ct); IPage? page = null;
        try
        {
            if (!HasMatchingBrowserContext(settings) || _context is null) throw new InvalidOperationException("Ouvrez la session GLPI de cette installation pour consulter son index.");
            page = await LiveNewPageAsync(_context, ct); OwnTicketPage(page);
            await LibraryCollectionPacer.BeforeNavigationAsync(ct);
            if (includeHistory) await NavigateTicketSyncAsync(page, source, source.AbsoluteUri, settings, false, ct);
            else await LiveGotoAsync(page, source.AbsoluteUri, settings, ct);
            var liveScope = await LiveScopeAsync(page, source, ct);
            var dom = await SearchIndexContextAsync(page, source, ct);
            var titles = await SearchIndexScopeAsync(page, source, dom.Scope, ct);
            var history = includeHistory ? await SearchIndexScopeAsync(page, source, dom.Scope, ct, true, liveScope) : "";
            return (titles, history);
        }
        finally { try { if (page != null) await CloseTicketFamilyAsync(page); } finally { _ticketReadGate.Release(); } }
    }

    /// <summary>One bounded native page, checkpoint boundary verified before each continuation. No ticket detail is opened.</summary>
    public Task<TicketSearchIndexPage> ReadTicketSearchIndexPageAsync(AppSettings settings, TicketSearchIndexState checkpoint,
        CancellationToken ct, string sourceDateOrder = "") => ReadSearchIndexPageCoreAsync(settings, checkpoint, false, sourceDateOrder, ct);

    /// <summary>Re-read the first and last committed boundaries before declaring the list complete.</summary>
    public async Task<int> VerifyTicketSearchIndexAsync(AppSettings settings, TicketSearchIndexState checkpoint,
        CancellationToken ct, string sourceDateOrder = "") => (await ReadSearchIndexPageCoreAsync(settings, checkpoint, true, sourceDateOrder, ct)).Total;

    private async Task<string> SearchIndexScopeAsync(IPage page, Uri source, string raw, CancellationToken ct,
        bool history = false, string expectedScope = "")
    {
        // Include the dedicated user/profile selectors as well as the library header. Some themes
        // put the account menu outside the navbar recognized by the older inventory reader.
        // A manual refresh or targeted verification may start on a filtered
        // URL. The identity belongs to the installation, never its query.
        var identity = history ? await VerifiedObservedScopeAsync(page, new Uri(source.GetLeftPart(UriPartial.Path)), expectedScope, ct)
            : await page.EvaluateAsync<string>(LiveScopeScript, new { origin = source.GetLeftPart(UriPartial.Authority), createForm = false,
                prefix = source.AbsolutePath[..^"ticket.php".Length] }).WaitAsync(ct);
        if (history && identity.Length != 64) return "";
        if (identity.Length == 0 || identity.Length > 64000) throw new InvalidOperationException("L’identité GLPI de l’index n’est pas vérifiable.");
        var durable = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.GetLeftPart(UriPartial.Path) + "\n" + raw + "\n" + identity)));
        if (history) RememberHistoryScope(page, durable, identity);
        return durable;
    }

    private async Task<LibraryIndexDom> SearchIndexContextAsync(IPage page, Uri source, CancellationToken ct)
    {
        var dom = await ReadLibraryIndexDomAsync(page, source, "reset", ct);
        if (!dom.Ready && await LiveFormSettledAsync(page, ct)) dom = await ReadLibraryIndexDomAsync(page, source, "reset", ct);
        if (!dom.Ready || dom.RestoreUrl.Length == 0 || dom.Scope.Length == 0)
            throw new InvalidOperationException("Le profil, les entités ou le filtre natif GLPI ne sont pas vérifiables. Ouvrez la liste des tickets dans GLPI.");
        return dom;
    }

    private async Task<TicketSearchIndexPage> ReadSearchIndexPageCoreAsync(AppSettings settings, TicketSearchIndexState checkpoint,
        bool verifyOnly, string sourceDateOrder, CancellationToken ct, bool automatic = false, DateOnly? modifiedSince = null)
    {
        var filter = checkpoint.Filter.Normalize();
        InvalidOperationException Drift(string message) => automatic ? new TicketSyncDriftException(message) : new InvalidOperationException(message);
        InvalidOperationException ScopeMismatch(string message) => automatic ? new TicketSyncScopeException(message) : new InvalidOperationException(message);
        var source = new Uri(ObjectIdentity.Installation(settings.PortalUrl) + "/front/ticket.php");
        if (checkpoint.Installation != ObjectIdentity.Installation(source.AbsoluteUri)) throw new InvalidOperationException("L’installation GLPI de l’index a changé.");
        if (verifyOnly && checkpoint.Pages == 0) throw new InvalidOperationException("L’index ne contient aucune page vérifiable.");
        await _ticketReadGate.WaitAsync(ct);
        IPage? page = null; var searched = false; var restoreAllowed = true;
        string restore = "", liveScope = "", durableScope = ""; int? retainedPageLimit = null;
        try
        {
            if (_unsettledLibraryIndexPage is { } unsettled && HasUnclosedLibraryPages(unsettled))
            {
                await CloseTicketFamilyAsync(unsettled);
                if (HasUnclosedLibraryPages(unsettled)) throw new InvalidOperationException("La fenêtre du précédent index n’est pas encore fermée. Aucune nouvelle recherche n’a été envoyée.");
            }
            _unsettledLibraryIndexPage = null;
            if (!HasMatchingBrowserContext(settings)) await EnsureBrowserContextAsync(settings, ct, background: true);
            var context = _context ?? throw new InvalidOperationException("Ouvrez une session GLPI.");
            // As in the live assistant, borrow the filter from the displayed list
            // when possible. All actual requests use a separate, owned page.
            var active = automatic ? ActivePage : null;
            page = await LiveNewPageAsync(context, ct); OwnTicketPage(page);
            var origin = active is { IsClosed: false } && TargetUrlPolicy.SamePage(active.Url, source.AbsoluteUri) ? active : page;
            if (origin == page) await Navigate(source.AbsoluteUri);
            liveScope = await LiveScopeAsync(origin, source, ct);
            var initial = await SearchIndexContextAsync(origin, source, ct); restore = initial.RestoreUrl;
            durableScope = await SearchIndexScopeAsync(origin, source, initial.Scope, ct, automatic, liveScope);
            if (durableScope.Length == 0 || checkpoint.Scope.Length > 0 && checkpoint.Scope != durableScope)
            { restoreAllowed = false; throw ScopeMismatch("Le compte, le profil ou les entités GLPI ont changé. Cet index n’est pas repris dans ce nouveau périmètre."); }
            if (await origin.EvaluateAsync<bool>(LiveOversizedPager).WaitAsync(ct))
                throw new InvalidOperationException("La page GLPI dépasse 1 000 lignes. Réduisez sa taille native avant de lancer cet index.");
            var criteria = await ResolveLiveCriteriaAsync(filter.Query(), origin, page, source, settings, liveScope, () => searched = true, ct);
            // A title/entity filter must not inherit GLPI's usual notold default.
            if (filter.Status == "all" && criteria.All(c => c.Field != "12")) criteria.Insert(0, new("12", "equals", "all"));
            // 19 = last modification. Never substitute opening date (15).
            // NOT before midnight includes the complete first day in GLPI.
            if (modifiedSince is { } day)
                criteria.Add(new("19", "lessthan", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "AND NOT"));
            var minimumTotal = checkpoint.Expected ?? 0;
            var boundary = _syncBoundary;
            _syncBoundary = null;
            if (modifiedSince.HasValue)
                return await ReadPage(verifyOnly ? checkpoint.LastStart : checkpoint.NextStart, preparePager: checkpoint.Pages == 0);

            var contiguous = automatic && !verifyOnly && checkpoint.Pages > 0 && checkpoint.NextStart < minimumTotal
                && checkpoint.NextStart - checkpoint.LastStart == checkpoint.PageSize
                && boundary == new SyncBoundary(checkpoint.RunId, liveScope, checkpoint.LastPageHash, checkpoint.LastStart);
            if (checkpoint.Pages > 0 && !contiguous)
            {
                var previous = await ReadPage(checkpoint.LastStart);
                var committed = checkpoint.NextStart - checkpoint.LastStart;
                if (previous.Total < checkpoint.Expected || previous.PageSize != checkpoint.PageSize || previous.Rows.Count < committed
                    || (previous with { Rows = previous.Rows.Take(committed).ToArray() }).Hash != checkpoint.LastPageHash)
                    throw Drift("La page au point de reprise a changé dans GLPI. L’index reste partiel ; recommencez avec ces filtres pour éviter une omission.");
                minimumTotal = previous.Total;
                if (automatic && verifyOnly && checkpoint.LastStart == 0 && checkpoint.FirstPageRows == committed
                    && checkpoint.FirstPageHash == checkpoint.LastPageHash) return previous;
                // Keep offsets aligned to GLPI's pager when new tickets fill a short final
                // page. The store checks this prefix again and commits only the new suffix.
                if (!verifyOnly && committed < checkpoint.PageSize)
                {
                    if (previous.Rows.Count <= committed)
                        throw Drift("La dernière page n’a pas progressé dans GLPI. Reprenez l’index pour vérifier le total.");
                    return previous;
                }
            }
            if (verifyOnly)
            {
                var first = await ReadPage(0);
                if (first.Total < checkpoint.Indexed || first.PageSize != checkpoint.PageSize
                    || (first with { Rows = first.Rows.Take(checkpoint.FirstPageRows).ToArray() }).Hash != checkpoint.FirstPageHash)
                    throw Drift("Le début de la liste GLPI a changé pendant l’indexation. La couverture complète n’est pas confirmée ; les pages conservées restent partielles.");
                return first;
            }
            return await ReadPage(checkpoint.NextStart, preparePager: checkpoint.Pages == 0);

            async Task Navigate(string url)
            {
                await LibraryCollectionPacer.BeforeNavigationAsync(ct);
                if (automatic) await NavigateTicketSyncAsync(page!, source, url, settings, modifiedSince.HasValue, ct);
                else await LiveGotoAsync(page!, url, settings, ct);
            }
            async Task<TicketSearchIndexPage> ReadPage(int start, bool preparePager = false)
            {
                var pairs = IndexSearchPairs(criteria, start, initial.DefaultFilter);
                searched = true; await Navigate(source.AbsoluteUri + "?" + string.Join('&', pairs));
                await CheckScope();
                var live = await LiveResultsAsync(page!, source, criteria, start, start, RelaisNativePageCap, ct, automatic);
                if (live.Narrowed)
                    throw new InvalidOperationException("Un filtre par défaut de GLPI cache des tickets dans cette liste, et ce compte ne peut pas le lever. L’index ne serait pas complet.");
                if (live.Total > TicketLibraryStore.CaptureTicketLimit)
                    throw new InvalidOperationException("GLPI annonce plus d’un million de titres. Resserrez les filtres ; cet index ne sera pas présenté comme complet.");
                if (live.Total < minimumTotal)
                    throw Drift("Le nombre de tickets accessibles a diminué pendant la lecture. La couverture complète n’est pas confirmée.");
                if (preparePager && live.Total > live.Size && live.Size < RelaisNativePageCap)
                {
                    using var pagerBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    if (!automatic) pagerBudget.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.ListTimeoutSeconds, 5, 60)));
                    NativeTicketPageLimitOutcome prepared;
                    try
                    {
                        prepared = await PrepareNativeTicketPageLimitOnPageAsync(page!, page!.MainFrame, source, "", settings,
                            notice => Log?.Invoke("INDEX DE RECHERCHE · " + notice.Message), pagerBudget.Token, maximumPageSize: RelaisNativePageCap,
                            inventoryTotal: filter == new TicketSearchIndexFilter() ? live.Total : null);
                    }
                    catch (GlpiLibraryIndexException error) when (automatic && error.Category == "index-count")
                    { throw new TicketSyncDriftException(error.Message); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    { throw new TimeoutException("GLPI n’a pas confirmé le réglage de pagination dans le délai. L’index est interrompu ; aucune commande de pagination n’a été renvoyée."); }
                    if (prepared.Changed)
                    {
                        retainedPageLimit = prepared.AppliedLimit;
                        await CheckScope();
                        live = await LiveResultsAsync(page!, source, criteria, start, start, RelaisNativePageCap, ct, automatic);
                    }
                }
                // The displayed page can still advertise the previous setting
                // after the session was promoted to 1,000 in the work page.
                if (automatic && origin != page && live.Size == RelaisNativePageCap) retainedPageLimit = live.Size;
                if (retainedPageLimit is { } limit)
                {
                    var previous = new UriBuilder(restore);
                    previous.Query = string.Join('&', TicketReferenceResolver.ParseQuery(previous.Uri).Select(pair => QueryPair(pair.Key,
                        pair.Key is "list_limit" or "glpilist_limit" ? limit.ToString(CultureInfo.InvariantCulture) : pair.Value)));
                    restore = previous.Uri.AbsoluteUri;
                }
                if (live.Total < minimumTotal || live.Total > TicketLibraryStore.CaptureTicketLimit)
                    throw Drift("Le total a changé au-delà des limites de cette lecture GLPI.");
                var metadata = automatic && live.Total == 0 ? new SearchIndexMetadata() :
                    await ReadJsonAsync<SearchIndexMetadata>(page!.MainFrame, SearchIndexMetadataScript,
                    new { url = source.AbsoluteUri, total = live.Total }, ct);
                if (metadata.Error.Length > 0 || metadata.Rows.Count != live.Rows.Count
                    || metadata.Rows.Where((row, i) => row.Id != live.Rows[i].Id || row.Title[..Math.Min(row.Title.Length, 600)] != live.Rows[i].Title).Any())
                    throw new InvalidDataException("Les colonnes du tableau GLPI ont changé ou dépassent les limites d’une page. Aucun titre de cette page n’a été compté.");
                var unique = metadata.Headers.Select((name, position) => (name, position)).Where(c => c.name.Length > 0)
                    .GroupBy(c => c.name, StringComparer.Ordinal).Where(g => g.Count() == 1).Select(g => g.First()).ToArray();
                var observed = DateTimeOffset.UtcNow; var seeds = new List<TicketLibrarySeed>();
                foreach (var row in metadata.Rows)
                {
                    var reference = ValidateTicketReference(new(row.Id, row.Url), settings);
                    var modification = ReadLibraryModification(row.Modified, row.ModificationProven, sourceDateOrder);
                    var seed = new TicketLibrarySeed { Ticket = reference, Title = row.Title, Status = row.Status, StatusCode = row.StatusCode, Category = row.Category,
                        LastModifiedRaw = row.Modified, LastModifiedReliable = modification.Reliable, LastModifiedPrecision = modification.Precision,
                        LastModifiedAt = modification.Instant, ObservedAt = observed, IndexHeaders = metadata.Headers, IndexValues = row.Values };
                    foreach (var column in unique) seed.Fields[column.name] = row.Values[column.position];
                    seeds.Add(seed);
                }
                await CheckScope();
                var result = new TicketSearchIndexPage(durableScope, live.Total, start, live.Size, seeds);
                if (automatic)
                {
                    ValidateSyncPage(result, checkpoint, modifiedSince.HasValue);
                    if (!verifyOnly && !modifiedSince.HasValue)
                        _syncBoundary = new(checkpoint.RunId, liveScope, result.Hash, start);
                }
                return result;
            }
            async Task CheckScope()
            {
                try
                {
                    await CheckLiveScopeAsync(page!, source, liveScope, ct);
                    var dom = await SearchIndexContextAsync(page!, source, ct);
                    if (await SearchIndexScopeAsync(page!, source, dom.Scope, ct, automatic, liveScope) != durableScope) throw new InvalidOperationException("Le périmètre GLPI de l’index a changé.");
                }
                catch (InvalidOperationException) when (automatic && !ct.IsCancellationRequested)
                {
                    restoreAllowed = false;
                    throw new TicketSyncScopeException("Le compte, le profil ou les entités de la liste GLPI ne sont plus vérifiables.");
                }
                catch { restoreAllowed = false; throw; }
            }
        }
        catch (TicketSyncScopeException) { restoreAllowed = false; throw; }
        catch (GlpiLibraryIndexException error) when (automatic && error.Category is "index-session" or "index-scope")
        {
            restoreAllowed = false;
            throw new TicketSyncScopeException(error.Message);
        }
        catch (LibraryCollectorLeaseException) { restoreAllowed = false; throw; }
        finally
        {
            try
            {
                if (page != null)
                {
                    await CloseTicketFamilyAsync(page);
                    if (HasUnclosedLibraryPages(page)) { _unsettledLibraryIndexPage = page; restoreAllowed = false; }
                }
                if (searched && restoreAllowed && restore.Length > 0)
                {
                    using var cleanup = automatic ? null : new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await RestoreLibrarySearchAsync(restore, source, settings,
                        notice => { if (notice.Category == "restore-unconfirmed") Log?.Invoke("INDEX DE RECHERCHE · " + notice.Message); }, cleanup?.Token ?? ct, retainedPageLimit);
                }
            }
            finally { _ticketReadGate.Release(); }
        }
    }

    private sealed class SearchIndexMetadata
    {
        [JsonPropertyName("error")] public string Error { get; set; } = "";
        [JsonPropertyName("headers")] public List<string> Headers { get; set; } = [];
        [JsonPropertyName("rows")] public List<LibraryIndexRow> Rows { get; set; } = [];
    }

    private const string SearchIndexMetadataScript = """
        arg => {
          const visible=e=>e instanceof Element&&e.getClientRects().length>0&&!e.closest('[hidden],[aria-hidden="true"]')&&getComputedStyle(e).visibility!=='hidden';
          const text=e=>visible(e)?e.innerText.trim():'';
          const fail=error=>({error,headers:[],rows:[]});
          if(location.origin+location.pathname!==arg.url)return fail('origin');
          let owners=[...document.querySelectorAll('form[data-search-itemtype="Ticket"]')].filter(visible); const legacy=!owners.length;
          if(legacy)owners=[...document.querySelectorAll('form[name=massformTicket i]')].filter(visible);
          if(legacy&&!owners.length&&arg.total===0)return {error:'',headers:[],rows:[]};
          if(owners.length!==1)return fail('owner');
          const tables=[...owners[0].querySelectorAll(legacy?'table.tab_cadrehov,table.tab_cadre_fixehov':'table.search-results')].filter(visible);
          if(tables.length!==1)return fail('table');const table=tables[0];
          const headingRows=[...table.querySelectorAll('thead>tr')].filter(r=>r.closest('table')===table);
          if(headingRows.length!==1)return fail('headers'); const headings=[...headingRows[0].cells];
          if(headings.length>256||headings.some(c=>c.colSpan!==1))return fail('columns');
          const option=e=>{if(!legacy)return e.getAttribute('data-searchopt-id');const links=[...e.querySelectorAll('a[href]')].map(a=>new URL(a.href)).filter(u=>u.origin+u.pathname===arg.url&&u.searchParams.getAll('sort').length===1);return links.length===1?links[0].searchParams.get('sort'):''};
          const primary=id=>{const found=headings.map((e,i)=>({e,i})).filter(c=>visible(c.e)&&option(c.e)===id&&c.e.getAttribute('data-nosort')!=='true');return found.length===1?found[0].i:-1};
          const titled=primary('1'),status=primary('12'),category=primary('7'),modified=primary('19');
          const headers=headings.map(text);if(headers.some(h=>h.length>1000))return fail('header-size');
          const statuses=[...document.querySelectorAll('form[name=searchformticket i],form.search-form-container')].flatMap(f=>[...f.elements].filter(e=>/^criteria\[\d+\]\[field\]$/.test(e.name)&&e.value==='12').flatMap(e=>[...f.elements].filter(v=>v.name===e.name.replace('[field]','[value]')&&v instanceof HTMLSelectElement).flatMap(v=>[...v.options].filter(o=>/^[1-6]$/.test(o.value)).map(o=>({code:Number(o.value),label:o.textContent.trim()})))));
          const entries=[...table.querySelectorAll('tbody>tr')].filter(r=>r.closest('table')===table&&visible(r)&&![...r.cells].every(c=>c.localName==='th'));
          if(entries.length>1000)return fail('row-limit');const rows=[];let characters=0;const path=new URL(arg.url).pathname.replace(/\.php$/,'.form.php');
          for(const row of entries){
            const cells=[...row.cells];let links=[...row.querySelectorAll('a[href]')].filter(a=>visible(a)&&a.closest('tr')===row).flatMap(a=>{try{const u=new URL(a.href);return u.origin===location.origin&&u.pathname===path&&!u.hash&&!u.username&&!u.password&&u.searchParams.getAll('id').length===1&&/^[1-9]\d{0,19}$/.test(u.searchParams.get('id'))&&[...u.searchParams.keys()].every(k=>['id','forcetab','_glpi_tab'].includes(k))?[{id:u.searchParams.get('id'),title:text(a),cell:a.closest('td,th')}]:[]}catch{return []}});
            if(titled>=0&&links.some(l=>l.cell===cells[titled]))links=links.filter(l=>l.cell===cells[titled]);
            if(arg.total===0&&!links.length)continue;
            if(new Set(links.map(l=>l.id)).size!==1||cells.length!==headings.length||cells.some(c=>c.colSpan!==1||c.rowSpan!==1))return fail('row');
            const link=links.find(l=>l.title)||links[0],values=cells.map(text);characters+=values.reduce((n,v)=>n+v.length,0);
            if(link.title.length>10000||values.some(v=>v.length>500000)||characters>4000000)return fail('size');
            const label=status<0?'':values[status]||[...cells[status].querySelectorAll('[title]')].filter(visible).map(e=>e.title).filter(Boolean).join(' ');
            const codes=[...new Set(statuses.filter(s=>s.label===label).map(s=>s.code))];
            rows.push({id:link.id,url:location.origin+path+'?id='+link.id,title:link.title,status:label,statusCode:codes.length===1?codes[0]:null,
              category:category<0?'':values[category],modified:modified<0?'':values[modified],modificationProven:modified>=0&&visible(cells[modified]),values});
          }
          return {error:'',headers,rows};
        }
        """;
}
