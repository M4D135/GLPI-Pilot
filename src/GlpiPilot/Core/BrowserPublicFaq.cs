using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed record RelaisPublicFaqHit(string Title, string Text, string Url);

public sealed partial class BrowserService
{
    private const int PublishedOpened = 3;
    private static bool IsSupportHome(string address,string installation) => address.Split('?','#')[0]==installation+SupportHome;
    private const string FaqForm = """
        url=>{
          if(location.origin+location.pathname!==url)return null;
          const forms=[...document.forms].filter(f=>f.method.toLowerCase()==='get' && f.action===url);
          const valid=forms.map(f=>[...f.elements].filter(e=>e.name==='contains' && e.tagName==='INPUT' &&
            e.type==='text' && !e.disabled && e.getClientRects().length)).filter(a=>a.length===1);
          return valid.length===1?{value:valid[0][0].value}:null;
        }
        """;
    private const string FaqRows = """
        a=>{
          const visible=e=>e&&e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]');
          const rows=[];
          for(const cell of document.querySelectorAll('table td .kb')) {
            if(!visible(cell)||cell.querySelector('.not-published'))continue;
            const icon=cell.querySelector(':scope > i.fa-question-circle.faq[title]');
            const links=[...cell.querySelectorAll(':scope > a[href]')].filter(visible);
            if(!visible(icon)||!icon.title.trim()||links.length!==1)continue;
            const url=new URL(links[0].href);
            if(url.origin+url.pathname!==a||url.username||url.password||url.hash||[...url.searchParams].length!==1
              ||!(/^[1-9][0-9]{0,18}$/).test(url.searchParams.get('id')||''))continue;
            if(!rows.some(r=>r[0]===url.href))rows.push([url.href,links[0].innerText.trim(),icon.title.trim()]);
            if(rows.length===3)break;
          }
          return rows;
        }
        """;
    private const string FaqAnswer = """
        a=>{
          if(location.href!==a.url)return null;
          const visible=e=>e&&e.getClientRects().length&&!e.closest('[hidden],[aria-hidden=true]');
          const clean=text=>(text||'').replace(/\s+/g,' ').trim();
          const answers=[...document.querySelectorAll('table.tab_cadre_fixe td #kbanswer')].filter(visible);
          if(answers.length!==1)return null;
          const body=answers[0], row=body.closest('tr'),table=row.closest('table'),titleCell=row.previousElementSibling?.querySelector('td.left');
          const heading=titleCell?.querySelector(':scope > h2');
          const footer=[...table.querySelectorAll('th.tdkb')].filter(visible);
          if(!visible(heading)||!footer.some(e=>!e.querySelector('.red,.not-published')&&e.innerText.split(/\r?\n/).some(line=>clean(line)===clean(a.badge))))return null;
          const title=clean(titleCell.innerText.slice(titleCell.innerText.indexOf(heading.innerText)+heading.innerText.length));
          const link=clean(a.label).replace(/(?:\.{2,}|…+)$/,'').trimEnd();
          const text=body.innerText.trim();
          return link && (title===clean(a.label)||link!==clean(a.label)&&title.startsWith(link)) && text
            ? [title.slice(0,320),text.slice(0,2400)]:null;
        }
        """;

