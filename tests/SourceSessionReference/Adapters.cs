using System.Globalization;
using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Adapters
{
    const string Home="https://adapters.invalid/glpi/";
    const string Other="https://adapters.invalid/second/";
    const string Read="workplace.actions.get",Save="workplace.actions.adapter.save",Remove="workplace.actions.adapter.remove";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static TicketReference Ref(string id)=>new(id,(id=="3"?Other:Home)+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));

    static TicketActionAdapter Form(string key,string kind,string home=Home)
    {
        string action=kind switch{
            "followup"=>"itilfollowup","task"=>"tickettask","solution"=>"itilsolution",
            "assignment"=>"ticket_user",_=>"ticket"
        };
        bool change=kind is "status" or "priority";
        return new(){
            Key=key,Kind=kind,Name="Réglage "+key,Installation=home,
            FormSelector="form[name="+kind+"]",
            FieldName=change?kind:kind=="assignment"?"users_id":"content",
            SubmitName=change?"update":"add",SubmitValue=change?"Actualiser":"Ajouter",
            ActionPath=new Uri(home).AbsolutePath+"front/"+action+".form.php",StructureHash=new('A',64)
        };
    }

    // Only the in-memory catalogue preceding WorkSaveAdapter is synthetic.
    // No browser, form inspection, preview, confirmation or submission.
    static TicketActionCandidate[] Candidates()
    {
        var list=new List<TicketActionCandidate>();
        void Add(TicketActionAdapter adapter)
        {
            TicketActionChoice[] choices=adapter.Kind=="status" ? new TicketActionChoice[]{new("1","Nouveau"),new("5","Résolu")} : Array.Empty<TicketActionChoice>();
            list.Add(new(adapter,choices,choices.Length==0?"":"1","Champs fictifs"));
        }
        Add(Form("new","followup"));
        Add(Form("change","status"));
        Add(Form("foreign","assignment",Other));
        var field=Form("field","solution");field.FieldName="description";Add(field);
        var path=Form("path","task");path.ActionPath="/glpi/front/ticket.form.php";Add(path);
        var hash=Form("hash","priority");hash.StructureHash="invalid";Add(hash);
        var site=Form("site","assignment");site.Installation=Home.TrimEnd('/');Add(site);
        return list.ToArray();
    }
    static void SetCandidates(PilotApplication app,string key,TicketActionCandidate[] candidates)
    {
        const BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(PilotApplication);
        type.GetField("_workplaceCandidateTicket",Flags)!.SetValue(app,key);
        var fields=(Dictionary<string,TicketActionCandidate>)type.GetField("_workplaceCandidates",Flags)!.GetValue(app)!;
        fields.Clear();
        foreach(var c in candidates)fields[c.Adapter.Key]=c;
    }

    static object Receipt(char id,string ticket,int day,string state)
    {
        var requestedAt=new DateTimeOffset(2026,1,day,15,0,0,TimeSpan.FromHours(1));
        return new{id=new string(id,32),ticketKey=Key(ticket),ticketId=ticket,operation="Lecture historique",before="Avant",
            after="Après",otherFields="",requestedAt,finishedAt=(DateTimeOffset?)null,state,message="Historique fictif",
            reviewedAt=(DateTimeOffset?)null};
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","file","archive","noSource","unverified","otherList"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Action adapters require a disposable profile");
            var workplace=Path.Combine(root,"workplace.json");
            var profiles=Path.Combine(root,"ticket-action-adapters.json");
            var journal=Path.Combine(root,"workplace-action-receipts.json");
            if(File.Exists(workplace)||File.Exists(profiles)||File.Exists(journal))throw new InvalidDataException("A fresh fixture is required");
            var seed=new WorkplaceDocument();
            foreach(var id in new[]{"1","2","3"}){
                var p=WorkplaceStore.Remember(seed,Ref(id),"Titre "+id,false);
                p.LastActionReceipt=id=="1"?"Ancien justificatif":"";
                p.Notes="PRIVÉ";
            }
            WorkplaceStore.Save(workplace,seed);
            var doc=new{tickets=seed.Tickets.Select(t=>new{t.Id,t.Key,t.Url,t.LastActionReceipt}).ToArray()};
            var data=SessionFixture.Data();
            data.Provenance.SourceKind=mode=="file"?"file":"browser";
            data.Provenance.ScopeVerified=mode!="unverified";
            var portalUrl=f.App.Settings.PortalUrl=Home+"front/ticket.php";
            data.SourceUrl=data.Provenance.RequestedUrl=mode switch{
                "file"=>"","otherList"=>portalUrl+"?status=all",_=>portalUrl
            };
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            if(mode=="archive")f.App.LoadSessionFixture(data,new SnapshotDocument{Data=data,Dashboard=f.App.Settings.Dashboard,Cities=new(),Queries=QueryLibrarySettings.CreateDefault()});
            else if(mode!="noSource")f.App.LoadSessionFixture(data);
            f.App.UseOperatorFixture("tech");
            var adapters=mode=="browser"?new[]{Form("old","followup"),Form("other","task"),Form("old","followup",Other)}:Array.Empty<TicketActionAdapter>();
            var receipts=mode=="browser"?new[]{Receipt('a',"1",1,"unknown"),Receipt('b',"2",4,"pending"),Receipt('c',"1",2,"notSent")}:Array.Empty<object>();
            TicketActionProfileStore.Save(profiles,adapters);
            var history=JsonSerializer.Serialize(receipts,Json);
            File.WriteAllText(journal,history);
            var revision=f.App.Revision;
            var calls=new List<object>();
            var candidates=mode=="browser"?Candidates():Array.Empty<TicketActionCandidate>();
            bool inspected=false;
            string Normalized()
            {
                var d=WorkplaceStore.Load(workplace);
                d.LastSessionStartedAt=null;
                return JsonSerializer.Serialize(d,Json);
            }
            async Task Step(string op,string id,object? adapterKey=null,string role="tech")
            {
                var input=new{ticketKey=Key(id),adapterKey};
                var before=File.ReadAllText(profiles);
                var document=Normalized();
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                JsonElement? result=null;
                string error="";
                try{result=await f.Call(op,input);}
                catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException)
                {error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                var after=File.ReadAllText(profiles);
                var step=$"{mode} / {op} / {role} / ticket {id}";
                if(f.App.Revision!=revision)throw new InvalidDataException($"{step}: revision changed");
                if(Normalized()!=document)throw new InvalidDataException($"{step}: dossier changed");
                if(File.ReadAllText(journal)!=history)throw new InvalidDataException($"{step}: receipt journal changed");
                if(f.Events.Any(e=>e.Name.StartsWith("workplace.",StringComparison.Ordinal)))
                    throw new InvalidDataException($"{step}: unexpected workplace event");
                if((op==Read||error.Length>0)&&after!=before)throw new InvalidDataException($"{step}: profile list changed");
                var saved=before==after?null:TicketActionProfileStore.Load(profiles);
                calls.Add(new{role,op,input,inspected,error,result,saved});
            }
            await Step(Read,"1");
            if(mode is "browser" or "file")
            {
                foreach(var op in new[]{Read,Save,Remove})await Step(op,"1","old","user");
                await Step(Save,"1","new");
                await Step(Remove,"1","unknown");
            }
            if(mode=="browser")
            {
                await Step(Read,"3");
                await Step(Read,"99");
                await Step(Save,"3","new");
                await Step(Save,"1",new string('x',101));
                await Step(Remove,"1",42);
                await Step(Remove,"1",new string('x',99)+"😀");
                SetCandidates(f.App,Key("1"),candidates);
                inspected=true;
                await Step(Read,"1");
                await Step(Read,"2");
                await Step(Save,"2","new");
                foreach(var key in new[]{"missing","foreign","field","path","hash","site","new","change","new"})
                    await Step(Save,"1",key);
                await Step(Remove,"2","other");
                await Step(Remove,"1","new");
                await Step(Remove,"1",null);
                await Step(Read,"1");
            }
            var session=new{historical=mode=="archive",data.SourceUrl,provenance=new{
                data.Provenance.RequestedUrl,data.Provenance.SourceKind,
                data.Provenance.SearchVerified,data.Provenance.ScopeVerified
            }};
            cases.Add(new{mode,revision,portalUrl,doc,session,registry=new{adapters,receipts},
                inspection=new{ticketKey=Key("1"),candidates},calls});
        }
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{cases},Json);
    }
}
