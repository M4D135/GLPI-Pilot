using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

// Only the browser interfaces are substituted. BrowserService and the
// application execute their ordinary discovery, read, merge and save paths.
public class PanelsPort : DispatchProxy
{
    Func<MethodInfo,object?[]?,object?> dispatch=null!;
    public static T For<T>(Func<MethodInfo,object?[]?,object?> handler) where T:class
    {
        var port=DispatchProxy.Create<T,PanelsPort>();
        ((PanelsPort)(object)port).dispatch=handler;
        return port;
    }
    protected override object? Invoke(MethodInfo? targetMethod,object?[]? args)
    {
        var method=targetMethod??throw new InvalidDataException("Unknown test port");
        if(method.Name.StartsWith("add_")||method.Name.StartsWith("remove_"))return null;
        return dispatch(method,args);
    }
}

internal static class Panels
{
    const string Home="https://panels.invalid/glpi/";
    static readonly TicketReference Ref=new("42",Home+"front/ticket.form.php?id=42");
    static readonly DateTimeOffset BodyAt=new(2001,1,1,10,0,0,TimeSpan.Zero);
    static readonly DateTimeOffset PartAt=BodyAt.AddMinutes(40);
    static JsonSerializerOptions Json=>PilotApplication.Json;

    sealed class Memory : IAsyncDisposable
    {
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        public bool Load;
        public int Visits;
        public IBrowserContext Context {get;}
        public Memory()
        {
            var frame=PanelsPort.For<IFrame>((method,args)=>method.Name switch{
                "get_Url"=>Ref.Url,"get_IsDetached"=>false,
                "EvaluateAsync" when method.ReturnType==typeof(Task<string>)=>
                    Task.FromResult(JsonSerializer.Serialize(Answer((string)args![0]!),Json)),
                "EvaluateAsync" when method.ReturnType==typeof(Task<JsonElement?>)=>Task.FromResult<JsonElement?>(null),
                "EvaluateAsync" when method.ReturnType==typeof(Task)=>Task.CompletedTask,
                _=>throw new NotSupportedException("Unexpected synthetic frame call "+method.Name)
            });
            var page=PanelsPort.For<IPage>((method,args)=>method.Name switch{
                "get_Url"=>Ref.Url,"get_IsClosed"=>false,"get_MainFrame"=>frame,"get_Frames"=>new IFrame[]{frame},
                "get_Context"=>Context,"GotoAsync"=>Visit((string)args![0]!),
                "AddInitScriptAsync"=>Task.FromResult<IAsyncDisposable>(this),
                "CloseAsync"=>Task.CompletedTask,
                _=>throw new NotSupportedException("Unexpected synthetic page call "+method.Name)
            });
            Context=PanelsPort.For<IBrowserContext>((method,args)=>method.Name switch{
                "get_Pages"=>Array.Empty<IPage>(),"NewPageAsync"=>Task.FromResult(page),
                "get_Browser" or "SetDefaultTimeout" or "SetDefaultNavigationTimeout"=>null,
                "CloseAsync"=>Task.CompletedTask,
                _=>throw new NotSupportedException("Unexpected synthetic context call "+method.Name)
            });
        }
        Task<IResponse?> Visit(string address)
        {
            if(address!=Ref.Url)throw new InvalidDataException("Only the fictitious ticket is available");
            Visits++;
            return Task.FromResult<IResponse?>(null);
        }
        object Answer(string script)
        {
            if(script.Contains("__glpiPilotTicket.inspect("))return new{
                ready=true,identityConfirmed=true,title="Titre après lecture",
                sections=new[]{new{name="Étapes",kind="table",selector="#steps"}}
            };
            if(script.Contains("__glpiPilotTicket.tabs("))return new[]{
                new{key="main",name="Fiche actualisée",selector="#home",category="overview",isActive=false},
                new{key="work",name="Tâches",selector="#current",category="task",isActive=true},
                new{key="new",name="Nouveau",selector="#new",category="other",isActive=false}
            };
            if(script.Contains("__glpiPilotTicket.tab("))return new{matches=1,allowed=Load,reason="Consultation indisponible",
                alreadyActive=true,key="work",selector="#current",targetSelector="#steps"};
            if(script.Contains("__glpiPilotTicket.read("))return new{found=true,matches=1,headers=new[]{"ID","Titre"},
                rows=new[]{new[]{"7","Étape lue"}},totalRows=2,warnings=new[]{"Lecture partielle"}};
            if(script.Contains("__glpiPilotTicket.observe("))return new[]{new{kind="task",identity="7",title="Étape lue"}};
            throw new NotSupportedException("Unexpected synthetic DOM call");
        }
    }

