using System.IO;
using System.Text;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

/// <summary>An article of the knowledge base of GLPI. Published: the helpdesk put it in its FAQ, for everybody.</summary>
public sealed record GlpiArticle(string Id, string Title, string Text, string Url, bool Published);

// The knowledge base as a technician reads it in GLPI, with the rights of the open session. GLPI sorts the articles by relevance and gives an
// extract of each one. The caller chooses among them, and only those are opened: GLPI counts every opening as a view of the article.
public sealed partial class BrowserService
{
    private const int ArticlesListed = 8, ArticlesOpened = 2, ArticlesCompared = 50, ArticleCharacters = 4000;
    private static readonly TimeSpan KnowledgeLeaving = TimeSpan.FromSeconds(20);

    // The parts of the page that GLPI itself asks for when a tab is clicked, in every version from 9.5 on. They are read as inert documents:
    // nothing in them runs, and nothing is loaded from elsewhere.
    private const string KnowledgeTabs = """
        const root=location.pathname.slice(0,location.pathname.indexOf('/front/'));
        // Whoever only has the published help stays in its page: the list and the articles have the same address there.
        const help=location.pathname===root+'/front/helpdesk.faq.php';
        const shelf=help?location.pathname:root+'/front/knowbaseitem.php',sheet=help?location.pathname:root+'/front/knowbaseitem.form.php';
        const flat=text=>(text||'').replace(/[\s\u00a0]+/g,' ').trim().replace(/ ?\(\.\.\.\)$/,'…');
        const tab=async asked=>{
          // A template has no browsing context. Article scripts, frames and images stay inert.
          const parse=html=>{
            const template=document.createElement('template');
            template.innerHTML=html;
            return template.content;
          };
          if(typeof a.html==='string')return parse(a.html);
          const url=new URL(root+'/ajax/common.tabs.php',location.origin);
          for(const [key,value] of Object.entries(asked))url.searchParams.set(key,value);
          const reply=await fetch(url,{credentials:'same-origin',redirect:'error',cache:'no-store'});
          return reply.ok?parse(await reply.text()):null;
        };
        """;
    private const string KnowledgeShelf = KnowledgeTabs + """
        // The list, with the box where one types. A list that GLPI refuses is not an empty one.
        const shown=async contains=>{
          const page=await tab({_target:shelf,_itemtype:'Knowbase',_glpi_tab:'Knowbase$1',...(contains===null?{}:{contains})});
          if(!page)throw new Error('La base de connaissances de GLPI n’a pas répondu.');
          return [page,page.querySelector('form input[name=contains]')];
        };
        """;
    // What is typed there now: nothing at all when this profile has no list.
    private const string KnowledgeTyped = "async a=>{" + KnowledgeShelf + "const [,box]=await shown(a.query);return box?box.getAttribute('value')||'':null;}";
    private const string KnowledgeList = "async a=>{" + KnowledgeShelf + """
          const [found,box]=await shown(a.query);
          if(!box)return null;
          const rows=[];
          for(const cell of found.querySelectorAll('.kb')){
            const link=cell.querySelector(':scope > a[href]');
            if(!link||cell.querySelector('.not-published'))continue;
            const url=new URL(link.getAttribute('href'),location.href),id=url.searchParams.get('id')||'';
            if(url.origin!==location.origin||url.pathname!==sheet||!/^[1-9][0-9]{0,18}$/.test(id)||rows.some(row=>row[0]===id))continue;
            rows.push([id,flat(link.textContent).slice(0,320),flat(cell.parentElement?.querySelector('.kb_resume')?.textContent).slice(0,700),url.origin+url.pathname+'?id='+id,cell.querySelector('.faq')?'1':'']);
            if(rows.length===a.most)break;
          }
          return rows;
        }
        """;
    private const string KnowledgeArticle = "async a=>{" + KnowledgeTabs + """
          const page=await tab({_target:sheet,_itemtype:'KnowbaseItem',_glpi_tab:'KnowbaseItem$1',id:a.id});
          const body=page?.querySelector('#kbanswer,[data-glpi-kb-content],.rich_text_container');
          if(!body)return null;
          const blocks=/^(?:P|DIV|LI|UL|OL|TR|TABLE|PRE|BLOCKQUOTE|SECTION|H[1-6])$/,out=[];
          const rank=item=>item.parentElement.start+[...item.parentElement.children].filter(child=>child.tagName==='LI').indexOf(item);
          const walk=node=>{
            if(node.nodeType===3){out.push(node.parentElement?.closest('pre')?node.data:node.data.replace(/[\s\u00a0]+/g,' '));return;}
            if(node.nodeType!==1||/^(?:SCRIPT|STYLE|TEMPLATE|NOSCRIPT)$/.test(node.tagName))return;
            const block=blocks.test(node.tagName);
            if(block||node.tagName==='BR')out.push('\n');
            if(node.tagName==='LI')out.push(node.parentElement?.tagName==='OL'?rank(node)+'. ':'- ');
            if(/^T[DH]$/.test(node.tagName))out.push(' ');
            node.childNodes.forEach(walk);
            if(block)out.push('\n');
          };
          walk(body);
          const text=out.join('').replace(/[ \t\u00a0]*\n[ \t\u00a0]*/g,'\n').replace(/\n{2,}/g,'\n').replace(/[ \t\u00a0]{2,}/g,' ').trim();
          // The list cuts a long title. Versions 9.5 and 10 write it whole beside its heading, version 12 in a title of its own.
          const cell=page.querySelector('#kbanswer')?.closest('tr')?.previousElementSibling?.querySelector('td.left'),heading=cell?.querySelector(':scope > h2');
          const title=cell&&heading?flat(cell.textContent).slice(flat(heading.textContent).length).trim():flat(page.querySelector('[data-glpi-kb-subject]')?.textContent);
          // A step cut in its middle would pass for a whole one.
          const part=text.slice(0,a.most),line=part.lastIndexOf('\n');
          return text?[title.slice(0,320),text===part?text:(line>a.most/2?part.slice(0,line):part.replace(/\s+\S*$/,''))+'\n… (suite dans GLPI)']:null;
        }
        """;

