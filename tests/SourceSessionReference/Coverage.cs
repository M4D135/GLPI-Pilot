using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Real 6.4 handlers in an isolated profile with a fixed calculation clock.
// Only the invented inputs and the two read-only command responses are kept.
internal static class Coverage
{
    const string Matrix = "workplace.technicians.coverage", Relief = "workplace.technicians.relief";
    const string Home = "https://coverage.invalid/glpi/";
    const string Date = "2026-10-22";
    static JsonSerializerOptions Json => PilotApplication.Json;

    public static async Task Run(string path, Func<SessionFixture,string,string,List<object>,Task>? scenario=null)
    {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        var cases = new List<object>();
        foreach (var mode in new[] {"browser", "file", "noAssignment", "noStatus", "noSkills", "noSource"})
        {
            await using var f = new SessionFixture(loadResult: false);
            var root = Path.GetFullPath(f.Root);
            if (!string.Equals(AppPaths.TestDataRoot, root, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot), root, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile), Path.Combine(root, "settings.json"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The coverage probe requires a disposable session");
            var local = Path.Combine(root, "technician-preferences.json");
            if (File.Exists(local)) throw new InvalidDataException("Expected a new local preference store");
            string[] roles = ["id","status","assignee","priority","due","category","location","title"];
            string[] headers = ["ID","Statut","Attribution","Priorité","Échéance","Catégorie","Lieu","Titre"];
            string[][] rows = [
                ["12","Nouveau","Ana;Jo","Haute","","Réseau","Nord","INTERNE"],
                ["13","En cours (Attribué)","Ana","2","20/10/2026","Poste","Sud","INTERNE"],
                ["14","En attente","Ana","2","20/10/2026","Poste","Sud","INTERNE"],
                ["15","Résolu","Ana","Majeure","","Autre","Résolu","INTERNE"],
                ["16","Nouveau","Bob","2","","Poste","Nord","INTERNE"],
                ["17","Inconnu","Cam","Haute","","Réseau","Ouest","INTERNE"],
                ["18","Nouveau","Dan","2","","Réseau","Nord","INTERNE"],
                ["19","Clos","Eve","2","","Poste","Fermé","INTERNE"],
                ["20","Résolu","Flo","2","","Divers","Fermé","INTERNE"],
                ["21","Nouveau","Ana","Haute","","Poste","Doublon","INTERNE"],
                ["21","Nouveau","Bob","Haute","","Poste","Doublon","INTERNE"],
                ["22","En cours (Planifié)","Ana","Haute","","","","INTERNE"],
                ["","Nouveau","Ana","Haute","","Poste","Sans ID","INTERNE"]
            ];
            int[] omit = mode switch { "noAssignment" => [2], "noStatus" => [1], _ => [] };
            var keep = Enumerable.Range(0, headers.Length).Except(omit).ToArray();
            var data = SessionFixture.Data();
            data.Headers.Clear(); data.Headers.AddRange(keep.Select(i => headers[i]));
            data.Rows.Clear(); data.Rows.AddRange(rows.Select(row => keep.Select(i => row[i]).ToArray()));
            var dashboard = f.App.Settings.Dashboard;
            var mappings = keep.ToDictionary(i => roles[i], i => headers[i]);
            dashboard.ColumnMappings = mappings;
            f.App.Settings.PortalUrl = Home + "front/ticket.php";
            data.Provenance.SourceKind = mode == "file" ? "file" : "browser";
            data.Provenance.RequestedUrl = data.SourceUrl = mode == "file" ? "" : f.App.Settings.PortalUrl;
            f.App.Settings.Sources.Single(s => s.Id == SessionFixture.ProfileA).Capture(f.App.Settings);
            if (mode != "noSource")
            {
                var archive = new SnapshotDocument { Data=data, Dashboard=dashboard, Cities=new(), Queries=QueryLibrarySettings.CreateDefault() };
                f.App.LoadSessionFixture(data, archive);
                if (!f.App.IsHistorical) throw new InvalidDataException("A fixed archive clock is required");
            }
            f.App.UseOperatorFixture("tech");
            var seeds = new List<object>();
            async Task Seed(string technicianKey, object preference)
            {
                var args = new { technicianKey, preference };
                await f.Call("workplace.technicians.save",args);
                seeds.Add(args);
            }
            if (mode != "noSource")
            {
                await Seed("ANA",new {
                    primaryTerritories=new[]{"Nord","Sud"}, dailyCapacityMinutes=300, estimatedTicketMinutes=60,
                    unavailableFrom=Date, unavailableUntil="2026-10-23", notes="INTERNE", availabilityNote="INTERNE"
                });
            }
            if (mode is not ("noSource" or "noSkills"))
            {
                await Seed("BOB",new {
                    skills=new[]{"Réseau","Poste"}, backupTerritories=new[]{"nord"}, primaryTerritories=new[]{"Sud"},
                    estimatedTicketMinutes=30,
                    workPeriods=new[]{new {day=4,startMinute=600,endMinute=840,capacityMinutes=180}},
                    capacityDays=new[]{new {date="2026-10-23",morningMinutes=80,afternoonMinutes=0}},
                    categoryEstimates=new[]{
                        new {category="poste",minutes=40,minimumMinutes=30,maximumMinutes=50},
                        new {category="Réseau",minutes=75,minimumMinutes=50,maximumMinutes=90}
                    }
                });
                await Seed("CAM",new {skills=new[]{"Réseau"}, primaryTerritories=new[]{"Nord"}, estimatedTicketMinutes=45, dailyCapacityMinutes=450});
                await Seed("DAN",new {skills=new[]{"Réseau"}, primaryTerritories=new[]{"Nord"}, estimatedTicketMinutes=45, dailyCapacityMinutes=60});
                await Seed("EVE",new {skills=new[]{"poste"}, backupTerritories=new[]{"Sud"}, estimatedTicketMinutes=30, dailyCapacityMinutes=300});
                await Seed("FLO",new {skills=new[]{"Réseau"}, backupTerritories=new[]{"Nord"}, estimatedTicketMinutes=40, dailyCapacityMinutes=0});
                await Seed("JO",new {skills=new[]{"Réseau"}, primaryTerritories=new[]{"Nord"}, estimatedTicketMinutes=20, dailyCapacityMinutes=480});
                await Seed("ZED",new {skills=new[]{"Bureautique"}, primaryTerritories=new[]{"Est"}, dailyCapacityMinutes=300});
            }
            long revision = f.App.Revision;
            var calls = new List<object>();
            if (scenario is not null)
            {
                if (mode is "file" or "browser" or "noSkills")
                {
                    await scenario(f, mode, Home, calls);
                    cases.Add(new {mode,home=Home,data.Headers,data.Rows,data.ExtractedAt,mappings,revision,seeds,calls});
                }
                continue;
            }
            string Prefs() => JsonSerializer.Serialize(TechnicianPreferences.Load(local).Technicians,Json);
            async Task Step(string op, object args, string role="tech", bool stale=false)
            {
                var input = JsonSerializer.SerializeToNode(args,Json)!.AsObject();
                input["revision"] = revision+(stale?1:0);
                if (input["date"] is null) input["date"]=Date;
                var before = Prefs();
                var error = "";
                JsonElement? result = null;
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                try { result=await f.Call(op,input); }
                catch(Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
                {
                    error=e.Message;
                }
                finally { f.App.UseOperatorFixture("tech"); }
                if (before!=Prefs() || f.App.Revision!=revision || f.Events.Any(e=>e.Name=="technicians.changed"))
                    throw new InvalidDataException("A read or refusal had a side effect");
                if (result.HasValue && result.Value.GetRawText().Contains("INTERNE",StringComparison.Ordinal))
                    throw new InvalidDataException("Private text leaked into a read-only response");
                calls.Add(new {op,args=input,role,error,result});
            }
            var who = new {technicianKey="ANA"};
            await Step(Matrix,new {days=1,pageSize=4});
            await Step(Relief,who);
            if (mode=="browser")
            {
                string Key(string id) => WorkplaceStore.TicketKey(new TicketReference(id,Home+"front/ticket.form.php?id="+id));
                foreach (var id in new[]{"13","14","21","22"})
                    await Step(Relief,new {who.technicianKey,ticketKey=Key(id)});
                await Step(Relief,new {who.technicianKey,skill="poste"});
                await Step(Relief,new {who.technicianKey,skill=""});
                await Step(Relief,new {technicianKey="BOB"});
                await Step(Relief,new {technicianKey="ana"});
                await Step(Relief,new {who.technicianKey,date="2026-10-24"});
                await Step(Relief,new {who.technicianKey,ticketKey=new string('x',2049)});
                await Step(Matrix,new {days=2,pageSize=5,page=1});
                await Step(Matrix,new {territory="Nord",skill="réseau",days=3});
                await Step(Matrix,new {territory="Est",skill="?",days=1});
                await Step(Matrix,new {skill="Toute spécialité",days=1});
                await Step(Matrix,new {territory="  SUD ",days=1});
                await Step(Matrix,new {days=31,page=100000,pageSize=100});
                await Step(Matrix,new {days=32});
                await Step(Matrix,new {days=0});
                await Step(Matrix,new {page=-1});
                await Step(Matrix,new {pageSize=101});
                await Step(Matrix,new {territory=new string('x',161)});
                foreach (var op in new[]{Matrix,Relief})
                {
                    await Step(op,who,"user");
                    await Step(op,who,stale:true);
                    await Step(op,new {who.technicianKey,date="22/10/2026"});
                    await Step(op,new {who.technicianKey,skill=string.Concat(Enumerable.Repeat("😀",81))});
                }
            }
            cases.Add(new {mode,home=Home,data.Headers,data.Rows,data.ExtractedAt,mappings,revision,seeds,calls});
        }
        await using var target = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new {cases},Json);
    }
}