    static TicketDetailResult Old()
    {
        var d=new TicketDetailResult{Ticket=Ref,ReadAt=BodyAt,Title="Avant",Warnings=new(){"Ancienne","Ancienne"}};
        d.Tabs.AddRange([
            new(){Key="main",Name="Fiche",Selector="#main",Loaded=true,IsActive=true},
            new(){Key="work",Name="Tâches",Selector="#previous",Loaded=true},
            new(){Key="other",Name="Autre",Selector="#other",Loaded=false},
            new(){Key="invalid",Name="",Selector="#bad"}
        ]);
        foreach(var (key,selector) in new[]{("main","#main"),("work","#old"),("renamed","#previous"),("other","#other")})
        {
            var origin=new ExtractionProvenance{RunId=(d.Sections.Count+1).ToString("D32"),
                StartedAt=BodyAt,FinishedAt=BodyAt};
            d.Sections.Add(new(){Name="Section "+key,TabKey=key,TabSelector=selector,Kind="table",
                Data=new(){Headers=new(){"Valeur"},Rows=new(){new[]{key}},Complete=true,ExtractedAt=BodyAt,Provenance=origin}});
            d.ObservedItems.Add(new(){Kind="task",Identity=key,Title=key,SourceTabKey=key,SourceTabSelector=selector,ObservedAt=BodyAt});
        }
        return d;
    }

