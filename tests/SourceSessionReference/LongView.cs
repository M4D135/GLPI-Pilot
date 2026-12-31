using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class LongView
{
    const string Url="https://recurrence.invalid/glpi/front/ticket.php";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected new output");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(AppPaths.TestDataRoot!=root||Path.GetFullPath(AppPaths.DataRoot)!=root)
            throw new InvalidOperationException("Longitudinal analysis requires a disposable profile");
        var settings=f.App.Settings;
        settings.History.RetentionDays=3650;
        settings.PortalUrl=Url;
        settings.Dashboard.ColumnMappings["group"]="Groupe";
        settings.Dashboard.ColumnMappings["assignee"]="Technicien";
        settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(settings);
        f.App.UseOperatorFixture("tech");
        var store=new SnapshotStore(Path.Combine(root,"history"));
        var ids=new List<string>();
        var sources=new List<object>();
        ExtractionResult Source(int i)
        {
            var v=SessionFixture.Data();
            v.SourceUrl=v.Provenance.RequestedUrl=Url;
            v.Provenance.RunId=(400+i).ToString("x32");
            v.Provenance.SourceKind="browser";
            v.ExtractedAt=new DateTimeOffset(2026,1,i<11?i:i+2,15,0,0,TimeSpan.FromHours(1));
            v.Headers=["ID","Titre","Statut","Technicien","Groupe"];
            v.Rows=[
                ["42","Réseau",i<3?"Nouveau":i<5?"Résolu":i<8?"En cours":"Clos",i%2==1?"Alice":"Paul","Réseau"],
                ["9","Écran","En attente",i>2?"Alice":"","Support"],
                ["71","Messagerie",i>3?"En cours":"Nouveau",i>5?"Paul":"Alice",i>4?"Support":"Accueil"],
                ["31","Archive","Autre","Paul",""],
                ["12","École","Résolu","Paul",""]
            ];
            if(i%3!=0)v.Rows.Add(["75","Vidéo","Nouveau",i<6?"Alice":"Paul","Réseau"]);
            if(i>=7)v.Rows.Add(["300","Portable","Clos","Alice","Support"]);
            if(i==10)v.Complete=false;
            if(i==12)v.Provenance.ScopeFingerprint="other-unit";
            if(i==14)v.Rows.Add(["0042","Collision","Clos","Paul","Réseau"]);
            v.ExpectedTotal=v.Rows.Count;
            return v;
        }
        for(var i=1;i<=14;i++){
            var v=Source(i);
            ids.Add(store.Save(v,settings).Id);
            sources.Add(new{v.Headers,v.Rows,v.SourceUrl,v.Provenance.RequestedUrl,v.Provenance.ScopeFingerprint,v.Provenance.RunId,
                v.Provenance.Method,v.Provenance.ScopeVerified,v.ExtractedAt,v.Complete,v.ExpectedTotal});
        }
        if(store.List().Count!=14)throw new InvalidDataException("Archive lost");
        f.App.LoadSessionFixture(Source(8));
        long revision=f.App.Revision;
        var calls=new List<object>();
        var active="";
        var reports=new Dictionary<string,string>();
        JsonNode? Clean(object value)
        {
            var result=JsonSerializer.SerializeToNode(value,Json);
            if(result is not JsonObject node)return result;
            if(node["snapshotId"] is JsonValue entry && ids.IndexOf(entry.ToString()) is int pos && pos>=0)node["snapshotId"]=(pos+1).ToString("x32");
            if(node["reportId"] is JsonValue report && reports.TryGetValue(report.ToString(),out var alias))node["reportId"]=alias;
            if(node["analysedAt"] is JsonValue time){
                var last=node["lastObservation"]!.GetValue<DateTimeOffset>();
                var age=(time.GetValue<DateTimeOffset>()-last).TotalHours;
                if(age<36||Math.Abs(node["freshnessHours"]!.GetValue<double>()-age)>1e-8)
                    throw new InvalidDataException("Unreliable freshness");
                var warning=node["warnings"]![0]!.ToString();
                var prefix=$"Dernière observation de cette sélection âgée de {age:0.#} h";
                if(!warning.StartsWith(prefix,StringComparison.Ordinal))throw new InvalidDataException("Wrong age");
                node["warnings"]![0]="Dernière observation de cette sélection âgée de 48 h"+warning[prefix.Length..];
                node["analysedAt"]=last.AddHours(48);node["freshnessHours"]=48;
            }
            return node;
        }
        async Task Step(string name,object input,string role="tech")
        {
            f.App.UseOperatorFixture(role);f.Events.Clear();
            JsonNode? result=null;string error="";
            JsonElement response=default;
            try{response=await f.Call("history."+name,input);}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or IOException){error=e.Message;}
            if(error.Length==0){
                if(name=="analyze"){
                    active=response.GetProperty("reportId").GetString()!;
                    if(!Guid.TryParseExact(active,"N",out _))throw new InvalidDataException("Missing analysis id");
                    reports.Add(active,(100+reports.Count).ToString("x32"));
                }
                result=Clean(response);
            }
            var events=f.Events.Where(e=>e.Name=="analytics.progress").Select(e=>e.Data).ToArray();
            if(f.App.Revision!=revision||store.List().Count!=14)throw new InvalidDataException("Unexpected history mutation");
            calls.Add(new{role,name,input=Clean(input),result,error,events});
        }
        Task Analyze(int i,int count=30,int cadenceHours=24,string role="tech")=>Step("analyze",new{snapshotId=ids[i-1],count,cadenceHours},role);
        Task Page(string section,string role="tech")=>Step("analysis.page",new{reportId=active,section},role);
        Task Rows(int index,string role="tech")=>Step("analysis.rows",new{reportId=active,revision,transferIndex=index},role);
        await Page("movements");await Rows(0);
        await Analyze(9,role:"user");await Analyze(9,0);await Analyze(9,121);await Analyze(9,1,721);
        await Step("analyze",new{snapshotId="unknown"});
        await Analyze(9);
        if(reports.Count!=1)throw new InvalidDataException("History probe failed");
        string[] sections=["movements","calendar","transfers","cohorts","durations","intervals","variations","anomalies","scenarios"];
        foreach(var section in sections)await Page(section);
        await Page("invalid");await Page("calendar","user");await Page("calendar","admin");
        await Step("analysis.page",new{reportId=active,offset=1,limit=2});
        await Step("analysis.page",new{reportId=active,limit=201});
        await Rows(0,"user");await Rows(-1);await Rows(0);await Rows(1);await Rows(2);await Rows(99);
        await Step("analysis.rows",new{reportId=active,revision,transferIndex=0,limit=1,offset=1,columnOffset=2});
        await Step("analysis.rows",new{reportId=active,revision,transferIndex=0,limit=101});
        await Step("analysis.rows",new{reportId=active,revision=revision+1,transferIndex=0});
        var old=active;
        await Analyze(14,8);
        await Step("analysis.rows",new{reportId=old,revision,transferIndex=0});
        await Step("analysis.page",new{reportId=old});
        foreach(var section in sections)await Page(section);
        await Analyze(12);await Rows(0);await Page("movements");
        await Analyze(8,3,6);await Page("movements");await Page("calendar");
        if(reports.Count!=4)throw new InvalidDataException("Wrong report count");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{revision,sources,calls},Json));
    }
}
