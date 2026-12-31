using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Isolated 6.4 reference. No browser, scheduler, collection or network.
// The automatic step invokes the actual post-collection EvaluateAlerts
// after placing already received synthetic rows into the application.
internal static class AlertDesk
{
    const string Home="https://desk.invalid/glpi/front/ticket.php";
    static readonly DateTimeOffset Clock=new(2026,1,18,12,30,0,TimeSpan.FromHours(1));
    static JsonSerializerOptions Json=>PilotApplication.Json;

    static DashboardSettings Options()
    {
        var config=new DashboardSettings{
            OldDays=15,StaleDays=3,DueSoonHours=37,SatisfactionScale=10,
            PriorityRules=new(){["2:3"]=1,["3:4"]=5},
            ValueDictionaries=new(){["status"]=new(){["Ouvert I"]="Nouveau",["Arrêt"]="En attente"}},
            MultiValueSeparators=";\n|/",
            AssignmentCountingMode="fractional"
        };
        foreach(var key in Roles)config.ColumnMappings[key]="Champ "+key;
        return config;
    }
    static readonly string[] Roles=["id","title","status","priority","urgency","impact","type","assignee","group","category",
        "requester","created","updated","resolved","closed","due","taskAuthor","followupAuthor","solution","satisfaction","satisfaction-invited"];
    static List<string[]> Entries(bool dated)
    {
        var rows=new List<string[]>();
        void Row(string id,string status,string p,string urgency,string impact,string type,string tech,string team,string category,
            string owner,string created,string updated,string resolved,string closed,string due,string tasks,string follow,
            string solution,string score,string invited,string cost)
        {
            string[] cells=[id,"Fiche "+rows.Count,status,p,urgency,impact,type,tech,team,category,owner,
                dated?created:"",dated?updated:"",dated?resolved:"",dated?closed:"",dated?due:"",tasks,follow,solution,score,invited,cost];
            if(cells.Length!=Roles.Length+1)throw new InvalidDataException("Column count");
            rows.Add(cells);
        }
        Row("91","Ouvert I","5","3","2","Incident","A/B","G;H","Informatique","L","01/12/2025 09:00","10/01/2026 10:10","","","17/01/2026 12:30","A","B","","9,5","Oui","10,5");
        Row("90","En cours (planifié)","Haute","4","3","Demande","","","","","17/01/2026","17/01/2026 12:30","","","19/01/2026 11:30","","","","5","Oui","?");
        Row("91","Arrêt","2","5","2","Incident","","G","","M","01/01/2025 00:00","12/12/2025","","","16/01/2026","","","","9","","3");
        Row("93","Résolu","3","1","1","Incident","A","","X","M","01/01/2026 19:00","10/01/2026","09/01/2026 16:00","","15/01/2026","A","","Fait","11","Oui","-4");
        Row("94","Clos","1","2","1","Demande","A;B;A","G","X","R","12/01/2026","17/01/2026","14/01/2026","15/01/2026","16/01/2026","","B","Oui","0","Oui","6");
        Row("","Hors classe","Indéfini","","","?","","","","","2027-01-01","date inconnue","2025-01-04","2024-01-02","?","","","","","","3");
        Row("94","Nouveau","6","4","3","Incident","C","","","","2026-01-10","2026-01-09","","","2026-01-18 17:00","","","","4","Oui","1");
        Row("abs","En cours (attribué)","","","","Demande","","","","","2026-01-17","2026-01-17","","","2026-01-26","","","","","Oui","1");
        Row("97","Résolu","1","1","1","Demande","B","","","","2026-01-14","2026-01-14","","","","","","","","","2");
        return rows;
    }
    static QueryLibrarySettings Library()
    {
        var q=new QueryLibrarySettings();
        q.Queries.Add(new(){Id=new string('a',32),Name="Tickets ouverts",BaseProbe="active"});
        q.Queries.Add(new(){Id=new string('b',32),Name="Montant des dossiers",Aggregate="sum",AggregateField="column:Montant"});
        q.Queries.Add(new(){Id=new string('c',32),Name="Données manquantes",Aggregate="average",AggregateField="column:Inconnue"});
        q.Queries.Add(new(){Id=new string('d',32),Name="Urgents du groupe",BaseProbe="high",Aggregate="percent",GroupBy="role:assignee"});
        q.Validate();
        return q;
    }
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("New output required");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Disposable fixture required");
        var journal=Path.Combine(root,"alerts.json");
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var field=typeof(PilotApplication).GetField("_alerts",flags)!;
        var health=(CollectionHealthStore)typeof(PilotApplication).GetField("_health",flags)!.GetValue(f.App)!;
        var evaluate=typeof(PilotApplication).GetMethod("EvaluateAlerts",flags)!;
        AlertDocument Live()=>((AlertService)field.GetValue(f.App)!).Document;
        string Stable()=>JsonSerializer.Serialize(Live(),Json);
        if(File.Exists(journal)||Live().Rules.Count!=0||Live().Incidents.Count!=0||health.Entries.Count!=0)
            throw new InvalidDataException("New profile required");
        var settings=f.App.Settings;
        settings.PortalUrl=Home;settings.Dashboard=Options();settings.Queries=Library();
        settings.Automation.FailureAlertThreshold=2;
        settings.Automation.FreshnessHours=12;
        var active=settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA);
        foreach(var source in settings.Sources)source.IncludedInCampaign=source==active;
        active.Capture(settings);
        var sources=new List<object>();
        var calls=new List<object>();
        var timed=new List<object>();
        var ids=new Dictionary<string,string>();
        ExtractionResult Source(List<string[]> rows,int n)
        {
            var data=SessionFixture.Data();
            data.Headers=Roles.Select(k=>"Champ "+k).Append("Montant").ToList();data.Rows=rows;
            data.SourceUrl=data.Provenance.RequestedUrl=Home;data.Provenance.SourceKind="browser";
            data.Provenance.RunId=n.ToString("D32");
            data.ExpectedTotal=rows.Count;data.ExtractedAt=Clock.AddHours(n-100);
            return data;
        }
        void Timed(ExtractionResult data,DashboardSettings dash)
        {
            var snapshot=DashboardService.Calculate(data,dash,referenceTime:Clock);
            QueryService.AppendDashboardQueries(snapshot,data,dash,settings.Queries);
            timed.Add(new{data.Headers,data.Rows,dashboard=new{dash.ColumnMappings,dash.OldDays,dash.StaleDays,dash.DueSoonHours,dash.NumberCulture,
                dash.DateCulture,dash.SatisfactionScale,dash.PriorityRules,dash.ValueDictionaries,dash.AssignmentCountingMode,dash.MultiValueSeparators},
                metrics=snapshot.Metrics.Select(m=>new{m.Key,m.Label,m.Value,m.Unit,sample=m.Sample??snapshot.RowCount,m.Rows}).ToArray()});
        }
        var dates=Source(Entries(true),99);
        Timed(dates,settings.Dashboard.Copy());
        var alt=settings.Dashboard.Copy();
        alt.NumberCulture="invariant";alt.SatisfactionScale=5;alt.PriorityRules.Clear();alt.OldDays=60;
        alt.StaleDays=14;alt.DueSoonHours=2;alt.AssignmentCountingMode="cell";alt.MultiValueSeparators=";";
        Timed(dates,alt);
        var few=Source([["44","Produit"],["44","Produit 2"]],98);
        few.Headers=["ID","Titre"];Timed(few,SessionFixture.MappingA());
        Timed(Source([],97),settings.Dashboard.Copy());

        void Load(List<string[]> rows,bool complete=true,bool verified=true,bool search=true,int? expected=null,
            bool history=false,string kind="browser",bool schema=false)
        {
            var data=Source(rows,sources.Count+1);
            data.Complete=complete;data.Provenance.ScopeVerified=verified;data.Provenance.SearchVerified=search;
            data.ExpectedTotal=expected??rows.Count;data.Provenance.SourceKind=kind;
            if(schema){data.Headers.Add("Autre");data.Rows=rows.Select(r=>r.Append("Valeur").ToArray()).ToList();}
            f.App.LoadSessionFixture(data,history?new SnapshotDocument{Data=data,Dashboard=settings.Dashboard,Cities=new(),Queries=settings.Queries}:null);
            sources.Add(new{data.Headers,data.Rows,session=new{source=Home,sourceKind=kind,historical=history,data.Complete,
                data.ExpectedTotal,date=data.ExtractedAt,provenance=new{data.Provenance.ScopeFingerprint,
                data.Provenance.SearchVerified,data.Provenance.ScopeVerified,data.Provenance.RequestedUrl,
                data.Provenance.SourceKind,data.Provenance.RunId}}});
        }
        string Alias(string id)
        {
            if(!Guid.TryParseExact(id,"N",out var g)||g==Guid.Empty)throw new InvalidDataException("Incident identifier");
            if(!ids.TryGetValue(id,out var alias))ids.Add(id,alias="f"+(ids.Count+1).ToString("D31"));
            return alias;
        }
        JsonNode? Compared(JsonElement answer)
        {
            var value=JsonSerializer.SerializeToNode(answer,Json);
            var incidents=value is JsonObject obj?obj["incidents"] as JsonArray:value as JsonArray;
            if(incidents!=null)foreach(var item in incidents)
                if(item is JsonObject row&&row["history"] is JsonArray)row["id"]=Alias(row["id"]!.GetValue<string>());
            return value;
        }
        async Task Step(string name,object? args=null,string role="tech",bool reopen=false,bool automatic=false)
        {
            if(reopen)
            {
                var old=Stable();
                field.SetValue(f.App,new AlertService(journal));
                if(Stable()!=old||Live().Incidents.Any(i=>i.Rows.Length!=0))
                    throw new InvalidDataException("Unexpected restored state");
            }
            var input=JsonSerializer.SerializeToNode(args??new{},Json)!.AsObject();
            var before=Stable();
            var revision=f.App.Revision;
            f.App.UseOperatorFixture(role);f.Events.Clear();
            JsonNode? result=null;
            string error="";
            try
            {
                if(automatic)
                {
                    if(role!="tech"||name!="evaluate")throw new InvalidDataException("Invalid post collection fixture");
                    evaluate.Invoke(f.App,new object[]{CancellationToken.None});
                }
                else result=Compared(await f.Call("alerts."+name,input));
            }
            catch(Exception e) when(!automatic&&(e is InvalidDataException or InvalidOperationException or ArgumentException))
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            var changed=before!=Stable();
            if(f.App.Revision!=revision||error!=""&&changed||Live().Incidents.Select(i=>i.Id).Distinct().Count()!=Live().Incidents.Count)
                throw new InvalidDataException("Invalid mutation");
            if(changed&&JsonSerializer.Serialize(new AlertService(journal).Document,Json)!=Stable())
                throw new InvalidDataException("Invalid persistence");
            var events=f.Events.Where(e=>e.Name.StartsWith("alerts.",StringComparison.Ordinal)).ToArray();
            if(events.Any(e=>e.Name!="alerts.changed")||events.Length>1||events.Length!=0&&(name!="evaluate"||error!=""))
                throw new InvalidDataException("Unexpected notification");
            calls.Add(new{op="alerts."+name,role,input,automatic,source=sources.Count-1,revision,reopen,error,result,
                notified=events.SingleOrDefault().Data,health=JsonSerializer.SerializeToNode(health.Entries,Json)});
        }

        static AlertRule Rule(char id,string metric,double threshold,string op="gt")=>new(){
            Id=new string(id,32),Name="Alerte "+id,MetricKey=metric,Threshold=threshold,Operator=op};
        var a=Rule('a',"query:"+new string('a',32),3,"gte");a.RecoveryThreshold=2;
        var b=Rule('b',"query:"+new string('b',32),1);b.EvaluationMode="delta";
        var c=Rule('c',"query:"+new string('c',32),0);
        var d=Rule('d',"satisfaction-score",8,"lt");d.MinimumSample=3;d.RequireComplete=false;
        var e=Rule('e',"total",0);e.ConsecutiveSamples=2;e.RequireComplete=false;
        var g=Rule('1',"duplicate",0);g.Enabled=false;
        var rules=new[]{a,b,c,d,e,g};
        await Step("get");await Step("rules",new{rules});
        var initial=Entries(false);
        Load(initial);
        foreach(var command in new[]{"get","measures","evaluate","rules"})await Step(command,new{},"user");
        await Step("measures");await Step("evaluate",automatic:true);await Step("get");
        await Step("evaluate");await Step("get",reopen:true);
        Load(initial.Take(4).ToList(),complete:false);
        await Step("evaluate",automatic:true);await Step("get");
        Load(initial.Take(5).ToList(),search:false);await Step("evaluate");await Step("get");
        Load(initial.Take(3).ToList(),verified:false);await Step("evaluate",automatic:true);
        Load(initial,expected:50);await Step("evaluate");await Step("get",reopen:true);
        Load(initial.Take(2).ToList());await Step("evaluate",automatic:true);await Step("get");
        Load(initial.Skip(3).Take(2).ToList());await Step("evaluate");await Step("get");
        Load(initial,schema:true);await Step("evaluate",automatic:true);await Step("get");
        Load(initial,history:true);await Step("evaluate",automatic:true);await Step("get");
        Load(initial,kind:"file");await Step("evaluate",automatic:true);await Step("get");
        Load([]);await Step("measures",role:"admin");await Step("evaluate",role:"admin");
        await Step("get",role:"admin",reopen:true);

        var healthCases=new List<object>();
        void Record(bool success,DateTimeOffset when,string? sourceId=null)
        {
            var id=sourceId??active.Id;
            var name=settings.Sources.Single(s=>s.Id==id).Name;
            health.Record(id,name,success,"Incident fictif",when);
            var read=new CollectionHealthStore(Path.Combine(root,"collection-health.json"));
            if(JsonSerializer.Serialize(read.Entries,Json)!=JsonSerializer.Serialize(health.Entries,Json))
                throw new InvalidDataException("Invalid health persistence");
            healthCases.Add(new{id,name,success,when,entries=JsonSerializer.SerializeToNode(read.Entries,Json),
                result=read.Alerts(settings.Sources,settings.Automation,Clock)});
        }
        Record(false,Clock.AddDays(-1),SessionFixture.ProfileB);
        Record(false,Clock.AddDays(-1));
        await Step("get");Record(false,Clock.AddHours(-18));await Step("get");
        Record(true,Clock.AddHours(-12).AddTicks(-1));
        Record(true,Clock.AddHours(-12));Record(false,Clock.AddHours(-1));
        Record(true,Clock.AddYears(-20));await Step("get");
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{clock=Clock,sources,calls,timed,healthCases,
            profiles=settings.Sources.Select(p=>new{p.Id,p.Name,p.IncludedInCampaign}),
            automation=new{settings.Automation.FailureAlertThreshold,settings.Automation.FreshnessHours},
            queries=settings.Queries.Queries},Json);
    }
}
