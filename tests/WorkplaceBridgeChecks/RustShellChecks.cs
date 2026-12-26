#if GLPI_PILOT_RUST
using System.Collections.Concurrent;
using System.Threading.Channels;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;
using static WorkAssert;

internal static partial class RustDesktopChecks
{
    // Use the entire production document and the registered handlers. Only
    // chrome.webview and host window services are substituted on non-Windows.
    internal static async Task Shell(IBrowser browser)
    {
        const string origin="https://glpi-pilot.local";
        var shots=Environment.GetEnvironmentVariable("PILOT_CHECK_SCREENSHOTS");
        if (shots!=null) Directory.CreateDirectory(shots);
        await using var fixture=new WorkFixture();
        await using var context=await browser.NewContextAsync(new(){ViewportSize=new(){Width=1440,Height=940},Locale="fr-FR"});
        var page=await context.NewPageAsync();
        page.SetDefaultTimeout(12000);
        var errors=new ConcurrentQueue<string>();
        page.PageError+=(_,error)=>errors.Enqueue(error);
        await page.RouteAsync("**/*",async route=>{
            var url=new Uri(route.Request.Url);
            if (url.GetLeftPart(UriPartial.Authority)!=origin || route.Request.Method!="GET")
            {await route.AbortAsync();return;}
            var path=url.AbsolutePath[1..];
            var bytes=RustDesktop.ReadAsset(path);
            if(bytes==null) {await route.FulfillAsync(new(){Status=404,Body="Missing"});return;}
            var type=Path.GetExtension(path) switch {".html"=>"text/html",".css"=>"text/css",".js"=>"text/javascript",_=>"image/png"};
            await route.FulfillAsync(new(){ContentType=type,BodyBytes=bytes});
        });
        var responses=Channel.CreateUnbounded<string>();
        WebBridge? active=null;
        await using var app=new PilotApplication(fixture.Host,(name,data)=>active?.Publish(name,data),fixture.App.Settings);
        app.LoadFixture(fixture.Source);
        app.ReadFixture(WorkFixture.Detail());
        async Task<object?> Execute(string op,JsonElement args,CancellationToken ct)
        {
            if(op=="app.ready")return new{ready=true,engine="Chromium"};
            if(op=="host.editor")return new{updated=true};
            if(op=="host.screens")return new[]{new{id="test",primary=true,width=1440,height=940}};
            return await app.ExecuteAsync(op,args,ct);
        }
        await using var bridge=new WebBridge(app.Operations.Concat(["app.ready","host.editor","host.screens"]),Execute,
            json=>responses.Writer.TryWrite(json));
        active=bridge;
        await page.ExposeFunctionAsync("rustSend",(string json)=>bridge.ReceiveLocal(page.Url,json));
        await page.AddInitScriptAsync(script:"""
            if (location.origin === 'https://glpi-pilot.local') {
              const endpoint = new EventTarget();
              endpoint.postMessage = value => window.rustSend(JSON.stringify(value));
              window.chrome ??= {};
              Object.defineProperty(window.chrome,'webview',{value:endpoint});
            }
            """);
        async Task Pump()
        {
            await foreach (var json in responses.Reader.ReadAllAsync())
            {
                try {await page.EvaluateAsync("s=>window.chrome.webview.dispatchEvent(new MessageEvent('message',{data:JSON.parse(s)}))",json);}
                catch(PlaywrightException e) when(page.IsClosed || e.Message.Contains("Execution context was destroyed",StringComparison.Ordinal)) {
                    // A profile change deliberately destroys the old JS context.
                }
            }
        }
        var pump=Pump();
        async Task Capture(string name)
        {
            if (shots==null) return;
            var bytes=await page.ScreenshotAsync(new(){Animations=ScreenshotAnimations.Disabled});
            await using var file=File.Open(Path.Combine(shots,name+".png"),FileMode.CreateNew);
            await file.WriteAsync(bytes);
        }
        try
        {
            await page.GotoAsync(origin+"/index.html");
            await page.Locator("body[data-ready=true]").WaitForAsync();
            var pages=await page.Locator(".nav-item[data-page]").EvaluateAllAsync<string[]>("ns=>ns.map(n=>n.dataset.page)");
            Check(new[]{"home","records","interventions","pilot","data","settings"}.All(pages.Contains),string.Join(",",pages));
            foreach(var name in pages.Distinct())
            {
                await page.Locator($".nav-item[data-page='{name}']").ClickAsync();
                var surface=page.Locator($".page-content[data-page='{name}']");
                await surface.WaitForAsync();
                await page.WaitForFunctionAsync("id=>document.querySelector('.page-content[data-page='+id+']')?.innerText.trim().length>20",name);
                await page.EvaluateAsync("async()=>{const {api}=await import('/js/bridge.js');await api.settled();await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)))}");
                if(name=="records")await surface.Locator(".tickets-record-grid tbody tr").First.WaitForAsync();
                await Capture(name);
                if(name=="records")
                {
                    var row=surface.Locator(".tickets-record-grid tbody tr").Filter(new(){Has=page.Locator(".tickets-row-id",new(){HasText="#42"})}).First;
                    await row.GetByRole(AriaRole.Button, new() { Name="Ouvrir", Exact=true }).ClickAsync();
                    var title=page.Locator(".work-ticket-heading h2");
                    await title.WaitForAsync();
                    Check((await title.InnerTextAsync()).StartsWith("#42",StringComparison.Ordinal));
                    await Capture("ticket-42");
                }
            }
            var ticket=await page.EvaluateAsync<JsonElement>("async()=> (await import('/js/bridge.js')).api.call('workplace.ticket.open',{ticketId:'#42',rowIndex:2})");
            Check(S(ticket.GetProperty("personal"),"id")=="42" && I(ticket,"rowIndex")==0);
            await page.EvaluateAsync("()=>{import('/js/bridge.js').then(({api})=>api.call('profile.select',{audience:'user'}))}");
            await page.Locator("body[data-ready=true] .relais-user-main").WaitForAsync();
            Check(await page.Locator(".nav-item").CountAsync()==0);
            Check(await page.EvaluateAsync<bool>("async()=>{try{await (await import('/js/bridge.js')).api.call('workplace.ticket.open',{ticketId:'42'});return false}catch(e){return e.code==='OPERATION_FAILED'}}"));
            await Capture("user");
            await page.EvaluateAsync("()=>{import('/js/bridge.js').then(({api})=>api.call('profile.select',{audience:'tech'}))}");
            await page.Locator("body[data-ready=true] .page-content[data-page=home]").WaitForAsync();
            Check(errors.IsEmpty,string.Join(" / ",errors));
        }
        finally
        {
            active=null;
            responses.Writer.TryComplete();
            await pump.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
#endif
