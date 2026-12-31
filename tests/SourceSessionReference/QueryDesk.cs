using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class QueryDesk
{
    const BindingFlags Fields=BindingFlags.NonPublic|BindingFlags.Instance;
    const string Id="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",Other="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A fresh isolated session is required");
        // Only this disposable app, never the Windows policy.
        var app=typeof(PilotApplication);
        app.GetField("_assignment",Fields)!.SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        void Profile(string role)
        {
            f.App.UseOperatorFixture(role);
            if(app.GetProperty("CurrentAudience",Fields)!.GetValue(f.App)?.ToString()!=role)
                throw new InvalidDataException("Wrong profile");
        }
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>throw new InvalidDataException("Unexpected model invocation"));
        var data=SessionFixture.Data();
        data.Headers=["ID","Titre","Statut","Coût","Plafond","Début","Fin","Zone","Zone"];
        data.Rows=[
            ["41","Alpha 🧰","Nouveau","12,5","10","01/10/2026","12/10/2026","A","B"],
            ["42","Beta","Clos","7","2","20/10/2026","18/10/2026","A","C"],
            ["43","Sans repère","Nouveau","","4","","09/10/2026","A","C"],
            ["44","Beta et Alpha","En cours","illisible","0","illisible","20/10/2026","C","B"],
            ["45","","Inconnu","3,5","12","01/11/2026","","D","A"],
            ["46","Alpha","En attente","1 200","","08/10/2026","10/10/2026","A","B"]];
        data.SourceUrl=data.Provenance.RequestedUrl="https://queries.invalid/glpi/front/ticket.php";
        data.Provenance.SourceKind="browser";
        data.Provenance.RunId="11111111111111111111111111111111";
        data.ExpectedTotal=data.Rows.Count;
        var cities=f.App.Settings.Cities;
        cities.Enabled=true; cities.TitleColumn="Titre";
        cities.Cities=[new CityDefinition{Id=Id,Name="Alpha"},new CityDefinition{Id=Other,Name="Beta"}];
        var saved=new SavedQuery{Id=Id,Name="Version de référence",GroupBy="role:status"};
        var lib=new QueryLibrarySettings{Queries=[saved]};
        var desk=f.App.Settings.Dashboard;
        desk.PersonalTechnician="";
        f.App.Settings.Queries.Queries=[saved.Copy()];
        var metric=new DashboardWidgetSettings{Id="11111111111111111111111111111111",SourceKey="query:"+Id};
        var dist=new DashboardWidgetSettings{Id="22222222222222222222222222222222",SourceKey="query-group:"+Id,Title="Par état",Kind="distribution",Hidden=true,TopCount=3};
        desk.Layout.Boards=[new DashboardBoardSettings{Id="main",Name="Suivi du service",Widgets=[metric,dist]}];
        desk.PersonalLayout.Boards=[new DashboardBoardSettings{Id="personal",Name="Mes dossiers",Widgets=[metric.Copy()]}];
        var calls=new List<object>();var sources=new List<object>();
        void Load(bool enriched)
        {
            var places=enriched?CityDetectionService.Enrich(data,cities,desk):null;
            var d=places?.Data??data;
            if(enriched&&places?.Applied!=true)throw new InvalidDataException("Missing geography");
            var snapshot=new SnapshotDocument{Data=d,Dashboard=SessionFixture.MappingA(),
                Queries=lib.Copy(),Cities=cities.Copy(),LocationEvidence=SnapshotLocationEvidence.Capture(d,places)};
            f.App.LoadSessionFixture(d,snapshot);
            sources.Add(new{d.Headers,d.Rows,d.Complete,d.ExtractedAt,nativeWidth=data.Headers.Count,
                states=places?.Matches.Select(m=>(int)m.State).ToArray()});
        }
        var issued=new List<string>();
        async Task Call(string op,JsonObject input,string role="tech")
        {
            var rev=f.App.Revision;
            if(!input.ContainsKey("revision"))input["revision"]=rev;
            var actual=input.DeepClone().AsObject();
            if(input["runId"] is JsonNode label&&int.TryParse(label.ToString(),out var i))actual["runId"]=issued[i];
            Profile(role);f.Events.Clear();
            JsonObject? output=null;var error="";
            try{output=JsonSerializer.SerializeToNode(await f.Call(op,actual),Json)!.AsObject();}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {error=e.Message;}
            finally{Profile("tech");}
            if(output?["runId"] is JsonNode n)
            {
                var id=n.GetValue<string>();
                if(!Guid.TryParseExact(id,"N",out var guid)||guid==Guid.Empty||issued.Contains(id))throw new InvalidDataException("Invalid calculation id");
                output["runId"]=issued.Count;
                issued.Add(id);
            }
            if(f.App.Revision!=rev||f.Events.Any(e=>e.Name is "session.changed" or "settings.changed"))
                throw new InvalidDataException("Query altered the profile");
            calls.Add(new{op,role,source=sources.Count-1,revision=rev,input,output,error});
        }
        async Task Preview(SavedQuery q,int[] rows,object? parameters=null,bool compare=false,string role="tech")
        {
            var a=JsonSerializer.SerializeToNode(new{query=q,compareSaved=compare,parameters=parameters??new{}},Json)!.AsObject();
            var before=issued.Count;
            await Call("queries.preview",a,role);
            if(issued.Count==before)return;
            foreach(var r in rows)await Call("queries.explain",new JsonObject{["rowIndex"]=r,["runId"]=before},role);
        }
        SavedQuery New(string name)=>new(){Id=Other,Name=name,Category="Exercices"};
        QueryCondition Rule(string field,string op,string value,string source="literal")=>
            new(){Field=field,Operator=op,Value=value,ValueSource=source};
        Load(false);
        var basic=New("Toutes les lignes");
        await Preview(basic,[] ,role:"user");
        await Preview(basic,[0,6,-1],role:"admin");
        await Call("queries.explain",new JsonObject{["rowIndex"]=0,["runId"]="inconnu"});
        await Call("queries.explain",new JsonObject{["rowIndex"]=0,["runId"]=0},"user");
        await Call("queries.preview",new JsonObject{["revision"]=0,["query"]=JsonSerializer.SerializeToNode(basic,Json)});
        await Preview(basic,[],compare:true);
        var test=New("Bornes et statut");
        test.Parameters=[new(){Key="seuil",Label="Seuil de coût",Type="number",DefaultValue="5"}];
        test.Conditions=[Rule("column:Coût","number-gt","seuil","parameter"),Rule("role:title","contains","beta"),Rule("role:status","equals","Clos")];
        test.ConditionExpression="(1 OR 2) AND NOT 3";
        await Preview(test,[0,1,2,3,4],new{seuil=" 10 "});
        await Call("queries.explain",new JsonObject{["rowIndex"]=0,["runId"]=0});
        foreach(var value in new[]{"","pas un nombre",new string('x',501)})await Preview(test,[0],new{seuil=value});
        var bounds=New("Lecture des intervalles");
        bounds.Conditions=[new(){Field="column:Coût",Operator="number-between",Value="0",Value2Source="field",Value2="column:Plafond"}];
        await Preview(bounds,[0,3,4,5]);
        bounds.Conditions[0].Value="8";bounds.Conditions[0].Value2Source="literal";bounds.Conditions[0].Value2="1";
        await Preview(bounds,[0]);
        bounds.Conditions=[new(){Field="column:Début",Operator="date-outside",Value="01/10/2026",Value2="22/10/2026"}];
        await Preview(bounds,[0,2,4]);
        bounds.Conditions[0].Value2="impossible";await Preview(bounds,[1]);
        var calc=New("Coût calculé");calc.Aggregate="sum";calc.AggregateField="calc:fraction";
        calc.ComputedFields=[new(){Key="fraction",Label="Coût relatif",Function="divide",Field="column:Coût",OtherField="column:Plafond",Unit="pts"}];
        calc.Conditions=[Rule("calc:fraction","number-gt","1")];
        await Preview(calc,[0,3,4]);
        var text=New("Formules texte");
        text.ComputedFields=[new(){Key="nom",Label="Nom",Function="lower",Field="role:title"},
            new(){Key="lib",Label="Libellé",Function="concat",Field="calc:nom",Constant=" / ",OtherField="role:status"},
            new(){Key="taille",Label="Longueur",Function="length",Field="role:title"}];
        text.Conditions=[Rule("calc:lib","starts-with","alpha"),Rule("calc:taille","number-gte","5"),Rule("role:title","empty","ignoré")];
        text.ConditionExpression="(1 AND 2) OR 3";await Preview(text,[0,3,4]);
        var dates=New("Délais");
        dates.ComputedFields=[new(){Key="jours",Label="Écart",Function="days-between",Field="column:Début",OtherField="column:Fin",Unit="j"}];
        dates.Conditions=[Rule("calc:jours","number-gt","0")];await Preview(dates,[0,1,2]);
        foreach(var field in new[]{"column:Zone","column:Absent","role:requester"}){
            var q=New("Entrée indisponible");
            q.Conditions=[Rule(field,"not-empty","")];await Preview(q,[0]);
        }
        foreach(var aggregate in new[]{"count","percent","sum","average","median","percentile","min","max","distinct"}){
            var q=New("Agrégat "+aggregate);q.Aggregate=aggregate;q.Percentile=75;
            if(aggregate is not ("count" or "percent"))q.AggregateField=aggregate=="distinct"?"role:status":"column:Coût";
            if(aggregate=="percent")q.Conditions=[Rule("column:Coût","number-gt","3")];
            await Preview(q,[]);
        }
        var absent=New("Aucune valeur");absent.Aggregate="average";absent.AggregateField="column:Coût";
        absent.Conditions=[Rule("role:title","equals","zzz")];await Preview(absent,[0]);
        var active=New("Actifs");active.BaseProbe="active";active.Conditions=[Rule("role:title","contains","a")];
        await Preview(active,[0,1]);
        var changed=saved.Copy();changed.Name="Version adaptée";changed.Conditions=[Rule("role:title","contains","alpha")];
        await Preview(changed,[0,2],compare:true);
        changed.GroupBy="";await Preview(changed,[],compare:true);
        var where=New("Villes");where.BaseProbe="city-matched";await Preview(where,[0]);
        var old=issued.Count-1;
        Load(true);
        await Call("queries.explain",new JsonObject{["rowIndex"]=0,["runId"]=old});
        foreach(var probe in new[]{"city-matched","city-unmatched","city-ambiguous","city-no-title"}){
            where.BaseProbe=probe;await Preview(where,[0,2,3,4]);
        }
        // Exercise the full public population catalogue on one frozen source.
        // QueryService must retain actual row identity, including duplicate or unusable IDs.
        data=SessionFixture.Data();
        data.Headers=["ID","Titre","Statut","Priorité","Urgence","Impact","Type","Ouverture",
            "Dernière modification","Date de résolution","Date de clôture","Échéance","Technicien","Groupe","Demandeur","Catégorie"];
        data.Rows=[
            ["1","Alpha","Nouveau","Majeure","4","5","Incident","01/09/2026","10/09/2026","","","22/10/2026 08:00","","","",""],
            ["2","Beta","En cours (planifié)","Haute","2","Haut","1","13/10/2026","18/10/2026","","","19/10/2026","","Nord","ZA","Écran"],
            ["1","Alpha et Beta","En attente","Très haute","5","Moyen","Demande","01/09/2026","01/10/2026","","","10/10/2026","Axel; Zoé","Sud","ZB","Copieur"],
            ["4","Sans ville","En cours (attribué)","3","3","3","2","01/10/2026","21/10/2026","","","22/10/2026 11:00","Zoé","Sud","ZC","Copieur"],
            ["5","","Nouveau","3","4","2","Request","02/10/2026","01/10/2026","","","23/10/2026 08:55","Axel","Nord","","Écran"],
            ["6","Alpha","Résolu","","","","Incident","01/10/2026","05/10/2026","05/10/2026","","","","","","Réseau"],
            ["7","Suite","Résolu","","","","","15/10/2026","20/10/2026","","","","","","",""],
            ["8","Fin","Clos","","","","","15/10/2026","21/10/2026","19/10/2026","21/10/2026","","","","",""],
            ["9","Écart","Inconnu","","","","","30/10/2026","illisible","","","","","","",""],
            ["abc","Sans date","En attente","","","","","illisible","20/10/2026","","","","","Sud","",""]];
        data.ExpectedTotal=data.Rows.Count;
        data.SourceUrl=data.Provenance.RequestedUrl="https://queries.invalid/glpi/front/ticket.php";
        data.Provenance.SourceKind="browser";
        data.Provenance.RunId="22222222222222222222222222222222";
        Load(true);
        var probes=QueryService.BaseProbes;
        if(probes.Count!=52)throw new InvalidDataException("Unexpected population catalogue");
        foreach(var probe in probes)
        {
            var sample=New("Population "+probe.Key);sample.BaseProbe=probe.Key;
            await Preview(sample,[0,2]);
        }
        var people=New("Affectations multiples");people.Aggregate="distinct";people.AggregateField="role:assignee";
        people.Conditions=[Rule("role:assignee","in","ZOÉ;Autre")];
        await Preview(people,[0,2,3]);
        if(issued.Count<20)throw new InvalidDataException("Expected successful evaluations");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{sources,calls,saved,layout=desk.Layout.Boards,personal=desk.PersonalLayout.Boards},Json));
    }
}
