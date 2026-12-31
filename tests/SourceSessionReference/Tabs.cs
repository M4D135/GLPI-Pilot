using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Tabs
{
    const string Home="https://tabs.invalid/glpi/";
    const string ListOp="workplace.ticket.list", Position="workplace.ticket.position", Close="workplace.ticket.close";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static TicketReference Ref(string id)=>new(id,Home+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));

    static WorkplaceDocument Document()
    {
        var doc=new WorkplaceDocument{DesktopReminders=false,ChecklistTemplates=new()};
        var at=new DateTimeOffset(2026,10,22,9,0,0,TimeSpan.Zero);
        PersonalTicket Add(string id,string title,bool pinned,int? age)
        {
            var row=WorkplaceStore.Remember(doc,Ref(id),title,open:false);
            row.Pinned=pinned;
            if(age.HasValue)row.LastOpenedAt=at.AddHours(-age.Value);
            return row;
        }
        var a=Add("11","Panne écran",true,3);
        a.Notes="INTERNE vérifier la lumière";
        a.FollowupDraft="BROUILLON non envoyé";
        a.QueueOrder=1; a.LastReadAt=at; a.Offline=true;
        a.Checklist.Add(new(){Text="Revoir le matériel",Done=true});
        Add("12","Réseau",false,0).Notes="Étage nord";
        Add("13","Panne écran annexe",true,2);
        Add("14","Jamais ouvert",false,null);
        Add("15","Autre poste",false,0);
        doc.OpenTicketKeys=new(){Key("11"),Key("12"),Key("13")};
        doc.ActiveTicketKey=Key("12");
        return doc;
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","file","noSource"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The tab probe needs a disposable session");
            var workplace=Path.Combine(root,"workplace.json");
            var cache=Path.Combine(root,"TicketCache");
            if(File.Exists(workplace)||Directory.Exists(cache))throw new InvalidDataException("A fresh fixture is required");
            var data=SessionFixture.Data();
            data.Headers=new(){"Titre","ID","Statut","Attribution","Échéance","Lieu"};
            data.Rows=new(){
                new[]{"  Écran noir  ","11","Nouveau","Ana","26/10/2026 10:00","Pôle Nord"},
                new[]{"Réseau","12","En attente","Jo","","Sud"},
                new[]{"Réseau bis","12","Clos","Ana","","Nord"},
                new[]{"Intervention sans clé","?","","","","Ouest"},
                new[]{"","14","Autre","","",""}
            };
            var mappings=new Dictionary<string,string>{{"title","Titre"},{"id","ID"},{"status","Statut"},{"assignee","Attribution"},{"due","Échéance"}};
            var dashboard=f.App.Settings.Dashboard;
            dashboard.ColumnMappings=mappings;
            dashboard.PersonalTechnician="ANA";
            f.App.Settings.PortalUrl=Home+"front/ticket.php";
            data.Provenance.SourceKind=mode=="file"?"file":"browser";
            data.Provenance.RequestedUrl=data.SourceUrl=mode=="file"?"":f.App.Settings.PortalUrl;
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            if(mode!="noSource")f.App.LoadSessionFixture(data,new SnapshotDocument{Data=data,Dashboard=dashboard,Cities=new(),Queries=QueryLibrarySettings.CreateDefault()});
            var example=new TicketDetailResult{Ticket=Ref("11"),Title="ARCHIVE conservée",ReadAt=data.ExtractedAt};
            WorkplaceStore.SaveOffline(cache,example);
            WorkplaceStore.Save(workplace,Document());
            var seed=WorkplaceStore.Load(workplace);
            var a=Key("11");var b=Key("12");var c=Key("13");
            f.App.UseOperatorFixture("tech");
            var revision=f.App.Revision;
            var calls=new List<object>();
            string Persistent(WorkplaceDocument d)
            {
                d.LastSessionStartedAt=null;
                return JsonSerializer.Serialize(d,Json);
            }
            async Task Step(string op,object args,string role="tech")
            {
                var input=JsonSerializer.SerializeToNode(args,Json)!.AsObject();
                var before=WorkplaceStore.Load(workplace);
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                JsonObject? result=null;
                string error="";
                try{result=JsonSerializer.SerializeToNode(await f.Call(op,input),Json)!.AsObject();}
                catch(Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
                {error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                var events=f.Events.Where(e=>e.Name.StartsWith("workplace.",StringComparison.Ordinal)).Select(e=>new{e.Name,e.Data}).ToArray();
                var after=WorkplaceStore.Load(workplace);
                var write=error=="" && op!=ListOp;
                var key=input["ticketKey"]?.GetValue<string>()??"";
                TicketReadingPosition? position=null;
                if(write&&op==Position)
                {
                    position=after.Tickets.Single(t=>t.Key==key).ReadingPosition;
                    before.Tickets.Single(t=>t.Key==key).ReadingPosition=position;
                }
                if(write&&op==Close)
                {
                    before.ActiveTicketKey=after.ActiveTicketKey;
                    before.OpenTicketKeys=after.OpenTicketKeys;
                }
                if(f.App.Revision!=revision||events.Length!=(write?1:0)||Persistent(before)!=Persistent(after))
                    throw new InvalidDataException("Unrelated state changed while handling a ticket tab");
                var retained=WorkplaceStore.LoadOffline(cache,example.Ticket);
                if(retained is null||retained.ReadAt!=example.ReadAt||retained.Title!=example.Title)
                    throw new InvalidDataException("Offline record changed");
                if(op==ListOp && result is not null && new[]{"INTERNE","BROUILLON","ARCHIVE"}.Any(s=>result.ToJsonString().Contains(s,StringComparison.Ordinal)))
                    throw new InvalidDataException("Private text escaped into ticket results");
                calls.Add(new{op,role,input,result,error,events,position,after.ActiveTicketKey,after.OpenTicketKeys});
            }

            await Step(ListOp,new{revision});
            await Step(ListOp,new{});
            await Step(ListOp,new{revision=revision+1});
            await Step(ListOp,new{saved=true,revision=revision+1,page=1,pageSize=2});
            await Step(ListOp,new{saved=true,search="ecran LUMIERE"});
            await Step(ListOp,new{revision,search="ana nord",pageSize=1,page=1});
            foreach(var op in new[]{ListOp,Position,Close})await Step(op,new{revision,ticketKey=a,position=new{}},"user");
            if(mode=="browser")
            {
                await Step(ListOp,new{saved=true});
                await Step(ListOp,new{saved=true,search="BROUILLON"});
                await Step(ListOp,new{saved=true,search="\"panne écran\""});
                await Step(ListOp,new{revision,search="#12"});
                await Step(ListOp,new{revision,search="« Écran noir »"});
                await Step(ListOp,new{revision,search=(string?)null,page=100000,pageSize=100});
                await Step(ListOp,new{revision,page=-1});
                await Step(ListOp,new{revision,page=100001});
                await Step(ListOp,new{saved=true,pageSize=0});
                await Step(ListOp,new{revision,pageSize=101});
                await Step(ListOp,new{saved="true"});
                await Step(ListOp,new{revision,search=new string('x',299)+"😀"});
                await Step(Position,new{ticketKey="absent",position=new{}});
                await Step(Position,new{ticketKey=a});
                await Step(Position,new{ticketKey=a,position=(object?)null});
                await Step(Position,new{ticketKey=b,position=new{SectionKey="  principal ",VIEWMODE=1,other=42}});
                await Step(Position,new{ticketKey=b,position=new{search=(string?)null,author=" Moi "}});
                await Step(Position,new{ticketKey=b,position=new{}});
                await Step(Position,new{ticketKey=Key("14"),position=new{rowIndex=7,scrollOffset=1}});
            }
            await Step(Position,new{ticketKey=a,position=new{sectionKey="  suivi  ",search=" un mot ",wholeTicketSearch="deux",
                intelligenceSearch="cas",viewMode=1,type=" suivi ",author=" Ana ",from="2026-10-22",to="2026-10-01T10:11:12.1234000Z",
                scrollOffset=42.75,rowIndex=100000,pageIndex=20}});
            if(mode=="browser")
            {
                foreach(var position in new object[]{new{scrollOffset=-0.01},new{rowIndex=-2},new{rowIndex=100001},new{pageIndex=-1},
                    new{pageIndex=21},new{viewMode=-1},new{viewMode=2},new{type=new string('x',101)},new{author="a\tb"},
                    new{sectionKey=new string('x',1001)},new{search=new string('x',499)+"😀"},new{wholeTicketSearch=new string('x',501)},
                    new{intelligenceSearch=new string('x',301)}})
                    await Step(Position,new{ticketKey=a,position});
                await Step(Close,new{});
                await Step(Close,new{ticketKey="absent"});
                await Step(Close,new{ticketKey=new string('x',65)});
            }
            await Step(Close,new{ticketKey=b});
            if(mode=="browser")
            {
                await Step(Close,new{ticketKey=b});
                await Step(Close,new{ticketKey=Key("14")});
                await Step(Close,new{ticketKey=a});
                await Step(Close,new{ticketKey=c});
                await Step(ListOp,new{saved=true,search="lumiere"});
            }
            cases.Add(new{mode,home=Home,revision,data.Headers,data.Rows,data.ExtractedAt,data.Complete,mappings,
                dashboard.PersonalTechnician,autoRead=f.App.Settings.TicketDetails.AutoLoadOnSelection,seed,calls});
        }
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{cases},Json);
    }
}
