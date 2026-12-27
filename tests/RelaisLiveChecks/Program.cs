using GlpiPilot.Core;
using Microsoft.Playwright;
using System.Net;

if (RelaisDecisionWorker.TryRunBundled(args, out var workerCode)) { Environment.ExitCode = workerCode; return; }
if (RelaisLlamaWorker.TryRunBundled(args, out var engineCode)) { Environment.ExitCode = engineCode; return; }
if (RelaisHarnessFakes.TryRun(args, out var fakeCode)) { Environment.ExitCode = fakeCode; return; }
using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = Environment.GetEnvironmentVariable("GLPI_TEST_CHROMIUM"),
    Headless = true, Args = ["--no-sandbox"] });
if (args.Contains("--only-support-fallback")) { await SupportFallbackChecks.RunAsync(browser); return; }
if (args.Contains("--only-support-login")) { await SupportLoginChecks.RunAsync(browser); return; }
if (args.Contains("--only-faq")) { await PublicFaqChecks.RunAsync(browser); return; }
if (args.Contains("--only-user-harness")) { await PublicFaqChecks.RunAsync(browser, withHarness: true); return; }
if (args.Contains("--only-user-history")) { await PublicFaqChecks.RunAsync(browser, withHistory: true); return; }
if (args.Contains("--only-create")) { await TicketCreateChecks.RunAsync(browser, new AgentJourney.NoDialogs()); return; }
if (args.Contains("--only-manual-learning")) { await ManualLearningUiChecks.RunAsync(browser); return; }
if (args.Contains("--only-precedents")) { await WrittenJourney.RunAsync(browser, onlyPrecedents: true); await ManualLearningUiChecks.RunAsync(browser); return; }
if (args.Contains("--only-written")) { await WrittenJourney.RunAsync(browser); return; }
if (args.Contains("--only-harness")) { await HarnessJourney.RunAsync(browser); return; }
if (args.Contains("--only-select2"))
{
    await Select2ClaimsChecks.Run(browser, Environment.GetEnvironmentVariable("GLPI_TEST_SELECT2_DIR") ?? throw new Exception("Set GLPI_TEST_SELECT2_DIR"));
    return;
}
// Every journey runs even after another one fails, so that one CI run reports all of them; the program still fails at the end.
var failedJourneys = new System.Collections.Generic.List<string>();
async Task RunJourney(string name, Func<Task> journey)
{
    try { await journey(); }
    catch (Exception error) { failedJourneys.Add(name); Console.Error.WriteLine("FAIL " + name + " · " + error); }
}
var ticketsOnly = args.Contains("--only-ticket-reads");
if (!ticketsOnly && !args.Contains("--only-agent"))
{
    await RunJourney("SupportLoginChecks", () => SupportLoginChecks.RunAsync(browser));
    await RunJourney("PublicFaqChecks", () => PublicFaqChecks.RunAsync(browser, withHarness: true, withModel: args.Contains("--with-model")));
    await RunJourney("TicketCreateChecks", () => TicketCreateChecks.RunAsync(browser, new AgentJourney.NoDialogs()));
    // These three script the engines and expect no weights beside them: the step without a model runs them. Real weights in the pack
    // would rank their invented tickets by meaning, and a resident engine would be handed over to their fake component.
    if (!args.Contains("--with-model"))
    {
        await RunJourney("SupportFallbackChecks", () => SupportFallbackChecks.RunAsync(browser));
        await RunJourney("WrittenJourney", () => WrittenJourney.RunAsync(browser));
        await RunJourney("PrecedentConversations", () => WrittenJourney.RunAsync(browser, onlyPrecedents: true));
        await RunJourney("ManualLearningUiChecks", () => ManualLearningUiChecks.RunAsync(browser));
        await RunJourney("HarnessJourney", () => HarnessJourney.RunAsync(browser));
    }
}
await using var context = await browser.NewContextAsync();
const string source = "https://glpi-live.invalid/glpi/front/ticket.php";
var settings = new AppSettings { PortalUrl = source, BrowserChannel = "msedge", DetailTimeoutSeconds = 6, ListTimeoutSeconds = 6, TimeoutSeconds = 6 };
var service = new BrowserService(); var scenarios = 0; var calls = new List<string>();
var mode = ""; string lastScope = "Nord"; bool legacy = false;
static string H(string s) => WebUtility.HtmlEncode(s);
static string Select(string name, string selected, params (string Key,string Label)[] options) =>
    "<select name='" + H(name) + "'>" + string.Concat(options.Select(o => "<option value='" + H(o.Key) + "' " + (o.Key == selected ? "selected" : "") + ">" + H(o.Label) + "</option>")) + "</select>";
