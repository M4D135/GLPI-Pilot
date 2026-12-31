using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Intelligence
{
    const string Home="https://intelligence.invalid/glpi/";
    const string Operation="workplace.ticket.intelligence";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static readonly DateTimeOffset Stamp=new(2026,1,16,15,0,0,TimeSpan.FromHours(1));
    static TicketReference Ref(string id)=>new(id,Home+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));

    static TicketDetailResult Detail(string id,params string[][] rows)=>new()
    {
        Ticket=Ref(id),Title="Titre de la fiche, distinct du relevé",ReadAt=Stamp,
        Sections=new(){
            new(){Name="Échanges",Kind="timeline",Data=new(){
                Headers=new(){"Type","Date","Auteur","Contenu"},
                Rows=rows.ToList(),Complete=true,ExtractedAt=Stamp}},
            new(){Name="Autres",Kind="fields",Data=new(){
                Headers=new(){"Champ","Valeur"},Rows=new(){new[]{"Solution","HORS-CHRONOLOGIE"}},Complete=true,ExtractedAt=Stamp}}
        }
    };

    static ExtractionResult Receipt(string mode,DashboardSettings settings)
    {
        var data=SessionFixture.Data();
        data.Provenance.SourceKind=mode=="file"?"file":"browser";
        data.Provenance.RequestedUrl=data.SourceUrl=mode switch
        {
            "file"=>"", "different"=>Home+"other/front/ticket.php",
            _=>Home+"front/ticket.php"
        };
        const string title="Écran noir 24";
        data.Headers=new(){"ID","Titre","Statut","Catégorie","Commune","Résolu le","Texte de la solution"};
        settings.ColumnMappings["category"]="Catégorie";
        settings.ColumnMappings["city"]="Commune";
        settings.ColumnMappings["resolved"]="Résolu le";
        data.Rows=new(){new[]{"00042",title,"Nouveau","Matériel","Évry","",""}};
        if(mode=="browser")
        {
            void Row(string id,string name,string status,string solution,string category="Matériel",string city="Évry")
                =>data.Rows.Add(new[]{id,name,status,category,city,"15/01/2026",solution});
            Row("099","ECRAN-noir, 24 !","Nouveau","NON-RÉSOLU");
            Row("13",title,"Résolu","Colonne remplacée");
            Row("14",title,"Clos","Colonne retenue");
            Row("15",title,"Résolu","Repli sans date","Autre");
            Row("16",title,"En attente","NON-RÉSOLU","","");
            Row("17","Écran noir 40","En attente","","","EVRY");
            Row("18","Écran noir 24 bureau","6","Solution courte");
            Row("19","Écran noir 24 bureau secondaire perdu","Statut inconnu","");
            Row("20","Incident écran avec noir 24","Résolu","");
            Row("21","Écran imprimante","Clos","Titre trop éloigné");
            Row("22","Écran noir toute la journée 14","Clos","Intersection insuffisante");
            Row("3 012",title,"Résolu","Solution id groupé");
            Row("4\u00a0012",title,"Clos","Solution id insécable");
            Row("5\u202f012",title,"Clos","Solution id étroit");
            Row("6\u2007012",title,"Clos","Solution id espace chiffre");
            foreach(var bad in new[]{"9 99","0","+100","18446744073709551616","123","0123"})
                Row(bad,title,"Clos","IDENTIFIANT-EXCLU");
            Row("8","Un ticket de demande avec incident","Clos","");
        }
        else if(mode=="archive")
        {
            data.Complete=false;
            data.Headers.Add("Solution content");
            data.Rows[0]=data.Rows[0].Append("").ToArray();
            data.Rows.Add(new[]{"13",title,"Résolu","Matériel","Évry","hier","AMBIGU-1","AMBIGU-2"});
        }
        else if(mode=="duplicate")data.Rows.Add(new[]{"42",title,"Clos","Matériel","Évry","",""});
        else if(mode=="missing")data.Rows[0][0]="43";
        else if(mode=="generic")data.Rows[0][1]="Le ticket incident de la demande à 4";
        else if(mode=="noTitle")data.Headers[1]="Sans correspondance";
        else if(mode=="minimal")
        {
            settings.ColumnMappings.Clear();
            data.Headers=new(){"ID","Titre"};
            data.Rows=new(){new[]{"42",title},new[]{"71",title},new[]{"72","Écran noir 99"}};
        }
        else if(mode=="limit")
        {
            for(int i=101;i<=159;i++)
                data.Rows.Add(new[]{i.ToString(CultureInfo.InvariantCulture),title,"Résolu","Matériel","Évry","",i==159?"Dernière solution":""});
        }
        return data;
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","archive","duplicate","missing","generic","noTitle","minimal","limit","different","file","noSource"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Intelligence requires an isolated disposable profile");
            var workplace=Path.Combine(root,"workplace.json");
            var cache=Path.Combine(root,"TicketCache");
            if(File.Exists(workplace)||Directory.Exists(cache))throw new InvalidDataException("A fresh fixture is required");
            var seed=new WorkplaceDocument();
            var target=Detail("42",new[]{"Suivi","15/01/2026","Zoé","HORS-CIBLE"});
            var p=WorkplaceStore.Remember(seed,target.Ticket,"Titre du dossier",false);
            p.Notes="NOTE-PRIVÉE";p.Offline=true;
            WorkplaceStore.Remember(seed,Ref("77"),"Fiche à relire",false);
            WorkplaceStore.SaveOffline(cache,target);
            WorkplaceStore.Save(workplace,seed);
            var dashboard=f.App.Settings.Dashboard;
            var data=Receipt(mode,dashboard);
            f.App.Settings.PortalUrl=Home+"front/ticket.php";
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            if(mode=="archive")f.App.LoadSessionFixture(data,new SnapshotDocument{Data=data,Dashboard=dashboard,Cities=new(),Queries=QueryLibrarySettings.CreateDefault()});
            else if(mode!="noSource")f.App.LoadSessionFixture(data);
            f.App.UseOperatorFixture("tech");
            var bodies=new List<TicketDetailResult>{target};
            if(mode=="browser")
            {
                bodies.Add(Detail("13",new[]{"Solution","15/01/2025 13:15","Zoé","Ancienne"},
                    new[]{"Suivi","16/01/2026","Zoé","HORS-SOLUTION"},
                    new[]{"sOlUtIoN","09/01/2026 10:15","Zoé","Dernière solution lue"},
                    new[]{"Solution","non datée","Zoé","Sans date"},
                    new[]{"Solution","15/01/2026","Zoé","   "}));
                bodies.Add(Detail("14",new[]{"Suivi","15/01/2026","Zoé","HORS-SOLUTION"}));
                bodies.Add(Detail("15",new[]{"Solution","","Zoé","Solution sans date"}));
                bodies.Add(Detail("16",new[]{"Solution","15/01/2026","Zoé","NON-RÉSOLU"}));
                bodies.Add(Detail("8",new[]{"Suivi","15/01/2026","Zoé","HORS-SOLUTION"}));
                foreach(var detail in bodies.Skip(1))f.App.AcceptTicketCacheFixture(detail);
            }
            var doc=new{tickets=WorkplaceStore.Load(workplace).Tickets.Select(t=>new{
                t.Key,t.Id,t.Url,t.Title,t.Notes,t.Offline
            }).ToArray()};
            var details=bodies.ToDictionary(d=>WorkplaceStore.TicketKey(d.Ticket),d=>new{
                d.Ticket,d.Title,d.ReadAt,sections=d.Sections.Select(s=>new{s.Kind,data=new{s.Data.Rows}}).ToArray()
            });
            var revision=f.App.Revision;
            var calls=new List<object>();
            string Normalized()
            {
                var d=WorkplaceStore.Load(workplace);
                d.LastSessionStartedAt=null;
                return JsonSerializer.Serialize(d,Json);
            }
            async Task Step(object input,string role="tech")
            {
                var before=Normalized();
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                JsonElement? result=null;
                string error="";
                try{result=await f.Call(Operation,input);}
                catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException)
                {error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                if(f.App.Revision!=revision||Normalized()!=before||f.Events.Any(e=>e.Name=="workplace.changed"))
                    throw new InvalidDataException("Intelligence changed the session or personal data");
                var text=result?.GetRawText()??"";
                foreach(var marker in new[]{"NOTE-PRIVÉE","HORS-CIBLE","HORS-CHRONOLOGIE","HORS-SOLUTION","NON-RÉSOLU","IDENTIFIANT-EXCLU","AMBIGU-"})
                    if(text.Contains(marker,StringComparison.Ordinal))
                        throw new InvalidDataException("Unexpected intelligence disclosure");
                calls.Add(new{role,input,error,result});
            }
            if(mode is "browser" or "file" or "noSource")
            {
                await Step(new{ticketKey=Key("42")},"user");
                await Step(new{ticketKey=Key("77")});
                await Step(new{ticketKey=Key("404")});
            }
            if(mode=="browser")
            {
                await Step(new{ticketKey=(string?)null});
                await Step(new{ticketKey=new string('x',65)});
                await Step(new{ticketKey=42});
                await Step(new{ticketKey=Key("8")});
            }
            await Step(new{ticketKey=Key("42"),revision=0,search="ignoré",resolvedOnly=true,limit=1,sourceUrl="https://other.invalid/front/ticket.php"});
            cases.Add(new{mode,revision,doc,details,data.Headers,data.Rows,data.Complete,data.ExtractedAt,
                data.SourceUrl,dashboard.ColumnMappings,calls});
        }
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{cases},Json);
    }
}