    public async Task<IReadOnlyList<RelaisPublicFaqHit>> SearchPublicFaqAsync(AppSettings settings,string query,CancellationToken ct)
    {
        query=LiveInput(query,200);
        if(query.Length==0)return [];
        var installation=ObjectIdentity.Installation(settings.PortalUrl);
        string faq=installation+SupportHelp;
        await _ticketReadGate.WaitAsync(ct);
        IPage? page=null; string? original=null,before=null; bool searched=false;
        string identity="";
        KnowledgeSession? source=null;
        async Task CheckIdentity(IPage current,CancellationToken cancellation)
        {
            if(RequireRelaisSupportIdentity(settings)!=identity || await RelaisSupportIdentityAsync(current,installation,cancellation)!=identity)
            {
                await ForgetRelaisSupportSessionAsync();
                throw new InvalidOperationException("La session ou le profil de consultation de la FAQ a changé. Reconnectez-vous au portail.");
            }
        }
        async Task<string?> ReadSearch(IPage current,CancellationToken cancellation)
        {
            try
            {
                await using var control=await current.WaitForFunctionAsync(FaqForm,faq,new(){Timeout=Math.Clamp(settings.ListTimeoutSeconds,2,8)*1000}).WaitAsync(cancellation);
                return await control.EvaluateAsync<string>("e=>e.value").WaitAsync(cancellation);
            }
            catch(TimeoutException) { return null; }
        }
        try
        {
            identity=RequireRelaisSupportIdentity(settings);
            var portal=Volatile.Read(ref _supportSession)?.Portal ?? throw new InvalidOperationException("La session de la FAQ a expiré.");
            await CheckIdentity(portal,ct);
            if(portal.Url.Split('?','#')[0]!=faq && !await portal.EvaluateAsync<bool>("""
                faq=>[...document.querySelectorAll('#c_menu a[href],#menu a[href],nav a[href],aside.navbar a[href],header.navbar a[href],[role=navigation] a[href]')]
                  .some(link=>link.href===faq&&!link.matches('[aria-disabled=true],.disabled'))
                """,faq).WaitAsync(ct)) return [];
            page=await LiveNewPageAsync(portal.Context,ct); OwnTicketPage(page);
            var response=await page.GotoAsync(faq,new(){WaitUntil=WaitUntilState.DOMContentLoaded,Timeout=Math.Clamp(settings.ListTimeoutSeconds,3,45)*1000}).WaitAsync(ct);
            if(response is {Status:403 or 404})return [];
            await CheckIdentity(page,ct);
            if(response is {Status:>=400} || page.Url.Split('?','#')[0]!=faq)return [];
            // From GLPI 11 on, the page brings its list by itself: it is asked for in the same way, with the rights of the same session. Version 12
            // opens it on a first article, whose number follows the address.
            if(IsSupportHome(portal.Url,installation))
            {
                source=TrackKnowledge(page,settings,installation,true);
                before=await KnowledgeInputAsync(source,null,ct);
                if(before==null)return [];
                var published=(await ListedArticlesAsync(source,query,ArticlesListed,ct)).Where(article=>article.Published).Take(PublishedOpened);
                var articles=await WholeArticlesAsync(source,published,ct);
                await CheckIdentity(page,ct);
                return articles.Select(article=>new RelaisPublicFaqHit(article.Title,article.Text,article.Url)).ToList();
            }
            original=await ReadSearch(page,ct);
            if(original==null||original.Length>512||original.Any(char.IsControl))return [];
            string search=faq+"?contains="+Uri.EscapeDataString(query);
            searched=true;
            await LiveGotoAsync(page,search,settings,ct);
            await CheckIdentity(page,ct);
            if(page.Url!=search||await ReadSearch(page,ct)!=query)return [];
            var rows=await page.EvaluateAsync<string[][]>(FaqRows,faq).WaitAsync(ct);
            var hits=new List<RelaisPublicFaqHit>();
            await QuietAsync(page,faq,ct);
            foreach(var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                response=await page.GotoAsync(row[0],new(){WaitUntil=WaitUntilState.DOMContentLoaded,Timeout=Math.Clamp(settings.DetailTimeoutSeconds,3,45)*1000}).WaitAsync(ct);
                if(response is {Status:403 or 404})continue;
                await CheckIdentity(page,ct);
                if(response is {Status:>=400}||page.Url!=row[0])continue;
                var data=await page.EvaluateAsync<string[]?>(FaqAnswer,new {url=row[0],label=row[1],badge=row[2]}).WaitAsync(ct);
                if(data is {Length:2})hits.Add(new(data[0],data[1],row[0]));
            }
            await CheckIdentity(portal,ct);
            return hits;
        }
        finally
        {
            if(before!=null)await LeaveKnowledgeAsync(page,before,source);
            else try
            {
                // Both GLPI versions remember the FAQ search in the server session. Do not overwrite
                // a new search entered in another tab, or restore a filter under a different profile.
                if(page!=null && searched && original!=null && original!=query && HasRelaisSupportSession(settings))
                {
                    using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(7));
                    await LiveGotoAsync(page,faq,settings,cleanup.Token);
                    if(await RelaisSupportIdentityAsync(page,installation,cleanup.Token)==identity && await ReadSearch(page,cleanup.Token)==query)
                    {
                        await LiveGotoAsync(page,faq+"?contains="+Uri.EscapeDataString(original),settings,cleanup.Token);
                        await ReadSearch(page,cleanup.Token); // Native AJAX may apply the filter after DOMContentLoaded.
                    }
                }
            }
            catch(Exception e) when (e is PlaywrightException or InvalidOperationException or TimeoutException or OperationCanceledException)
            { Log?.Invoke("FAQ · restauration de la recherche non confirmée."); }
            finally { try { if(page!=null)await CloseTicketFamilyAsync(page); } finally { _ticketReadGate.Release(); } }
        }
    }
}
