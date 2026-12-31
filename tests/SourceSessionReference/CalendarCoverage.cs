// Real 6.4 calendar checks. No external server, data source, notification or clock input.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CalendarCoverage
{
    const string Id="11111111111111111111111111111111",Site="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    const string Zone="Europe/Paris";
    static JsonSerializerOptions Json=>PilotApplication.Json;

    static void Stable(JsonNode? n)
    {
        if(n is JsonArray list)foreach(var x in list)Stable(x);
        if(n is not JsonObject row)return;
        foreach(var key in new[]{"updatedAt","atUtc"})
            if(row[key] is JsonValue clock){
                if(!DateTimeOffset.TryParse(clock.ToString(),out _))throw new InvalidDataException("Invalid generated clock");
                row[key]="<time>";
            }
        foreach(var pair in row)Stable(pair.Value);
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var settings=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.App)!;
        var db=Path.GetFullPath(settings.DatabasePath);
        var local=Path.Combine(root,"technician-preferences.json");
        if(File.Exists(local)||!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected an isolated calendar");
        settings.AutoSync=false;settings.SharedFolder=Path.Combine(root,"synthetic");settings.SyncMode="folder";
        var store=new TeamWorkspaceStore(db);
        await TeamWorkspaceSyncService.SynchronizeAsync(store,new InMemoryTeamWorkspaceReplica());
        var sites=new List<SiteDefinition>{new(){Id=Site,Name="Atelier école",
            Openings=[new(){Day=DayOfWeek.Tuesday,From="10:00",Until="12:00"},new(){Day=DayOfWeek.Tuesday,From="14:00",Until="16:00"}],
            ClosedDates=["2040-01-10"]}};
        f.App.Settings.Cities.Sites=sites;f.App.Settings.Cities.Cities=[];
        var seeds=new List<object>();var prefs=new TechnicianPreferences();
        void Seed(string key,object input)
        {
            var preference=JsonSerializer.Deserialize<TechnicianPreference>(JsonSerializer.Serialize(input,Json),Json)!;
            prefs=prefs.With(key,preference);
            seeds.Add(new{key,preference=input});
        }
        Seed("ADA",new{skills=new[]{"Réseau"},dailyCapacityMinutes=60,unavailableFrom="2040-01-03",unavailableUntil="2040-01-04"});
        Seed("BEN",new{skills=new[]{"Support"},workPeriods=new[]{new{day=2,startMinute=540,endMinute=720,capacityMinutes=90},
            new{day=0,startMinute=600,endMinute=780,capacityMinutes=120}},
            capacityDays=new[]{new{date="2040-01-10",morningMinutes=0,afternoonMinutes=0}}});
        Seed("CAM",new{dailyCapacityMinutes=0});
        prefs=prefs.With("ADA",SetPrivate(prefs.Get("ADA")));prefs.Save(local);
        var before=File.ReadAllText(local);
        var calls=new List<object>();var aliases=new Dictionary<string,string>();
        async Task<JsonObject?> Step(string op,object input,string? remember=null,string role="tech")
        {
            var original=JsonSerializer.SerializeToNode(input,Json)!.AsObject();
            var sent=original.DeepClone().AsObject();
            if(sent["token"] is JsonNode alias&&aliases.TryGetValue(alias.ToString(),out var value))sent["token"]=value;
            var revision=f.App.Revision;
            var previous=await store.CalendarPendingCountAsync(default);
            JsonObject? answer=null;string error="";
            f.App.UseOperatorFixture(role);f.Events.Clear();
            try{answer=JsonNode.Parse((await f.Call("calendar."+op,sent)).GetRawText())!.AsObject();}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            if(remember!=null){
                var field=answer?["undoToken"]!=null?"undoToken":"token";
                var raw=answer?[field]?.ToString();
                if(!Guid.TryParseExact(raw,"N",out var guid)||guid==Guid.Empty||aliases.ContainsValue(raw!))
                    throw new InvalidDataException("Missing action at "+calls.Count+" "+op+" "+error);
                aliases.Add(remember,raw!);answer![field]=remember;
            }else if(answer?["token"] is JsonValue token){
                answer["token"]=aliases.Single(p=>p.Value==token.ToString()).Key;
            }
            Stable(answer);
            var events=f.Events.Where(e=>e.Name is "calendar.changed" or "workplace.changed").Select(e=>new{e.Name,e.Data}).ToArray();
            var pending=await new TeamWorkspaceStore(db).CalendarPendingCountAsync(default);
            if(error!=""&&(pending!=previous||revision!=f.App.Revision))throw new InvalidDataException("Failed command changed the calendar");
            calls.Add(new{op,input=original,role,remember,answer,error,events,pending,revision,next=f.App.Revision,personal=f.App.Settings.Dashboard.PersonalTechnician});
            return answer;
        }
        var window=new{from="2040-01-02",to="2040-01-15",timeZoneId=Zone};
        CalendarIntervention Visit(string start,string end,string person="ADA")=>new(){Id=Id,Title="Vérification fictive",
            StartLocal=start,EndLocal=end,TimeZoneId=Zone,SiteId=Site,ParticipantKeys=[person],RequiredSkills=["réseau"]};
        var a=Visit("2040-01-03T10:00","2040-01-03T11:00");a.TravelBeforeMinutes=5;
        var b=Visit("2040-01-03T10:00","2040-01-03T12:00","BEN");
        foreach(var op in new[]{"get","summary","identity","preview","save","shift","resource.save"})
            await Step(op,new{},role:"user");
        await Step("get",window);
        await Step("preview",new{intervention=b});
        await Step("preview",new{intervention=Visit("2040-01-10T10:00","2040-01-10T11:00","BEN")});
        await Step("preview",new{intervention=Visit("2040-01-08T10:00","2040-01-08T11:00","BEN")});
        await Step("preview",new{intervention=Visit("2040-01-03T11:45","2040-01-03T14:15","CAM")});
        await Step("preview",new{intervention=Visit("2040-01-03T23:45","2040-01-04T00:15")});
        var remote=Visit("2040-01-03T14:00","2040-01-03T14:20","BEN");
        remote.SiteId="absent";await Step("preview",new{intervention=remote});
        remote.Remote=true;await Step("preview",new{intervention=remote});
        remote.Remote=false;remote.State="cancelled";await Step("preview",new{intervention=remote});
        var ok=Visit("2040-01-03T10:00","2040-01-03T11:00","BEN");ok.RequiredSkills=["Support"];
        await Step("preview",new{intervention=ok});
        var preview=await Step("preview",new{intervention=a,expectedRevision=0});
        string fingerprint=preview?["conflictFingerprint"]?.ToString()??throw new InvalidDataException("Missing availability fingerprint");
        await Step("save",new{intervention=a,expectedRevision=0});
        await Step("save",new{intervention=a,expectedRevision=0,allowConflicts=true,conflictFingerprint=new string('A',64)});
        await Step("save",new{intervention=a,expectedRevision=0,allowConflicts=true,conflictFingerprint=fingerprint},"created");
        await Step("get",window);await Step("summary",window);
        var shift=await Step("shift",new{minutes=-30,items=new[]{new{id=Id,expectedRevision=1}}},"move");
        await Step("shift",new{token="move",allowConflicts=true,conflictFingerprint=fingerprint});
        await Step("shift",new{token="move",allowConflicts=true,conflictFingerprint=shift!["conflictFingerprint"]!.ToString()},"shifted");
        await Step("shift",new{token="move"});await Step("get",window);
        await Step("identity",new{key="BEN"});await Step("identity",new{key="BEN"});
        await Step("get",window);await Step("identity",new{key="UNKNOWN"});
        var resource=new{key="BEN",label="Renfort",timeZoneId=Zone,teamKeys=new[]{"group:SAV"}};
        await Step("resource.save",new{resource,expectedRevision=0});
        await Step("resource.save",new{resource,expectedRevision=1},role:"admin");
        await Step("get",window);await Step("summary",window);
        await Step("preview",new{intervention=b,expectedRevision=2});
        if(before!=File.ReadAllText(local))throw new InvalidDataException("Private preferences changed");
        var data=JsonSerializer.Serialize(new{seeds,sites,zone=TimeZoneInfo.Local.Id,calls},Json);
        if(data.Contains("PRIVE-ESSAI",StringComparison.Ordinal))throw new InvalidDataException("Private data exposed");
        await File.WriteAllTextAsync(path,data);
    }

    static TechnicianPreference SetPrivate(TechnicianPreference p)
    {
        p.Notes="PRIVE-ESSAI";p.AvailabilityNote="PRIVE-ESSAI";return p;
    }
}
