using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// One disposable archive per scenario, local personal preferences only.
// The comparison omits the location and serialization of the live store.
internal static class Workload
{
    const string Get = "workplace.technicians.get", Rows = "workplace.technicians.rows";
    const string Read = "workplace.technicians.preference", Save = "workplace.technicians.save";
    static JsonSerializerOptions Json => PilotApplication.Json;

    public static async Task Run(string path)
    {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        var cases = new List<object>();
        foreach (var mode in new[] {"standard", "noAssignment", "noStatus", "noDates", "unknown", "empty", "noSource"})
        {
            await using var f = new SessionFixture(loadResult: false);
            var root = Path.GetFullPath(f.Root);
            if (!string.Equals(AppPaths.TestDataRoot, root, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot), root, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile), Path.Combine(root, "settings.json"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The workload probe requires a disposable session");
            var local = Path.Combine(root, "technician-preferences.json");
            if (File.Exists(local)) throw new InvalidDataException("Expected a new local preference store");
            string[] roles = ["id","status","assignee","created","updated","due","priority","title"];
            string[] headers = ["ID","Statut","Techniciens","Ouverture","Modification","Échéance","Priorité","Titre"];
            string[][] rows = [
                ["12","Nouveau","Éva Test;ÉVA TEST | Jo","01/09/2026 09:00","10/10/2026 09:00","20/10/2026 09:00","Haute","A"],
                ["9","En attente","éva   test","01/10/2026 09:00","01/09/2026","12/10/2026","2","B"],
                ["9","En cours (Attribué)","Jo<br/>Éva Test","01/10/2026 09:00","21/10/2026 09:00","23/10/2026 09:00","Majeure","C"],
                ["7","Résolu","Jo","","","","4","D"],
                ["10","Clos","Léo","","","","","E"],
                ["11","Indéterminé","Sam","","","","","F"],
                ["15","Nouveau","Aucun","01/01/2026","","","Très basse","G"],
                ["16","Nouveau","","","","","","H"],
                ["18","Nouveau","Éva Test","23/10/2026","31/02/2026","?","?","I"],
                ["19","En cours (Planifié)","Jo","22/09/2026 09:00","15/10/2026 09:00","22/10/2026 09:00","3","J"]
            ];
            if (mode == "empty") rows = [];
            if (mode == "unknown") foreach (var row in rows) row[1] = "?";
            int[] omit = mode switch {
                "noAssignment" => [2], "noStatus" => [1], "noDates" => [3,4,5,6], _ => []
            };
            var keep = Enumerable.Range(0, headers.Length).Except(omit).ToArray();
            var data = SessionFixture.Data();
            data.Headers.Clear(); data.Headers.AddRange(keep.Select(i => headers[i]));
            data.Rows.Clear(); data.Rows.AddRange(rows.Select(row => keep.Select(i => row[i]).ToArray()));
            var dashboard = f.App.Settings.Dashboard;
            var mappings=keep.ToDictionary(i => roles[i], i => headers[i]);
            dashboard.ColumnMappings=mappings;
            dashboard.PersonalTechnician="ÉVA TEST";
            f.App.Settings.Sources.Single(s => s.Id == SessionFixture.ProfileA).Capture(f.App.Settings);
            if (mode!="noSource")
            {
                var archive = new SnapshotDocument { Data=data, Dashboard=dashboard, Cities=new(), Queries=QueryLibrarySettings.CreateDefault() };
                f.App.LoadSessionFixture(data, archive);
                if (!f.App.IsHistorical) throw new InvalidDataException("A fixed archive clock is required");
            }
            f.App.UseOperatorFixture("tech");
            long revision=f.App.Revision;
            var calls=new List<object>();
            string Prefs() => JsonSerializer.Serialize(TechnicianPreferences.Load(local).Technicians,Json);
            async Task Step(string op, object args, string role="tech", bool stale=false)
            {
                var input=JsonSerializer.SerializeToNode(args,Json)!.AsObject();
                if (op==Get || op==Rows || stale) input["revision"]=revision+(stale?1:0);
                if (op==Get && input["date"] is null) input["date"]="2026-10-22";
                var before=Prefs();
                var error="";
                JsonElement? result=null;
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                try { result=await f.Call(op,input); }
                catch(Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
                {
                    error=e.Message;
                }
                finally { f.App.UseOperatorFixture("tech"); }
                var changed=before!=Prefs();
                var events=f.Events.Where(e=>e.Name=="technicians.changed").Select(e=>e.Data).ToArray();
                if (f.App.Revision!=revision || (op!=Save || error!="") && (changed || events.Length>0))
                    throw new InvalidDataException("A read or refusal had a side effect");
                if (op==Save && error=="")
                {
                    var key=result!.Value.GetProperty("key").GetString()!;
                    var saved=TechnicianPreferences.Load(local).Get(key);
                    if (JsonSerializer.Serialize(saved,Json)!=result.Value.GetProperty("preference").GetRawText())
                        throw new InvalidDataException("Local preference failed round-trip");
                }
                calls.Add(new {op, args=input, role, error, result, changed, events});
            }
            var who=new {technicianKey="  éva  Test  "};
            var value=new {technicianKey="Jo", preference=new {
                favorite=true, activeTarget=4, dailyCapacityMinutes=450, estimatedTicketMinutes=60,
                notes="  Ligne A\r\nLigne B  ", availabilityNote="  Fictif  ",
                skills=new[]{" Réseau ","réseau","Postes"},primaryTerritories=new[]{"Nord"},backupTerritories=new[]{"Sud"},
                unavailableFrom="2026-10-23",unavailableUntil="2026-10-24"
            }};
            await Step(Get,new {});
            await Step(Rows,new {measure="unassigned"});
            await Step(Rows,new {technicianKey="Éva Test", measure="active", pageSize=2});
            if (mode=="standard")
            {
                foreach (var metric in new[]{"total","active","pending","high","overdue","old","stale","soon"})
                    await Step(Rows,new {who.technicianKey,measure=metric});
                foreach (var metric in new[]{"assigned","multiple"}) await Step(Rows,new {measure=metric});
                await Step(Rows,new {technicianKey="jo", pageSize=2, page=1});
                await Step(Rows,new {technicianKey="Sam",measure="old"});
                await Step(Rows,new {measure="total"});
                await Step(Rows,new {technicianKey="Jo",measure="other"});
                await Step(Rows,new {technicianKey="inconnu"});
                await Step(Rows,new {measure="assigned", pageSize=0});
                await Step(Get,new {page=-1});
                await Step(Get,new {date="31/02/2026"});
                await Step(Get,new {search="EVA"});
                await Step(Get,new {pageSize=2,page=1});
                await Step(Get,new {favorites=true});
                await Step(Get,new {},stale:true);
                await Step(Rows,who,stale:true);
                foreach(var op in new[]{Get,Rows,Read,Save}) await Step(op,value,"user");
                await Step(Read,who);
                await Step(Read,new {technicianKey=" "});
                await Step(Save,who);
                await Step(Save,new {technicianKey="Jo",preference=new {activeTarget=0}});
                await Step(Save,new {technicianKey="Jo",preference=new {dailyCapacityMinutes=1441}});
                await Step(Save,new {technicianKey="Jo",preference=new {notes="A\u0001B"}});
                await Step(Save,new {technicianKey="Jo",preference=new {skills=new[]{"A\tB"}}});
                await Step(Save,value,stale:true);
                await Step(Read,new {technicianKey="JO"});
                await Step(Get,new {favorites=true});
                await Step(Get,new {date="2026-10-23",pageSize=1});
                await Step(Save,new {technicianKey="Jo",preference=new {}});
                await Step(Read,new {technicianKey="Jo"});
            }
            if (mode=="noSource")
            {
                await Step(Read,who);
                await Step(Save,value);
                await Step(Read,new {technicianKey="jo"});
            }
            cases.Add(new {mode,data.Headers,data.Rows,data.ExtractedAt,mappings,revision,dashboard.PersonalTechnician,
                dashboard.StaleDays,dashboard.OldDays,dashboard.DueSoonHours,calls});
        }
        await using var target = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new {cases},Json);
    }
}