const string criteria = "criteria[";
await context.RouteAsync("**/*", async r =>
{
    var uri = new Uri(r.Request.Url);
    if (r.Request.Method != "GET" || uri.Host != "glpi-live.invalid") { await r.AbortAsync(); throw new Exception("Unexpected external request"); }
    var query = TicketReferenceResolver.ParseQuery(uri).ToDictionary(p => p.Key, p => p.Value);
    calls.Add(uri.PathAndQuery);
    string Q(int i,string part) => query.GetValueOrDefault("criteria[" + i + "][" + part + "]") ?? "";
    bool filtered = Q(0,"value") != "" && Q(0,"value") != "notold";
    // GLPI moves the titles of its tooltips and redraws its lists just after it shows a page. One page out of two is read before that, the other after: the session is the same.
    var settled = calls.Count % 2 == 0;
    string Tip(string text) => settled ? "title='' data-bs-original-title='" + text + "'" : "title='" + text + "'";
    var header = "<div id='header_top'>Profil Technicien · Entité " + H(mode == "scope" && filtered || mode == "detail-scope" && uri.AbsolutePath.EndsWith(".form.php") ? "Sud" : lastScope)
        + "<b data-bs-toggle='tooltip' " + Tip("Entité de la personne") + ">·</b><i data-bs-toggle='tooltip' " + Tip("Aide") + (settled ? " aria-label='Aide'" : "") + "></i>"
        + "<span style='display:none'><select><option>English</option><option selected>Français</option></select>" + (settled ? "<span class='select2-container'><span title='Français'>Français</span></span>" : "") + "</span></div>";
    if(uri.AbsolutePath.EndsWith("helpdesk.public.php"))
    {
        await r.FulfillAsync(new() { ContentType="text/html; charset=utf-8", Body=header+"<nav><a href='logout.php'>Déconnexion</a></nav><h1>Assistance</h1>" });
        return;
    }
    if(uri.AbsolutePath.EndsWith("ticket.form.php"))
    {
        if (mode == "denied") { await r.FulfillAsync(new() { Status = 403, Body = "Accès refusé" }); return; }
        var detailId = mode == "other-detail" ? "99" : query["id"];
        await r.FulfillAsync(new() { ContentType="text/html; charset=utf-8", Body = $$"""
            <!doctype html><meta charset=utf-8><title>Ticket fixture</title>{{header}}<a href='logout.php'>Déconnexion</a>
            <div id=itil-form role=tabpanel><form name=form action='ticket.form.php?id={{detailId}}'>
            <input type=hidden name=id value='{{detailId}}'><label for=name>Titre</label><input id=name name=name value='Imprimante {{detailId}}'>
            <label for=content>Description</label><textarea id=content name=content>Diagnostic visible et vérifié</textarea>
            <label for=pass>Mot de passe</label><input id=pass name=password type=password value='' hidden></form></div>
            """ }); return;
    }
    if (!uri.AbsolutePath.EndsWith("ticket.php")) { await r.AbortAsync(); return; }
    var fields = new (string,string)[]{("1","Titre"),("2","ID"),("12","Statut"),("3","Priorité"),("15","Date d'ouverture"),("5","Technicien"),("8","Groupe de techniciens"),("7","Catégorie"),("80","Entité")};
    if (mode == "status-matrix") fields = [.. fields, ("21", "Description")];
    var statuses = new (string,string)[]{("all","Tous"),("notold","Actifs"),("old","Résolus et clos"),("1","Nouveau"),("5","Résolu"),("6","Clos")};
    var grouped = query.ContainsKey("criteria[1][criteria][0][field]");
    var count = grouped ? 1 : Math.Max(1,query.Keys.Count(p => p.EndsWith("[field]")));
    var controls = "";
    string idFilter = "", titleFilter = "", statusFilter = "notold", shown = "Clos";
    for(int i=0;i<count;i++)
    {
        var prefix=criteria+i+"]"; var field=Q(i,"field"); var val=Q(i,"value");
        if(field=="") {field="12";val="notold";}
        if (field == "12")
        {
            if (mode == "reset-status" && val == "all") val = "notold";
            statusFilter = val;
            // As in GLPI, a list of open tickets shows open ones. The others stay « Clos »: a check below opposes them to a solved-only filter.
            shown = val is "notold" or "1" ? "Nouveau" : "Clos";
        }
        var op=Q(i,"searchtype"); if(op=="")op="equals";
        controls+=Select(prefix+"[field]",field,fields);
        if(i>0)controls+=Select(prefix+"[link]",Q(i,"link"),("AND","Et"),("AND NOT","Et pas"));
        controls+=Select(prefix+"[searchtype]",op,field switch { "1" or "21"=>[("contains","contient")], "2"=>[("contains","est")],
            "15"=>[("lessthan","avant")], _=>[("equals","est")] });
        controls+=field switch {
            "12"=>Select(prefix+"[value]",val,statuses), "3"=>Select(prefix+"[value]",val,("1","Très basse"),("4","Haute")),
            "5" or "8" or "7" or "80"=>Select(prefix+"[value]",val,("0","-----"),("17","Atelier")),
            _=>"<input name='"+prefix+"[value]' value='"+H(mode=="ignored"&&filtered?"":val)+"'>" };
        if(field=="2")idFilter=val;
        if(field=="1")titleFilter=val;
    }
    if (grouped)
    {
        controls += Select("criteria[1][link]", Q(1, "link"), ("AND","Et"));
        for (var index = 0; index < 2; index++)
        {
            var prefix = $"criteria[1][criteria][{index}]";
            controls += Select(prefix + "[field]", query[prefix + "[field]"], fields)
                + Select(prefix + "[link]", query[prefix + "[link]"], ("AND","Et"), ("OR","Ou"))
                + Select(prefix + "[searchtype]", query[prefix + "[searchtype]"], ("contains","contient"))
                + "<input name='" + prefix + "[value]' value='" + H(query[prefix + "[value]"]) + "'>";
        }
    }
    var total=idFilter!=""?(idFilter=="404"?0:1):"Imprimante".Contains(titleFilter,StringComparison.OrdinalIgnoreCase)?180000:0; int size=mode=="large"?2000:mode=="size25"?25:mode=="size40"?40:30;
    if(mode=="search-error"&&filtered)total=0;
    int start=int.Parse(query.GetValueOrDefault("start")??"0");
    if(mode=="wrong-offset"&&start>0)start=0;
    var ids=idFilter!=""&&total==1?new[]{mode=="wrong-id"?123:int.Parse(idFilter)}:Enumerable.Range(start+1,Math.Min(size,total-start)).ToArray();
    if (filtered && ids.Length == 30)
    {
        if (mode == "duplicate-tail") ids[29] = ids[28];
        if (mode == "overlap" && start == 30) ids[0] = 26;
        if (mode == "already-shown" && start == 30) ids[0] = 1;
    }
    // The displayed native view shows only the active item. Without an explicit
    // status, a reset also returns just that item, even with text or an ID.
    if (mode == "status-matrix")
    {
        ids = statusFilter switch
        {
            "all" => [11,25,36], "old" => [25,36], "5" => [25], "6" => [36], "1" or "notold" => [11],
            _ => throw new Exception("Unexpected simulated status " + statusFilter)
        };
        if (idFilter.Length > 0) ids = ids.Where(id => id.ToString() == idFilter).ToArray();
        total = ids.Length;
    }
    string DisplayedStatus(int id) => mode != "status-matrix" ? shown : id switch { 11 => "Nouveau", 25 => "Résolu", _ => "Clos" };
    var h1=legacy?"<a href='ticket.php?sort=1'>Titre</a>":"Titre";var h2=legacy?"<a href='ticket.php?sort=12'>Statut</a>":"Statut";
    bool linked = mode == "linked", narrowed = query.GetValueOrDefault("nodefault") != "1";
    // Like GLPI, which unticks the switch as the address asks, and greys it for an account that may not lift the filter.
    if (mode.StartsWith("narrowed", StringComparison.Ordinal)) controls += "<input type=checkbox class=default-filter" + (narrowed ? " checked" : "") + (mode == "narrowed-locked" ? " disabled" : "") + ">";
    if (linked) h2 += "</th><th data-searchopt-id=40>Tous les tickets liés";
    var rows=string.Concat(ids.Select(id=>"<tr><td><a href='ticket.form.php?id="+id+"'>Imprimante "+id+"</a></td><td>"+DisplayedStatus(id)+"</td>"+(linked?"<td><a href='ticket.form.php?id="+(id+500000)+"'>Lié "+id+"</a></td>":"")+"</tr>"));
    if (mode == "search-error") rows = "<tr><td colspan=2><div class='alert alert-danger'>Une erreur est survenue pendant la recherche.</div></td></tr>";
    if(mode=="date-ajax"&&filtered&&query.Values.Contains("15"))
        controls+="<script>window.jQuery={active:1};let date=document.querySelector('input[value^=\\\"2025-01-01\\\"]');if(date){let label=date.name;date.removeAttribute('name');setTimeout(()=>{date.name=label;window.jQuery.active=0;},180);}</script>";
    var pager=legacy?"<table class=tab_cadre_pager><tr><td class=b>Affichage de "+(start+1)+" à "+(start+ids.Length)+" sur "+total+"</td><td><select name=glpilist_limit><option value="+size+">"+size+"</option></select></td></tr></table>":"";
    var owner=legacy?"":"<form data-search-itemtype=Ticket data-start="+start+" data-limit="+size+" data-count="+total+">";
    await r.FulfillAsync(new() { ContentType="text/html; charset=utf-8", Body="<!doctype html><meta charset=utf-8>"+header+
        "<form name=searchformticket method=get action='ticket.php'>"+controls+"<input name=is_deleted type=hidden value=0><a class=search-reset href='ticket.php?reset=reset'>Recommencer</a></form>"+
        pager+owner+"<table class="+(legacy?"tab_cadrehov":"search-results")+"><thead><tr><th data-searchopt-id=1>"+h1+"</th><th data-searchopt-id=12>"+h2+"</th></tr></thead><tbody>"+rows+"</tbody></table>"+(legacy?"":"</form>") });
});
var page = await context.NewPageAsync(); await page.GotoAsync(source); service.AttachForTesting(context,source);
void Require(bool condition,string name) { if(!condition)throw new Exception(name); Console.WriteLine("PASS "+name);scenarios++; }
async Task Reject(Func<Task> call,string name) {
    try {await call();}catch(Exception e) when (e is InvalidOperationException or InvalidDataException)
        {Console.WriteLine("PASS "+name);scenarios++;return;} throw new Exception("Unexpected acceptance: "+name);
}
Task<RelaisLivePage> Search(RelaisLiveQuery q,string? cursor=null)=>service.SearchRelaisLiveAsync(settings,q,cursor,CancellationToken.None);
void VerifyStatus(RelaisLivePage response, string otherField, string expected, string[] idsExpected)
{
    var uri = new Uri(response.SourceUrl);
    var query = TicketReferenceResolver.ParseQuery(uri).ToDictionary(p => p.Key, p => p.Value);
    var fields = query.Where(p => p.Key.EndsWith("[field]", StringComparison.Ordinal)).ToArray();
    var field = fields.Single(p => p.Value == "12").Key;
    var prefix = field[..field.LastIndexOf('[')];
    Require(calls.Contains(uri.PathAndQuery) && query.GetValueOrDefault("reset") == "reset"
        && query.GetValueOrDefault("is_deleted") == "0" && query.GetValueOrDefault("as_map") == "0" && query.GetValueOrDefault("browse") == "0"
        && query.GetValueOrDefault(prefix + "[searchtype]") == "equals" && query.GetValueOrDefault(prefix + "[value]") == expected
        && fields.Length == 2 && fields.Any(p => p.Value == otherField)
        && response.SearchedDescription == (otherField == "21") && !response.SearchedHistory
        && query.GetValueOrDefault("criteria[1][link]") == "AND"
        && response.Total == idsExpected.Length && response.Rows.Select(hit => hit.Id).SequenceEqual(idsExpected)
        && Uri.UnescapeDataString(calls.Last()).Contains("criteria[0][value]=notold", StringComparison.Ordinal),
        "Explicit native status " + expected + " with active-only view restored");
}

