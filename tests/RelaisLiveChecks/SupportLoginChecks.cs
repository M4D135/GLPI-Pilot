using System.Collections.Concurrent;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

internal static class SupportLoginChecks
{
    // GLPI 11 and 12 answer the former address of the portal with another one. That one alone is accepted, and never a page that looks like it.
    private static async Task ModernAsync(IBrowser browser)
    {
        const string root="https://support-modern.invalid/glpi";
        foreach(var (landing,accepted) in new[]{("/Helpdesk",true),("/Helpdesk/Autre",false),("/helpdesk",false),("/Central",false)})
        {
            await using var context=await browser.NewContextAsync();
            // The title of a tooltip moves to another attribute just after the page is shown. It is read before that once, and after it the next time.
            var shown=0;
            string Tip()=>shown++%2==0?"title='Entité du portail'":"data-bs-original-title='Entité du portail'";
            await context.RouteAsync("**/*",route=>route.Request.Url==root+"/front/helpdesk.public.php"
                ? route.FulfillAsync(new(){ContentType="text/html",Body="<script>location.replace('"+root+landing+"')</script>"})
                : route.Request.Url==root+landing ? route.FulfillAsync(new(){ContentType="text/html",Body="<div class='user-menu'><div class='user-menu-dropdown-toggle'><span data-bs-toggle='tooltip' "+Tip()+">Portail</span></div><div class='dropdown-header'>Personne fictive</div><a href='/glpi/front/logout.php?noAUTO=1'>Quitter</a></div>"})
                : route.AbortAsync());
            await context.NewPageAsync();
            await using var service=new BrowserService(_=>Task.FromResult(context));
            var settings=new AppSettings{PortalUrl=root+"/front/ticket.php",BrowserChannel="msedge",TimeoutSeconds=5,ListTimeoutSeconds=5};
            try{await service.ConnectRelaisSupportAsync(settings,default);}
            catch(TimeoutException)when(!accepted){}
            if(service.HasRelaisSupportSession(settings)!=accepted)throw new Exception("Portail « "+landing+" » : "+(accepted?"refusé":"accepté")+" à tort.");
            if(accepted)await service.VerifyRelaisSupportIdentityAsync(settings,service.RequireRelaisSupportIdentity(settings),default);
        }
        Console.WriteLine("PASS The portal of GLPI 11 and 12 opens the user mode, and no other page does.");
    }

    internal static async Task RunAsync(IBrowser browser)
    {
        await IsolatedAsync(()=>RunAsync(browser,"front/helpdesk.public.php"));
        // From GLPI 11 on, the former page no longer exists and a requester is received at another address.
        await IsolatedAsync(()=>RunAsync(browser,"Helpdesk"));
        await IsolatedAsync(()=>ModernAsync(browser));
    }

