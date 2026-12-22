using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed record GlpiObjectModule(string Key, string Label);
public sealed record GlpiArchiveObject(string Id, string Title, string[] Cells)
{
    public Dictionary<string, string> Fields { get; set; } = new();
}
public sealed record GlpiObjectListPage(int Start, int Total, int PageSize, string Scope, string[] Headers, GlpiArchiveObject[] Rows)
{
    internal string Identity => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", Rows.Select(row => row.Id)))));
}

public sealed partial class BrowserService
{
    // Only list controllers with a known read-only GET are opened from a menu.
    // Unknown plugin or administration routes remain available through GLPI itself.
    private static readonly HashSet<string> ObjectLists = new((
        "computer monitor software networkequipment peripheral printer cartridgeitem consumableitem phone rack enclosure " +
        "pdu passiveequipment unmanaged cable appliance databaseinstance database softwarelicense line " +
        "problem change recurrentchange ticketrecurrent itilfollowuptemplate solutiontemplate tasktemplate " +
        "supplier contact contract document budget project projecttask knowbaseitem reminder rssfeed " +
        "user group entity profile location network vlan domain datacenter cluster reservationitem certificate " +
        "servicelevel agreement sla ola itilcategory").Split(' '), StringComparer.Ordinal);

    internal static string ObjectListUrl(string portal, string key)
    {
        if (!ObjectLists.Contains(key)) throw new InvalidDataException("Ce module ne possède pas de lecteur de liste GLPI reconnu.");
        var uri = TargetUrlPolicy.Validate(portal);
        return uri.GetLeftPart(UriPartial.Authority) + TargetUrlPolicy.DeploymentBase(portal) + "front/" + key + ".php";
    }

    private async Task<IBrowserContext> ObjectSessionAsync(AppSettings settings, CancellationToken ct)
    {
        if (_context is null || _profileInstallation != ObjectIdentity.InstallationKey(settings.PortalUrl))
            await OpenAsync(settings, ct).ConfigureAwait(false);
        return _context ?? throw new InvalidOperationException("Ouvrez la session GLPI.");
    }

