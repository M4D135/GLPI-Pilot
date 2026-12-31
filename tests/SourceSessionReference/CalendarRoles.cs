// Real 6.4 registration, role gates, edit confirmations and preview expiry over a disposable SQLite team outbox.
// The only peer is the in-process replica; no contact with a shared service.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CalendarRoles
{
    const string A="11111111111111111111111111111111",B="22222222222222222222222222222222";
    const string Zone="Europe/Paris",Key="ESSAI AGENDA";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static void Stable(JsonNode? node)
    {
        if(node is JsonArray array)foreach(var row in array)Stable(row);
        if(node is not JsonObject obj)return;
        foreach(var name in new[]{"updatedAt","atUtc","createdAt"})
            if(obj[name] is JsonValue clock){
                if(!DateTimeOffset.TryParse(clock.ToString(),out _))throw new InvalidDataException("Invalid stored time");
                obj[name]="<time>";
            }
        foreach(var pair in obj)Stable(pair.Value);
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
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The calendar requires a disposable local workspace");
        settings.AutoSync=false;settings.SharedFolder=Path.Combine(root,"synthetic");settings.SyncMode="folder";
        var store=new TeamWorkspaceStore(db);var peer=new InMemoryTeamWorkspaceReplica();
        await TeamWorkspaceSyncService.SynchronizeAsync(store,peer);
        var calls=new List<object>();var aliases=new Dictionary<string,string>();
        var resourceId=CalendarWorkspaceDocuments.ResourceId(Key);
        const string C="33333333333333333333333333333333";
        var ids=new[]{A,B,C,resourceId};
        async Task<JsonArray> Snapshot()
        {
            var reopened=new TeamWorkspaceStore(db);
            var rows=new JsonArray();
            foreach(var key in ids){
                var item=await reopened.GetAsync(key);
                if(item==null)continue;
                var row=JsonNode.Parse(TeamWorkspaceCodec.Write(item))!.AsObject();
                if(item.Kind==CalendarWorkspaceDocuments.InterventionKind)row["payload"]!["revision"]=item.Revision;
                Stable(row);rows.Add(row);
            }
            return rows;
        }
        async Task<long> Rev(string id)=>(await store.GetAsync(id))?.Revision??0;
        long central=0;
        async Task<JsonObject?> Step(string op,object input,string? remember=null,string role="tech")
        {
            var original=JsonSerializer.SerializeToNode(input,Json)!.AsObject();
            var sent=original.DeepClone().AsObject();
            if(sent["token"] is JsonNode alias&&aliases.TryGetValue(alias.ToString(),out var value))sent["token"]=value;
            var revision=f.App.Revision;var before=await Snapshot();
            JsonObject? answer=null;string error="";
            f.App.UseOperatorFixture(role);f.Events.Clear();
            try{
                if(op=="sync"){
                    // Independent outbox groups run in random GUID order. Flush
                    // one group per step. Members of an atomic group are sorted
                    // by id in InMemoryTeamWorkspaceReplica. Preserve every actual
                    // central and local revision and check both before projection.
                    var queued=before.OfType<JsonObject>().Where(row=>row["pending"]!.GetValue<bool>())
                        .OrderBy(row=>row["id"]!.ToString(),StringComparer.Ordinal).ToArray();
                    var result=await TeamWorkspaceSyncService.SynchronizeAsync(store,peer);
                    if(queued.Length==0)throw new IOException("Missing pending group");
                    foreach(var member in queued){
                        var after=await new TeamWorkspaceStore(db).GetAsync(member["id"]!.ToString());
                        if(after is null||after.Pending||after.CentralRevision!=++central||after.Revision!=member["revision"]!.GetValue<long>()+1)
                            throw new IOException("Unexpected acknowledgement at "+calls.Count);
                    }
                    if(result.Conflicts!=0||result.Pending!=0)throw new IOException("Unexpected failed synchronization");
                    answer=new JsonObject{{"pushed",result.Pushed},{"pending",result.Pending}};
                }else answer=JsonNode.Parse((await f.Call("calendar."+op,sent)).GetRawText())!.AsObject();
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            if(remember!=null){
                var key=answer?["undoToken"]!=null?"undoToken":"token";
                var raw=answer?[key]?.ToString();
                if(!Guid.TryParseExact(raw,"N",out var guid)||guid==Guid.Empty||aliases.ContainsValue(raw!))
                    throw new InvalidDataException("Missing action at "+calls.Count+" "+op+" "+error);
                aliases.Add(remember,raw!);answer![key]=remember;
            }
            else if(answer?["token"] is JsonNode repeated){
                if(original["token"] is not JsonNode supplied||!aliases.TryGetValue(supplied.ToString(),out var saved)||saved!=repeated.ToString())
                    throw new InvalidDataException("An unexpected preview was issued at "+calls.Count);
                answer["token"]=supplied.DeepClone();
            }
            else if(answer?["undoToken"]!=null)throw new InvalidDataException("Unexpected change at "+calls.Count);
            Stable(answer);
            var current=await Snapshot();
            var changed=!JsonNode.DeepEquals(before,current);
            if(error!=""&&(changed||revision!=f.App.Revision))throw new InvalidDataException("Failed edit changed the agenda");
            var events=f.Events.Where(e=>e.Name is "calendar.changed" or "workplace.changed").Select(e=>new{e.Name,e.Data}).ToArray();
            var pending=await new TeamWorkspaceStore(db).CalendarPendingCountAsync(default);
            if((error!=""||op=="preview"||op=="shift"&&answer?["saved"]?.GetValue<bool>()!=true)&&(events.Length!=0||changed))
                throw new InvalidDataException("A read or refusal had a durable effect");
            calls.Add(new{op,pending,input=original,role,remember,answer,error,events,saved=changed?current:null,
                revision,next=f.App.Revision,personal=f.App.Settings.Dashboard.PersonalTechnician});
            return answer;
        }
        var a=new CalendarIntervention{Id=A,Title="Entretien",ParticipantKeys=[Key],TimeZoneId=Zone,
            StartLocal="2040-01-03T10:00",EndLocal="2040-01-03T11:00"};
        var b=new CalendarIntervention{Id=B,Title="Réseau",ParticipantKeys=[Key],TimeZoneId=Zone,
            StartLocal="2040-01-03T10:30",EndLocal="2040-01-03T11:30"};
        var hours=new{day=2,startMinute=480,endMinute=1080,capacityMinutes=600};
        var resource=new{key=Key,label="Atelier d’essai",timeZoneId=Zone,workPeriods=new[]{hours}};
        var fresh=new{intervention=a,expectedRevision=0};
        foreach(var role in new[]{"tech","admin"}){
            await Step("preview",new{},role:role);
            await Step("save",new{intervention=a,scope="occurrence"},role:role);
            await Step("save",new{intervention=a,scope=" series "},role:role);
            await Step("preview",new{intervention=a,scope=new string('x',21)},role:role);
            await Step("preview",new{intervention=a,expectedRevision=-1},role:role);
            await Step("save",new{intervention=a,expectedRevision=17},role:role);
            await Step("shift",new{items=Array.Empty<object>(),minutes=5},role:role);
            await Step("shift",new{token=new string('x',33)},role:role);
            await Step("shift",new{token=false},role:role);
            await Step("shift",new{token="missing"},role:role);
            await Step("shift",new{minutes=-1,items=new[]{new{id=C,expectedRevision=-1}}},role:role);
        }
        foreach(var op in new[]{"preview","save","shift"})await Step(op,fresh,role:"user");
        foreach(var kind in new[]{"blank","duplicate","clock","full","backwards","long","ticket","repeat","day","weekly"}){
            var invalid=a.Copy();
            switch(kind){
                case "blank":invalid.Title="  ";break;
                case "duplicate":invalid.ParticipantKeys=[Key,Key];break;
                case "clock":invalid.StartLocal="2040-01-33T09:00";break;
                case "full":invalid.AllDay=true;break;
                case "backwards":invalid.EndLocal=invalid.StartLocal;break;
                case "long":invalid.EndLocal="2040-02-05T12:00";break;
                case "ticket":invalid.Tickets=[new(){Key="essai",Installation="fictif",Id="21",Url="ftp://test.invalid/depot"}];break;
                case "repeat":invalid.Recurrence=new(){Count=0};break;
                case "day":invalid.Recurrence=new(){Frequency="daily",WeekDays=[2],Count=3};break;
                case "weekly":invalid.Recurrence=new(){WeekDays=[4],Count=3};break;
            }
            await Step("preview",new{intervention=invalid},role:"tech");
            await Step("save",new{intervention=invalid},role:"admin");
        }
        await Step("resource.save",new{resource,expectedRevision=0},role:"admin");
        await Step("sync",new{});
        await Step("preview",fresh);
        await Step("save",fresh,"created-a");
        await Step("save",fresh,role:"admin");
        await Step("save",new{intervention=a},role:"tech");
        await Step("sync",new{});
        var incoming=new{intervention=b,expectedRevision=0};
        var preview=await Step("preview",incoming,role:"admin");
        if(preview?["requiresConfirmation"]?.GetValue<bool>()!=true)throw new InvalidDataException("Expected overlap");
        var fingerprint=preview["conflictFingerprint"]!.ToString();
        await Step("save",incoming,role:"admin");
        await Step("save",new{intervention=b,allowConflicts=1,conflictFingerprint=fingerprint},role:"admin");
        await Step("save",new{intervention=b,allowConflicts=true,conflictFingerprint=false},role:"tech");
        await Step("save",new{intervention=b,allowConflicts=true,conflictFingerprint=fingerprint+" "},role:"admin");
        await Step("save",new{intervention=b,allowConflicts=true,conflictFingerprint="stale"});
        await Step("save",new{intervention=b,allowConflicts=true,conflictFingerprint=fingerprint},role:"user");
        await Step("save",new{intervention=b,allowConflicts=true,conflictFingerprint=fingerprint},"created-b","admin");
        await Step("sync",new{});
        var item=new{id=B,expectedRevision=await Rev(B)};
        var items=new[]{item};
        await Step("shift",new{minutes=20,items},role:"user");
        await Step("shift",new{minutes=0,items},role:"admin");
        await Step("shift",new{minutes=525601,items});
        await Step("shift",new{minutes=1,items=Enumerable.Repeat(item,51)});
        await Step("shift",new{minutes=1,items=new[]{new{id=new string('a',33)}}});
        await Step("shift",new{minutes=1,items=new[]{new{id=B,expectedRevision=0}}});
        var moved=await Step("shift",new{minutes=20,items},"move","admin");
        if(moved?["requiresConfirmation"]?.GetValue<bool>()!=true)throw new InvalidDataException("Expected shift warning");
        var movedFp=moved["conflictFingerprint"]!.ToString();
        await Step("shift",new{token="move"},role:"admin");
        await Step("shift",new{token="move",allowConflicts="yes"},role:"admin");
        await Step("shift",new{token="move",allowConflicts=true,conflictFingerprint=new string('x',65)},role:"admin");
        await Step("shift",new{token="move",allowConflicts=true,conflictFingerprint=fingerprint},role:"admin");
        await Step("shift",new{token="move",allowConflicts=true,conflictFingerprint=movedFp},"moved","admin");
        await Step("shift",new{token="move"},role:"admin");
        await Step("shift",new{minutes=20,items},role:"admin");
        await Step("sync",new{});
        var current=new{id=B,expectedRevision=await Rev(B)};
        await Step("shift",new{minutes=90,items=new[]{current}},"later");
        var edit=b.Copy();edit.Title="Créneau déplacé";edit.StartLocal="2040-01-03T14:00";edit.EndLocal="2040-01-03T15:00";
        edit.History=[new(){Action="forged",Actor="Test",AtUtc=DateTimeOffset.UnixEpoch}];
        await Step("save",new{intervention=edit,expectedRevision=await Rev(B)},"edited");
        await Step("shift",new{token="later"});
        await Step("sync",new{});
        var both=new[]{new{id=A,expectedRevision=await Rev(A)},new{id=B,expectedRevision=await Rev(B)}};
        await Step("shift",new{minutes=-15,items=both},"both");
        await Step("shift",new{token="both"},"batch");
        await Step("shift",new{token="both"});
        await Step("sync",new{});
        var series=new CalendarIntervention{Id=C,Title="Passage récurrent",TimeZoneId=Zone,
            StartLocal="2040-01-05T13:00",EndLocal="2040-01-05T14:00",Recurrence=new(){Frequency="daily",Count=4}};
        await Step("save",new{intervention=series},"series","admin");
        var version=await Rev(C);
        await Step("preview",new{intervention=series,expectedRevision=version,reviewExceptions="true"});
        await Step("save",new{intervention=series,expectedRevision=version,scope="occurrence"});
        var occurrence=new{id=C,expectedRevision=version,originalStartLocal="2040-01-06T13:00"};
        await Step("shift",new{minutes=15,items=new[]{occurrence,occurrence}});
        await Step("shift",new{minutes=15,items=new[]{new{id=C,expectedRevision=version,originalStartLocal="2040-01-10T13:00"}}});
        await Step("shift",new{minutes=15,items=new[]{new{id=C,expectedRevision=version,originalStartLocal="2040-01-06T13:000"}}});
        await Step("shift",new{minutes=15,items=new[]{occurrence}},"occurrence","admin");
        await Step("shift",new{token="occurrence"},"exception","admin");
        await Step("shift",new{token="occurrence"},role:"admin");
        await Step("sync",new{});
        await Step("item",new{id=C},role:"admin");
        await Step("item",new{id=A});
        await Step("item",new{id=B},role:"user");
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{ids,calls,zone=TimeZoneInfo.Local.Id},Json);
    }
}
