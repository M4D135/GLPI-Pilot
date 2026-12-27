using Microsoft.Playwright;
using System.Text.Json;

namespace GlpiPilot.Core;

public sealed record TicketCreateField(string Label, string Value);
public sealed record TicketCreatePreview(string Token, string Title, string Description, IReadOnlyList<TicketCreateField> Fields,
    string FormUrl, DateTimeOffset ExpiresAt)
{
    public string[] SimilarTicketIds { get; init; } = [];
    public string SimilarityNotice { get; init; } = "";
}
public sealed record TicketCreateResult(string State, string TicketId, string Url, string Message);

public sealed partial class BrowserService
{
    private sealed record CreateState(string? Problem, string Action, string Snapshot, TicketCreateField[] Fields,
        string Title, string Description, int TitleMax, int BodyMax);

    private sealed class CreatePermit
    {
#if GLPI_PILOT_RUST
        internal WriteGate Gate { get; set; } = null!;
        public bool Consumed => Gate.Consumed;
        public TaskCompletionSource<IResponse> Response => Gate.Response;
#else
        public bool Consumed => Volatile.Read(ref Available) == 0;
        public string Destination { get; set; } = "";
        public int Available;
        public TaskCompletionSource<IResponse> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
#endif
    }

    private sealed record PendingCreate(IPage Page, string Installation, string Scope, CreateState Form, CreatePermit Permit,
        TicketCreatePreview Preview, string[] ExistingNotices, string SupportIdentity);

    private PendingCreate? _pendingCreate;

    private static string CheckCreateText(string? value, int length, bool multiline)
    {
        string text = (value ?? "").Replace("\r\n","\n").Trim();
        if (text.Length == 0 || text.Length > length || text.Any(c=>char.IsControl(c) && !(multiline && c is '\n' or '\t')))
            throw new InvalidOperationException(multiline ? "La description doit contenir de 1 à 16 000 caractères." : "Le titre doit contenir de 1 à 250 caractères sur une ligne.");
        return text;
    }

    private static object CreateArgs(string baseUrl, string mode = "inspect", string title = "", string description = "", string snapshot = "") =>
        new { @base = baseUrl, mode, title, description, snapshot };

    // Neither the portal HTML, the URL after a redirect nor the name/value of a custom
    // field may end up in the error displayed by the bridge and its session journal.
    private static string CreateProblem(string? reason) => reason switch
    {
        "session" => "La session GLPI doit être vérifiée. Reconnectez-vous au portail puis préparez un nouvel aperçu.",
        "denied" => "GLPI refuse l’accès au formulaire. Vérifiez le droit de créer une demande dans le profil et l’entité en cours.",
        "loading" => "Le formulaire GLPI n’a pas fini de se charger. Vérifiez la connexion au portail puis réessayez.",
        "redirect" => "Le portail a redirigé la création vers une autre page. Ouvrez la création de demande dans GLPI.",
        "missing" => "GLPI n’a pas présenté de formulaire de création reconnu. Vérifiez le modèle et le profil dans le portail.",
        "destination" => "Le formulaire utilise une autre méthode ou destination d’envoi. Créez la demande directement dans GLPI.",
        "existing" => "La page présente un ticket existant ou une action de modification. Ouvrez une nouvelle demande vierge dans GLPI.",
        "ambiguous" => "Plusieurs formulaires ou champs de création sont possibles. Choisissez le formulaire directement dans GLPI.",
        "csrf" => "La protection du formulaire GLPI est absente ou illisible. Reconnectez-vous au portail puis réessayez.",
        "button" => "Le bouton d’ajout GLPI est absent ou désactivé. Vérifiez les champs du modèle et le droit de créer une demande.",
        "editor" => "L’éditeur de description GLPI n’est pas prêt ou n’est pas compatible. Réessayez ou complétez la demande dans le portail.",
        "fields" => "Le modèle GLPI ne propose pas de titre et de description modifiables compatibles. Complétez la demande dans le portail.",
        "required.actor" => "Le modèle exige un demandeur ou un intervenant. Sélectionnez-le dans GLPI.",
        "required.category" => "Le modèle exige une catégorie. Sélectionnez-la dans GLPI.",
        "required" => "Un champ obligatoire ou invalide du modèle doit être complété directement dans GLPI.",
        "linked" => "Le formulaire inclut une relation ou un document supplémentaire. Ouvrez un formulaire de nouveau ticket vierge.",
        "length" => "Le titre ou la description dépasse la longueur admise par ce formulaire GLPI.",
        _ => "La structure du formulaire GLPI n’a pas pu être vérifiée. Complétez la demande directement dans le portail."
    };

