using Microsoft.Playwright;

internal static class UiChecks
{
    internal static async Task RunAsync(IBrowser browser)
    {
        var web = Path.Combine(Directory.GetCurrentDirectory(), "web");
        await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 1280, Height = 1000 } });
        await context.RouteAsync("**/*", async route =>
        {
            var uri = new Uri(route.Request.Url);
            if (uri.AbsolutePath == "/")
            {
                await route.FulfillAsync(new() { ContentType = "text/html", Body = """
                    <!doctype html><meta charset=utf-8><div id=root></div><script type=module>
                    import {createTicketSearchIndex} from '/js/pages/library-search-index.js';
                    window.calls=[];window.model={available:true,state:{state:'idle'},schedule:{automatic:false,intervalMinutes:120,delayMilliseconds:3000},activity:{running:false}};
                    const api={on:()=>()=>{},call:async(op,args)=>{calls.push({op,args});if(op==='library.index.get')return model;if(op==='library.index.start'){model.state={...model.state,runId:'abc',state:'running',indexed:1000,expected:180000,pages:1,embedded:0,filter:args.filter,installation:'https://glpi.invalid',updatedAt:'2026-12-09T12:00:00Z'};model.activity={running:true,state:'working',phase:'index'};return {started:true};}if(op==='library.index.pause'){model.activity={running:false,state:'paused'};model.state.state='paused';model.schedule.held=true;return {paused:true};}return {};}};
                    const panel=createTicketSearchIndex({api,notify:()=>{},navigate:()=>{},state:{session:{}}});document.querySelector('#root').append(panel.element);window.panel=panel;
                    </script>
                    """ }); return;
            }
            var path = Path.GetFullPath(Path.Combine(web, uri.AbsolutePath.TrimStart('/')));
            if (!path.StartsWith(web + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(path)) { await route.AbortAsync(); return; }
            await route.FulfillAsync(new() { ContentType = path.EndsWith(".js", StringComparison.Ordinal) ? "application/javascript" : "text/css", Body = await File.ReadAllTextAsync(path) });
        });
        var page = await context.NewPageAsync(); var errors = new List<string>(); page.PageError += (_, error) => errors.Add(error);
        await page.GotoAsync("https://index-ui.invalid/");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Index de recherche du chatbot" }).WaitForAsync();
        if (await page.GetByLabel("Statuts à récupérer", new() { Exact = true }).InputValueAsync() != "all") throw new Exception("UI did not default to all statuses");
        // The custom scope is folded: indexing every title is the main action.
        await page.GetByText("Indexer un périmètre personnalisé", new() { Exact = true }).ClickAsync();
        await page.GetByLabel("Le titre contient", new() { Exact = true }).FillAsync("Imprimante");
        await page.GetByRole(AriaRole.Button, new() { Name = "Indexer les titres", Exact = true }).ClickAsync();
        await page.GetByText("1 000 / 180 000 titres", new() { Exact = false }).WaitForAsync();
        if (!await page.EvaluateAsync<bool>("()=>calls.some(c=>c.op==='library.index.start'&&c.args.filter.status==='all'&&c.args.filter.text==='Imprimante')")) throw new Exception("UI did not send explicit filter");
        if (!await page.GetByLabel("Statuts à récupérer", new() { Exact = true }).IsDisabledAsync()) throw new Exception("running filter mutated");
        await page.GetByRole(AriaRole.Button, new() { Name = "Mettre en pause", Exact = true }).ClickAsync();
        if (await page.GetByRole(AriaRole.Button, new() { Name = "Reprendre l’index", Exact = true }).IsDisabledAsync()) throw new Exception("UI resume unavailable after partial pause");
        if (errors.Count != 0) throw new Exception(string.Join("\n", errors));
        await page.EvaluateAsync("()=>panel.dispose()");
        Console.WriteLine("PASS UI explicit all-status filters, 180000 progress, immutable running scope and resumable pause");
    }
}
