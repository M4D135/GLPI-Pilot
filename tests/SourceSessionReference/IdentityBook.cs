// Real 6.4 identity operations on two disposable Windows sessions.
// The profile, technician directory, tour and SQLite calendar are synthetic.
// Nothing connects to a server, exports preferences or starts a model.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class IdentityBook
{
    const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    const string Home="https://equipe.invalid/glpi/";
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(!OperatingSystem.IsWindows()||File.Exists(path)||Path.GetTempPath().StartsWith(@"\\",StringComparison.Ordinal)
            ||new DriveInfo(Path.GetPathRoot(Path.GetTempPath())!).DriveType!=DriveType.Fixed)
            throw new IOException("Expected a disposable local Windows session and fresh output");
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        var cases=new List<object>();
        foreach(bool source in new[]{false,true}){
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            var local=Path.Combine(root,"technician-preferences.json");
            var visits=Path.Combine(root,"scheduled-tours.json");
            if(f.App.IsTestMode||root!=AppPaths.TestDataRoot||root!=Path.GetFullPath(AppPaths.DataRoot)||File.Exists(local)||File.Exists(visits)
                ||!string.Equals(Path.GetDirectoryName(root),Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),StringComparison.OrdinalIgnoreCase))
                throw new IOException("Unexpected root");
            for(var parent=new DirectoryInfo(root);parent!=null;parent=parent.Parent)
                if((parent.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked directory");
            // Only this instance can switch to the administrator ceiling.
            typeof(PilotApplication).GetField("_assignment",Fields)!.SetValue(f.App,
                new AdministrationCapabilities.Assignment("admin","tech",false));
            f.App.SealRelaisMemoryFixture();
            f.App.ScriptRelaisModelFixture((_,_,_)=>throw new IOException("Unexpected model invocation"));
            var prefs=new LibraryPreferences{LocalFolder=Path.Combine(root,"library-only"),SyncMode="local",AutoSync=false};
            if(File.Exists(prefs.DatabasePath)||!Path.GetFullPath(prefs.DatabasePath).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Unexpected database");
            Directory.CreateDirectory(prefs.LocalFolder);
            var store=new TeamWorkspaceStore(prefs.DatabasePath);
            typeof(PilotApplication).GetField("_libraryPreferences",Fields)!.SetValue(f.App,prefs);
            typeof(PilotApplication).GetField("_teamWorkspace",Fields)!.SetValue(f.App,store);

            var data=SessionFixture.Data();
            data.SourceUrl=data.Provenance.RequestedUrl=f.App.Settings.PortalUrl=Home+"front/ticket.php";
            data.Provenance.SourceKind="browser";
            data.Provenance.RunId="77777777777777777777777777777777";
            data.Headers=["ID","Titre","Statut","Lieu","Technicien","Groupe"];
            data.Rows=[["41","Alpha","Nouveau","","Test Un","Nord"],["42","Beta","Clos","","Test Un","Sud"],
                ["43","Observation","En attente","","Ana Test","Sud"],["44","Retrait","Nouveau","","Fin Test","Nord"]];
            data.ExpectedTotal=data.Rows.Count;
            data.ExtractedAt=new DateTimeOffset(2026,3,25,11,45,0,TimeSpan.FromHours(1));
            var mapping=SessionFixture.MappingA();
            mapping.ColumnMappings["assignee"]="Technicien";mapping.ColumnMappings["group"]="Groupe";
            f.App.Settings.Dashboard=mapping;
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            typeof(PilotApplication).GetMethod("SaveSettings",Fields)!.Invoke(f.App,null);
            var directory=new TechnicianPreferences();var seeds=new List<object>();
            void Seed(string key,object input){
                var p=JsonSerializer.Deserialize<TechnicianPreference>(JsonSerializer.Serialize(input,Json),Json)!;
                p.Notes=p.AvailabilityNote="PRIVE-ESSAI";
                directory=directory.With(key,p);
                seeds.Add(new{key,preference=input});
            }
            Seed("PLAN NORD",new{workPeriods=new[]{new{day=2,startMinute=540,endMinute=720,capacityMinutes=120}},
                capacityDays=new[]{new{date="2040-01-03",morningMinutes=90,afternoonMinutes=30}}});
            Seed("TEST UN",new{dailyCapacityMinutes=120,skills=new[]{"Support"}});
            Seed("ABSENT TEST",new{dailyCapacityMinutes=60});
            directory.Save(local);
            var initial=File.ReadAllText(local);
            string[] tourKeys=[];
            if(source){
                var cities=new CitySettings{Enabled=true,TitleColumn="Titre",Cities=[
                    new CityDefinition{Id=new string('a',32),Name="Alpha",Latitude=45,Longitude=3},
                    new CityDefinition{Id=new string('b',32),Name="Beta",Latitude=46,Longitude=4}]};
                var ctx=TourPlanningService.Prepare(CityDetectionService.Enrich(data,cities,mapping),cities,mapping,data.ExtractedAt);
                var tour=ScheduledTourService.Create(ctx,[0,1],"Tournée fictive",new DateOnly(2026,3,26),"Tour Est");
                if(tour.Stops.Count!=2)throw new IOException("Expected two local stops");
                tour.Stops[0].TechnicianKey="";
                tour.Stops[1].TechnicianKey="TOUR SUD";
                new ScheduledTourStore{Tours=[tour]}.Save(visits);
                tourKeys=ScheduledTourStore.Load(visits).Tours.SelectMany(t=>t.Stops.Select(s=>s.TechnicianKey==""?t.TechnicianKey:s.TechnicianKey)).ToArray();
                f.App.LoadSessionFixture(data);
            }
            async Task Add(string key,string label,bool active=true,bool removed=false){
                var resource=new CalendarResource{Key=key,Label=label,TimeZoneId="UTC",Active=active};
                var item=await store.SaveAsync(CalendarWorkspaceDocuments.ForResource(resource,"Essai"),null);
                if(removed)await store.RemoveAsync(item.Id,item.Revision);
            }
            await Add("A1","Même Nom");await Add("A2","Même Nom");
            await Add("PAUSE","Agent en pause",false);
            await Add("FIN TEST","Fin Test",removed:true);
            await Add("ABSENT TEST","Absent Test",removed:true);
            var calls=new List<object>();var resources=new List<JsonNode>();
            async Task<int> State(){
                var saved=await new TeamWorkspaceStore(prefs.DatabasePath).CalendarResourcesAsync();
                var rows=saved.Select(item=>CalendarWorkspaceDocuments.ReadResource(item)).OrderBy(v=>v.Key,StringComparer.Ordinal).ToArray();
                var state=JsonSerializer.SerializeToNode(rows,Json)!;
                for(int i=0;i<rows.Length;i++){
                    var row=state[i]!;
                    var builtin=rows[i].Key is "PAUSE" or "A1" or "A2";
                    if(builtin){if(rows[i].TimeZoneId!="UTC")throw new IOException("Changed static time zone");}
                    else{
                        var zone=TimeZoneInfo.Local.Id;
                        if(TimeZoneInfo.TryConvertWindowsIdToIanaId(zone,out var iana))zone=iana;
                        if(rows[i].TimeZoneId!=zone)throw new IOException("Unexpected calendar time zone");
                        row["timeZoneId"]="@local";
                    }
                }
                var existing=resources.FindIndex(other=>JsonNode.DeepEquals(other,state));
                if(existing>=0)return existing;
                resources.Add(state);return resources.Count-1;
            }
            var basis=f.App.Revision;
            async Task Step(string command,object? raw=null,string role="tech"){
                if(root!=AppPaths.TestDataRoot||root!=AppPaths.DataRoot||prefs.SharingEnabled||prefs.AutoSync)throw new IOException("Unexpected profile");
                f.App.UseOperatorFixture(role);
                if(typeof(PilotApplication).GetProperty("CurrentAudience",Fields)!.GetValue(f.App)?.ToString()!=role)
                    throw new IOException("Wrong operator");
                var sent=JsonSerializer.SerializeToNode(raw??new{},Json)!.AsObject();
                var input=sent.DeepClone().AsObject();
                if(input["revision"] is JsonNode rev)input["revision"]=rev.GetValue<long>()-basis;
                var before=await State();var old=f.App.Revision;f.Events.Clear();
                JsonObject? answer=null;string error="";
                try{answer=JsonNode.Parse((await f.Call("identity."+command,sent)).GetRawText())!.AsObject();}
                catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException){error=e.Message;}
                if(answer?["revision"] is JsonNode revision)answer["revision"]=revision.GetValue<long>()-basis;
                var events=f.Events.Select(v=>v.Name).Where(s=>s is "calendar.changed" or "workplace.changed" or "session.changed" or "settings.changed").ToArray();
                var calendar=f.Events.Where(v=>v.Name=="calendar.changed").Select(v=>v.Data).ToArray();
                var after=await State();
                if((error!=""||command=="get")&&(before!=after||old!=f.App.Revision||events.Length!=0))
                    throw new IOException("Unexpected side effect of read or refusal");
                if(File.ReadAllText(local)!=initial||f.Host.SaveRequests.Count!=0||f.Host.Clipboard!="")
                    throw new IOException("Unexpected preference or UI change");
                calls.Add(new{command,input,role,before,after,answer,error,events,calendar,revision=old-basis,next=f.App.Revision-basis,
                    personal=f.App.Settings.Dashboard.PersonalTechnician});
            }
            foreach(var op in new[]{"get","set","create"})await Step(op,new{revision=f.App.Revision,key="PAUSE",label="Interdit"},"user");
            await Step("get");await Step("get",new{currentOnly=true});await Step("get",new{search="  test  ",limit=2,offset=1});
            await Step("get",new{search="meme"});await Step("get",new{limit=0});await Step("get",new{offset=-1});
            await Step("get",new{currentOnly=1});await Step("get",new{search=new string('x',301)});
            await Step("get",new{search=(string?)null,limit=1,offset=1000000});
            await Step("set",new{key="PLAN NORD"});await Step("set",new{key="PLAN NORD",revision=f.App.Revision-1});
            await Step("set",new{key=9,revision=f.App.Revision});await Step("set",new{key="ABSENT TEST",revision=f.App.Revision});
            await Step("create",new{label="Même Nom",revision=f.App.Revision});await Step("create",new{label=9,revision=f.App.Revision});
            await Step("create",new{label="A\nB",revision=f.App.Revision});
            await Step("create",new{label="A;B",revision=f.App.Revision});
            await Step("create",new{label=new string('é',301),revision=f.App.Revision});
            await Step("set",new{key="PAUSE",revision=f.App.Revision});await Step("get",new{currentOnly=true});
            await Step("set",new{key="A2",revision=f.App.Revision},"admin");
            await Step("set",new{key="PLAN NORD",revision=f.App.Revision});
            await Step("create",new{label=" Plan   Nord ",revision=f.App.Revision});await Step("get",new{currentOnly=true});
            if(source){
                await Step("set",new{key="FIN TEST",revision=f.App.Revision});
                await Step("set",new{key="TOUR EST",revision=f.App.Revision});
                await Step("create",new{label="tour sud",revision=f.App.Revision});await Step("get",new{search="tour"});
                await Step("set",new{key="ANA TEST",revision=f.App.Revision});await Step("get",new{currentOnly=true});
            }
            await Step("create",new{label="test un",revision=f.App.Revision});await Step("get");
            await Step("create",new{label="  Zoë   Test ",revision=f.App.Revision},"admin");
            await Step("get",new{currentOnly=true});await Step("create",new{label="Zoe\u0308 Test",revision=f.App.Revision});
            await Step("get");await Step("set",new{revision=f.App.Revision,key="inconnu"});
            // The default GLPI actor separators keep a comma in one person's
            // name. A new calendar resource and an existing identity produce
            // different event payloads, even with identical response fields.
            await Step("create",new{label=" Test, Camille ",revision=f.App.Revision});
            await Step("get",new{currentOnly=true});
            await Step("set",new{key="PAUSE",revision=f.App.Revision});
            await Step("create",new{label="test,  camille",revision=f.App.Revision});
            await Step("set",new{key="TEST, CAMILLE",revision=f.App.Revision});
            await Step("get",new{search="Camille"});
            cases.Add(new{source,headers=data.Headers,rows=data.Rows,seeds,tourKeys,resources,calls});
        }
        var result=JsonSerializer.SerializeToUtf8Bytes(new{cases},Json);
        var text=System.Text.Encoding.UTF8.GetString(result);
        if(text.Contains("PRIVE-ESSAI")||text.Contains("GLPI-Pilot-Checks-"))throw new IOException("Unexpected private data in response");
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);output.Write(result);
    }
}