var request=new RelaisLiveQuery(Text:"Imprimante",StatusGroup:"closed",Priority:4,Technician:"Atelier",Group:"Atelier",Entity:"Atelier",Category:"Atelier",DateFrom:"2025-01-01",DateTo:"2025-12-31");
var first=await Search(request);
Require(first.Total==180000&&first.Rows.Count==25&&first.Rows[0].Url.EndsWith("id=1")&&first.NextCursor!=""&&calls.Count<14,"Server count and bounded page for 180000 authorized tickets");
Require(calls.Any(p=>Uri.UnescapeDataString(p).Contains("[link]=AND NOT")&&Uri.UnescapeDataString(p).Contains("2026-01-01")),"Inclusive creation dates using verified native operators");
Require(calls.Last().Contains("notold"),"Previously displayed criteria restored");
var second=await Search(request,first.NextCursor);
Require(second.Start==25&&second.Rows.Count==25&&second.Rows[0].Id=="26"&&second.Rows[^1].Id=="50"&&second.NextCursor!="","At most one following slice per action, unique references");
await Reject(()=>Search(request,first.NextCursor),"Consumed cursor rejected");
var normalSize = await Search(request);
mode="size40";
var requestCount = calls.Count;
await Reject(()=>Search(request,normalSize.NextCursor),"Changed native page size invalidates the cursor");
Require(!calls.Skip(requestCount).Any(call=>call.Contains("start=40&")), "Changed page size does not trigger a speculative GET");
mode="duplicate-tail";
await Reject(()=>Search(request),"Duplicate beyond the materialized 25 rows refused");
mode="overlap";
var crossing=await Search(request);
await Reject(()=>Search(request,crossing.NextCursor),"Overlapping IDs at the native page boundary refused");
mode="already-shown";
var beforeShift=await Search(request);
var shifted=await Search(request,beforeShift.NextCursor);
Require(shifted.AlreadyShown==1&&shifted.Rows.Count==24&&shifted.Rows.All(row=>row.Id!="1")
    &&(await Search(request,shifted.NextCursor)).Start==50,"Seen rows consume their positions without appearing twice");
