using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Overview
{
    const string Get="workplace.overview", Rows="workplace.overview.rows", Outages="workplace.day.outages";
    const string Home="https://overview.invalid/glpi/";
    static JsonSerializerOptions Json => PilotApplication.Json;

    public static async Task Run(string path)
    {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        var cases = new List<object>();
        foreach (var mode in new[]{"browser","file","noStatus","noAssignment","unclassified","partial","empty","noSource"})
        {
            await using var f = new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if (!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The overview probe requires a disposable session");
            string[] roles=["id","title","status","assignee","group","priority","created","updated","due","location","description",""];
            string[] headers=["ID","Titre","Statut","Attribution","Groupe","Priorité","Ouverture","Modification","Échéance","Lieu","Description","Service concerné"];
            string[][] rows=[
                ["10","Portail inaccessible 503","Nouveau","Ana;Jo","Nord","Haute","22/10/2026 08:25","22/10/2026 08:30","22/10/2026 08:55","Paris","Connexion lente ; erreur 503","Courrier"],
                ["11","Portail lent","En attente","Ana","Nord","Haute","22/10/2026 07:30","22/10/2026 08:00","21/10/2026","PARIS","Panne 503 ; erreur 503","COURRIER"],
                ["12","Portail en panne","Inconnu","Cam","Sud","Basse","22/10/2026 08:30","","","Paris","503, lenteurs et panne","Courrier"],
                ["13","Portail inaccessible","Nouveau","Jo","Nord","Basse","22/10/2026 07:00","","","Paris","503","Courrier"],
                ["14","Bureau bloqué","Nouveau","","Sud","Très haute","22/10/2026","","","Aucun","Impression | identifiants","Postes"],
                ["15","Bureau instable","Nouveau","Aucun","Sud","3","22/10/2026","","","N/A","Imprimer et authentification","Postes"],
                ["16","Bureau indisponible","Nouveau","Bob","Nord","2","22/10/2026","","","","Imprimer, login","postes"],
                ["17","Ancien poste","En cours (Attribué)","Jo","Nord","4","01/08/2026","02/09/2026","20/10/2026","Paris","INTERNE","Courrier"],
                ["18","Clôture","Clos","Bob","Sud","5","22/10/2026 07:45","","","Paris","INTERNE","Courrier"],
                ["19","Doublon","Nouveau","Ana","Sud","2","22/10/2026 07:45","","","Paris","INTERNE","Courrier"],
                ["19","Doublon","Nouveau","Bob","Nord","3","22/10/2026 07:45","","","Paris","INTERNE","Courrier"],
                ["","Sans ID","Résolu","Sam","Sud","","","","","","INTERNE",""],
                ["24","À revoir","Nouveau","","Nord","?","15/10/2026","12/10/2026","valeur invalide","Paris","INTERNE",""],
                ["25","Horloge","Nouveau","Jo","Sud","1","23/10/2026","","","Paris","INTERNE","Courrier"]
            ];
            if (mode=="empty") rows=[];
            if (mode=="unclassified") foreach (var row in rows) row[2]="?";
            if (mode=="partial") rows=rows.Take(4).ToArray();
            int[] omit=mode switch { "noStatus"=>[2,11], "noAssignment"=>[3,5,6,7,8], _=>[] };
            var keep=Enumerable.Range(0,headers.Length).Except(omit).ToArray();
            var data=SessionFixture.Data();
            data.Headers.Clear(); data.Headers.AddRange(keep.Select(i=>headers[i]));
            data.Rows.Clear(); data.Rows.AddRange(rows.Select(row=>keep.Select(i=>row[i]).ToArray()));
            if(mode=="partial"){ data.Complete=false; data.ExpectedTotal=12; }
            var dashboard=f.App.Settings.Dashboard;
            var mappings=keep.Where(i=>roles[i]!="").ToDictionary(i=>roles[i],i=>headers[i]);
            dashboard.ColumnMappings=mappings;
            dashboard.PersonalTechnician=mode=="noAssignment" ? "" : "ANA";
            f.App.Settings.PortalUrl=Home+"front/ticket.php";
            data.Provenance.SourceKind=mode=="file"?"file":"browser";
            data.Provenance.RequestedUrl=data.SourceUrl=mode=="file"?"":f.App.Settings.PortalUrl;
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            if(mode!="noSource")
            {
                var archive=new SnapshotDocument{Data=data,Dashboard=dashboard,Cities=new(),Queries=QueryLibrarySettings.CreateDefault()};
                f.App.LoadSessionFixture(data,archive);
                if(!f.App.IsHistorical) throw new InvalidDataException("A fixed archive clock is required");
            }
            f.App.UseOperatorFixture("tech");
            var revision=f.App.Revision;
            var calls=new List<object>();
            var selections=new List<string>();
            // Store only the index in the sequence of successful computations.
            // Session selection handles are generated and kept in memory.
            async Task Step(string op,object args,string role="tech",int? useSelection=null)
            {
                var input=JsonSerializer.SerializeToNode(args,Json)!.AsObject();
                var request=input.DeepClone().AsObject();
                if(useSelection is int n)
                    request["token"]=n<0 || n>=selections.Count ? "obsolete" : selections[n];
                f.App.UseOperatorFixture(role);
                string error="";
                JsonObject? result=null;
                int? produced=null;
                try { result=JsonSerializer.SerializeToNode(await f.Call(op,request),Json)!.AsObject(); }
                catch(Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
                {
                    error=e.Message;
                }
                finally { f.App.UseOperatorFixture("tech"); }
                if(result?["token"] is JsonNode handle)
                {
                    var value=handle.GetValue<string>();
                    if(!Guid.TryParseExact(value,"N",out _) || selections.Contains(value))
                        throw new InvalidDataException("Expected a fresh overview selection");
                    produced=selections.Count;
                    selections.Add(value);
                    result.Remove("token");
                }
                if(f.App.Revision!=revision || (result?.ToJsonString().Contains("INTERNE",StringComparison.Ordinal)??false))
                    throw new InvalidDataException("Unexpected change or private description in the result");
                calls.Add(new{op,input,role,useSelection,produced,result,error});
            }
            await Step(Rows,new{key="active"},useSelection:-1);
            await Step(Get,new{});
            await Step(Outages,new{revision});
            await Step(Rows,new{key="active"},useSelection:0);
            if(mode=="browser")
            {
                foreach(var key in new[]{"high","overdue","stale","old","pending","unassigned","absent",new string('a',31)})
                    await Step(Rows,new{key},useSelection:0);
                await Step(Get,new{mine=true});
                await Step(Rows,new{key="active"},useSelection:0);
                await Step(Rows,new{key="active"},useSelection:1);
                await Step(Get,new{technicianKeys=new[]{"@unassigned"}});
                await Step(Get,new{focusKeys=new[]{"group:Nord"},technicianKeys=new[]{"JO","ANA"}});
                await Step(Get,new{focusKeys=new[]{"group:Inconnu"}});
                await Step(Get,new{focusKeys=new[]{"team:absente"}});
                await Step(Get,new{technicianKeys=Enumerable.Repeat("JO",65).ToArray()});
                await Step(Get,new{technicianKeys=new[]{"ana"}});
                await Step(Get,new{mine=true,technicianKeys=new[]{"JO"},indices=new[]{3},statusScope="completed"});
                await Step(Rows,new{key="high"},useSelection:selections.Count-1);
                await Step(Outages,new{revision=revision+1});
                await Step(Outages,new{});
                foreach(var op in new[]{Get,Rows,Outages})
                    await Step(op,new{revision,key="active"},"user",op==Rows?selections.Count-1:null);
            }
            if(mode=="noAssignment")
            {
                await Step(Get,new{mine=true});
                await Step(Get,new{technicianKeys=new[]{"ANA"}});
            }
            cases.Add(new{mode,home=Home,data.Headers,data.Rows,data.ExtractedAt,data.Complete,data.ExpectedTotal,
                mappings,revision,dashboard.PersonalTechnician,dashboard.StaleDays,dashboard.OldDays,dashboard.DueSoonHours,calls});
        }
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{cases},Json);
    }
}