    static TicketDetailResult Fixed(TicketDetailResult detail)
    {
        // Preserve the body and old observation dates. Normalize only fresh
        // reads after checking the timestamps originated in this run.
        DateTimeOffset Time(DateTimeOffset t)
        {
            if(t==BodyAt)return t;
            if((t-DateTimeOffset.UtcNow).Duration()>TimeSpan.FromMinutes(5))
                throw new InvalidDataException("Unexpected browser observation time");
            return PartAt;
        }
        detail.ReadAt=Time(detail.ReadAt);
        var ids=new HashSet<Guid>();
        var slot=1000;
        foreach(var s in detail.Sections)
        {
            var origin=s.Data.Provenance;
            if(!Guid.TryParseExact(origin.RunId,"N",out var id)||id==Guid.Empty||!ids.Add(id))
                throw new InvalidDataException("A section receipt has no unique run identifier");
            if(s.Data.ExtractedAt==BodyAt)
            {
                if(origin.StartedAt!=BodyAt||origin.FinishedAt!=BodyAt)
                    throw new InvalidDataException("An older section was restamped");
                continue;
            }
            if(origin.StartedAt>origin.FinishedAt || origin.StartedAt==BodyAt || origin.FinishedAt==BodyAt)
                throw new InvalidDataException("Inconsistent generated capture timestamps");
            origin.StartedAt=Time(origin.StartedAt);
            origin.FinishedAt=Time(origin.FinishedAt);
            origin.RunId=(slot++).ToString("D32");
            s.Data.ExtractedAt=Time(s.Data.ExtractedAt);
        }
        foreach(var item in detail.ObservedItems)if(item.ObservedAt.HasValue)item.ObservedAt=Time(item.ObservedAt.Value);
        return detail;
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The tab probe needs a disposable session");
        var store=Path.Combine(root,"workplace.json");
        var cache=Path.Combine(root,"TicketCache");
        if(File.Exists(store)||Directory.Exists(cache))throw new InvalidDataException("A fresh fixture is required");
        var seed=new WorkplaceDocument();
        var ticket=WorkplaceStore.Remember(seed,Ref,"Avant",open:false);
        ticket.Offline=true;
        WorkplaceStore.Save(store,seed);
        var data=SessionFixture.Data();
        data.Provenance.RequestedUrl=data.SourceUrl=f.App.Settings.PortalUrl=Home+"front/ticket.php";
        data.ExtractedAt=BodyAt.AddMinutes(-10);
        f.App.Settings.BrowserChannel=BrowserChannels.Firefox;
        f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
        f.App.LoadSessionFixture(data);
        f.App.UseOperatorFixture("tech");
        var old=Old();
        f.App.AcceptTicketCacheFixture(old);
        var receipt=WorkplaceStore.Load(store).Tickets.Single().LastReadSource
            ?? throw new InvalidDataException("The main ticket needs a reference receipt");

        // Test-only hooks are internal to the unmodified reference assembly.
        var port=new Memory();
        var browser=f.App.Browser;
        const BindingFlags Methods=BindingFlags.Instance|BindingFlags.NonPublic;
        var attach=typeof(BrowserService).GetMethod("AttachForTesting",Methods)??throw new MissingMethodException();
        var matched=typeof(BrowserService).GetMethod("HasMatchingBrowserContext",Methods)??throw new MissingMethodException();
        attach.Invoke(browser,[port.Context,f.App.Settings.PortalUrl,f.App.Settings.BrowserChannel]);
        void Bound()
        {
            if(matched.Invoke(browser,[f.App.Settings]) is not true)
                throw new InvalidOperationException("The in-memory test context must already be bound");
        }
        var cases=new List<object>();
        async Task Read(string key,bool? load=null,string role="tech")
        {
            var args=new{ticketKey=ticket.Key,tabKey=key};
            TicketDetailResult? part=null;
            if(load.HasValue)
            {
                port.Load=load.Value;
                Bound();
                var reference=old.Tabs.Single(t=>t.Key==key);
                part=Fixed(await browser.ReadTicketTabAsync(Ref,f.App.Settings.Copy(),reference,null,CancellationToken.None));
            }
            f.App.UseOperatorFixture(role);
            f.Events.Clear();
            int visits=port.Visits;
            Bound();
            bool? loaded=null;
            string[]? warnings=null;
            string error="";
            try
            {
                var response=await f.Call("workplace.ticket.tab",args);
                loaded=response.GetProperty("loaded").GetBoolean();
                warnings=response.GetProperty("warnings").Deserialize<string[]>(Json);
            }
            catch(Exception e) when(e is InvalidOperationException or InvalidDataException or ArgumentException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            var persisted=WorkplaceStore.Load(store).Tickets.Single();
            var changed=f.Events.Any(e=>e.Name=="workplace.changed");
            if(loaded!=load||changed!=(load==true)||port.Visits-visits!=(load.HasValue?1:0))
                throw new InvalidDataException("Unexpected reading or mutation: "+error);
            var saved=WorkplaceStore.LoadOffline(cache,Ref)??throw new InvalidDataException("The copy is missing");
            if((load==true)!=(saved.ReadAt!=BodyAt)||persisted.LastReadAt!=saved.ReadAt)
                throw new InvalidDataException("Unexpected body replacement");
            cases.Add(new{role,args,part,loaded,warnings,error,changed,
                merged=load==true?Fixed(saved):null,version=persisted.LastReadSource});
        }
        await Read("work",role:"user");
        await Read("absent");
        await Read("WORK");
        await Read(new string('x',2049));
        await Read("invalid");
        await Read("work",false);
        await Read("work",true);
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{old,receipt,cases},Json);
    }
}