mode="";
await Reject(()=>Search(new(Technician:"Introuvable")),"Unknown dropdown label rejected");
try{await Search(new(Technician:"Introuvable"));throw new Exception("Unknown dropdown label accepted.");}
catch(InvalidDataException refused){Require(refused.Message=="Le libellé « Introuvable » demandé pour le technicien est absent ou ambigu dans les choix GLPI autorisés.","The refusal names the filter and the label");}
var wideText = new RelaisLiveQuery(Text: "Imprimante", StatusGroup: "closed") { Anywhere = true };
var titlesOnly = await Search(wideText);
Require(!titlesOnly.SearchedDescription && !titlesOnly.SearchedHistory && titlesOnly.Rows.Count > 0,
    "An unavailable description must not be reported when GLPI only searched titles");
mode="status-matrix";
await page.ReloadAsync();
Require(await page.Locator("table.search-results tbody tr").CountAsync() == 1, "The original native view shows only one active item");
VerifyStatus(await Search(new(Text:"Imprimante")), "1", "all", ["11","25","36"]);
VerifyStatus(await Search(new(Text:"Imprimante", Description:true)), "21", "all", ["11","25","36"]);
var widePage = await Search(wideText);
Require(widePage.SearchedDescription && !widePage.SearchedHistory && widePage.Rows.Select(row => row.Id).SequenceEqual(["25","36"])
    && widePage.Rows.All(row => row.Told is null), "The description filter is confirmed even if the table shows only titles and statuses");
