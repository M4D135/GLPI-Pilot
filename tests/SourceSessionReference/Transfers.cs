using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Transfers
{
    const string Home="https://transfers.invalid/glpi/";
    const string Relation="workplace.relation.open",Document="workplace.document.download";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static readonly DateTimeOffset Stamp=new DateTimeOffset(2026,1,16,15,0,0,TimeSpan.FromHours(1)).AddMilliseconds(125);
    static string Site(string id)=>id=="90"?Home+"other/":Home;
    static TicketReference Ref(string id)=>new(id,Site(id)+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));

    static TicketDetailResult Detail(string id)
    {
        var detail=new TicketDetailResult{Ticket=Ref(id),Title="Copie "+id,ReadAt=Stamp};
        void Add(string identity,string path,string title,string type="")
        {
            detail.ObservedItems.Add(new TicketObservedItem{
                Kind=type==""?"document":"relation",RelatedType=type,SourceSection="Éléments liés",
                Identity=identity,Title=title,Url=path.StartsWith("https://",StringComparison.Ordinal)?path:Site(id)+"front/"+path
            });
        }
        Add("43","ticket.form.php?id=43","  Titre\ncorrigé  ","ticket");  // 0
        Add("44","ticket.form.php?id=44","Nouveau dossier","ticket");
        Add("8","document.send.php?docid=8&tickets_id="+id,"Dossier\\partage/a:b <test>?*|\"\t.pdf");
        if(id=="90")return detail;
        Add("9","document.send.php?docid=9","");                         // 3
        Add("10","document.send.php?docid=10&items_id=42&itemtype=Ticket",new string('x',158)+"😀suite");
        Add("42","ticket.form.php?id=42","Boucle","ticket");
        Add("45","ticket.form.php?id=46","Identité différente","ticket");
        Add("46","ticket.form.php?id=46&id=46","Doublon","ticket");
        Add("47","https://other.invalid/glpi/front/ticket.form.php?id=47","Autre site","ticket");
        Add("11","document.send.php?docid=11&tickets_id=12","Étranger");   // 9
        Add("12","document.send.php?docid=12&itemtype=Ticket","Incomplet");
        Add("13","document.send.php?docid=13&","Paramètres");
        Add("14","document.send.php?docid=14#fragment","Fragment");
        Add("15","document.send.php?docid=15&extra=1","Inconnu");
        Add("16","https://transfers.invalid/autre/front/document.send.php?docid=16","Autre installation");
        Add("00048","ticket.form.php?id=00048","Numéro normalisé","ticket"); // 15
        Add("49","ticket.form.php?id=49",new string('y',1998)+"😀suite","ticket");
        Add("50","ticket.form.php?%69d=50","Encodage","ticket");
        detail.ObservedItems.Add(new(){Kind="task",Title="Tâche"});
        // Deliberately never called from this C# probe. Only the Rust caller
        // tests preparation of an external relation without following it.
        Add("80","computer.form.php?id=80","Poste","computer");          // 19
        return detail;
    }

    static object Row(PersonalTicket t)=>new{
        t.Key,t.Id,t.Title,t.Url,t.Pinned,t.Offline,t.LastOpenedAt,t.Notes,t.Checklist,t.FollowupDraft
    };
    static string Stable(WorkplaceDocument doc)
    {
        doc.LastSessionStartedAt=null;
        return JsonSerializer.Serialize(doc,Json);
    }
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","file","cached","noSource"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Transfers require an isolated disposable profile");
            var workplace=Path.Combine(root,"workplace.json");
            var cache=Path.Combine(root,"TicketCache");
            if(File.Exists(workplace)||Directory.Exists(cache))throw new InvalidDataException("A fresh fixture is required");
            var seed=new WorkplaceDocument{DesktopReminders=false};
            foreach(var id in new[]{"42","43","89","90"})
            {
                var t=WorkplaceStore.Remember(seed,Ref(id),"Dossier "+id,false);
                t.Offline=id is "42" or "90";
                if(id!="43")continue;
                t.LastOpenedAt=Stamp.AddDays(-1);
                t.Pinned=true;t.Notes="Note de terrain";t.FollowupDraft="Brouillon indépendant";
                t.Checklist.Add(new(){Text="Revoir le matériel",Done=true});
            }
            seed.OpenTicketKeys=new(){Key("42"),Key("43")};seed.ActiveTicketKey=Key("42");
            var bodies=new[]{Detail("42"),Detail("90")};
            foreach(var detail in bodies)WorkplaceStore.SaveOffline(cache,detail);
            WorkplaceStore.Save(workplace,seed);
            var doc=WorkplaceStore.Load(workplace);
            var details=bodies.ToDictionary(d=>WorkplaceStore.TicketKey(d.Ticket),d=>new{d.Ticket,d.Title,d.ReadAt,d.ObservedItems});
            var data=SessionFixture.Data();
            data.Provenance.SourceKind=mode=="file"?"file":"browser";
            var portalUrl=f.App.Settings.PortalUrl=Home+"front/ticket.php";
            data.SourceUrl=data.Provenance.RequestedUrl=mode=="file"?"":portalUrl;
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            f.App.UseOperatorFixture("tech");
            if(mode=="cached")
            {
                new LastSourceCacheStore().Save(data,f.App.Settings);
                await f.Call("cache.restore");
                if(!f.App.IsCachedSource)throw new InvalidDataException("Offline receipt was not restored");
            }
            else if(mode!="noSource")f.App.LoadSessionFixture(data);
            var revision=f.App.Revision;
            var calls=new List<object>();
            var cancelled=0;
            // SessionHost only records suggestions. A non-null SavePath would
            // enter the browser download branch, so reject it before any call.
            f.Host.SavePath=null;
            f.Host.BeforeSave=()=>{
                if(f.Host.SavePath!=null)throw new InvalidOperationException("Unexpected file destination");
                cancelled++;return Task.CompletedTask;
            };
            async Task Step(string op,object input,string role="tech")
            {
                if(f.Host.SavePath!=null)throw new InvalidOperationException("The chooser must cancel");
                var before=WorkplaceStore.Load(workplace);
                var count=cancelled;
                f.Host.SaveRequests.Clear();f.Events.Clear();
                f.App.UseOperatorFixture(role);
                JsonElement? result=null;
                string error="";
                try{result=await f.Call(op,input);}
                catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException)
                {error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                var after=WorkplaceStore.Load(workplace);
                var events=f.Events.Where(e=>e.Name=="workplace.changed").Select(e=>new{e.Name,e.Data}).ToArray();
                var dialogs=f.Host.SaveRequests.Select(r=>new{r.Title,r.Filter,r.SuggestedName}).ToArray();
                object? saved=null;
                bool internalOpen=op==Relation&&error=="";
                bool prompt=op==Document&&error=="";
                if(internalOpen)
                {
                    if(result!.Value.GetProperty("external").GetBoolean())throw new InvalidDataException("A linked ticket must stay local");
                    var key=result.Value.GetProperty("ticketKey").GetString();
                    var row=after.Tickets.Single(t=>t.Key==key);
                    saved=Row(row);
                    WorkplaceStore.Remember(before,new(row.Id,row.Url),row.Title,false);
                }
                if(prompt&&(!result!.Value.GetProperty("cancelled").GetBoolean()||result.Value.GetProperty("saved").GetBoolean()))
                    throw new InvalidDataException("No transfer may be performed in this test");
                if(f.App.Revision!=revision||events.Length!=(internalOpen?1:0)||dialogs.Length!=(prompt?1:0)||
                   cancelled-count!=dialogs.Length||Stable(before)!=Stable(after))
                    throw new InvalidDataException($"{mode} {op}: unexpected change of dossier, dialog or event");
                calls.Add(new{role,op,input,error,result,saved,dialogs,events});
            }

            var a=Key("42");
            foreach(var op in new[]{Relation,Document})
            {
                var i=op==Relation?0:2;
                await Step(op,new{ticketKey=a,index=i},"user");
                await Step(op,new{ticketKey=Key("89"),index=i});
                await Step(op,new{ticketKey=Key("404"),index=i});
                await Step(op,new{ticketKey=Key("90"),index=i});
                if(mode=="browser")
                {
                    await Step(op,new{ticketKey=new string('x',65),index=i});
                    await Step(op,new{ticketKey=a});
                    await Step(op,new{ticketKey=a,index=-1});
                    await Step(op,new{ticketKey=a,index=20});
                    await Step(op,new{ticketKey=a,index=18});
                    await Step(op,new{ticketKey=a,index=i,readAt=Stamp.AddTicks(1)});
                    await Step(op,new{ticketKey=a,index=i,readAt="invalide"});
                    await Step(op,new{ticketKey=a,index=i,readAt=(string?)null});
                    await Step(op,new{ticketKey=a,index=i,readAt=7});
                }
            }
            if(mode=="browser")
            {
                foreach(var index in new[]{2,5,6,7,8})await Step(Relation,new{ticketKey=a,index});
                foreach(var index in new[]{0,9,10,11,12,13,14})await Step(Document,new{ticketKey=a,index});
                foreach(var index in new[]{1,1,15,16,17})await Step(Relation,new{ticketKey=a,index});
            }
            await Step(Relation,new{ticketKey=a,index=0,readAt=Stamp.ToUniversalTime(),url="https://unused.invalid/",revision=0});
            await Step(Document,new{ticketKey=a,index=2,readAt=Stamp.ToUniversalTime(),filename="nom non fiable"});
            if(mode=="browser"){
                await Step(Document,new{ticketKey=a,index=3});
                await Step(Document,new{ticketKey=a,index=4});
            }
            cases.Add(new{mode,revision,portalUrl,cached=f.App.IsCachedSource,doc,details,calls});
        }
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{cases},Json);
    }
}