    /// <summary>The articles that this session may read and that <paramref name="choose"/> keeps among those that GLPI finds, whole. None when the
    /// profile does not open the knowledge base. It throws when the session is closed or GLPI cannot be read. It never opens a browser: the
    /// articles only complete an answer.</summary>
    public async Task<IReadOnlyList<GlpiArticle>> SearchKnowledgeBaseAsync(AppSettings settings, string query,
        Func<IReadOnlyList<GlpiArticle>, CancellationToken, Task<IReadOnlyList<GlpiArticle>>> choose, CancellationToken ct)
    {
        query = LiveInput(query, 200);
        return query.Length == 0 ? [] : await InKnowledgeBaseAsync(settings, async page =>
        {
            var listed = await ListedArticlesAsync(page, query, ArticlesListed, ct);
            return listed.Count == 0 ? [] : await WholeArticlesAsync(page, (await choose(listed, ct)).Take(ArticlesOpened), ct);
        }, ct) ?? [];
    }

    /// <summary>Tells of each article whether GLPI still lists it for this session, when it is searched by its own words. None is opened: GLPI counts no
    /// view. Each one is told as soon as it is known.</summary>
    public async Task CheckArticlesAsync(AppSettings settings, IReadOnlyList<(string Url, string Query)> articles, Action<string, bool> told, CancellationToken ct)
    {
        var asked = articles.Select(article => (article.Url, Query: LiveInput(article.Query, 200))).Where(article => article.Query.Length > 0).ToList();
        if (asked.Count == 0) return;
        await InKnowledgeBaseAsync(settings, async page =>
        {
            foreach (var (url, query) in asked) told(url, (await ListedArticlesAsync(page, query, ArticlesCompared, ct)).Any(article => article.Url == url));
            return asked;
        }, ct);
    }

    // Null when the profile does not open the knowledge base.
    private async Task<T?> InKnowledgeBaseAsync<T>(AppSettings settings, Func<KnowledgeSession, Task<T>> read, CancellationToken ct) where T : class
    {
        var installation = ObjectIdentity.Installation(settings.PortalUrl);
        await _ticketReadGate.WaitAsync(ct);
        IPage? page = null; string? before = null; KnowledgeSession? source = null;
        try
        {
            if (!HasMatchingBrowserContext(settings) || _context is not { } context) throw new InvalidOperationException("Ouvrez une session GLPI.");
            page = await LiveNewPageAsync(context, ct); OwnTicketPage(page);
            var response = await AskGlpiAsync(page, installation + "/front/knowbaseitem.php", Math.Clamp(settings.ListTimeoutSeconds, 3, 45) * 1000, settings, ct);
            EnsureServed(response);
            if (response is { Status: 403 or 404 }) return null;
            // The same proof as for the published help: a page of this GLPI, with a way out, that belongs to somebody.
            if (response is { Status: >= 400 } || (await RelaisSupportIdentityAsync(page, installation, ct)).Length == 0) throw new InvalidOperationException("La session GLPI n’est pas ouverte.");
            source = TrackKnowledge(page, settings, installation, false);
            before = await KnowledgeInputAsync(source, null, ct);
            if (before == null) return null;
            var result = await read(source);
            source.Check();
            return result;
        }
        finally { await LeaveKnowledgeAsync(page, before, source); }
    }

    /// <summary>Ends once the last reading has left the knowledge base as the person had it.</summary>
    internal Task KnowledgeLeft { get; private set; } = Task.CompletedTask;

