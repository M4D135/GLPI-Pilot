using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class TechnicianFiles
{
    const string Pick = "workplace.technicians.me";
    const string Export = "workplace.technicians.export";

    public static async Task Run(string path)
    {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        var cases = new List<object>();
        foreach (var mode in new[]{"standard", "empty", "noSource"})
        {
            await using var f = new SessionFixture(loadResult:false);
            var root = Path.GetFullPath(f.Root);
            if (!string.Equals(AppPaths.TestDataRoot, root, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot), root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The export probe requires an isolated test directory");
            var data = SessionFixture.Data();
            data.Headers = new() {"ID", "Statut", "Techniciens", "Échéance", "Priorité", "Titre"};
            data.Rows = new() {
                new[]{"2","En attente","Éva Test;Zélie","20/10/2026","Haute","Titre fictif"},
                new[]{"1","Nouveau","Jo;Zélie","01/10/2026","Normale","Autre ticket"},
                new[]{"3","Clos","Jo","","Haute","Déjà clos"},
                new[]{"7","Indéterminé","=FICTIF","","","Essai"},
                new[]{"8","Nouveau","Jo;Jo","01/01/2027","Majeure","Dernier"}
            };
            if(mode=="empty") data.Rows.Clear();
            var dashboard=f.App.Settings.Dashboard;
            var mappings=new[]{"id","status","assignee","due","priority","title"}.Zip(data.Headers).ToDictionary(p=>p.First,p=>p.Second);
            dashboard.ColumnMappings=mappings;
            dashboard.PersonalTechnician="";
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            if(mode!="noSource"){
                var archive=new SnapshotDocument{Data=data,Dashboard=dashboard,Cities=new(),Queries=QueryLibrarySettings.CreateDefault()};
                f.App.LoadSessionFixture(data,archive);
            }
            f.App.UseOperatorFixture("tech");
            var start=f.App.Revision;
            var calls=new List<object>();
            async Task Step(string op, object args, bool cancel=false, string role="tech", bool stale=false)
            {
                var input=JsonSerializer.SerializeToNode(args)!.AsObject();
                if(op==Export) input["revision"]=f.App.Revision+(stale?1:0);
                var output=Path.Combine(root,$"equipe-{calls.Count}.csv");
                f.Host.SavePath=cancel?null:output;
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                JsonElement? result=null;
                var error="";
                try{result=await f.Call(op,input);}
                catch(Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException){error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                var csv=File.Exists(output)?System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(output)):null;
                if((cancel||error.Length>0||op!=Export)&&csv!=null) throw new InvalidDataException("Unexpected file");
                var events=f.Events.Select(v=>v.Name).Where(x=>x is "session.changed" or "settings.changed" or "calendar.changed" or "workplace.changed").ToArray();
                calls.Add(new{op,input,role,result,error,cancel,csv,events,delta=f.App.Revision-start,identity=f.App.Settings.Dashboard.PersonalTechnician});
            }
            var date=new{date="2026-10-22"};
            var who=new{technicianKey="  jo  "};
            await Step(Export,date);
            await Step(Pick,who);
            if(mode=="standard"){
                await Step(Pick,who);
                await Step(Pick,new{technicianKey="Inconnu"});
                await Step(Pick,new{technicianKey=""});
                await Step(Pick,who,role:"user");
                await Step(Pick,new{technicianKey="Éva Test"});
                await Step(Export,date,role:"user");
                await Step(Export,date,cancel:true);
                await Step(Export,date,stale:true);
                await Step(Export,new{date="31/02/2026"});
                await Step("workplace.technicians.save",new{technicianKey="Jo",preference=new{favorite=true,activeTarget=4,dailyCapacityMinutes=450,unavailableFrom="2026-10-23",unavailableUntil="2026-10-24"}});
                await Step(Export,date);
                await Step(Export,new{date="2026-10-23"});
            }
            cases.Add(new{mode,data.Headers,data.Rows,data.ExtractedAt,mappings,revision=start,calls});
        }
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new{cases},new JsonSerializerOptions(PilotApplication.Json){ WriteIndented=true,NewLine="\n" }));
    }
}