    /// <summary>The application refuses to open the browser of a check that has no folder of its own.</summary>
    private static async Task IsolatedAsync(Func<Task> check)
    {
        var (root,mode)=(Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_ROOT"),Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_MODE"));
        var scratch=Directory.CreateTempSubdirectory("GLPI-Pilot-Checks-SupportLogin-");
        try
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",scratch.FullName);
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE","1");
            await check();
        }
        finally
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",root);
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE",mode);
            scratch.Delete(true);
        }
    }

    private static async Task RunAsync(IBrowser browser,string place)
    {
        const string root="https://support-login.invalid/glpi/", front=root+"front/", former=front+"helpdesk.public.php";
        const string login="https://idp-login.invalid/auth";
        string home=root+place;
        const string staff=front+"central.php";
        await using var context=await browser.NewContextAsync();
        var requests=new ConcurrentQueue<string>();
        var challenge=new TaskCompletionSource<IPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool authenticated=false,down=true;
        await context.RouteAsync("**/*",async route=>{
            string url=route.Request.Url;
            // A gateway with nobody behind it: it says so for a page of its own, and does not know the address of version 11.
            if(down){await route.FulfillAsync(new(){Status=url==former?502:404,ContentType="text/html",Body="<h1>Passerelle</h1>"});return;}
            if(route.Request.Method!="GET")throw new InvalidOperationException("The support login attempted a write.");
            requests.Enqueue(url);
            if(url==home && !authenticated){await route.FulfillAsync(new(){ContentType="text/html",Body="<script>location.replace('"+login+"')</script>"});return;}
            if(url==login)
            {
                await route.FulfillAsync(new(){ContentType="text/html",Body="<h1>SSO de test</h1><a href='"+staff+"'>Valider le SSO fictif</a>"});challenge.TrySetResult(route.Request.Frame.Page);return;
            }
            if(url==former && url!=home){await route.FulfillAsync(new(){Status=404,ContentType="text/html",Body="<h1>Page introuvable</h1>"});return;}
            if(url!=staff && url!=home){await route.AbortAsync();return;}
            await route.FulfillAsync(new(){ContentType="text/html",Body="<div class='user-menu'><div class='dropdown-header'>Personne fictive</div><div class='user-menu-dropdown-toggle'><div class='pe-2'>Assistance / Nord</div></div><a href='/glpi/front/logout.php'>Quitter</a></div><h1>"+(url==home?"Portail assistance":"Espace technique")+"</h1>"});
        });
        var settings=new AppSettings{PortalUrl=front+"ticket.php",BrowserChannel="msedge",TimeoutSeconds=15,ListTimeoutSeconds=5};
        await using var service=new BrowserService(_=>Task.FromResult(context));
        await using var app=new PilotApplication(new AgentJourney.NoDialogs(),(_,_)=>{},settings,service);
        async Task<JsonElement> Call(string name, object? args=null) => JsonSerializer.SerializeToElement(await app.ExecuteAsync(name,JsonSerializer.SerializeToElement(args??new {})),PilotApplication.Json);
        await Call("profile.select",new {audience="user"});
        var told="";try{await Call("relais.agent.connect");}catch(Exception error){told=error.Message;}
        if(!told.Contains("erreur 502",StringComparison.Ordinal))throw new Exception("A silent server was not told apart from an absent page: "+told);
        down=false;requests.Clear();
        var unrelated=await context.NewPageAsync();await unrelated.GotoAsync(staff);
        var before=await Call("relais.agent.status");
        if(before.GetProperty("available").GetBoolean()||!before.GetProperty("canConnect").GetBoolean())throw new Exception("Fresh SSO was bypassed.");
        var connection=Call("relais.agent.connect");
        if (await Task.WhenAny(challenge.Task,connection).WaitAsync(TimeSpan.FromSeconds(10))==connection)
            throw new Exception("Unexpected initial response: "+await connection);
        if(connection.IsCompleted||service.HasRelaisSupportSession(settings))throw new Exception("Another open staff tab satisfied the user login.");
        var idp=await challenge.Task;
        await idp.GetByRole(AriaRole.Link,new(){Name="Valider le SSO fictif"}).WaitForAsync();
        authenticated=true;
        await idp.GetByRole(AriaRole.Link,new(){Name="Valider le SSO fictif"}).ClickAsync();
        if(!(await connection).GetProperty("available").GetBoolean())throw new Exception("Support login did not return to conversation.");
        var after=await Call("relais.agent.status");
        if(!after.GetProperty("available").GetBoolean() || after.GetProperty("installation").GetString()!=ObjectIdentity.InstallationKey(settings.PortalUrl)
            || unrelated.Url!=staff || requests.Any(x=>x.Contains("/ticket.php")))throw new Exception("Staff data was requested or the support identity was not proved.");
        await idp.GotoAsync(staff);await idp.GotoAsync(home);
        if((await Call("relais.agent.status")).GetProperty("available").GetBoolean())throw new Exception("A stale portal navigation was retained as proof.");
        Console.WriteLine("PASS "+place+" · Fresh self-service SSO returns to the user conversation without ticket inventory and invalidates a changed portal.");
    }
}
