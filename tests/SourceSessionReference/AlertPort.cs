using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class AlertPort
{
    const string Home="https://alerts.invalid/glpi/front/ticket.php";
    static readonly DateTimeOffset Clock=new(2026,1,18,12,32,56,TimeSpan.FromHours(1));
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Alerts require a disposable profile");
        var journal=Path.Combine(root,"alerts.json");
        var field=typeof(PilotApplication).GetField("_alerts",BindingFlags.Instance|BindingFlags.NonPublic)!;
        AlertDocument Live()=>((AlertService)field.GetValue(f.App)!).Document;
        if(File.Exists(journal)||Live().Rules.Count!=0||Live().Incidents.Count!=0)
            throw new InvalidDataException("A fresh fixture is required");
        var settings=f.App.Settings;
        settings.PortalUrl=Home;settings.Queries=new();
        foreach(var source in settings.Sources)source.IncludedInCampaign=source.Id==SessionFixture.ProfileA;
        var active=settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA);
        active.Capture(settings);
        var sources=new List<object>();
        var calls=new List<object>();
        var reportTimes=new Dictionary<string,DateTimeOffset>();
        var ids=new Dictionary<string,string>();
        string Alias(string id)
        {
            if(!Guid.TryParseExact(id,"N",out var g)||g==Guid.Empty)
                throw new InvalidDataException("Unexpected incident identifier");
            if(!ids.TryGetValue(id,out var alias))ids.Add(id,alias="f"+(ids.Count+1).ToString("D31"));
            return alias;
        }
        void Load(string[] statuses,string kind="browser",bool complete=true,bool historical=false,bool verified=true,int? expected=null)
        {
            var n=sources.Count+1;
            var data=SessionFixture.Data();
            data.Headers=["ID","Titre","Statut"];
            data.Rows=statuses.Select((s,i)=>new[]{(41+i).ToString(),"Fiche "+i,s}).ToList();
            data.SourceUrl=data.Provenance.RequestedUrl=Home;
            data.Provenance.ScopeVerified=verified;
            data.Provenance.SourceKind=kind;
            data.Provenance.RunId=n.ToString("D32");
            data.Complete=complete;
            data.ExpectedTotal=expected??statuses.Length;
            data.ExtractedAt=Clock.AddDays(-12).AddHours(n);
            f.App.LoadSessionFixture(data,historical?new SnapshotDocument{Data=data,Dashboard=settings.Dashboard,Cities=new(),Queries=new()}:null);
            sources.Add(new{data.Headers,data.Rows,session=new{source=Home,sourceKind=kind,historical,data.Complete,
                data.ExpectedTotal,date=data.ExtractedAt,provenance=new{data.Provenance.ScopeFingerprint,
                data.Provenance.SearchVerified,data.Provenance.ScopeVerified,data.Provenance.RequestedUrl,
                data.Provenance.SourceKind,data.Provenance.RunId}}});
        }
        JsonNode? Compared(JsonElement answer)
        {
            var value=JsonSerializer.SerializeToNode(answer,Json);
            var incidents=value is JsonObject obj?obj["incidents"] as JsonArray:value as JsonArray;
            if(incidents==null)return value;
            foreach(var item in incidents)
            {
                if(item is not JsonObject row||row["history"] is not JsonArray events)continue;
                row["id"]=Alias(row["id"]!.GetValue<string>());
                if(row["snoozedUntil"] is JsonNode until)
                    row["snoozedUntil"]=reportTimes[until.GetValue<DateTimeOffset>().ToString("O")];
                foreach(var e in events)
                {
                    if(e!["action"]!.GetValue<string>() is not ("Prise en compte" or "Report" or "Résolution manuelle"))continue;
                    e["at"]=Clock;
                    if(e["action"]!.GetValue<string>()=="Report")
                        e["reason"]=reportTimes[e["reason"]!.GetValue<string>()].ToString("O");
                }
            }
            return value;
        }
        string Stable()=>JsonSerializer.Serialize(Live(),Json);
        async Task Step(string name,object? args=null,string role="tech",bool reopen=false,string shape="")
        {
            if(reopen)
            {
                var old=Stable();
                field.SetValue(f.App,new AlertService(journal));
                if(Stable()!=old||Live().Incidents.Any(i=>i.Rows.Length!=0))
                    throw new InvalidDataException("Unexpected persisted alert state");
            }
            var input=JsonSerializer.SerializeToNode(args??new{},Json)!.AsObject();
            var actual=input.DeepClone().AsObject();
            if(input["id"] is JsonNode label&&label.GetValueKind()==JsonValueKind.String
                &&ids.TryGetValue(label.GetValue<string>(),out var alias))input["id"]=alias;
            if(shape=="tooMany")actual["rules"]=JsonSerializer.SerializeToNode(Enumerable.Range(1,51).Select(n=>new AlertRule{Id=n.ToString("D32")}),Json);
            if(shape=="longReason")actual["reason"]=new string('x',1999)+"😀";
            var before=Stable();
            var disk=File.Exists(journal)?File.ReadAllText(journal):null;
            var revision=f.App.Revision;
            f.App.UseOperatorFixture(role);f.Events.Clear();
            JsonNode? result=null;
            string error="";
            var start=DateTimeOffset.UtcNow;
            JsonElement? answer=null;
            try{answer=await f.Call("alerts."+name,actual);}
            catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            var end=DateTimeOffset.UtcNow;
            var changed=before!=Stable();
            var saved=File.Exists(journal)?File.ReadAllText(journal):null;
            if(f.App.Revision!=revision||error!=""&&(changed||saved!=disk)
                ||Live().Incidents.Select(i=>i.Id).Distinct().Count()!=Live().Incidents.Count)
                throw new InvalidDataException("Unexpected alert side effect: "+name);
            if(changed)
            {
                if(saved==null||JsonSerializer.Serialize(new AlertService(journal).Document,Json)!=Stable())
                    throw new InvalidDataException("Uncommitted alert document: "+name);
                if(name is "acknowledge" or "snooze" or "resolve")
                {
                    var row=Live().Incidents.Single(i=>i.Id==actual["id"]!.GetValue<string>());
                    var e=row.History.Last();
                    if(e.At<start||e.At>end)throw new InvalidDataException("Unexpected lifecycle clock");
                    if(name=="snooze")
                    {
                        var minutes=actual["minutes"]?.GetValue<int>()??60;
                        var until=row.SnoozedUntil!.Value;
                        if(until.AddMinutes(-minutes)<start||until.AddMinutes(-minutes)>end||until.ToString("O")!=e.Reason)
                            throw new InvalidDataException("Inconsistent snooze duration");
                        reportTimes[e.Reason]=Clock.AddMinutes(minutes);
                    }
                }
            }
            if(answer.HasValue)result=Compared(answer.Value);
            var events=f.Events.Where(e=>e.Name.StartsWith("alerts.",StringComparison.Ordinal)).ToArray();
            if(events.Any(e=>e.Name!="alerts.changed")||events.Length>1||events.Length!=0&&(name!="evaluate"||error!=""))
                throw new InvalidDataException("Unexpected alert notification");
            calls.Add(new{op="alerts."+name,role,input,shape,source=sources.Count-1,revision,reopen,error,result,
                notified=events.SingleOrDefault().Data});
        }

        static AlertRule Rule(char id,string metric,double threshold,string op="gt")=>new(){
            Id=new string(id,32),Name="Alerte "+id,MetricKey=metric,Threshold=threshold,Operator=op};
        var a=Rule('a',"active",1);a.RecoveryThreshold=0.5;
        var b=Rule('b',"pending",1,"gte");b.ConsecutiveSamples=2;
        var c=Rule('c',"total",0);c.EvaluationMode="delta";
        var d=Rule('d',"completed-share",10);d.EvaluationMode="percent";
        var missing=Rule('e',"missing",1);
        var g=Rule('1',"new",0);g.MinimumSample=8;
        var rules=new[]{a,b,c,d,missing,g};
        foreach(var command in new[]{"get","measures","rules","evaluate","rows","acknowledge","snooze","resolve"})
            await Step(command,new{},"user");
        await Step("get");await Step("measures");await Step("rows");await Step("evaluate");
        await Step("rules",new{rules=(object?)null});
        await Step("rules",shape:"tooMany");
        await Step("rules",new{rules=new[]{a,a}});
        foreach(var bad in new object[]{new{id="bad"},new{name=""},new{metricKey=" "},new{minimumSample=-1},
            new{evaluationMode="ratio"},new{threshold=1e13},new{consecutiveSamples=21},new{recoveryThreshold=2}})
        {
            var row=JsonSerializer.SerializeToNode(a,Json)!.AsObject();
            foreach(var item in JsonSerializer.SerializeToNode(bad,Json)!.AsObject())row[item.Key]=item.Value?.DeepClone();
            await Step("rules",new{rules=new[]{row}});
        }
        await Step("rules",new{rules});
        foreach(var cmd in new[]{"acknowledge","snooze","resolve"})await Step(cmd,new{id="absente",reason="Faux positif"});
        await Step("snooze",new{id="x",minutes=4});
        await Step("snooze",new{id="x",minutes=10081});
        await Step("resolve",new{id="x",reason="  👀  "});
        await Step("resolve",new{id="x"},shape:"longReason");
        await Step("acknowledge",new{id=new string('x',81)});
        await Step("resolve",new{id=1,reason=2});
        string[] initial=["Nouveau","En attente","Clos","Inconnu"];
        Load(initial,kind:"file");await Step("evaluate");await Step("get");
        Load(initial,historical:true);await Step("evaluate");
        Load(initial);await Step("measures");await Step("evaluate");await Step("rows",new{id="absente"});
        var first=Live().Incidents.Single(i=>i.RuleId==a.Id).Id;
        await Step("rows",new{id=first});
        await Step("evaluate");await Step("get");
        await Step("acknowledge",new{id=first},"user");
        await Step("acknowledge",new{id=first});await Step("rows",new{id=first});
        await Step("acknowledge",new{id=first});
        await Step("snooze",new{id=first});await Step("get");
        await Step("snooze",new{id=first,minutes=5});await Step("get",reopen:true);
        Load(["En attente","En attente","Clos","Résolu","Nouveau"]);
        await Step("rows",new{id=first});await Step("evaluate");await Step("rows",new{id=first});await Step("get");
        var pending=Live().Incidents.Single(i=>i.RuleId==b.Id).Id;
        await Step("resolve",new{id=pending,reason="  Motif explicite  "});
        await Step("snooze",new{id=pending,minutes=10080});await Step("acknowledge",new{id=pending});
        await Step("get",reopen:true);
        Load(["En attente","Clos"],complete:false);
        await Step("evaluate");await Step("rows",new{id=first});await Step("get");
        Load(["En attente","Clos"]);await Step("evaluate");await Step("rows",new{id=first});
        Load(["Clos","Résolu"]);await Step("evaluate");
        Load(initial,expected:5);await Step("evaluate");
        Load(initial,verified:false);await Step("evaluate");
        Load(initial);await Step("evaluate");await Step("get");
        a.Name="Renommée";await Step("rules",new{rules});
        a.Threshold=2;await Step("rules",new{rules});await Step("get");
        await Step("rules",new{rules=Array.Empty<object>()});await Step("get",reopen:true);
        await Step("evaluate");
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{clock=Clock,sources,calls,
            profiles=settings.Sources.Select(p=>new{p.Name,p.IncludedInCampaign})},Json);
    }
}