VerifyStatus(await Search(new(TicketId:"36")), "2", "all", ["36"]);
VerifyStatus(await Search(new(DateTo:"2025-12-31")), "15", "all", ["11","25","36"]);
VerifyStatus(await Search(new(Text:"Imprimante", StatusGroup:"active")), "1", "notold", ["11"]);
VerifyStatus(await Search(new(Text:"Imprimante", StatusGroup:"closed")), "1", "old", ["25","36"]);
VerifyStatus(await Search(new(Text:"Imprimante", StatusCode:5)), "1", "5", ["25"]);
VerifyStatus(await Search(new(Text:"Imprimante", StatusCode:6)), "1", "6", ["36"]);
Require(await page.Locator("table.search-results tbody tr").CountAsync() == 1 && page.Url == source,
    "The assistant does not overwrite the visible native table");
mode="";await page.ReloadAsync();
mode="reset-status";await Reject(()=>Search(new(Text:"Imprimante")),"GLPI substituted its active filter for all statuses");mode="";
await Reject(()=>Search(new(Text:"Imprimante",StatusCode:5)),"A closed row does not satisfy a solved-only filter");
mode="ignored";await Reject(()=>Search(new(Text:"Imprimante")),"Ignored filter rejected");mode="";
mode="wrong-id";await Reject(()=>Search(new(TicketId:"42")),"Rows contradicting the native ID rejected");mode="";
mode="scope";await Reject(()=>Search(new(Text:"Imprimante")),"Entity change during a search rejected");mode="";
mode="large";await Reject(()=>Search(new(Text:"Imprimante")),"Unexpected native page above ceiling refused");mode="";
mode="linked"; var beside=await Search(new(Text:"Imprimante"));
Require(beside.Rows.Count==25&&beside.Rows[0].Id=="1"&&beside.Rows[^1].Id=="25","A column that names other tickets does not change which ticket a row is");
mode="narrowed"; await page.ReloadAsync(); var lifted=await service.SearchRelaisCandidatesAsync(settings,new(Text:"Imprimante"),default);
Require(!lifted.Narrowed&&calls.Any(call=>call.Contains("nodefault=1",StringComparison.Ordinal))&&!calls.Last().Contains("nodefault",StringComparison.Ordinal),"The default filter of GLPI 11 is lifted for the search, and for the search only");
mode="narrowed-locked"; await page.ReloadAsync(); var kept=await service.SearchRelaisCandidatesAsync(settings,new(Text:"Imprimante"),default);
Require(kept.Narrowed&&kept.Rows.Count>0,"A default filter that the account cannot lift is told with the results");
mode="";await page.ReloadAsync();
mode="search-error";await Reject(()=>Search(new(Text:"Imprimante")),"An error that GLPI shows instead of the list is not an empty list");mode="";
{
    // Several lists for one question: the list of the person is put back once, after the last one.
    var before=calls.Count; var seen=new List<int>();
    await service.SearchRelaisListsAsync(settings,[new(Text:"Imprimante"),new(Text:"Badge"),new(Text:"imprim")],list=>seen.Add(list.Total),default);
    var asked=calls.Skip(before).Select(Uri.UnescapeDataString).ToList();
    Require(seen.SequenceEqual([180000,0,180000])&&asked.Count(call=>call.Contains("reset=reset",StringComparison.Ordinal)&&call.Contains("notold",StringComparison.Ordinal)&&!call.Contains("contains",StringComparison.Ordinal))==1&&asked[^1].Contains("notold",StringComparison.Ordinal)&&context.Pages.Count==1,
        "Three lists for one question, and the search of the person put back once");
    Console.WriteLine("     pages of GLPI for three lists: "+asked.Count);
    var shown=await Search(new(Text:"Imprimante"));
    await service.SearchRelaisListsAsync(settings,Enumerable.Repeat(new RelaisLiveQuery(Text:"Imprimante"),17),list=>seen.Add(list.Rows.Count),default);
    Require(seen.Count==20&&(await Search(new(Text:"Imprimante"),shown.NextCursor)).Start==shown.Rows.Count,"The lists of the assistant leave the person the next page of their own search");
}
await Reject(()=>Search(new(StatusCode:1,StatusGroup:"active")),"Conflicting status rejected");
mode="size25"; var pagedQuery=new RelaisLiveQuery(Text:"Imprimante"); var slice=await Search(pagedQuery);
for(int pageNumber=1; pageNumber<=BrowserService.RelaisMaximumPages; pageNumber++)
{
    int offset=(pageNumber-1)*25;
    if (!Uri.UnescapeDataString(slice.SourceUrl).Contains("criteria[1][field]=12&criteria[1][searchtype]=equals&criteria[1][value]=all&criteria[1][link]=AND", StringComparison.Ordinal))
        throw new Exception("A native page lost the requested all-status filter");
    if(slice.Start!=offset||slice.Rows.Count!=25||slice.Rows[0].Id!=(offset+1).ToString()||slice.Rows[^1].Id!=(offset+25).ToString())
        throw new Exception("Wrong native 25-row pagination slice");
    if (pageNumber<BrowserService.RelaisMaximumPages) slice=await Search(pagedQuery,slice.NextCursor);
}
Require(slice.NextCursor==""&&slice.Total==180000,"10 user-requested pages of 25, no skipped row or automatic full inventory"); mode="";
mode="date-ajax"; var dated=await Search(new(Text:"Imprimante",DateFrom:"2025-01-01"));
Require(dated.Total==180000,"Delayed native date control verified after AJAX"); mode="";
legacy=true;
var old=await Search(new(Text:"Imprimante",StatusCode:6));
Require(old.Total==180000&&old.Rows.Count==25,"GLPI 9.5 read-only legacy pager and table");
legacy=false;
var no=await Search(new(TicketId:"404"));
Require(no.Total==0&&no.Rows.Count==0&&no.NextCursor=="","Native empty range for missing ID");
var ticket=await Search(new(TicketId:"42"));
var detail=await service.ReadRelaisLiveTicketAsync(settings,"42",ticket.Scope,default);
Require(detail.Url==source.Replace("ticket.php","ticket.form.php?id=42")&&detail.Evidence.Any(e=>e.Text.Contains("Diagnostic visible")),"Detail evidence and native citation");
mode="other-detail";await Reject(()=>service.ReadRelaisLiveTicketAsync(settings,"42",ticket.Scope,default),"Wrong form identity rejected despite the correct address");mode="";
mode="denied";await Reject(()=>service.ReadRelaisLiveTicketAsync(settings,"42",ticket.Scope,default),"403 on ticket detail");mode="";
mode="detail-scope";await Reject(()=>service.ReadRelaisLiveTicketAsync(settings,"42",ticket.Scope,default),"Detail is in the same live entity");mode="";
await Reject(()=>service.ReadRelaisLiveTicketAsync(settings,"42","unrelated-scope",default),"Foreign scope rejected before detail");
Require(context.Pages.Count==1&&page.Url==source,"Original search tab preserved and all temporary tabs closed");
await service.VerifyRelaisScopeAsync(settings,ticket.Scope,default);
Require(!calls[^1].Contains('?'),"Fresh scope verification uses a plain list GET");
lastScope="Sud";
await Reject(()=>service.VerifyRelaisScopeAsync(settings,ticket.Scope,default),"Server-side change while original tab is stale");
await Reject(()=>service.ShowRelaisQueryAsync(settings,request,ticket.Scope,default),"Aggregate citation cannot cross scope");
lastScope="Nord"; await service.ShowRelaisQueryAsync(settings,request,first.Scope,default);
Require(context.Pages.Count==2&&context.Pages.Any(p=>p.Url==first.SourceUrl),"Explicitly opened citation keeps original structured query in the browser");
if (!ticketsOnly)
{
    await RunJourney("ConversationRecoveryChecks", () => ConversationRecoveryChecks.RunAsync(context,source,settings,scope => lastScope = scope));
    await RunJourney("AgentHarnessJourney", () => AgentHarnessJourney.RunAsync(context,source,settings,calls));
    await RunJourney("AgentJourney", () => AgentJourney.RunAsync(service,settings,calls,scope => lastScope = scope,args.Contains("--with-model")));
}
await using (var captured = await browser.NewContextAsync())
{
    const string native95 = "http://glpi95.test/front/ticket.php";
    await captured.RouteAsync("**/*", async r => {
        var address = new Uri(r.Request.Url);
        if (address.Host != "glpi95.test" || address.AbsolutePath != "/front/ticket.php" || r.Request.ResourceType != "document")
        { await r.AbortAsync(); return; }
        var pairs = TicketReferenceResolver.ParseQuery(address).ToDictionary(p => p.Key, p => p.Value);
        string name = pairs.GetValueOrDefault("criteria[0][value]") == "all" ? "list-all-start" + pairs.GetValueOrDefault("start", "0") : "list-default";
        if (name is not ("list-default" or "list-all-start0" or "list-all-start10" or "list-all-start20")) throw new Exception("Unexpected fixture " + name);
        var html = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "fixtures", "glpi95", name + ".html"));
        await r.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = html });
    });
    var nativePage=await captured.NewPageAsync(); await nativePage.GotoAsync(native95);
    var client=new BrowserService(); client.AttachForTesting(captured,native95);
    var opts=new AppSettings {PortalUrl=native95,ListTimeoutSeconds=5,DetailTimeoutSeconds=5};
    var one=await client.SearchRelaisLiveAsync(opts,new(),null,default);
    var two=await client.SearchRelaisLiveAsync(opts,new(),one.NextCursor,default);
    var three=await client.SearchRelaisLiveAsync(opts,new(),two.NextCursor,default);
    Require(one.Total==30&&one.Rows.Count==10&&two.Start==10&&two.Rows.Count==10&&three.Start==20&&three.Rows.Count==10&&three.NextCursor==""&&one.Rows.Select(x=>x.Id).Intersect(two.Rows.Select(x=>x.Id)).Count()==0,
        "Archived native GLPI 9.5 HTML: Tous, counts, authenticated controls and distinct pages");
}
if (Environment.GetEnvironmentVariable("GLPI_TEST_SELECT2_DIR") is { Length: >0 } widgetAssets) await Select2ClaimsChecks.Run(browser,widgetAssets);
var fix = new RelaisLiveEvidence("Solution", "Intervention", true, true) { Event = "Solution", Date = "12/11/2026 10:00" };
var failure = new RelaisLiveEvidence("Suivi", "Encore en panne") { Event = "Suivi", Date = "12/11/2026 11:00", Reserve = "Panne" };
var chronology = Enumerable.Range(1, 45).Select(i => new RelaisLiveEvidence("Suivi", i.ToString())).ToList();
chronology.Add(fix);
chronology.Add(failure);
BrowserService.ResolveObjections(chronology, false);
Require(!chronology[45].IsSolution && !chronology[45].PublicSolution && chronology[45].Reserve.Contains("après la solution")
    && BrowserService.TimelineExcerpts(chronology).Count() == 40, "Late objection is evaluated before clipping the evidence");
foreach (var stamp in new[] { "", fix.Date })
{
    var uncertain = new List<RelaisLiveEvidence> { failure with { Date = stamp }, fix };
    BrowserService.ResolveObjections(uncertain, false);
    Require(!uncertain[1].IsSolution && uncertain[1].Reserve.Contains("incertain"), "Missing or equal date cannot establish event order");
}
var partial = new List<RelaisLiveEvidence> { fix };
BrowserService.ResolveObjections(partial, true);
Require(!partial[0].IsSolution && !partial[0].PublicSolution, "Partial history cannot confirm a remedy");
var earlier = new List<RelaisLiveEvidence> { failure with { Date = "12/11/2026 09:00" }, fix };
BrowserService.ResolveObjections(earlier, false);
Require(BrowserService.TimelineExcerpts(earlier).First() == fix, "An earlier incident leaves the later remedy first");
if (failedJourneys.Count > 0) throw new Exception(failedJourneys.Count + " journeys failed: " + string.Join(", ", failedJourneys));
Console.WriteLine(scenarios+" live browser checks passed.");
