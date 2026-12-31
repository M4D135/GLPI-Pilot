using System.Globalization;
using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

internal static class Recheck
{
    const string Home="https://recheck.invalid/glpi/";
    const string Op="workplace.actions.recheck";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static readonly DateTimeOffset Stamp=new(2026,1,16,15,0,0,TimeSpan.FromHours(1));
    static TicketReference Ref(string id)=>new(id,(id=="43"?"https://recheck.invalid/other/":Home)+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));
    static string Id(char c)=>new(c,32);
    static string Marker(char c)=>"[Référence GLPI Pilot : "+Id(c)[..12]+"]";
    static string Sent(char c)=>"Remise en service.\n\n"+Marker(c);
    static object Row(char c,string ticket,string state,string after,bool reviewed=false)=>new{
        id=Id(c),ticketKey=Key(ticket),ticketId=ticket,operation="Ajouter un suivi",
        before="",after,otherFields="",requestedAt=Stamp,
        finishedAt=state=="pending"?(DateTimeOffset?)null:Stamp.AddMinutes(1),
        state,message="Historique fictif",reviewedAt=reviewed?Stamp.AddHours(1):(DateTimeOffset?)null
    };

    // Dispatch to the real 6.4 browser service with a bound in-memory page.
    // No browser, URL fetch, click, submit or persistent session is provided.
    internal sealed class Memory : IAsyncDisposable
    {
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        public IBrowserContext Context {get;}
        public int Visits,Reads;
        public bool Deferred;
        public string Kind="timeline";
        public string[][] Rows=Array.Empty<string[]>();
        bool opened;
        public Memory()
        {
            var frame=PanelsPort.For<IFrame>((method,args)=>method.Name switch{
                "get_Url"=>Ref("42").Url,"get_IsDetached"=>false,
                "EvaluateAsync" when method.ReturnType==typeof(Task<string>)=>
                    Task.FromResult(JsonSerializer.Serialize(Answer((string)args![0]!),Json)),
                "EvaluateAsync" when method.ReturnType==typeof(Task<JsonElement?>)=>Task.FromResult<JsonElement?>(null),
                "EvaluateAsync" when method.ReturnType==typeof(Task)=>Task.CompletedTask,
                _=>throw new NotSupportedException("Unexpected synthetic frame call "+method.Name)
            });
            var page=PanelsPort.For<IPage>((method,args)=>method.Name switch{
                "get_Url"=>Ref("42").Url,"get_IsClosed"=>false,"get_MainFrame"=>frame,"get_Frames"=>new IFrame[]{frame},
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
            if(address!=Ref("42").Url)throw new NotSupportedException("Only fictitious ticket 42 exists");
            Visits++;opened=false;
            return Task.FromResult<IResponse?>(null);
        }
        object Answer(string script)
        {
            if(script.Contains("__glpiPilotTicket.inspect("))return new{
                ready=true,identityConfirmed=true,title="Ticket 42",
                sections=Deferred&&!opened?Array.Empty<object>():new object[]{new{name="Traitement",kind=Kind,selector="#history"}}
            };
            if(script.Contains("__glpiPilotTicket.tabs("))return Deferred
                ?new object[]{new{key="treatment",name="Traitement",selector="#tab",category="treatment",isActive=true}}
                :Array.Empty<object>();
            if(script.Contains("__glpiPilotTicket.tab("))
            {
                opened=true;
                return new{matches=1,allowed=true,alreadyActive=true,key="treatment",selector="#tab",targetSelector="#history"};
            }
            if(script.Contains("__glpiPilotTicket.read("))
            {
                Reads++;
                return new{found=true,matches=1,headers=new[]{"Date","Type","Auteur","Contenu"},
                    rows=Rows,totalRows=Rows.Length,warnings=Array.Empty<string>()};
            }
            if(script.Contains("__glpiPilotTicket.observe("))return Array.Empty<object>();
            throw new NotSupportedException("Unexpected synthetic DOM call");
        }
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","file","cached","noSource","archive","search","scope","otherList","empty","invalid","duplicate"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Recheck requires a disposable profile");
            var workplace=Path.Combine(root,"workplace.json");
            var journal=Path.Combine(root,"workplace-action-receipts.json");
            var profiles=Path.Combine(root,"ticket-action-adapters.json");
            var cache=Path.Combine(root,"TicketCache");
            if(File.Exists(workplace)||File.Exists(journal)||File.Exists(profiles)||Directory.Exists(cache))
                throw new InvalidDataException("A fresh fixture is required");
            var seed=new WorkplaceDocument{DesktopReminders=false};
            foreach(var id in new[]{"42","43","44"})
            {
                var t=WorkplaceStore.Remember(seed,Ref(id),"Dossier "+id,false);
                t.LastActionReceipt="Justificatif antérieur";t.FollowupDraft="Brouillon à préserver";
            }
            WorkplaceStore.Save(workplace,seed);
            var doc=new{tickets=seed.Tickets.Select(t=>new{t.Key,t.Id,t.Url}).ToArray()};
            var data=SessionFixture.Data();
            data.Provenance.SourceKind=mode=="file"?"file":"browser";
            data.Provenance.SearchVerified=mode!="search";
            data.Provenance.ScopeVerified=mode!="scope";
            var settings=f.App.Settings;
            var portalUrl=settings.PortalUrl=Home+"front/ticket.php";
            data.SourceUrl=data.Provenance.RequestedUrl=mode switch{
                "file"=>"","otherList"=>portalUrl+"?status=all",_=>portalUrl
            };
            settings.BrowserChannel=BrowserChannels.Firefox;
            settings.TicketDetails.AutoReadTreatment=false;
            settings.TicketDetails.IncludeAutoDetected=true;
            settings.TicketDetails.Sections.Clear();
            settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(settings);
            f.App.UseOperatorFixture("tech");
            if(mode=="cached")
            {
                new LastSourceCacheStore().Save(data,settings);
                await f.Call("cache.restore");
                if(!f.App.IsCachedSource)throw new InvalidDataException("Offline fixture was not restored");
            }
            else if(mode=="archive")
                f.App.LoadSessionFixture(data,new SnapshotDocument{Data=data,Dashboard=settings.Dashboard,Cities=new(),Queries=QueryLibrarySettings.CreateDefault()});
            else if(mode!="noSource")f.App.LoadSessionFixture(data);

            var port=new Memory();
            const BindingFlags Methods=BindingFlags.Instance|BindingFlags.NonPublic;
            var attach=typeof(BrowserService).GetMethod("AttachForTesting",Methods)??throw new MissingMethodException();
            var matched=typeof(BrowserService).GetMethod("HasMatchingBrowserContext",Methods)??throw new MissingMethodException();
            attach.Invoke(f.App.Browser,[port.Context,f.App.Settings.PortalUrl,f.App.Settings.BrowserChannel]);
            void Bound()
            {
                if(matched.Invoke(f.App.Browser,[f.App.Settings.Copy()]) is not true)
                    throw new InvalidOperationException("The in-memory test context must already be bound");
            }
            Bound();
            var revision=f.App.Revision;
            var calls=new List<object>();
            var receipts=new List<object>();
            if(mode!="empty")receipts.Add(Row('a',"42","unknown",Sent('a')));
            if(mode=="browser")
            {
                receipts.Add(Row('b',"42","pending",Sent('b'),true));
                receipts.Add(Row('c',"42","verified",Sent('c')));
                receipts.Add(Row('d',"42","notSent",Sent('d')));
                receipts.Add(Row('e',"42","unknown","Résolu"));
                receipts.Add(Row('f',"42","pending",Sent('f')+"\n"));
                receipts.Add(Row('a',"43","unknown",Sent('a')));
                receipts.Add(Row('e',"43","unknown","Résolu"));
            }
            if(mode=="invalid")receipts.Add(Row('c',"44","invalid",""));
            if(mode=="duplicate")receipts.Add(Row('a',"42","pending",Sent('a')));
            var saved=JsonSerializer.Serialize(receipts,Json);
            if(receipts.Count!=0)File.WriteAllText(journal,saved);
            string Stable()
            {
                var d=WorkplaceStore.Load(workplace);
                d.LastSessionStartedAt=null;
                return JsonSerializer.Serialize(d,Json);
            }
            async Task Step(object input,string role="tech",string[][]? rows=null,string kind="timeline",bool deferred=false)
            {
                port.Rows=rows??Array.Empty<string[]>();
                port.Kind=kind;port.Deferred=deferred;
                var stable=Stable();var visits=port.Visits;var reads=port.Reads;
                f.App.UseOperatorFixture(role);f.Events.Clear();
                Bound();
                JsonElement? result=null;
                string error="";
                try{result=await f.Call(Op,input);}
                catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException)
                {error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                var expected=rows is null?0:1;
                if(port.Visits-visits!=expected||port.Reads-reads!=expected||expected==1&&error!="")
                    throw new InvalidDataException($"{mode}: unexpected consultation count or failure ({port.Visits-visits}, {port.Reads-reads}): {error}");
                if((receipts.Count==0?File.Exists(journal):File.ReadAllText(journal)!=saved)||File.Exists(profiles)
                    ||Directory.Exists(cache)||f.App.Revision!=revision||stable!=Stable()
                    ||f.App.Settings.TicketDetails.AutoReadTreatment||f.Events.Any(e=>e.Name.StartsWith("workplace.",StringComparison.Ordinal)))
                    throw new InvalidDataException($"{mode}: unexpected side effect");
                object? body=rows is null?null:new{ticket=Ref("42"),sections=new[]{new{kind,data=new{rows}}}};
                calls.Add(new{role,op=Op,input,body,deferred,result,error});
            }
            var key=Key("42");
            object Input(char c,string id="42")=>new{ticketKey=Key(id),receiptId=Id(c)};
            if(mode=="browser")
            {
                await Step(Input('a'),"user");
                await Step(new{});
                await Step(new{ticketKey=new string('x',65)});
                await Step(Input('a',"404"));
                await Step(new{ticketKey=key});
                await Step(new{ticketKey=key,receiptId=(string?)null});
                await Step(new{ticketKey=key,receiptId=42});
                await Step(new{ticketKey=key,receiptId=new string('x',63)+"😀"});
                await Step(new{ticketKey=key,receiptId=Id('a')[..12]});
                await Step(Input('A'));
                await Step(Input('c'));
                await Step(Input('d'));
                await Step(Input('e'));
                await Step(Input('f'));
                await Step(Input('a',"43"));
                await Step(Input('e',"43"));
                await Step(Input('a',"44"));
                static string[] Line(string text)=>new[]{"16/01/2026","Suivi","A",text};
                await Step(Input('a'),rows:[Line(" \tRemise\u00a0en\r\n service.  "+Marker('a')+" ")]);
                await Step(Input('b'),rows:[Line(Sent('b'))],deferred:true);
                await Step(Input('a'),rows:[Line("Autre texte "+Marker('a'))]);
                await Step(Input('a'),rows:[Line(Sent('a')),Line(Sent('a'))]);
                await Step(Input('a'),rows:[Line(Sent('b')),Line(Sent('a').ToUpperInvariant())]);
                await Step(Input('a'),rows:[new[]{"","",Sent('a')},Line("Suivi sans référence")]);
                await Step(Input('a'),rows:[Line(Sent('a'))],kind:"table");
                await Step(Input('a'),rows:Array.Empty<string[]>());
            }
            else
            {
                await Step(Input('a'));
                await Step(new{ticketKey=key,receiptId=42});
            }
            var session=new{historical=f.App.IsHistorical,data.SourceUrl,provenance=new{
                data.Provenance.RequestedUrl,data.Provenance.SourceKind,
                data.Provenance.SearchVerified,data.Provenance.ScopeVerified
            }};
            cases.Add(new{mode,revision,portalUrl,cached=f.App.IsCachedSource,doc,session,
                registry=new{receipts,adapters=Array.Empty<object>()},calls});
        }
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{cases},Json);
    }
}
