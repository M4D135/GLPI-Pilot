using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class ScopePlanner
{
    const string Url="https://scopes.invalid/glpi/front/ticket.php";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    public static async Task Run(string path, bool withJournal=false)
    {
        if(File.Exists(path))throw new IOException("Expected a fresh output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        var modes=withJournal ? new[]{"deferred"} : new[]{"verified","unconfirmed","missing","partial","local","empty"};
        foreach(var mode in modes){
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(AppPaths.TestDataRoot!=root||Path.GetFullPath(AppPaths.DataRoot)!=root||
                !Path.GetFullPath(new LibraryPreferences().DatabasePath).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The scope requires an isolated library");
            var v=Data();
            var settings=f.App.Settings;
            settings.PortalUrl=Url;
            v.Provenance.ScopeVerified=mode!="unconfirmed";
            if(mode=="partial")v.Complete=false;
            if(mode=="local")v.Provenance.SourceKind="file";
            if(mode=="empty")v.Rows.Clear();
            v.ExpectedTotal=v.Rows.Count;
            foreach(var (key,name) in new[]{("assignee","Assigné"),("group","Groupe"),("requester","Demandeur"),
                ("category","Catégorie"),("entity","Entité"),("priority","Priorité"),("created","Création"),("updated","Modification"),
                ("resolved","Résolution"),("closed","Clôture"),("due","Échéance"),("description","Description")})
                settings.Dashboard.ColumnMappings[key]=name;
            settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(settings);
            if(mode!="missing")f.App.LoadSessionFixture(v);
            if(withJournal)await CollectionPlanner.Prepare(f, root);
            var revision=f.App.Revision;
            var calls=new List<object>();
            string preview="";
            var aliases=new Dictionary<string,string>();
            var serial=0;
            async Task Step(string name,object input,string role="tech")
            {
                f.App.UseOperatorFixture(role);f.Events.Clear();
                var args=JsonSerializer.SerializeToNode(input,Json)!.AsObject();
                if(args["previewToken"] is JsonValue supplied && aliases.TryGetValue(supplied.ToString(),out var old))args["previewToken"]=old;
                JsonNode? result=null;string error="";
                try{result=JsonSerializer.SerializeToNode(await f.Call("library.collection."+name,input),Json);}
                catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or IOException){error=e.Message;}
                if(result?["previewToken"] is JsonValue token&&token.ToString().Length>0){
                    preview=token.ToString();
                    if(!Guid.TryParseExact(preview,"N",out _))throw new InvalidDataException("Invalid selection key");
                    var alias=(++serial).ToString("x32");
                    aliases.Add(preview,alias);
                    result["previewToken"]=alias;
                }
                if(f.App.Revision!=revision)throw new InvalidDataException("Scope changed the source");
                if(withJournal)calls.Add(new{role,name,input=args,result,error,otherSource=settings.ActiveSourceId!=SessionFixture.ProfileA});
                else calls.Add(new{role,name,input=args,result,error});
            }
            await Step("scope",new{column="Statut"});
            await Step("scope",new{});
            await Step("queues",new{previewToken="unknown"});
            await Step("preview",new{scope=new{enabled=true}});
            if(withJournal){
                if(preview=="")throw new InvalidDataException("The synthetic preview did not open");
                await Step("queues",new{previewToken=preview});
                await Step("queues",new{previewToken=preview,offset=1});
                await Step("queues",new{previewToken=preview,offset=25});
                for(int index=0;index<8;index++)await Step("queues",new{previewToken=preview,index});
                await Step("queues",new{previewToken=preview,index=6,offset=1});
                await Step("queues",new{previewToken=preview,index=8});
                await Step("queues",new{previewToken=preview},"user");
                var first=preview;
                await Step("preview",new{scope=new{enabled=true,ticketIds=new[]{"7","42"}}});
                await Step("queues",new{previewToken=first});
                await Step("queues",new{previewToken=preview});
                await Step("queues",new{previewToken=preview,index=0});
                var prior=settings.ActiveSourceId;
                settings.ActiveSourceId=SessionFixture.ProfileB;
                await Step("queues",new{previewToken=preview});
                settings.ActiveSourceId=prior;
                await Step("queues",new{previewToken=preview});
            }
            if(mode=="verified"){
                await Step("scope",new{},"user");
                await Step("scope",new{column="Assigné",search="ALI",limit=1});
                await Step("scope",new{column="Catégorie",limit=2},"admin");
                foreach(var column in new[]{"Priorité","Titre","Inconnue"})await Step("scope",new{column});
                await Step("scope",new{column="Statut",limit=501});
                await Step("scope",new{column="Statut",search=new string('x',2001)});
                await Step("preview",new{scope=new{enabled=true}},"user");
                await Step("queues",new{previewToken=preview});
                await Step("queues",new{previewToken=preview,index=0});
                await Step("queues",new{previewToken=preview,index=999});
                await Step("queues",new{previewToken=preview,offset=-1});
                await Step("queues",new{previewToken=preview},"user");
                var selections=JsonNode.Parse("""[{"enabled":true,"text":"imprimante"},{"enabled":true,"similarSubject":"Réseau en panne"},{"enabled":true,"dateRole":"created","fromDate":"2026-10-01","toDate":"2026-10-10"},{"enabled":true,"dateRole":"resolved","fromDate":"2026-09-10"},{"enabled":true,"ticketIds":["42","7","42"]},{"enabled":true,"fields":[{"column":"Groupe","values":["Support"]}]},{"enabled":true,"fields":[{"column":"Entité","values":["Inconnue"]}]},{"enabled":true,"fields":[{"column":"Absente","values":["Inconnue"]}]},{"enabled":true,"ticketIds":["x"]},{"enabled":true,"fromDate":"2025-02-29"},{"enabled":true,"dateRole":"other"},{"enabled":true,"toDate":"2026-10-01","fromDate":"2026-10-05"}]""")!.AsArray();
                foreach(var selection in selections)await Step("preview",new{scope=selection});
                await Step("queues",new{previewToken=preview});
                await Step("preview",new{scope=new{enabled=false},countGlobal=false});
            }
            cases.Add(new{mode,revision,v.Headers,v.Rows,v.ExtractedAt,v.Complete,v.ExpectedTotal,v.SourceUrl,v.Provenance.RunId,v.Provenance.ScopeFingerprint,
                v.Provenance.SourceKind,v.Provenance.ScopeVerified,settings.Dashboard.ColumnMappings,calls});
        }
        object evidence=withJournal ? new{passes=CollectionPlanner.Passes,classifications=CaptureLedger.Classifications(),cases} : new{cases};
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(evidence,Json));
    }
    internal static ExtractionResult Data() => new()
    {
        Headers = new() { "ID", "Titre", "Statut", "Assigné", "Groupe", "Demandeur", "Catégorie", "Entité", "Priorité", "Création", "Modification", "Résolution", "Clôture", "Échéance", "Description" },
        Rows = new()
        {
            new[] { "42", "Imprimante réseau en panne", "Nouveau", "Alice", "Support", "Bob", "Impression", "Entité A", "Haute", "2026-10-01", "2026-10-20 09:00:00", "", "", "", "Imprimante ne répond plus" },
            new[] { "42", "Imprimante réseau en panne", "Nouveau", "Alice", "Support", "Bob", "Impression", "Entité A", "Haute", "2026-10-01", "2026-10-20 09:00:00", "", "", "", "Imprimante ne répond plus" },
            new[] { "100", "Panne réseau", "En cours attribué", "Alice", "Support", "Bob", "Réseau", "Entité A", "Haute", "2026-10-05", "2026-10-06 09:00:00", "", "", "", "Premier texte" },
            new[] { "100", "Panne réseau différente", "En cours attribué", "Alice", "Support", "Bob", "Réseau", "Entité A", "Haute", "2026-10-05", "2026-10-06 09:00:00", "", "", "", "Autre texte" },
            new[] { "7", "VPN ne fonctionne pas", "Résolu", "alice", "Support", "Carole", "Réseau", "Entité A", "Moyenne", "2026-09-15", "2026-09-20 09:00:00", "2026-09-20 10:00:00", "", "", "VPN coupé" },
            new[] { "9", "Écran cassé", "En attente", "", "", "Dan", "Matériel", "Entité B", "", "??", "", "", "", "", "Écran" },
            new[] { "abc", "Sans identifiant", "Nouveau", "", "", "", "", "Entité A", "", "2026-10-02", "2026-10-02 09:00:00", "", "", "", "" },
            new[] { "", "Vide", "Nouveau", "", "", "", "", "Entité A", "", "2026-10-02", "2026-10-02 09:00:00", "", "", "", "" },
            new[] { "12", "Le ticket avec panne réseau", "Nouveau", "Bob", "Support", "Eve", "Réseau", "Entité A", "Basse", "2026-10-10", "2026-10-11 09:00:00", "", "", "", "Sujet similaire" },
        },
        SourceUrl = Url,
        ExtractedAt = new DateTimeOffset(2026, 10, 22, 9, 0, 0, TimeSpan.Zero),
        Complete = true,
        Provenance = new()
        {
            RequestedUrl = Url,
            SearchVerified = true,
            ScopeVerified = true,
            ScopeFingerprint = "entity-synthetic",
            SourceKind = "browser", RunId = new string('3',32),
        },
    };
}
