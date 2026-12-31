using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Day
{
    const string Get="workplace.day.get", Handover="workplace.day.handover";
    const string Home="https://day.invalid/glpi/";
    static JsonSerializerOptions Json=>PilotApplication.Json;

    static TicketReference Ref(string id)=>new(id,Home+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));
    static string Author(string name)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DashboardService.Normalize(name))));
    static WorkplaceDocument Document()
    {
        var doc=new WorkplaceDocument{DayScope=2,DesktopReminders=false};
        doc.ChecklistTemplates=new(){["Essai"]=new(){"Relire","Contrôler"}};
        PersonalTicket Add(string id,string title)=>WorkplaceStore.Remember(doc,Ref(id),title,open:false);
        var past=new DateTimeOffset(2000,1,1,9,0,0,TimeSpan.Zero);
        var later=new DateTimeOffset(2099,1,1,9,0,0,TimeSpan.Zero);
        var read=new DateTimeOffset(2026,10,22,9,0,0,TimeSpan.Zero);
        var at=new DateTime(2026,10,22,7,30,0);
        var first=Add("11","Dossier conservé");
        first.Pinned=true; first.Notes="INTERNE relance privée"; first.ReminderAt=past; first.QueueOrder=1;
        first.LatestAction=new(at,"team","","requester"); first.LastReadAt=read;
        first.WaitingFor="supplier"; first.WaitingCorrectedAt=at.AddDays(-1);
        first.Checklist.Add(new(){Text="INTERNE",Done=false});
        var second=Add("12","Deuxième ticket");
        second.SnoozedUntil=later; second.ReminderAt=past; second.QueueOrder=0;
        second.LastReadAt=read; second.LatestAction=new(at,"",Author("Diane"),"unknown");
        var third=Add("13","Autre site");
        third.ReminderAt=past; third.ReminderAcknowledgedAt=past;
        third.LastReadAt=read; third.LatestAction=new(at,"requester","","unknown");
        var fourth=Add("14","Compte");
        fourth.LastReadAt=read; fourth.LatestAction=new(at,"",Author("Jo"),"supplier");
        fourth.ReminderAt=later;
        var fifth=Add("15","Autre équipe");
        fifth.LastReadAt=read; fifth.LatestAction=new(at,"supplier","","unknown");
        fifth.Checklist.Add(new(){Text="INTERNE",Done=true});
        Add("19","Doublon conservé").Pinned=true;
        Add("99","Absent conservé").Pinned=true;
        return doc;
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","file","noIdentity","noSource"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The day probe requires a disposable session");
            var workplace=Path.Combine(root,"workplace.json");
            if(File.Exists(workplace)) throw new InvalidDataException("A fresh fixture is required");
            var seed=Document();
            WorkplaceStore.Save(workplace,seed);
            var data=SessionFixture.Data();
            data.Headers=new(){"ID","Titre","Statut","Attribution","Demandeur","Modification","Échéance","Priorité","Lieu"};
            data.Rows=new(){
                new[]{"11","Titre modifié","En attente","Ana","Diane","22/10/2026 08:00","01/01/2000 12:00","Haute","Pôle Nord"},
                new[]{"12","Réparer","Nouveau","Ana;Jo","Diane","","","Très haute","Centre"},
                new[]{"13","Autre","En cours (Attribué)","Jo","","22/10/2026 09:01","01/01/2000 15:00","3","Ouest"},
                new[]{"14","Compte","En attente","Jo","Diane","","","2","Ouest"},
                new[]{"15","Équipe","Nouveau","Bob","","","","1","Est"},
                new[]{"16","  Nouveau\tposte  ","Nouveau","Ana","","","01/01/2099 12:00","Majeure","Sud"},
                new[]{"17","État indéterminé","?","Ana","","","","?","Est"},
                new[]{"18","Clos","Clos","Ana","","","01/01/2000 13:15","4","Est"},
                new[]{"19","Doublon","Nouveau","Ana","","","","3","Nord"},
                new[]{"19","Doublon 2","Nouveau","Jo","","","","4","Nord"},
                new[]{"20","Hors sélection","Nouveau","Jo","","","","4","Nord"}
            };
            var roles=new[]{"id","title","status","assignee","requester","updated","due","priority","location"};
            var mappings=roles.Select((key,index)=>(key,index)).ToDictionary(x=>x.key,x=>data.Headers[x.index]);
            var dashboard=f.App.Settings.Dashboard;
            dashboard.ColumnMappings=mappings;
            dashboard.PersonalTechnician=mode=="noIdentity" ? "" : "ANA";
            f.App.Settings.PortalUrl=Home+"front/ticket.php";
            data.Provenance.SourceKind=mode=="file"?"file":"browser";
            data.Provenance.RequestedUrl=data.SourceUrl=mode=="file"?"":f.App.Settings.PortalUrl;
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            if(mode!="noSource")
            {
                var archive=new SnapshotDocument{Data=data,Dashboard=dashboard,Cities=new(),Queries=QueryLibrarySettings.CreateDefault()};
                f.App.LoadSessionFixture(data,archive);
                if(!f.App.IsHistorical) throw new InvalidDataException("A fixed archive clock is required");
            }
            f.App.UseOperatorFixture("tech");
            var revision=f.App.Revision;
            var calls=new List<object>();
            string State()=>JsonSerializer.Serialize(WorkplaceStore.Load(workplace).Tickets.Select(t=>new{
                t.Key,t.WaitingFor,corrected=t.WaitingCorrectedAt.HasValue
            }),Json);
            async Task Step(string op,object args,string role="tech",bool stale=false)
            {
                var input=JsonSerializer.SerializeToNode(args,Json)!.AsObject();
                if(op==Handover||stale) input["revision"]=revision+(stale?1:0);
                if(op==Get&&input["date"] is null) input["date"]="2026-10-22";
                var before=State();
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                JsonObject? result=null;
                string error="";
                try{result=JsonSerializer.SerializeToNode(await f.Call(op,input),Json)!.AsObject();}
                catch(Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
                {
                    error=e.Message;
                }
                finally{f.App.UseOperatorFixture("tech");}
                if(result?["now"] is JsonNode now)
                {
                    var span=result["end"]!.GetValue<DateTimeOffset>()-now.GetValue<DateTimeOffset>();
                    var requested=input["hours"]?.GetValue<int>()??12;
                    if(span!=TimeSpan.FromHours(requested)) throw new InvalidDataException("Incorrect handover horizon");
                    result.Remove("now");result.Remove("end");result["hours"]=requested;
                }
                var after=State();
                var changed=after!=before;
                var events=f.Events.Count(e=>e.Name=="workplace.changed");
                if(revision!=f.App.Revision || (changed||events>0)&&(op!=Handover||!input.ContainsKey("waitingFor")||error!=""))
                    throw new InvalidDataException("A read or refusal had a side effect");
                if(result?.ToJsonString().Contains("INTERNE",StringComparison.Ordinal)??false)
                    throw new InvalidDataException("A private note or checklist escaped");
                calls.Add(new{op,input,role,result,error,changed,events,state=changed?JsonNode.Parse(after):null});
            }
            await Step(Get,new{});
            await Step(Get,new{scope=0});
            await Step(Get,new{scope=6});
            await Step(Handover,new{});
            if(mode=="browser")
            {
                foreach(var scope in new[]{1,2,3,4,5}) await Step(Get,new{scope});
                await Step(Get,new{scope=0,search="privee"});
                await Step(Get,new{scope=1,search="pole"});
                await Step(Get,new{scope=0,page=1,pageSize=2});
                await Step(Get,new{scope=7});
                await Step(Get,new{pageSize=0});
                await Step(Get,new{date="22/10/2026"});
                await Step(Get,new{search=new string('x',301)});
                await Step(Get,new{},stale:true);
                await Step(Handover,new{hours=72});
                await Step(Handover,new{hours=0});
                await Step(Handover,new{waitingFor="other",ticketKey=Key("11")});
                await Step(Handover,new{waitingFor="supplier",ticketKey=Key("20")});
                await Step(Handover,new{waitingFor="supplier",ticketKey=Key("18")});
                await Step(Handover,new{waitingFor="team",ticketKey=Key("11")});
                await Step(Handover,new{waitingFor="requester",ticketKey=Key("16")});
                await Step(Handover,new{hours=1});
                await Step(Get,new{scope=6});
                await Step(Handover,new{waitingFor="",ticketKey=Key("11")});
                await Step(Handover,new{});
                await Step(Handover,new{},stale:true);
                await Step(Handover,new{waitingFor="team",ticketKey=Key("11")},"user");
                await Step(Get,new{},"user");
            }
            var doc=new{seed.DayScope,seed.DaySearch,seed.ChecklistTemplates,seed.DesktopReminders,seed.OpenTicketKeys,
                tickets=seed.Tickets.Select(t=>new{t.Key,t.Id,t.Url,t.Title,t.Notes,t.Pinned,t.Offline,t.QueueOrder,
                    t.Checklist,t.ReminderAt,t.ReminderAcknowledgedAt,t.SnoozedUntil,t.WaitingFor,t.WaitingCorrectedAt,t.LastReadAt,t.LatestAction}).ToArray()};
            cases.Add(new{mode,home=Home,data.Headers,data.Rows,data.ExtractedAt,data.Complete,mappings,revision,
                dashboard.PersonalTechnician,doc,calls});
        }
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{cases},Json);
    }
}
