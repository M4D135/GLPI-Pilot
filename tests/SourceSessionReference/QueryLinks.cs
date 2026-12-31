using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class QueryLinks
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
        var runs=new HashSet<string>();
        var scenes=new List<object>();
        foreach(var mode in new[]{"active","away","nomap","noCities"})
        {
            var data=SessionFixture.Data();
            data.Headers=["ID","Titre","Statut","Technicien","Groupe","Date d'ouverture","Catégorie","Coût"];
            data.Rows=[
                ["71","Alpha","Nouveau","Zoé Nord","Nord","01/10/2026","Matériel > Écran","5"],
                ["72","Beta","Clos","Zoé Nord; Lise","Sud","18/10/2026","Bureau","1"],
                ["73","Beta et Alpha","En attente","Lise | Zoé Nord","Nord","illisible","Matériel > Câble","12"],
                ["74","Alpha","En cours (attribué)","Zoé   Nord","Sud","21/10/2026","Bureau",""],
                ["75","Beta","En attente","Autre","Sud","19/10/2026","Matériel","7"],
                ["76","Alpha","Nouveau","","Sud","01/11/2026","Matériel","2"],
                ["77","","Nouveau","Zoé Nord","Nord","","Matériel > Écran","10"]];
            if(mode=="nomap")data.Headers[3]="Sans rôle";
            data.SourceUrl=data.Provenance.RequestedUrl="https://queries.invalid/glpi/front/ticket.php";
            data.Provenance.SourceKind="browser";
            data.Provenance.RunId="33333333333333333333333333333333";
            data.ExpectedTotal=data.Rows.Count;
            var cities=f.App.Settings.Cities;
            cities.Enabled=true; cities.TitleColumn="Titre";
            cities.Cities=[new CityDefinition{Id=Id,Name="Alpha"},new CityDefinition{Id=Other,Name="Beta"}];
            var saved=new SavedQuery{Id=Id,Name="Coûts et villes",GroupBy="role:status"};
            var dashboard=f.App.Settings.Dashboard;
            dashboard.PersonalTechnician=mode=="away"?"Absent":"ZOÉ NORD";
            f.App.Settings.Queries.Queries=[saved.Copy()];
            DashboardScopeFilter Metric(string key,bool exclude=false)=>new(){Kind="metric",SourceKey=key,Exclude=exclude};
            DashboardScopeFilter Distribution(string key,string value,bool branch=false)=>new(){Kind="distribution",SourceKey=key,Value=value,IncludeDescendants=branch};
            DashboardScopeFilter Dates(string key,bool exclude)=>new(){Kind="date",SourceKey=key,Value="2026-10-15",Value2="2026-10-20",Exclude=exclude};
            var nextId=100;
            DashboardWidgetSettings W(string title,bool groups,params DashboardScopeFilter[] filters)=>new(){
                Id=(++nextId).ToString("x32",CultureInfo.InvariantCulture),Title=title,
                Kind=groups?"distribution":"metric",TopCount=4,SourceKey=(groups?"query-group:":"query:")+Id,Filters=filters.ToList()
            };
            var board=new DashboardBoardSettings{Id="plant",Name="Interventions",Filters=[Metric("active")],Widgets=[
                W("Lignes actives",false),W("Ville unique",true,Metric("city-matched")),
                W("Sélection Nord",true,Distribution("group","Nord")),
                W("Hors plage",false,Dates("created",true)),
                W("Plage",false,Dates("created",false)),
                W("Branche",false,Distribution("category","Matériel",true)),
                W("Disponibilité",false,Metric("high")),W("Colonne de date absente",true,Dates("resolved",false)),
                W("Dépendance",false,Metric("query:"+Id)),W("Dépendance groupée",false,Distribution("query-group:"+Id,"Nouveau"))]};
            var mine=new DashboardBoardSettings{Id="perso",Name="Mon périmètre",Widgets=[
                W("Mes dossiers",false),W("Mes affectations",true,Metric("active")),
                W("Mes villes",true,Metric("city-matched")),W("Dates",false,Dates("created",true))]};
            dashboard.Layout.Boards=[board]; dashboard.Layout.ActiveBoardId=board.Id;
            dashboard.PersonalLayout.Boards=[mine]; dashboard.PersonalLayout.ActiveBoardId=mine.Id;
            var places=mode=="noCities"?null:CityDetectionService.Enrich(data,cities,dashboard);
            var d=places?.Data??data;
            if(places!=null&&!places.Applied)throw new InvalidDataException("Missing geography");
            var snapshot=new SnapshotDocument{Data=d,Dashboard=SessionFixture.MappingA(),
                Queries=new QueryLibrarySettings{Queries=[saved.Copy()]},Cities=cities.Copy(),LocationEvidence=SnapshotLocationEvidence.Capture(d,places)};
            f.App.LoadSessionFixture(d,snapshot);
            var calls=new List<object>();
            var identity=dashboard.PersonalTechnician;
            async Task Preview(SavedQuery q,string role)
            {
                var revision=f.App.Revision;
                var input=new{revision,query=q,compareSaved=true,parameters=new{seuil="4"}};
                Profile(role);f.Events.Clear();
                JsonObject? output=null;var error="";
                try{output=JsonSerializer.SerializeToNode(await f.Call("queries.preview",input),Json)!.AsObject();}
                catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
                {error=e.Message;}
                finally{Profile("tech");}
                if(output is not null)
                {
                    var id=output["runId"]!.GetValue<string>();
                    if(!Guid.TryParseExact(id,"N",out var guid)||guid==Guid.Empty||!runs.Add(id))throw new InvalidDataException("Invalid calculation id");
                    output["runId"]=runs.Count-1;
                    if(output["comparison"]?["linked"]?.GetValue<int>()!=board.Widgets.Count+mine.Widgets.Count)throw new InvalidDataException("Expected all dependencies");
                }
                if(f.App.Revision!=revision||f.Events.Any(e=>e.Name is "session.changed" or "settings.changed")||dashboard.PersonalTechnician!=identity)
                    throw new InvalidDataException("Query altered the profile");
                calls.Add(new{role,input,output,error});
            }
            var changed=saved.Copy();changed.Name="Coûts modifiés";
            changed.Parameters=[new(){Key="seuil",Label="Seuil",Type="number",DefaultValue="8"}];
            changed.Conditions=[new(){Field="column:Coût",Operator="number-gt",ValueSource="parameter",Value="seuil"}];
            await Preview(changed,"tech");
            var sum=changed.Copy();sum.Aggregate="sum";sum.AggregateField="column:Coût";sum.GroupBy="";
            await Preview(sum,"admin");
            var byCity=saved.Copy();byCity.BaseProbe="city-matched";byCity.GroupBy="role:group";
            await Preview(byCity,"tech");
            scenes.Add(new{mode,d.Headers,d.Rows,d.Complete,d.ExtractedAt,nativeWidth=data.Headers.Count,
                states=places?.Matches.Select(m=>(int)m.State).ToArray(),saved,calls,
                desk=new{personalTechnician=identity,layout=new{boards=new[]{board}},personalLayout=new{boards=new[]{mine}}}});
        }
        if(runs.Count!=12)throw new InvalidDataException("Expected twelve previews");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(scenes,Json));
    }
}