    private static async Task<CreateState> InspectCreateAsync(IPage page, string baseUrl, AppSettings settings, CancellationToken ct)
    {
        try
        {
            string json;
            try
            {
                await using var ready = await page.WaitForFunctionAsync(CreateFormScript, CreateArgs(baseUrl),new()
                    { Timeout = Math.Clamp(settings.DetailTimeoutSeconds, 3, 600) * 1000, PollingInterval = 200 }).WaitAsync(ct);
                json = await ready.EvaluateAsync<string>("value=>JSON.stringify(value)").WaitAsync(ct);
            }
            catch (TimeoutException)
            {
                ct.ThrowIfCancellationRequested();
                // One last read of the same document, without navigation, mutation or submission.
                json = await page.EvaluateAsync<string>("a=>JSON.stringify(("+CreateFormScript+")(a))",CreateArgs(baseUrl,"diagnose")).WaitAsync(ct);
            }
            var state = JsonSerializer.Deserialize<CreateState>(json);
            if (state is null || state.Problem != "" || string.IsNullOrEmpty(state.Action) || string.IsNullOrEmpty(state.Snapshot)
                || state.Fields is null || state.Title is null || state.Description is null)
                throw new InvalidOperationException(CreateProblem(state?.Problem));
            return state;
        }
        catch (Exception ex) when (ex is PlaywrightException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException(CreateProblem(null));
        }
    }

    private static async Task OpenCreatePageAsync(IPage page, string baseUrl, AppSettings settings, CancellationToken ct)
    {
        try
        {
            var response = await page.GotoAsync(baseUrl + "ticket.form.php", new() { WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = GlpiTransport.Begin("form", settings.ListTimeoutSeconds).TimeoutMs }).WaitAsync(ct);
            if (response is { Status: >= 400 })
                throw new InvalidOperationException(GlpiTransport.Server(response.Status) switch
                {
                    "login" => CreateProblem("session"),
                    "denied" => CreateProblem("denied"),
                    "missing" => "La page de création est introuvable. Vérifiez l’adresse de l’installation GLPI.",
                    "gateway" or "server" => "Le serveur GLPI ne peut pas fournir le formulaire de création. Réessayez plus tard.",
                    _ => "GLPI a refusé le chargement du formulaire de création. Vérifiez l’accès au portail."
                });
        }
        catch (TimeoutException) { throw new InvalidOperationException(CreateProblem("loading")); }
        catch (PlaywrightException)
        {
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Impossible d’ouvrir la page de création GLPI. Vérifiez l’accès au portail et la connexion.");
        }
    }

    private static async Task GuardCreatePageAsync(IPage page, string installation, CreatePermit permit)
    {
#if GLPI_PILOT_RUST
        permit.Gate = new WriteGate(page.MainFrame, installation, create: true);
        await page.RouteAsync("**/*", permit.Gate.Handle);
        page.Response += permit.Gate.Observe;
#else
        string baseUrl = installation + "/front/";
        IRequest? sent = null;
        await page.RouteAsync("**/*", async r =>
        {
            var req = r.Request;
            if (req.Method is "GET" or "HEAD" or "OPTIONS") { await r.FallbackAsync(); return; }
            if (req.Method == "POST" && req.IsNavigationRequest && req.Frame == page.MainFrame
                && req.Url == permit.Destination && Interlocked.Exchange(ref permit.Available,0) == 1)
            { sent = req; await r.FallbackAsync(); return; }
            // Native form tabs, dropdowns and read-only editor initialization use AJAX.
            var uri = new Uri(req.Url);
            string endpoint = uri.Segments.Last();
            bool readsForm = endpoint is "common.tabs.php" or "dropdownValue.php" or "getDropdownValue.php" or "getDropdownUsers.php" or "getDropdownTickets.php";
            if (readsForm && !req.IsNavigationRequest && uri.GetLeftPart(UriPartial.Authority) == new Uri(baseUrl).GetLeftPart(UriPartial.Authority)
                && uri.AbsolutePath.StartsWith(new Uri(installation).AbsolutePath.TrimEnd('/') + "/ajax/",StringComparison.Ordinal)
                && req.Method == "POST" && req.ResourceType is "xhr" or "fetch")
            { await r.FallbackAsync(); return; }
            await r.AbortAsync();
        });
        page.Response += (_, res) => { if (ReferenceEquals(res.Request,sent)) permit.Response.TrySetResult(res); };
#endif
    }

