using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Opening
{
    const string Home="https://opening.invalid/glpi/";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static TicketReference Ref(string id)=>new(id,Home+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","archive","noSource"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The dossier must be isolated");
            var workplace=Path.Combine(root,"workplace.json");
            var cache=Path.Combine(root,"TicketCache");
            if(File.Exists(workplace)||Directory.Exists(cache))throw new InvalidDataException("A fresh fixture is required");
            var doc=new WorkplaceDocument();
            var seed=WorkplaceStore.Remember(doc,Ref("16"),"Conservé",false);
            seed.Pinned=true;seed.Notes="Note de terrain";seed.Offline=true;
            var at=new DateTimeOffset(2026,1,16,15,0,0,TimeSpan.FromHours(1));
            var detail=new TicketDetailResult{Ticket=Ref("16"),Title="Fiche locale",ReadAt=at,Warnings=new(){"Copie de test"}};
            var section=new ExtractionResult{Complete=true};
            section.Headers=new(){"Champ","Valeur"};
            section.Rows=new(){new[]{"Priorité","Haute"},new[]{"Statut","Ouvert"}};
            section.ExtractedAt=at;
            detail.Sections.Add(new(){Name="Aperçu",Kind="fields",Data=section});
            WorkplaceStore.SaveOffline(cache,detail);
            WorkplaceStore.Save(workplace,doc);
            var data=SessionFixture.Data();
            data.Headers=new(){"ID","Titre","Statut","Modifié le"};
            data.Rows=new(){new[]{"42"," Recherche\nlocale  ","Nouveau","2026-01-15 12:32:42"},
                new[]{"56","Poste B","Nouveau",""},new[]{"56","Poste C","En attente",""},new[]{"?","Ticket 42","Clos",""}};
            data.Provenance.SourceKind="browser";
            data.Provenance.RequestedUrl=data.SourceUrl=f.App.Settings.PortalUrl=Home+"front/ticket.php";
            var dashboard=f.App.Settings.Dashboard;
            dashboard.ColumnMappings["updated"]="Modifié le";
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            if(mode=="archive")f.App.LoadSessionFixture(data,new SnapshotDocument{Data=data,Dashboard=dashboard,Cities=new(),Queries=QueryLibrarySettings.CreateDefault()});
            if(mode=="browser")f.App.LoadSessionFixture(data);
            f.App.UseOperatorFixture("tech");
            var revision=f.App.Revision;
            var calls=new List<object>();
            var tokens=new List<string>();
            async Task Step(object args,string role="tech", string op="workplace.ticket.open")
            {
                var input=JsonSerializer.SerializeToNode(args,Json)!.AsObject();
                f.App.UseOperatorFixture(role);f.Events.Clear();
                JsonObject? result=null;
                string error="";
                var begin=DateTimeOffset.UtcNow;
                try{result=JsonSerializer.SerializeToNode(await f.Call(op,input),Json)!.AsObject();}
                catch(Exception e) when(e is InvalidOperationException or InvalidDataException or ArgumentException)
                {error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                var after=WorkplaceStore.Load(workplace);
                if(result?["personal"] is JsonObject p)
                {
                    var clock=p["lastOpenedAt"]!.GetValue<DateTimeOffset>();
                    if(clock<begin||clock>DateTimeOffset.UtcNow)throw new InvalidOperationException("Invalid open time");
                    p.Remove("lastOpenedAt");
                }
                if(op=="workplace.personal.save" && result is not null)result.Remove("lastOpenedAt");
                if(result?["cache"] is JsonObject state && state["sourceToken"] is JsonNode token)
                {
                    var value=token.GetValue<string>();
                    if(value.Length>0)
                    {
                        if(value.Length!=64||!value.All(Uri.IsHexDigit))throw new InvalidOperationException("Invalid source token");
                        if(!tokens.Contains(value))tokens.Add(value);
                        state["sourceToken"]=tokens.IndexOf(value);
                    }
                }
                if(f.App.Revision!=revision)throw new InvalidOperationException("Unexpected source change");
                calls.Add(new{op,role,input,result,error,after.ActiveTicketKey,after.OpenTicketKeys,
                    changed=f.Events.Any(e=>e.Name=="workplace.changed"),offline=File.Exists(Path.Combine(cache,Key("16")+".json"))});
            }
            await Step(new{revision,rowIndex=0},"user");
            await Step(new{});
            await Step(new{ticketId="impossible"});
            await Step(new{ticketKey="absent"});
            await Step(new{ticketKey=Key("16"),ticketId="42"});
            await Step(new{ticketKey=Key("16")});
            await Step(new{ticketId="#16"});
            await Step(new{ticketId="75"});
            await Step(new{revision,rowIndex=0});
            if(mode!="noSource")
            {
                await Step(new{revision=revision+1,rowIndex=1});
                await Step(new{revision=revision+1,ticketId="42",rowIndex=2});
                await Step(new{revision,rowIndex=3});
                await Step(new{revision,rowIndex=9});
                await Step(new{ticketId="56",rowIndex=2});
                await Step(new{ticketId="56"});
                await Step(new{ticketId="42",rowIndex=0});
                await Step(new{ticketKey=Key("42")});
            }
            if(mode=="browser"){
                foreach(var n in Enumerable.Range(800,13))await Step(new{ticketId=n.ToString()});
                await Step(new{ticketKey=Key("16")});
                await Step(new{ticketKey=Key("16"),offline=false},op:"workplace.personal.save");
                await Step(new{ticketKey=Key("16"),offline=true},op:"workplace.personal.save");
            }
            var saved=JsonSerializer.SerializeToNode(detail,Json)!.AsObject();
            // The randomly generated extraction run ID belongs to the test harness.
            saved["sections"]![0]!["data"]!.AsObject().Remove("provenance");
            cases.Add(new{mode,home=Home,revision,data.Headers,data.Rows,data.ExtractedAt,mappings=dashboard.ColumnMappings,doc,detail=saved,calls});
        }
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{cases},Json);
    }
}
