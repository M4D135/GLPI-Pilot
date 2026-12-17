using GlpiPilot.Core;
using Microsoft.Playwright;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

internal static class Select2ClaimsChecks
{
    internal static async Task Run(IBrowser browser, string assets)
    {
        foreach (var (file, digest) in new[] {
            ("jquery.js", "f7f6a5894f1d19ddad6fa392b2ece2c5e578cbf7da4ea805b6885eb6985b6e3d"),
            ("select2.js", "5c6fdab80cb86a279695dccc226a1fac50e2c922bea70242edaa28f52b7bad2d"),
            ("select2.css", "15d6ad4dfdb43d0affad683e70029f97a8f8fc8637a28845009ee0542dccdf81") })
            if(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(assets,file)))).ToLowerInvariant()!=digest)
                throw new Exception("Use the original GLPI 9.5.13 Select2 4.0.13 and jQuery 3.5.1 assets.");
        await using var context=await browser.NewContextAsync();
        const string source="http://live-select.test/glpi/front/ticket.php";
        string mode=""; int ajaxPages=0, probes=0, appliedFilters=0;
        await context.RouteAsync("**/*",async route=>{
            var uri=new Uri(route.Request.Url);
            if(uri.Host!="live-select.test") {await route.AbortAsync();return;}
            if(uri.AbsolutePath.StartsWith("/assets/")){
                var name=Path.GetFileName(uri.AbsolutePath);
                if (name is not ("jquery.js" or "select2.js" or "select2.css"))throw new Exception("Unexpected asset");
                await route.FulfillAsync(new(){ContentType=name.EndsWith(".js")?"application/javascript":"text/css",Path=Path.Combine(assets,name)});return;
            }
            if(uri.AbsolutePath=="/glpi/ajax/getDropdownUsers.php"){
                if(route.Request.Method!="POST")throw new Exception("Expected GLPI dropdown POST");
                var parts=(route.Request.PostData??"").Split('&').Select(x=>x.Split('=',2)).ToDictionary(x=>x[0],x=>x.Length==2?WebUtility.UrlDecode(x[1]):"");
                var search=parts["searchText"];bool second=parts["page"]=="2";
                var options=Enumerable.Range(1,16).Select(i=>new{id=(100+i).ToString(),text="Atelier "+i}).ToList();
                if(search.Length>0)ajaxPages++;
                if(second){options.Clear();options.Add(new{id="17",text="Atelier"});}
                else if(mode=="duplicate")options.Add(new{id="91",text="Atelier"});
                await route.FulfillAsync(new(){ContentType="application/json",Body=JsonSerializer.Serialize(new{results=options,pagination=new{more=!second}})});return;
            }
            if(uri.AbsolutePath!="/glpi/front/ticket.php"||route.Request.Method!="GET"){await route.AbortAsync();return;}
            var query=TicketReferenceResolver.ParseQuery(uri).ToDictionary(p=>p.Key,p=>p.Value);
            bool technician=query.GetValueOrDefault("criteria[0][field]")=="5";
            bool applied=technician&&query.GetValueOrDefault("criteria[0][value]")=="17";
            // The probe and the final GET must both leave the current active-only view.
            // Simulate GLPI returning the requested native criterion, or dropping it.
            string statusControl="";
            if (technician)
            {
                if (query.GetValueOrDefault("reset") != "reset" || query.GetValueOrDefault("is_deleted") != "0"
                    || query.GetValueOrDefault("as_map") != "0" || query.GetValueOrDefault("browse") != "0"
                    || query.GetValueOrDefault("criteria[0][searchtype]") != "equals"
                    || query.GetValueOrDefault("criteria[0][value]") is not ("0" or "17")
                    || query.GetValueOrDefault("criteria[1][field]") != "12"
                    || query.GetValueOrDefault("criteria[1][searchtype]") != "equals"
                    || query.GetValueOrDefault("criteria[1][value]") != "all"
                    || query.GetValueOrDefault("criteria[1][link]") != "AND"
                    || query.Keys.Count(key => key.EndsWith("[field]", StringComparison.Ordinal)) != 2)
                    throw new Exception("Technician scope must be AND status=all on both native requests.");
                if (applied) appliedFilters++; else probes++;
                if (!applied || mode != "missing-status")
                    statusControl = """
                        <select name="criteria[1][link]"><option value="AND">Et</option></select>
                        <select name="criteria[1][field]"><option value="12">Statut</option></select>
                        <select name="criteria[1][searchtype]"><option value="equals">est</option></select>
                        <select name="criteria[1][value]"><option value="notold">Actifs</option><option value="all" selected>Tous</option></select>
                        """;
            }
            var input=technician?(applied
              ? "<select multiple name='criteria[0][value][]'><option selected value=17>Atelier</option><option "+(mode=="extra"?"selected":"")+" value=94>Autre</option></select>"
              : "<select id=tech name='criteria[0][value]'><option value=0>-----</option></select>")
              : "<select name='criteria[0][value]'><option value=notold>Non résolu</option><option value=all>Tous</option></select>";
            var html=$$"""
                <!doctype html><meta charset=utf-8><title>Fixture GLPI 9.5</title><link rel=stylesheet href=/assets/select2.css>
                <script src=/assets/jquery.js></script><script src=/assets/select2.js></script>
                <div id=header_top>Technicien · Camille</div><div id=c_ssmenu2><a href='#modal_entity_content' id=global_entity_select title='{{(mode=="entity"?"Région Sud":"Région Nord")}} &gt; Atelier'>Atelier</a></div>
                <form method=get action='ticket.php' name=searchformticket><select name='criteria[0][field]'><option value=12>Statut</option><option value=5 {{(technician?"selected":"")}}>Technicien</option></select>
                <select name='criteria[0][searchtype]'><option value=equals>est</option></select>{{input}}{{statusControl}}<input type=hidden name=is_deleted value=0><a class=search-reset href='ticket.php?reset=reset'>Reset</a></form>
                <form data-search-itemtype=Ticket data-start=0 data-count=1 data-limit=25><table class=search-results><thead><tr><th data-searchopt-id=1>Titre</th><th data-searchopt-id=5>Technicien</th></tr></thead><tbody>
                <tr><td><a href='ticket.form.php?id=42'>Exemple</a></td><td><a href='user.form.php?id=33'>Aide</a><br><a href='user.form.php?id={{(mode=="row"?"24":"17")}}'>Atelier</a></td></tr></tbody></table></form>
                <script>if(document.getElementById('tech'))$('#tech').select2({minimumResultsForSearch:0,ajax:{url:'/glpi/ajax/getDropdownUsers.php',type:'POST',dataType:'json',data:p=>({searchText:p.term||'',page:p.page||1}),processResults:d=>d} });</script>
                """;
            await route.FulfillAsync(new(){ContentType="text/html; charset=utf-8",Body=html});
        });
        var page=await context.NewPageAsync();await page.GotoAsync(source);
        var client=new BrowserService();client.AttachForTesting(context,source);
        var settings=new AppSettings{PortalUrl=source,ListTimeoutSeconds=5};
        Task<RelaisLivePage> Read()=>client.SearchRelaisLiveAsync(settings,new(Technician:"Atelier"),null,default);
        var good=await Read();
        if(good.Total!=1||good.Rows.Single().Id!="42"||ajaxPages<2)throw new Exception("Exact authorized choice on second option page not resolved");
        if (probes != 1 || appliedFilters != 1) throw new Exception("Expected one native probe and one filtered GET with all statuses.");
        Console.WriteLine("PASS GLPI 9.5.13 Select2 4.0.13: native POST options, second page and multi-assignee ticket");
        async Task Reject(Func<Task> run,string label){
            try{await run();}catch(Exception e) when(e is InvalidOperationException or InvalidDataException){Console.WriteLine("PASS "+label);return;}
            throw new Exception("Unexpected native acceptance: "+label);
        }
        mode="duplicate";await Reject(()=>Read(),"Ambiguous exact dropdown labels on different pages");
        mode="extra";await Reject(()=>Read(),"Unexpected second checked GLPI search value");
        mode="row";await Reject(()=>Read(),"Displayed actor IDs contradict selected technician");
        mode="missing-status";await Reject(()=>Read(),"Native technician filter omitted the all-status criterion");
        mode="entity";await Reject(()=>client.VerifyRelaisScopeAsync(settings,good.Scope,default),"Identical short entity names in different native branches");
    }
}