    // GLPI remembers the last search of the session, and shows it to the person who opens the knowledge base next. Theirs is put back however the
    // reading ended, a question that was stopped included. The answer does not wait for it; the next reading of GLPI does.
    private Task LeaveKnowledgeAsync(IPage? page, string? before, KnowledgeSession? source)
    {
        if (page is null || before is null || source?.LastQuery is not { } last || last == before) return CloseAsync();
        KnowledgeLeft = PutBackAsync();
        return Task.CompletedTask;

        async Task PutBackAsync()
        {
            try
            {
                using var limit = new CancellationTokenSource(KnowledgeLeaving);
                var shown = await KnowledgeInputAsync(source, null, limit.Token);
                if (shown == last)
                    await KnowledgeInputAsync(source, before, limit.Token);
            }
            catch (Exception error) when (error is PlaywrightException or TimeoutException or OperationCanceledException or InvalidOperationException or InvalidDataException)
            { Log?.Invoke("BASE DE CONNAISSANCES · la recherche d’avant n’a pas été remise dans GLPI."); }
            finally { await CloseAsync(); }
        }
        async Task CloseAsync() { try { if (page != null) await CloseTicketFamilyAsync(page); } finally { _ticketReadGate.Release(); } }
    }

    private sealed record KnowledgeSession(IPage Page, string Installation, bool Faq, int TimeoutMs, Func<bool> Current)
    {
        // A batch can include the initial query or a value retyped in another tab.
        // Only undo the last search we actually attempted.
        public string? LastQuery { get; set; }
        public void Check()
        {
            if (!Current()) throw new InvalidOperationException(ChangedSession);
        }
    }

    private KnowledgeSession TrackKnowledge(IPage page, AppSettings settings, string installation, bool faq)
    {
        var path = installation + (faq ? SupportHelp : "/front/knowbaseitem.php");
        // GLPI 12 can redirect the technician's shelf to its authorized root article.
        // Pin the exact destination. No other page, profile or installation qualifies.
        var opened = page.Url;
        var rootArticle = installation + "/front/knowbaseitem.form.php?id=";
        if (opened.Split('?', '#')[0] != path &&
            (faq || !opened.StartsWith(rootArticle, StringComparison.Ordinal) ||
             !System.Text.RegularExpressions.Regex.IsMatch(opened[rootArticle.Length..], @"\A[1-9][0-9]{0,18}\z")))
            throw new InvalidOperationException(ChangedSession);
        var revision = Interlocked.Read(ref _sessionRevision);
        var context = page.Context;
        _navigationTimes.TryGetValue(page, out var observed);
        bool Current() => !page.IsClosed && IsCurrentContext(context, settings) && revision == Interlocked.Read(ref _sessionRevision)
            && page.Url == opened && _navigationTimes.TryGetValue(page, out var latest) && latest == observed
            && (!faq || HasRelaisSupportSession(settings));
        return new(page, installation, faq, Math.Clamp(settings.ListTimeoutSeconds, 3, 45) * 1000, Current);
    }

    private async Task<T> KnowledgeReadAsync<T>(KnowledgeSession source, string script, string? query,
        string? id, int most, CancellationToken ct)
    {
        source.Check();
        ct.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(source.TimeoutMs);
        string? html = null;
        try
        {
#if GLPI_PILOT_RUST
            if (UseChromiumStream(source.Page.Context))
            {
                var installation = new Uri(source.Installation);
                var sheet = source.Faq ? SupportHelp : id == null ? "/front/knowbaseitem.php" : "/front/knowbaseitem.form.php";
                var target = installation.AbsolutePath.TrimEnd('/') + sheet;
                var type = id == null ? "Knowbase" : "KnowbaseItem";
                var suffix = $"_target={Uri.EscapeDataString(target)}&_itemtype={type}&_glpi_tab={type}%241";
                if (id != null) suffix += "&id=" + Uri.EscapeDataString(id);
                else if (query != null) suffix += "&contains=" + Uri.EscapeDataString(query);
                var address = new Uri(source.Installation + "/ajax/common.tabs.php?" + suffix);
                using var buffer = new MemoryStream();
                await ReadAuthenticatedAsync(source.Page.Context, address, null, buffer, source.Current, limit.Token);
                html = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            }
#endif
            source.Check();
            var value = await source.Page.EvaluateAsync<T>(script, new { query, id, most, html }).WaitAsync(limit.Token);
            source.Check();
            return value;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException("Le délai de lecture de la base de connaissances est dépassé."); }
    }

    private Task<string?> KnowledgeInputAsync(KnowledgeSession source, string? query, CancellationToken ct) =>
        KnowledgeReadAsync<string?>(source, KnowledgeTyped, query, null, 0, ct);

    private async Task<List<GlpiArticle>> ListedArticlesAsync(KnowledgeSession source, string query, int most, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        source.LastQuery = query;
        return (await KnowledgeReadAsync<string[][]?>(source, KnowledgeList, query, null, most, ct) ?? [])
            .Where(row => row is { Length: 5 }).Select(row => new GlpiArticle(row[0], row[1], row[2], row[3], row[4].Length > 0)).ToList();
    }

    private async Task<List<GlpiArticle>> WholeArticlesAsync(KnowledgeSession source, IEnumerable<GlpiArticle> articles, CancellationToken ct)
    {
        var read = new List<GlpiArticle>();
        foreach (var article in articles)
        {
            var whole = await KnowledgeReadAsync<string[]?>(source, KnowledgeArticle, null, article.Id, ArticleCharacters, ct);
            if (whole is { Length: 2 }) read.Add(article with { Title = whole[0].Length > 0 ? whole[0] : article.Title, Text = whole[1] });
        }
        return read;
    }
}
