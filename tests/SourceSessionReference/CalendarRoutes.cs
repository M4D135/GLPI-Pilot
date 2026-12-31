// Real tickets and suggestions on a disposable 6.4 agenda. No notification or remote access.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CalendarRoutes
{
    const string Home="https://calendar.invalid/glpi/", Paris="Europe/Paris";
    const string Hall="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Annex="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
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
        var file=Path.Combine(root,"scheduled-tours.json");
        if(File.Exists(file)||DateTime.UtcNow.Year is <2023 or >2038)
            throw new InvalidOperationException("Expected a fresh route journal and the past/future reference windows");
        var sites=new List<SiteDefinition>{
            new(){Id=Hall,Name="Atelier"},new(){Id=Annex,Name="Annexe"}};
        var d=SessionFixture.Data();
        d.Provenance.SourceKind="browser";
        d.Provenance.RunId="55555555555555555555555555555555";
        d.Provenance.ScopeFingerprint="scope-fictif";
        d.Provenance.RequestedUrl=d.SourceUrl=f.App.Settings.PortalUrl=Home+"front/ticket.php";
        d.Headers=new(){"ID","Titre","Statut","Attribution"};
        d.Rows=Enumerable.Range(41,9).Select(id=>new[]{id.ToString(CultureInfo.InvariantCulture),"Ticket "+id,
            id==49?"Clos":"Nouveau",id%2==0?"ADA":"BEN"}).ToList();
        d.ExpectedTotal=d.Rows.Count;
        var mapping=SessionFixture.MappingA();
        mapping.ColumnMappings["assignee"]="Attribution";
        f.App.Settings.Cities.Sites=sites;f.App.Settings.Cities.Cities=[];
        f.App.Settings.Dashboard=mapping;
        f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
        typeof(PilotApplication).GetMethod("SaveSettings",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(f.App,null);
        f.App.LoadSessionFixture(d);
        var calls=new List<object>();
        var journal=new ScheduledTourStore();
        var stages=new List<ScheduledTour[]>();
        DateTimeOffset clock=new(2030,1,1,12,0,0,TimeSpan.Zero);
        void Route(char id,string day,string start,string owner,string[] tickets,string state="ready",string site=Hall,
            string stopDay="",string person="",string source=Home,int travel=0,int duration=60)
        {
            var stop=new ScheduledTourStop{Id=new string(id,32),SiteId=site,TicketIds=tickets.ToList(),Date=stopDay,
                TechnicianKey=person,DurationMinutes=duration,TravelMinutes=travel};
            var tour=new ScheduledTour{Id=new string(id,32),Name="Circuit "+id,Date=day,TimeZoneId=Paris,State=state,
                SourceKey=source.TrimEnd('/'),StartTime=start,EndTime="23:59",TechnicianKey=owner,Stops=[stop],
                SourceExtractedAt=clock,UpdatedUtc=clock,
                Tickets=tickets.Select(t=>new ScheduledTourTicket{TicketId=t,PlaceKey=stop.PlaceKey,BaselineStatus=1,BaselineFingerprint=new string('a',64)}).ToList()};
            journal.Tours.Add(tour);
        }
        byte[] expected=[];
        void Stage()
        {
            journal.Save(file);
            var frozen=ScheduledTourStore.Load(file);
            expected=File.ReadAllBytes(file);
            stages.Add(frozen.Tours.Select(t=>t.Copy()).ToArray());
        }
        async Task<JsonObject?> Step(string op,object input,string role="tech")
        {
            var sent=JsonSerializer.SerializeToNode(input,Json)!.AsObject();
            var revision=f.App.Revision;
            var count=await store.CalendarPendingCountAsync(default);
            JsonObject? answer=null;string error="";
            f.App.UseOperatorFixture(role);f.Events.Clear();
            try{answer=JsonNode.Parse((await f.Call("calendar."+op,sent)).GetRawText())!.AsObject();}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            var pending=await new TeamWorkspaceStore(db).CalendarPendingCountAsync(default);
            if(pending!=count||revision!=f.App.Revision||!expected.SequenceEqual(File.ReadAllBytes(file))||
                f.Events.Any(e=>e.Name is "calendar.changed" or "workplace.changed" or "calendar.reminders.due"))
                throw new InvalidDataException("A read changed the calendar or the tour journal");
            if(answer?.ToJsonString().Contains("foreign.invalid",StringComparison.Ordinal)==true)
                throw new InvalidDataException("Foreign source exposed");
            calls.Add(new{op,input=sent,role,stage=stages.Count-1,answer,error,pending,revision,next=f.App.Revision});
            return answer;
        }
        async Task<JsonObject?> Tickets(string from,string to,object? extra=null,string role="tech")
        {
            var args=JsonSerializer.SerializeToNode(new{from,to,timeZoneId=Paris,unplanned=true},Json)!.AsObject();
            if(extra!=null)foreach(var pair in JsonSerializer.SerializeToNode(extra,Json)!.AsObject())args[pair.Key]=pair.Value?.DeepClone();
            return await Step("tickets",args,role);
        }
        async Task<JsonObject?> Suggest(string day,string until,string start,string finish,string who,string site=Hall,bool exclusive=false,string role="tech")
        {
            var item=new CalendarIntervention{Id=new string('f',32),Title="Intervention",ParticipantKeys=[who],
                SiteId=site,TimeZoneId=Paris,StartLocal=day+"T"+start,EndLocal=day+"T"+finish};
            return await Step("suggest",new{from=day,to=until,timeZoneId=Paris,intervention=item,limit=2,
                exclusiveRoom=exclusive,compatibleRooms=new[]{Annex}},role);
        }
        const string Past="2021-01-05",NextPast="2021-01-06",Future="2040-01-03",NextFuture="2040-01-04";
        Stage();
        var first=await Step("tickets",new{});
        if(first?["total"]?.GetValue<int>()!=9)throw new InvalidDataException("Expected nine tickets");
        await Tickets(Past,NextPast);
        var free=await Suggest(Past,NextPast,"10:00","10:30","BEN");
        Route('1',Past,"09:45","BEN",["41","42"],travel:15);
        Route('2',"2021-01-04","23:45","ADA",["47"],site:Annex,duration:45);
        Route('3',Past,"12:00","ADA",["43"],"draft",stopDay:Future,person:"CAM");
        Route('4',Future,"10:00","BEN",["44"]);
        Route('5',Future,"13:00","ADA",["45"],"done");
        Route('6',"2045-01-03","10:00","AUTRE",["46"],source:"https://foreign.invalid/glpi/");
        Route('7',"2045-01-04","10:00","BEN",["48"]);
        Stage();
        var prior=await Tickets(Past,NextPast);
        var later=await Tickets(Future,NextFuture);
        if(prior?["total"]?.GetValue<int>()!=2||later?["total"]?.GetValue<int>()!=5)
            throw new InvalidDataException("Expected the past overnight stop and the two future reservations");
        await Tickets("2021-01-06","2021-01-07");
        await Tickets("2021-01-04",Past);
        await Tickets(Past,NextPast,new{indices=new[]{0,3,4,5,7},offset=1,limit=1});
        await Tickets(Past,NextPast,new{ticketSearch=new{revision=f.App.Revision,indices=new[]{1,3,4,6,7}}});
        await Tickets(Past,NextPast,new{technicians=new[]{"ADA"}});
        await Tickets(Past,NextPast,new{ticketKey=first!["rows"]![0]!["key"]!.ToString()});
        await Tickets(Past,NextPast,new{scope="mine"});
        await Tickets(Past,NextPast,new{scope="bad"});
        await Tickets(Past,NextPast,new{revision=f.App.Revision-1});
        await Tickets(Past,NextPast,role:"admin");
        await Tickets(Past,NextPast,role:"user");
        await Suggest(Past,NextPast,"10:00","10:30","BEN",role:"user");
        var occupied=await Suggest(Past,NextPast,"10:00","10:30","BEN");
        if(free is null||occupied is null||JsonNode.DeepEquals(free,occupied))
            throw new InvalidDataException("The saved tour must affect suggestions");
        await Suggest(Past,NextPast,"09:30","10:00","BEN");
        await Suggest(Past,NextPast,"11:00","11:30","BEN");
        await Suggest(Past,NextPast,"10:00","10:30","ADA",exclusive:true);
        await Suggest(Past,NextPast,"00:00","00:15","ADA",site:Annex);
        await Suggest(Past,NextPast,"10:00","10:30","ADA",site:Annex);
        await Suggest(Future,NextFuture,"12:00","12:30","CAM");
        await Suggest(Future,NextFuture,"10:00","10:30","BEN",role:"admin");
        await Suggest(Future,NextFuture,"13:00","13:30","ADA");
        await Suggest(Future,NextFuture,"10:00","10:30","ADA",exclusive:true);
        journal.Tours[0].State="done";
        journal.Tours[2].State="done";
        Stage();
        await Tickets(Past,NextPast);
        await Tickets(Future,NextFuture);
        await Suggest(Past,NextPast,"10:00","10:30","BEN");
        await Suggest(Future,NextFuture,"12:00","12:30","CAM");
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{source="browser",home=Home,fingerprint=d.Provenance.ScopeFingerprint,
            headers=d.Headers,rows=d.Rows,columns=mapping.ColumnMappings,date=clock,zone=TimeZoneInfo.Local.Id,
            sites,stages,calls},Json);
    }
}