    public async Task<GlpiObjectModule[]> DiscoverObjectModulesAsync(AppSettings settings, CancellationToken ct)
    {
        await ObjectSessionAsync(settings, ct).ConfigureAwait(false);
        var deployment = TargetUrlPolicy.DeploymentBase(settings.PortalUrl);
        var uri = TargetUrlPolicy.Validate(settings.PortalUrl);
        var catalog = new Dictionary<string, GlpiObjectModule>(StringComparer.Ordinal);
        // Keep the first-choice navigation context. An old open tab must not add
        // a module from an earlier profile or a different installation.
        var page = ActivePage;
        if (page is null || !Uri.TryCreate(page.Url, UriKind.Absolute, out var current)
            || current.GetLeftPart(UriPartial.Authority) != uri.GetLeftPart(UriPartial.Authority)
            || !current.AbsolutePath.StartsWith(deployment, StringComparison.Ordinal))
            page = await OpenTargetAsync(settings, ct).ConfigureAwait(false);
        var moduleJson = await page.EvaluateAsync<string>("""
            args => {
              if(location.origin!==args.origin || !location.pathname.startsWith(args.deployment))return "[]";
              const found = new Map(), prefix=args.deployment+'front/';
              for(const a of document.querySelectorAll('nav a[href],aside a[href],header a[href],#menu_all a[href],#c_menu a[href],#c_ssmenu1 a[href],#c_ssmenu2 a[href],#menu a[href],.main-menu a[href]')){
                const u=new URL(a.href,document.baseURI);
                if(u.origin!==location.origin||!u.pathname.startsWith(prefix)||u.search||u.hash||u.username||u.password)continue;
                const m=/^([a-z][a-z0-9]*)\.php$/.exec(u.pathname.slice(prefix.length));
                if(!m||!args.keys.includes(m[1]))continue;
                const label=(a.getAttribute('aria-label')||a.textContent||a.title||m[1]).replace(/\s+/g,' ').trim().slice(0,200);
                if(!found.has(m[1]))found.set(m[1],{Key:m[1],Label:label||m[1]});
              }
              return JSON.stringify([...found.values()]);
            }
            """, new { origin = uri.GetLeftPart(UriPartial.Authority), deployment, keys = ObjectLists.ToArray() }).WaitAsync(ct);
        foreach (var module in JsonSerializer.Deserialize<GlpiObjectModule[]>(moduleJson) ?? [])
            if (ObjectLists.Contains(module.Key)) catalog.TryAdd(module.Key, module);
        return catalog.Values.OrderBy(x => x.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task OpenObjectModuleAsync(AppSettings settings, string key, string? id, CancellationToken ct)
    {
        var baseUrl = ObjectListUrl(settings.PortalUrl, key);
        if (!string.IsNullOrEmpty(id))
        {
            if (!Regex.IsMatch(id, @"\A[1-9][0-9]{0,19}\z", RegexOptions.CultureInvariant)) throw new InvalidDataException("Identifiant GLPI invalide.");
            baseUrl = baseUrl[..^4] + ".form.php?id=" + id;
        }
        var context = await ObjectSessionAsync(settings, ct).ConfigureAwait(false);
        var page = await context.NewPageAsync().ConfigureAwait(false);
        OwnTicketPage(page);
        try
        {
            await page.GotoAsync(baseUrl, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = settings.ListTimeoutSeconds * 1000 }).WaitAsync(ct);
            await ShowBrowserAsync(page, ct).ConfigureAwait(false);
        }
        catch { if (!page.IsClosed) await page.CloseAsync().ConfigureAwait(false); throw; }
    }

    internal const string ReadObjectList = """
        arg => {
          const visible=e=>e&&e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]')&&getComputedStyle(e).visibility!=='hidden';
          const txt=e=>(e?.innerText||'').trim();
          if(location.origin+location.pathname!==arg.baseUrl)throw Error('adresse');
          const owners=[...document.querySelectorAll('form[data-search-itemtype],form[name^="massform"]')].filter(e=>visible(e)&&
            (e.dataset.searchItemtype||e.name.slice(8)).toLowerCase()===arg.key);
          if(owners.length>1)throw Error('liste');
          const owner=owners[0]||document;
          // GLPI 9.5 can omit the mass-action form for a read-only profile.
          // In that case the URL, the unique legacy result table, row IDs and
          // pager ranges must together identify the list.
          const tables=[...owner.querySelectorAll(owners.length?'table.search-results,table.tab_cadrehov,table.tab_cadre_fixehov':'table.tab_cadrehov,table.tab_cadre_fixehov')].filter(visible);
          if(tables.length!==1)throw Error('tableau');
          const table=tables[0], legacy=!owners.length||!owner.hasAttribute('data-count');
          let start,total,size;
          if(legacy){
            const pagers=[...document.querySelectorAll('table.tab_cadre_pager')].filter(visible);
            const ranges=pagers.flatMap(p=>[...p.querySelectorAll('td.b')].map(e=>(txt(e).match(/\d[\d \u00a0\u202f]*/g)||[]).map(v=>Number(v.replace(/\s/g,''))))).filter(a=>a.length===3);
            const limits=pagers.flatMap(p=>[...p.querySelectorAll('[name=glpilist_limit]')].map(e=>Number(e.value)));
            if(!ranges.length||!limits.length||ranges.some(r=>r.join()!==ranges[0].join())||limits.some(v=>v!==limits[0]))throw Error('plage');
            [start,,total]=ranges[0]; start=total===0?0:start-1;size=limits[0];
            if(ranges[0][1]!==Math.min(total,start+size))throw Error('plage');
          }else{
            const number=n=>/^\d+$/.test(owner.dataset[n]||'')?Number(owner.dataset[n]):-1;
            start=number('start');total=number('count');size=number('limit');
          }
          if(![start,total,size].every(Number.isSafeInteger)||start!==arg.start||size<1||total<0||start>total)throw Error('plage');
          const heading=[...table.querySelectorAll('thead tr')].filter(r=>r.closest('table')===table);
          if(heading.length!==1)throw Error('colonnes');
          const columns=[...heading[0].cells];
          if(columns.length>500||columns.some(c=>c.colSpan!==1))throw Error('colonnes');
          const sensitive=/mot de passe|password|passphrase|secret|(?:api|access|auth|private|privée?|ssh|session)[ -]?(?:token|key|cl[ée])|cl[ée][ -](?:api|privée?|ssh|accès)|jeton|token/i;
          const keep=columns.map((e,i)=>({i,h:txt(e)})).filter(({i,h})=>visible(columns[i])&&h&&!sensitive.test(h));
          if(!keep.length)throw Error('colonnes');
          const Headers=keep.map(x=>x.h);
          const base=new URL(arg.baseUrl), path=base.pathname.slice(0,-4)+'.form.php';
          const Rows=[];let chars=0;
          for(const row of table.tBodies.length?[...table.tBodies].flatMap(b=>[...b.rows]):[]){
            if(!visible(row)||[...row.cells].every(c=>c.localName==='th'))continue;
            const links=[...row.querySelectorAll('a[href]')].filter(a=>a.closest('tr')===row && visible(a)).map(a=>[a,new URL(a.href,document.baseURI)])
              .filter(([a,u])=>u.origin===base.origin&&u.pathname===path&&!u.username&&!u.password&&u.searchParams.getAll('id').length===1&&/^[1-9]\d{0,19}$/.test(u.searchParams.get('id')));
            if(!links.length&&total===0)continue;
            if(!links.length||row.cells.length!==columns.length||new Set(links.map(([,u])=>u.searchParams.get('id'))).size!==1)throw Error('identité');
            const Cells=keep.map(x=>txt(row.cells[x.i]));
            const Title=txt(links[0][0]).slice(0,1000);
            chars+=Cells.reduce((n,x)=>n+x.length,0);
            if(chars>16000000)throw Error('volume de page');
            Rows.push({Id:links[0][1].searchParams.get('id'),Title,Cells});
          }
          if(Rows.length!==Math.min(size,total-start)||new Set(Rows.map(r=>r.Id)).size!==Rows.length)throw Error('couverture');
          const forms=[...document.querySelectorAll('form[name^="searchform" i],form.search-form-container')].filter(f=>new URL(f.action||location.href,document.baseURI).pathname===base.pathname);
          const context=[...document.querySelectorAll('#header_top,#c_ssmenu2,body>.page>header.navbar,body>.page>aside.navbar')].map(txt);
          const profile=[...document.querySelectorAll('select[name=newprofile],select[name=active_entity],input[name=profiles_id],input[name=active_entity]')].map(e=>[e.name,e.value]);
          if(!context.some(Boolean)&&!profile.length)throw Error('périmètre');
          const filters=forms.flatMap(f=>[...f.elements].filter(e=>/^(?:meta)?criteria\[|^(?:is_deleted|savedsearches_id|sort|order)(?:\[|$)/.test(e.name)).map(e=>[e.name,e.value]));
          return JSON.stringify({Start:start,Total:total,PageSize:size,Scope:JSON.stringify([context,profile,filters,Headers,arg.includeFields]),Headers,Rows});
        }
        """;

    private const string ReadObjectFields = """
        arg => {
          const u=new URL(arg.address), live=new URL(location.href);
          if(live.origin!==u.origin||live.pathname!==u.pathname||live.searchParams.getAll('id').length!==1||live.searchParams.get('id')!==arg.id)throw Error('adresse fiche');
          const visible=e=>e&&e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]')&&getComputedStyle(e).visibility!=='hidden';
          const forms=[...document.forms].filter(f=>visible(f)&&new URL(f.action||location.href,document.baseURI).origin===u.origin
            &&new URL(f.action||location.href,document.baseURI).pathname===u.pathname&&[...f.elements].filter(e=>e.name==='id').length===1
            &&[...f.elements].some(e=>e.name==='id'&&e.value===arg.id));
          if(forms.length!==1)throw Error('identité fiche');
          const result=Object.create(null), form=forms[0]; let length=0;
          const sensitive=/passw|passwd|passphrase|mot de passe|secret|token|jeton|(?:api|auth|access|ssh|private)[ _-]?(?:key|cl[ée])|cl[ée][ _-]?(?:api|priv|ssh|accès)|cookie|credential/i;
          for(const e of form.elements){
            if(!e.name||!visible(e)||!['INPUT','SELECT','TEXTAREA'].includes(e.tagName)||e.tagName==='INPUT'&&!['text','number','date','datetime-local','email','tel','url','time','checkbox','radio'].includes(e.type))continue;
            const label=([...e.labels||[]].map(l=>(l.innerText||'').trim()).filter(Boolean).join(' · ')||e.getAttribute('aria-label')||e.name).trim();
            if(sensitive.test(label)||sensitive.test(e.name)||e.autocomplete?.includes('password')||e.type==='radio'&&!e.checked)continue;
            const value=e.tagName==='SELECT'?[...e.selectedOptions].map(o=>o.textContent.trim()).join(' · '):e.type==='checkbox'?(e.checked?'Oui':'Non'):e.value;
            const name=Object.hasOwn(result,label)?label+' ['+e.name+']':label;
            if(Object.hasOwn(result,name))throw Error('champs ambigus');
            length+=name.length+value.length;
            if(length>1000000||Object.keys(result).length>=256)throw Error('volume fiche');
            result[name]=value;
          }
          if(!Object.keys(result).length)throw Error('champs de consultation absents');
          return JSON.stringify(result);
        }
        """;

    private static async Task<GlpiObjectListPage> ReadNativeObjectPageAsync(IPage page, string baseUrl, string key, int start,
        bool includeFields, AppSettings settings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await page.GotoAsync(start == 0 ? baseUrl : baseUrl + "?start=" + start.ToString(System.Globalization.CultureInfo.InvariantCulture),
            new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = settings.ListTimeoutSeconds * 1000 }).WaitAsync(ct);
        await page.Locator("form[data-search-itemtype] table.search-results,table.tab_cadrehov,table.tab_cadre_fixehov").First.WaitForAsync(new() { Timeout = settings.ListTimeoutSeconds * 1000 }).WaitAsync(ct);
        var pageJson = await page.EvaluateAsync<string>(ReadObjectList, new { baseUrl, key, start, includeFields }).WaitAsync(ct);
        var data = JsonSerializer.Deserialize<GlpiObjectListPage>(pageJson) ?? throw new InvalidDataException("La liste reçue est vide.");
        if (data.Scope.Length > 100000) throw new InvalidDataException("Le contexte de cette liste GLPI est trop volumineux.");
        return data with { Scope = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.Scope))) };
    }

    internal async Task<GlpiObjectListPage> ReadRelaisObjectsAsync(AppSettings settings, string key, int offset, CancellationToken ct)
    {
        if (!(await DiscoverObjectModulesAsync(settings, ct)).Any(module => module.Key == key))
            throw new InvalidOperationException("Ce module ne figure pas dans le menu GLPI du profil actif.");
        var url = ObjectListUrl(settings.PortalUrl, key);
        var context = await ObjectSessionAsync(settings, ct);
        var page = await NewWorkPageAsync(context, ct);
        OwnTicketPage(page);
        try { return await ReadNativeObjectPageAsync(page, url, key, offset, false, settings, ct); }
        catch (PlaywrightException) { throw new InvalidOperationException("GLPI ne confirme pas la liste et les droits de ce module."); }
        finally { if (!page.IsClosed) await CloseTicketPageAsync(page); }
    }

    public async Task ArchiveObjectModuleAsync(AppSettings settings, string key, TicketLibraryStore store,
        bool restart, Action<string> progress, CancellationToken ct, bool includeFields = false)
    {
        var baseUrl = ObjectListUrl(settings.PortalUrl, key);
        var installation = ObjectIdentity.Installation(settings.PortalUrl);
        var context = await ObjectSessionAsync(settings, ct).ConfigureAwait(false);
        var page = await NewWorkPageAsync(context, ct).ConfigureAwait(false);
        OwnTicketPage(page);
        Task<GlpiObjectListPage> ReadPage(int start) => ReadNativeObjectPageAsync(page, baseUrl, key, start, includeFields, settings, ct);
        IPage? detail = null;
        try
        {
            var first = await ReadPage(0);
            var state = await store.StartObjectArchiveAsync(installation, key, first, restart, ct);
            if (state.Done && !restart) { progress($"{key} · archive déjà terminée."); return; }
            var part = first;
            if (state.Offset > 0)
            {
                var previous = state.LastStart == 0 ? first : await ReadPage(state.LastStart);
                if (previous.Identity != state.LastIdentity || previous.Total != first.Total || previous.Scope != first.Scope)
                    throw new InvalidOperationException("La dernière page enregistrée a changé. Relancez une nouvelle archive du module.");
                part = await ReadPage(state.Offset);
            }
            while (true)
            {
                if (part.Total != first.Total || part.Scope != first.Scope)
                    throw new InvalidOperationException("La liste, ses filtres ou le profil GLPI ont changé. L’archive est partielle.");
                if (includeFields && part.Rows.Length != 0)
                {
                    if (detail is null)
                    {
                        detail = await NewWorkPageAsync(context, ct).ConfigureAwait(false);
                        OwnTicketPage(detail);
                    }
                    foreach (var row in part.Rows)
                    {
                        ct.ThrowIfCancellationRequested();
                        var address = baseUrl[..^4] + ".form.php?id=" + row.Id;
                        await QuietAsync(detail, address, ct);
                        await detail.GotoAsync(address, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = settings.DetailTimeoutSeconds * 1000 }).WaitAsync(ct);
                        await detail.Locator("form").Filter(new() { Has = detail.Locator("input[name=id]") }).First.WaitForAsync(
                            new() { State = WaitForSelectorState.Attached, Timeout = settings.DetailTimeoutSeconds * 1000 }).WaitAsync(ct);
                        var fields = await detail.EvaluateAsync<string>(ReadObjectFields, new { address, id = row.Id }).WaitAsync(ct);
                        row.Fields = JsonSerializer.Deserialize<Dictionary<string, string>>(fields) ?? throw new InvalidDataException("La fiche GLPI est illisible.");
                    }
                }
                state = await store.SaveObjectPageAsync(installation, key, state, part, ct);
                progress($"{key} · {state.Offset:N0} / {first.Total:N0} objets enregistrés.");
                if (state.Done) break;
                part = await ReadPage(state.Offset);
            }
        }
        catch (PlaywrightException)
        {
            throw new InvalidOperationException($"La liste « {key} » ou ses identifiants et sa pagination ne sont pas lisibles avec le profil GLPI actuel. Les pages enregistrées restent disponibles.");
        }
        finally
        {
            try { if (detail is { IsClosed: false }) await CloseTicketPageAsync(detail); }
            finally { if (!page.IsClosed) await CloseTicketPageAsync(page); }
        }
    }
}