    private async Task<(IPage Page, CreatePermit Permit, CreateState State, string Scope)> OpenCreateAsync(
        AppSettings settings, string installation, CancellationToken ct)
    {
        if (_context is null || !HasMatchingBrowserContext(settings)) throw new InvalidOperationException("La session GLPI active ne correspond plus à la source.");
        string baseUrl = installation + "/front/";
        var page = await LiveNewPageAsync(_context,ct);
        OwnTicketPage(page);
        var permit = new CreatePermit();
        try
        {
            await GuardCreatePageAsync(page,installation,permit);
            await OpenCreatePageAsync(page,baseUrl,settings,ct);
            var state = await InspectCreateAsync(page,baseUrl,settings,ct);
            var scope = await LiveScopeAsync(page,new Uri(baseUrl+"ticket.php"),ct,createForm:true);
            return (page,permit,state,scope);
        }
        catch
        {
            await CloseTicketFamilyAsync(page);
            throw;
        }
    }

    private sealed record OwnIncidentRow(string Id, string Title, string Status);

    private static string[] CreateRequesters(CreateState state) => (JsonSerializer.Deserialize<string[][]>(state.Snapshot) ?? [])
        .Where(p => p.Length == 4 && p[0] is "_users_id_requester" or "_users_id_requester[]")
        .Select(p => p[3]).Distinct().ToArray();

