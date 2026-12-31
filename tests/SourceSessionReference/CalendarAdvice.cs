// Real 6.4 handlers in an isolated workspace. Notifications are never requested.
// The two moving dates are shifted to fixed local and UTC labels after evaluation.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CalendarAdvice
{
    const string Home="https://calendar.invalid/glpi/", Paris="Europe/Paris";
    const string Hall="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Annex="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Closed="cccccccccccccccccccccccccccccccc";
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var prefs=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.App)!;
        var db=Path.GetFullPath(prefs.DatabasePath);
        var local=Path.Combine(root,"technician-preferences.json");
        if(File.Exists(local)||!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected an isolated calendar");
        prefs.AutoSync=false;
        prefs.SyncMode="folder";
        prefs.SharedFolder=Path.Combine(root,"synthetic");
        var store=new TeamWorkspaceStore(db);
        await TeamWorkspaceSyncService.SynchronizeAsync(store,new InMemoryTeamWorkspaceReplica());
        var sites=new List<SiteDefinition>{
            new(){Id=Hall,Name="Atelier",Openings=[new(){Day=DayOfWeek.Tuesday,From="10:00",Until="12:00"}]},
            new(){Id=Annex,Name="Annexe",Openings=[new(){Day=DayOfWeek.Tuesday,From="09:00",Until="17:00"}]},
            new(){Id=Closed,Name="Archives",ClosedDates=["2040-01-03"]}};
        var d=SessionFixture.Data();
        d.Provenance.SourceKind="browser";
        d.Provenance.RunId="55555555555555555555555555555555";
        d.Provenance.ScopeFingerprint="scope-fictif";
        d.Provenance.RequestedUrl=d.SourceUrl=f.App.Settings.PortalUrl=Home+"front/ticket.php";
        d.Headers=new(){"ID","Titre","Statut","Attribution","Note"};
        d.Rows=new(){
            new[]{"41","Voyage","Nouveau","BEN","PRIVE-ESSAI"},
            new[]{"42","Réseau école","Nouveau","BEN",""},
            new[]{"43","Courriel","Nouveau","ADA",""},
            new[]{"44","Bureau","Résolu","",""},
            new[]{"45","Accueil","Nouveau","",""}};
        var mapping=SessionFixture.MappingA();
        mapping.ColumnMappings["assignee"]="Attribution";
        f.App.Settings.Cities.Sites=sites;f.App.Settings.Cities.Cities=[];
        f.App.Settings.Dashboard=mapping;
        f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
        // Establish the site before loading the result. If the first identity
        // change also changes the portal, 6.4 discards the previous site's rows.
        typeof(PilotApplication).GetMethod("SaveSettings",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(f.App,null);
        f.App.LoadSessionFixture(d);
        var seeds=new List<object>();var directory=new TechnicianPreferences();
        void Seed(string key,object input)
        {
            var p=JsonSerializer.Deserialize<TechnicianPreference>(JsonSerializer.Serialize(input,Json),Json)!;
            p.Notes=p.AvailabilityNote="PRIVE-ESSAI";
            directory=directory.With(key,p);
            seeds.Add(new{key,preference=input});
        }
        Seed("ADA",new{dailyCapacityMinutes=30,skills=new[]{"Support"}});
        Seed("BEN",new{skills=new[]{"Réseau"},workPeriods=new[]{new{day=2,startMinute=540,endMinute=1020,capacityMinutes=480}}});
        Seed("CAM",new{unavailableFrom="2040-01-03",unavailableUntil="2040-01-04"});
        directory.Save(local);
        var before=File.ReadAllText(local);
        var moving=DateTime.UtcNow.Date.AddDays(2).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        // Keep a valid deterministic interval with the same relative reminder position.
        JsonNode? Fixed(JsonNode? node)
        {
            if(node is null)return null;
            return JsonNode.Parse(node.ToJsonString(Json).Replace(moving+"T","2040-02-02T",StringComparison.Ordinal));
        }
        var documents=new List<JsonNode>();
        var calls=new List<object>();
        async Task<JsonObject?> Step(string op,object input,string role="tech")
        {
            var sent=JsonSerializer.SerializeToNode(input,Json)!.AsObject();
            if(op=="reminders.check"&&sent["notify"]?.ToJsonString()=="true")throw new InvalidOperationException("Desktop notification forbidden");
            var revision=f.App.Revision;
            var count=await store.CalendarPendingCountAsync(default);
            JsonObject? answer=null;string error="";
            f.App.UseOperatorFixture(role);f.Events.Clear();
            try{answer=JsonNode.Parse((await f.Call("calendar."+op,sent)).GetRawText())!.AsObject();}
            // Only the invalid array test is expected to fail deserialization.
            // Record the exception class and location, never its localized text.
            catch(JsonException e)when(op=="suggest"&&sent["compatibleRooms"]?.ToJsonString()=="false"&&e.Path=="$")
            {error="JsonException:$";}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            var events=f.Events.Where(e=>e.Name is "calendar.changed" or "workplace.changed" or "calendar.reminders.due").Select(e=>new{e.Name,e.Data}).ToArray();
            var pending=await new TeamWorkspaceStore(db).CalendarPendingCountAsync(default);
            if((error!=""||op is "suggest" or "reminders.check" or "tickets")&&(pending!=count||revision!=f.App.Revision))
                throw new InvalidDataException("A read or failed command changed the calendar");
            if(answer?.ToJsonString().Contains("PRIVE-ESSAI",StringComparison.Ordinal)==true)throw new InvalidDataException("Private data exposed");
            calls.Add(new{op,input=sent,role,answer=Fixed(answer),error,events,pending,revision,next=f.App.Revision,personal=f.App.Settings.Dashboard.PersonalTechnician});
            return answer;
        }
        var first=await Step("tickets",new{});
        if(first?["rows"]?.AsArray().Count!=5)throw new InvalidDataException("Expected five active-source rows");
        CalendarTicketReference Ticket(int index)
        {
            var x=first!["rows"]![index]!;
            return new(){Key=x["key"]!.ToString(),Id=x["id"]!.ToString(),Installation=x["installation"]!.ToString(),
                Url=x["url"]!.ToString(),Title=x["title"]!.ToString()};
        }
        async Task Add(char id,string key,string from,string until,int? row,string state="planned",string site="",int? minutes=null)
        {
            var entry=new CalendarIntervention{Id=new string(id,32),Title="Intervention "+id,ParticipantKeys=[key],
                TimeZoneId=minutes.HasValue?"UTC":Paris,StartLocal=from,EndLocal=until,State=state,SiteId=site,ReminderMinutes=minutes};
            if(row.HasValue)entry.Tickets.Add(Ticket(row.Value));
            var saved=await store.SaveAsync(CalendarWorkspaceDocuments.ForIntervention(entry,"Technicien"),null);
            documents.Add(Fixed(JsonSerializer.SerializeToNode(CalendarWorkspaceDocuments.ReadIntervention(saved),Json))!);
        }
        await Add('1',"BEN",moving+"T10:00",moving+"T11:00",0,minutes:43200);
        await Add('2',"ADA",moving+"T11:00",moving+"T12:00",1,"done",minutes:43200);
        await Add('3',"ADA",moving+"T12:00",moving+"T13:00",1,"cancelled",minutes:43200);
        await Add('4',"ADA",moving+"T13:00",moving+"T14:00",null,minutes:43200);
        await Add('5',"BEN",moving+"T14:00",moving+"T15:00",null,minutes:10);
        await Add('6',"ADA","2040-01-03T10:00","2040-01-03T10:15",2,site:Hall);
        await Add('7',"AUTRE","2040-01-03T10:00","2040-01-03T10:15",null,site:Annex);
        foreach(var name in new[]{"tickets","suggest","reminders.check","identity","resource.save"})
            await Step(name,new{},role:"user");
        await Step("tickets",new{unplanned=true,from="2040-01-03",to="2040-01-04",timeZoneId=Paris});
        await Step("tickets",new{unplanned=true,from="2040-01-05",to="2040-01-06",timeZoneId=Paris});
        await Step("tickets",new{unplanned=true,from="2040-01-03",to="2040-01-04",scope="bad"});
        await Step("tickets",new{unplanned=true,from="2040-01-03",to="2040-01-04",ticketSearch=new{revision=f.App.Revision,indices=new[]{0,1,2}}});
        await Step("tickets",new{unplanned=true,from="2040-01-03",to="2040-01-04",scope="mine"});
        await Step("tickets",new{revision=f.App.Revision-1});
        await Step("reminders.check",new{notify=false});
        var due=await Step("reminders.check",new{scope="all",notify=false});
        if(due?["count"]?.GetValue<int>()!=2)throw new InvalidDataException("Expected two due test reminders");
        await Step("reminders.check",new{scope="all",notify=false},role:"admin");
        await Step("reminders.check",new{scope=" all ",notify=false});
        await Step("reminders.check",new{scope=false});
        await Step("reminders.check",new{notify=0});
        await Step("reminders.check",new{notify=(string?)null});
        var visit=new CalendarIntervention{Id=new string('8',32),Title="Créneau",SiteId=Hall,StartLocal="2040-01-03T10:00",
            EndLocal="2040-01-03T11:00",ParticipantKeys=["BEN"],RequiredSkills=["réseau"],TimeZoneId=Paris};
        async Task Suggest(string who,string site,string[] requirements,bool exclusive=true,bool remote=false,object? overrides=null)
        {
            visit.ParticipantKeys=[who];visit.SiteId=site;visit.RequiredSkills=requirements.ToList();visit.Remote=remote;
            var args=JsonSerializer.SerializeToNode(new{intervention=visit,from="2040-01-03",to="2040-01-04",timeZoneId=Paris,limit=3,
                exclusiveRoom=exclusive,compatibleRooms=new[]{Hall,Closed,Annex,Annex,"absent"}},Json)!.AsObject();
            if(overrides!=null)foreach(var pair in JsonSerializer.SerializeToNode(overrides,Json)!.AsObject())args[pair.Key]=pair.Value?.DeepClone();
            await Step("suggest",args);
        }
        await Suggest("BEN",Hall,["réseau"]);
        await Suggest("BEN",Hall,["Support"]);
        await Suggest("BEN",Closed,[],false);
        await Suggest("BEN","missing",[],false,true);
        await Suggest("ADA",Hall,[],false);
        await Suggest("CAM",Hall,[],false);
        await Suggest("BEN",Hall,[],overrides:new{compatibleRooms=false});
        await Suggest("BEN",Hall,[],overrides:new{originalStartLocal=new string('x',17)});
        await Suggest("BEN",Hall,[],overrides:new{scope="occurrence"});
        var resource=new{key="BEN",label="Renfort",timeZoneId=Paris,active=false};
        await Step("resource.save",new{resource,expectedRevision=0});
        await Step("identity",new{key="BEN"});
        await Step("identity",new{key="BEN"});
        var mine=await Step("tickets",new{scope="mine"});
        var available=await Step("tickets",new{scope="mine",unplanned=true,from="2040-01-03",to="2040-01-04"});
        if(mine?["total"]?.GetValue<int>()!=2||available?["total"]?.GetValue<int>()!=1)throw new InvalidDataException("Expected a live same-site personal catalogue");
        await Step("reminders.check",new{scope="mine",notify=false});
        await Suggest("BEN",Hall,[]);
        await Step("resource.save",new{resource,expectedRevision=1,chooseAsMe=true});
        await Step("resource.save",new{resource=new{key="ADA",label="Aide",timeZoneId=Paris,active=false},expectedRevision=0,chooseAsMe=true},role:"admin");
        await Step("reminders.check",new{scope="mine"});
        await Step("identity",new{key="absent"});
        if(before!=File.ReadAllText(local))throw new InvalidDataException("Private preferences changed");
        await using var stream=new FileStream(path,FileMode.CreateNew);
        await JsonSerializer.SerializeAsync(stream,new{source="browser",home=Home,fingerprint=d.Provenance.ScopeFingerprint,
            headers=d.Headers,rows=d.Rows.Select(row=>row.Select(cell=>cell=="PRIVE-ESSAI"?"":cell)),columns=mapping.ColumnMappings,
            date="2040-01-31T12:00:00Z",zone=TimeZoneInfo.Local.Id,seeds,sites,documents,calls},Json);
    }
}