    private async Task<(string[] Ids, string Notice)> SimilarOwnIncidentsAsync(IPage form, CreateState state,
        AppSettings settings, string installation, string scope, string supportIdentity, string title, CancellationToken ct)
    {
        // Never consult a shared index or match a display name. Restrict the comparison
        // to the requester's numeric ID, a fresh native listing and the same session.
        const string unavailable = "Rapprochement indisponible. Vérifiez vos demandes ouvertes dans GLPI.";
        var requesters = CreateRequesters(state);
        if (requesters.Length != 1 || requesters[0].Length is 0 or > 20 || requesters[0][0] == '0'
            || !requesters[0].All(char.IsAsciiDigit)) return ([], unavailable);
        var source = new Uri(installation + "/front/ticket.php");
        var page = await LiveNewPageAsync(form.Context, ct); OwnTicketPage(page);
        var restore = ""; var searched = false;
        try
        {
            await LiveGotoAsync(page, source.AbsoluteUri, settings, ct);
            await CheckLiveScopeAsync(page, source, scope, ct);
            await CheckCreateSupportIdentityAsync(settings, page, installation, supportIdentity, ct);
            async Task<OwnIncidentRow[]?> ReadOwnRows() => await page.EvaluateAsync<OwnIncidentRow[]?>("""
                ({base, requester}) => {
                  if (location.origin+location.pathname!==base+'ticket.php') return null;
                  const visible=e=>e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]')&&getComputedStyle(e).visibility!=='hidden';
                  const tables=[...document.querySelectorAll('table')].filter(t=>visible(t)&&t.tHead?.rows.length===1&&t.tHead.querySelector('[data-searchopt-id="4"]'));
                  if(tables.length!==1)return null;
                  const table=tables[0], cols=[...table.tHead.rows[0].cells].map(c=>c.dataset.searchoptId);
                  if(!['1','4','12'].every(k=>cols.filter(v=>v===k).length===1))return null;
                  const links=(cell,path)=>[...cell.querySelectorAll('a[href]')].filter(visible).map(a=>[a,new URL(a.href)])
                    .filter(([,u])=>!u.username&&!u.password&&u.origin+u.pathname===base+path+'.form.php'
                      &&u.searchParams.getAll('id').length===1&&/^[1-9][0-9]{0,19}$/.test(u.searchParams.get('id')));
                  const matches=[];
                  for(const row of table.querySelectorAll(':scope>tbody>tr')) {
                    if(!visible(row)||row.cells.length!==cols.length||[...row.cells].some(c=>c.colSpan!==1)) continue;
                    const cell=k=>row.cells[cols.indexOf(k)];
                    const users=links(cell('4'),'user');
                    if(users.length!==1||users[0][1].searchParams.get('id')!==requester)continue;
                    const ticket=links(cell('1'),'ticket');
                    if(ticket.length!==1)continue;
                    const status=cell('12').innerText.trim()||cell('12').querySelector('[title]')?.title||'';
                    matches.push({Id:ticket[0][1].searchParams.get('id'),Title:ticket[0][0].innerText.trim().slice(0,600),Status:status});
                  }
                  return matches.slice(0,1000);
                }
                """, new { @base = installation + "/front/", requester = requesters[0] }).WaitAsync(ct);
            var previous = await ReadLibraryIndexDomAsync(page, source, "reset", ct);
            if (previous.Ready) restore = previous.RestoreUrl;
            var normalized = DashboardService.Normalize(title);
            var terms = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length >= 4).Distinct().ToArray();
            bool Similar(string candidate)
            {
                var name = DashboardService.Normalize(candidate);
                if (name.Length == 0) return false;
                if (name == normalized) return true;
                var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return terms.Length >= 2 && terms.Intersect(words).Count() >= Math.Max(2, (terms.Length * 2 + 2) / 3);
            }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var first = await ReadOwnRows();
            if (first is not null)
                foreach (var row in first.Where(r => DashboardService.Status(r.Status) is >= 1 and <= 4 && Similar(r.Title))) ids.Add(row.Id);
            var complete = false;
            if (restore.Length > 0 && !await page.EvaluateAsync<bool>(LiveOversizedPager).WaitAsync(ct))
            {
                List<LiveCriterion> criteria = [new("4", "equals", requesters[0]), new("12", "equals", "notold")];
                var query = "?reset=reset&is_deleted=0&as_map=0&browse=0&"
                    + QueryPair("criteria[0][field]", "4") + "&" + QueryPair("criteria[0][searchtype]", "equals") + "&"
                    + QueryPair("criteria[0][value]", requesters[0]) + "&" + QueryPair("criteria[1][link]", "AND") + "&"
                    + QueryPair("criteria[1][field]", "12") + "&" + QueryPair("criteria[1][searchtype]", "equals") + "&"
                    + QueryPair("criteria[1][value]", "notold");
                var start = 0; int? total = null;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (var n = 0; n < settings.MaxPages && start < settings.MaxRows; n++)
                {
                    searched = true;
                    await LiveGotoAsync(page, source.AbsoluteUri + query + "&start=" + start.ToString(System.Globalization.CultureInfo.InvariantCulture), settings, ct);
                    await CheckLiveScopeAsync(page, source, scope, ct);
                    await CheckCreateSupportIdentityAsync(settings, page, installation, supportIdentity, ct);
                    LiveRows result;
                    try { result = await LiveResultsAsync(page, source, criteria, start, start, RelaisNativePageCap, ct); }
                    catch (InvalidOperationException) { break; }
                    if (total.HasValue && total != result.Total || result.Rows.Any(r => !seen.Add(r.Id))) return ([], unavailable);
                    total = result.Total;
                    var rows = await ReadOwnRows();
                    if (rows is null && result.Total > 0) break;
                    var verifiedIds = result.Rows.Take(settings.MaxRows - start).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
                    var own = (rows ?? []).Where(r => verifiedIds.Contains(r.Id)).ToList();
                    foreach (var row in own.Where(r => Similar(r.Title))) ids.Add(row.Id);
                    start += result.Rows.Count;
                    if (own.Count != result.Rows.Count) break;
                    if (start >= total.Value) { complete = true; break; }
                    if (result.Rows.Count == 0) break;
                }
            }
            await CheckLiveScopeAsync(page, source, scope, ct);
            await CheckCreateSupportIdentityAsync(settings, page, installation, supportIdentity, ct);
            return (ids.ToArray(), complete
                ? "Titres comparés aux demandes actives du demandeur vérifié dans GLPI."
                : "Comparaison partielle des titres. Seules les demandes actives avec un demandeur vérifié sont proposées.");
        }
        catch (Exception ex) when (ex is PlaywrightException or InvalidOperationException or TimeoutException)
        { return ([], unavailable); }
        finally
        {
            try
            {
                if (searched && !page.IsClosed && TargetUrlPolicy.SamePage(page.Url, source.AbsoluteUri))
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    if (await LiveScopeAsync(page, source, cleanup.Token) == scope)
                        await RestoreLibrarySearchAsync(restore, source, settings, _ => { }, cleanup.Token);
                }
            }
            catch (Exception ex) when (ex is PlaywrightException or InvalidOperationException or TimeoutException or OperationCanceledException)
            { Log?.Invoke("CRÉATION · restauration du filtre GLPI non confirmée."); }
            finally { await CloseTicketFamilyAsync(page); }
        }
    }

    internal async Task FollowExistingIncidentAsync(AppSettings settings, string token, string id, CancellationToken ct)
    {
        await _ticketReadGate.WaitAsync(ct);
        PendingCreate? pending = null; IPage? existing = null;
        try
        {
            if (_pendingCreate is not { } p || p.Preview.Token != token)
                throw new InvalidOperationException("Cet aperçu a expiré.");
            pending = p; _pendingCreate = null;
            if (p.Preview.ExpiresAt <= DateTimeOffset.UtcNow || !p.Preview.SimilarTicketIds.Contains(id)
                || ObjectIdentity.Installation(settings.PortalUrl) != p.Installation || !HasMatchingBrowserContext(settings)
                || p.Page.Context != _context || p.Page.IsClosed || p.Page.Url != p.Preview.FormUrl)
                throw new InvalidOperationException("Demande non vérifiable dans cette session. Préparez un nouvel aperçu.");
            var fresh = await OpenCreateAsync(settings, p.Installation, ct);
            try
            {
                await CheckCreateSupportIdentityAsync(settings, fresh.Page, p.Installation, p.SupportIdentity, ct);
                if (p.Scope != fresh.Scope || !CreateRequesters(p.Form).SequenceEqual(CreateRequesters(fresh.State)))
                    throw new InvalidOperationException("Le demandeur ou l’entité de création a changé.");
                var matches = await SimilarOwnIncidentsAsync(fresh.Page, fresh.State, settings, p.Installation, p.Scope, p.SupportIdentity, p.Preview.Title, ct);
                if (!matches.Ids.Contains(id)) throw new InvalidOperationException("Cette demande active n’est plus confirmée pour ce demandeur.");
                existing = await LiveNewPageAsync(fresh.Page.Context, ct); OwnTicketPage(existing);
                var reference = new TicketReference(id, p.Installation + "/front/ticket.form.php?id=" + id);
                await LiveGotoAsync(existing, reference.Url, settings, ct);
                EnsureTicketPageIdentity(existing, reference);
                await CheckLiveScopeAsync(existing, new Uri(p.Installation + "/front/ticket.php"), p.Scope, ct);
                await CheckCreateSupportIdentityAsync(settings, existing, p.Installation, p.SupportIdentity, ct);
                await ShowBrowserAsync(existing, ct); existing = null;
            }
            finally { await CloseTicketFamilyAsync(fresh.Page); }
        }
        finally
        {
            try
            {
                if (existing is not null) await CloseTicketFamilyAsync(existing);
                if (pending is not null) await CloseTicketFamilyAsync(pending.Page);
            }
            finally { _ticketReadGate.Release(); }
        }
    }

    public async Task<TicketCreatePreview> PrepareNewTicketAsync(AppSettings settings, string title, string description, string expectedScope, CancellationToken ct, string supportIdentity = "")
    {
        title = CheckCreateText(title,250,false); description = CheckCreateText(description,16000,true);
        string installation = ObjectIdentity.Installation(settings.PortalUrl);
        await _ticketReadGate.WaitAsync(ct);
        IPage? page = null;
        try
        {
            if (_pendingCreate is { } previous) { _pendingCreate = null; await CloseTicketFamilyAsync(previous.Page); }
            if (_context is null) await OpenAsync(settings,ct,background:true);
            var form = await OpenCreateAsync(settings,installation,ct);
            page = form.Page;
            await CheckCreateSupportIdentityAsync(settings,page,installation,supportIdentity,ct);
            if (expectedScope.Length != 0 && expectedScope != form.Scope) throw new InvalidOperationException("Le formulaire de création appartient à un autre périmètre GLPI.");
            if (form.State.TitleMax >= 0 && title.Length > form.State.TitleMax || form.State.BodyMax >= 0 && description.Length > form.State.BodyMax)
                throw new InvalidOperationException("Le titre ou la description dépasse la longueur admise par ce formulaire GLPI.");
            var fields = form.State.Fields.ToList();
            if (!string.IsNullOrWhiteSpace(form.State.Title)) fields.Add(new("Titre prérempli qui sera remplacé",form.State.Title));
            if (!string.IsNullOrWhiteSpace(form.State.Description)) fields.Add(new("Description préremplie qui sera remplacée",form.State.Description));
            var similar = await SimilarOwnIncidentsAsync(page, form.State, settings, installation, form.Scope, supportIdentity, title, ct);
            await CheckCreateSupportIdentityAsync(settings, page, installation, supportIdentity, ct);
            var preview = new TicketCreatePreview(Guid.NewGuid().ToString("N"),title,description,fields,page.Url,DateTimeOffset.UtcNow.AddMinutes(2))
                { SimilarTicketIds = similar.Ids, SimilarityNotice = similar.Notice };
            var notices = await page.EvaluateAsync<string[]>(CreateReceiptLinkScript,installation+"/front/").WaitAsync(ct);
            _pendingCreate = new(page,installation,form.Scope,form.State,form.Permit,preview,notices,supportIdentity);
            _ = ExpireCreateAsync(preview.Token);
            page = null;
            return preview;
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        { throw new InvalidOperationException("La session du navigateur GLPI n’a pas pu être vérifiée. Rouvrez le portail puis préparez un nouvel aperçu."); }
        finally { try { if (page != null) await CloseTicketFamilyAsync(page); } finally { _ticketReadGate.Release(); } }
    }

    private async Task CheckCreateSupportIdentityAsync(AppSettings settings,IPage page,string installation,string expected,CancellationToken ct)
    {
        if (expected.Length == 0) return;
        if (RequireRelaisSupportIdentity(settings) == expected && await RelaisSupportIdentityAsync(page,installation,ct) == expected) return;
        await ForgetRelaisSupportSessionAsync();
        throw new InvalidOperationException("La session du formulaire ne correspond plus au portail d’assistance. Reconnectez-vous.");
    }

    private async Task ExpireCreateAsync(string token)
    {
        await Task.Delay(TimeSpan.FromMinutes(2));
        try { await CancelNewTicketAsync(token,CancellationToken.None); }
        catch (PlaywrightException) { }
    }

    public async Task CancelNewTicketAsync(string token, CancellationToken ct)
    {
        await _ticketReadGate.WaitAsync(ct);
        try
        {
            if (_pendingCreate is { } pending && pending.Preview.Token == token)
            { _pendingCreate = null; await CloseTicketFamilyAsync(pending.Page); }
        }
        finally { _ticketReadGate.Release(); }
    }

    public async Task<TicketCreateResult> ConfirmNewTicketAsync(AppSettings settings, string token, bool confirmed, CancellationToken ct)
    {
        if (!confirmed) throw new InvalidOperationException("Confirmez explicitement la création de ce ticket.");
        await _ticketReadGate.WaitAsync(ct);
        PendingCreate? p = null;
        bool attempted = false;
        var phase = "envoi";
        try
        {
            if (_pendingCreate?.Preview.Token != token || _pendingCreate == null) throw new InvalidOperationException("Cet aperçu a expiré ou a déjà été utilisé.");
            p = _pendingCreate; _pendingCreate = null;
            var preview = p.Preview;
            string baseUrl = p.Installation + "/front/";
            if (preview.ExpiresAt <= DateTimeOffset.UtcNow || ObjectIdentity.Installation(settings.PortalUrl) != p.Installation
                || !HasMatchingBrowserContext(settings) || p.Page.Context != _context || p.Page.IsClosed || p.Page.Url != preview.FormUrl)
                throw new InvalidOperationException("La source, la session ou le formulaire a changé. Préparez un nouvel aperçu.");
            // The retained form can still display an old principal after a change in a different browser tab.
            var fresh = await OpenCreateAsync(settings,p.Installation,ct);
            try
            {
                await CheckCreateSupportIdentityAsync(settings,fresh.Page,p.Installation,p.SupportIdentity,ct);
                if (fresh.Scope != p.Scope || fresh.Page.Url != preview.FormUrl || fresh.State.Action != p.Form.Action)
                    throw new InvalidOperationException("Le profil, les droits ou l’entité de création ont changé.");
            }
            finally { await CloseTicketFamilyAsync(fresh.Page); }
            if (await LiveScopeAsync(p.Page,new Uri(baseUrl+"ticket.php"),ct,true) != p.Scope)
                throw new InvalidOperationException("Le profil ou l’entité du formulaire a changé.");
            var before = await InspectCreateAsync(p.Page,baseUrl,settings,ct);
            if (before.Action != p.Form.Action || before.Snapshot != p.Form.Snapshot || !before.Fields.SequenceEqual(p.Form.Fields)
                || before.Title != p.Form.Title || before.Description != p.Form.Description)
                throw new InvalidOperationException("Le formulaire de création a changé. Relisez ses valeurs dans un nouvel aperçu.");
            var filled = JsonSerializer.Deserialize<CreateState>(await p.Page.EvaluateAsync<string>("a=>JSON.stringify(("+CreateFormScript+")(a))",CreateArgs(baseUrl,"fill",preview.Title,preview.Description)).WaitAsync(ct));
            if (filled is null || !string.IsNullOrEmpty(filled.Problem) || filled.Snapshot != before.Snapshot || !filled.Fields.SequenceEqual(before.Fields)
                || filled.Title != preview.Title || filled.Description.Replace("\r\n","\n") != preview.Description)
                throw new InvalidOperationException("Le formulaire GLPI n’a pas conservé les valeurs de l’aperçu.");
            ct.ThrowIfCancellationRequested();
            await p.Page.EvaluateAsync("token=>document.documentElement.dataset.glpiPilotPreview=token",token).WaitAsync(ct);
#if GLPI_PILOT_RUST
            p.Permit.Gate.Arm(confirmed, preview.ExpiresAt, p.Page.Context == _context && p.Page.Url == preview.FormUrl
                && HasMatchingBrowserContext(settings), before.Action, before.Action == filled.Action && before.Action == p.Form.Action,
                filled.Title == preview.Title && filled.Description.Replace("\r\n","\n") == preview.Description,
                filled.Snapshot == before.Snapshot && filled.Fields.SequenceEqual(before.Fields), ct);
#else
            p.Permit.Destination = before.Action;
            Interlocked.Exchange(ref p.Permit.Available,1);
#endif
            attempted = true;
            try { await p.Page.EvaluateAsync(CreateFormScript,CreateArgs(baseUrl,"submit",preview.Title,preview.Description,before.Snapshot)).WaitAsync(ct); }
            catch (PlaywrightException) when (p.Permit.Consumed) { /* A committed native navigation can destroy the old JavaScript context. */ }
            phase = "réponse";
            var response = await p.Permit.Response.Task.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(settings.DetailTimeoutSeconds,4,25)),ct);
            if (response.Status is < 200 or >= 400) return UnknownCreate();
            TicketReference? candidate = null;
            if (response.Status is >= 300 and < 400 && await response.HeaderValueAsync("location") is { } location
                && Uri.TryCreate(new Uri(before.Action),location,out var target)) candidate = CreateReceiptUrl(target.AbsoluteUri,baseUrl);
            if (candidate == null)
            {
                // A redirection can return to the same URL with a flash message. GLPI can also
                // redirect with JavaScript after HTML output. Wait for a new receipt document.
                phase = "notice";
                candidate = await ReadCreationNoticeAsync(p.Page, baseUrl, token, p.ExistingNotices, settings.DetailTimeoutSeconds, ct);
                if (candidate == null) return UnknownCreate();
            }
            // The POST response exposes its headers before Chromium finishes following its
            // native redirect. Read the receipt independently, without navigating that form
            // again or granting another submission. The existing family cleanup owns both pages.
            phase = "ouverture";
            var receiptPage = await LiveNewPageAsync(p.Page.Context,ct);
            OwnTicketPage(receiptPage,p.Page);
            await GuardCreatePageAsync(receiptPage,p.Installation,new CreatePermit());
            await LiveGotoAsync(receiptPage,candidate.Url,settings,ct);
            phase = "périmètre";
            await CheckCreateSupportIdentityAsync(settings,receiptPage,p.Installation,p.SupportIdentity,ct);
            await CheckLiveScopeAsync(receiptPage,new Uri(baseUrl+"ticket.php"),p.Scope,ct);
            phase = "fiche";
            await using var evidence = await receiptPage.WaitForFunctionAsync(CreateReceiptDetailScript,new { @base=baseUrl,url=candidate.Url,id=candidate.Id,title=preview.Title,description=preview.Description },
                new() { Timeout=Math.Clamp(settings.DetailTimeoutSeconds,3,12)*1000 }).WaitAsync(ct);
            return new("created",candidate.Id,candidate.Url,"Ticket #"+candidate.Id+" créé et relu dans GLPI.");
        }
        catch (Exception ex) when (attempted && ex is PlaywrightException or TimeoutException or OperationCanceledException or InvalidOperationException)
        {
            // Fixed stage and exception type only. No address, form data or raw browser message.
            Log?.Invoke($"CRÉATION · résultat non confirmé ({phase}, {ex.GetType().Name}).");
            return UnknownCreate();
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        { throw new InvalidOperationException("Le formulaire ou le droit de création GLPI n’a pas pu être vérifié. Préparez un nouvel aperçu."); }
        finally { try { if (p != null) await CloseTicketFamilyAsync(p.Page); } finally { _ticketReadGate.Release(); } }
    }

    // A script may replace the document again at the very same URL. Collect
    // values in one evaluation instead of keeping a JS handle across navigations.
    // Only the observation is repeated. Nothing here navigates or arms a form.
    private static async Task<TicketReference?> ReadCreationNoticeAsync(IPage page, string baseUrl,
        string token, string[] seen, int timeoutSeconds, CancellationToken ct)
    {
        var script = """
            a=>{
                if(document.readyState==='loading'||!document.documentElement||
                   document.documentElement.dataset.glpiPilotPreview===a.token)return [];
                if(!location.href.startsWith(a.base)||!['ticket.form.php','ticket.php','helpdesk.public.php','tracking.injector.php'].includes(location.pathname.split('/').pop()))return [];
                if(location.href.startsWith(a.base+'ticket.form.php?id='))return [location.href];
                return (LINKS)(a.base).filter(u=>!a.seen.includes(u));
            }
            """.Replace("LINKS",CreateReceiptLinkScript,StringComparison.Ordinal);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // A 200 POST can commit one page which then redirects via script to
        // a second one. Allow both loads, keeping the previous 12 s upper bound.
        var noticeSeconds = Math.Min(12, 2 * Math.Clamp(timeoutSeconds, 3, 12));
        limit.CancelAfter(TimeSpan.FromSeconds(noticeSeconds));
        while (!page.IsClosed)
        {
            limit.Token.ThrowIfCancellationRequested();
            try
            {
                var links = await page.EvaluateAsync<string[]>(script, new { token, @base = baseUrl, seen }).WaitAsync(limit.Token);
                if (links.Length > 0) return links.Length == 1 ? CreateReceiptUrl(links[0], baseUrl) : null;
            }
            catch (PlaywrightException ex) when (!page.IsClosed &&
                (ex.Message.Contains("Execution context was destroyed", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("Cannot find context with specified id", StringComparison.OrdinalIgnoreCase)))
            { /* Reading can resume on the replacement document. */ }
            await Task.Delay(150, limit.Token);
        }
        return null;
    }

    private static TicketReference? CreateReceiptUrl(string url,string baseUrl)
    {
        string prefix=baseUrl+"ticket.form.php?id=";
        if(!url.StartsWith(prefix,StringComparison.Ordinal))return null;
        string id=url[prefix.Length..];
#if GLPI_PILOT_RUST
        return id.Length <= 19 && RustInterop.Call<bool>(new { kind = "glpiReceipt", id }) ? new(id,url) : null;
#else
        return id.Length is >=1 and <=19 && id[0]!='0' && id.All(char.IsAsciiDigit) ? new(id,url) : null;
#endif
    }

    private static TicketCreateResult UnknownCreate() => new("unverified","","","La création n’a pas pu être vérifiée. Consultez vos tickets dans GLPI avant toute nouvelle tentative.");
}
