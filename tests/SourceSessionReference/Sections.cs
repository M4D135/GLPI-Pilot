using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Sections
{
    const string Home="https://sections.invalid/glpi/";
    const string Section="workplace.ticket.section", Cell="workplace.ticket.cell", Search="workplace.ticket.search";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static readonly DateTimeOffset Stamp=new(2026,10,22,10,0,0,TimeSpan.Zero);
    static TicketReference Ref(string id)=>new(id,Home+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));

    static TicketDetailSection Part(string name,string kind,string[] headers,params string[][] rows)=>new()
    {
        Name=name,Kind=kind,TabKey=kind=="timeline"?"suivis":"",
        Data=new(){Headers=headers.ToList(),Rows=rows.ToList(),Complete=true,ExtractedAt=Stamp}
    };

    static TicketDetailResult Detail(bool previous)
    {
        var timeline=Part("Échanges","timeline",["Type","Date","Auteur","Contenu","Informations","Visibilité"],
            ["Suivi","21/10/2026 09:00","Élodie","Installation réseau","","Publique"],
            ["Tâche","22/10/2026 08:15:02","Ana",previous?"Ancien":"Câble + écran <ok>","détail\r\nPrivé",""],
            ["suivi","inconnue","ÉLODIE","À vérifier","","Ambiguë"],
            ["Solution","2026-10-22T11:00:00","Jo","Résolu","","Private"],
            ["Suivi","23/10/2026","Ana","Panne écran","internal","Publique"],
            ["Suivi","21/10/2026 09:00","Élodie","Installation réseau","","Publique"],
            ["Suivi","illisible"],
            []);
        timeline.Data.Complete=false;
        timeline.Data.Warnings.Add("Extrait de test incomplet");
        var fields=Part("Identité","fields",["Champ","Valeur"],
            ["Description","Écran noir"],["Sans valeur"],["Version","GLPI 10","Cellule hors en-tête"]);
        var text=Part("Texte","table",["Message"],[new string('x',11999)+"😀 fin"]);
        return new(){Ticket=Ref("42"),Title="Essai",ReadAt=previous?Stamp.AddDays(-1):Stamp,
            Sections=previous?new(){timeline,fields}:new(){timeline,fields,text,Part("Vide","table",["Colonne"])}};
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The section probe needs a disposable session");
        var workplace=Path.Combine(root,"workplace.json");
        var cache=Path.Combine(root,"TicketCache");
        if(File.Exists(workplace)||Directory.Exists(cache))throw new InvalidDataException("A fresh fixture is required");
        var data=SessionFixture.Data();
        data.Provenance.RequestedUrl=data.SourceUrl=f.App.Settings.PortalUrl=Home+"front/ticket.php";
        f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
        f.App.LoadSessionFixture(data);
        f.App.UseOperatorFixture("tech");
        var prior=Detail(true);
        var active=Detail(false);
        var offline=new TicketDetailResult{Ticket=Ref("43"),Title="Hors connexion",ReadAt=Stamp,
            Sections=new(){Part("Copie","timeline",["Type","Date","Auteur","Contenu"],["Suivi","22/10/2026","Marie","Copie locale"])}};
        var empty=new TicketDetailResult{Ticket=Ref("44"),Title="Aucune rubrique",ReadAt=Stamp};
        var seed=new WorkplaceDocument();
        foreach(var d in new[]{offline,empty})
        {
            var p=WorkplaceStore.Remember(seed,d.Ticket,d.Title,open:false);
            p.Offline=true;p.LastReadAt=d.ReadAt;
            WorkplaceStore.SaveOffline(cache,d);
        }
        WorkplaceStore.Remember(seed,Ref("45"),"Sans lecture",open:false).Notes="NOTE-PRIVEE";
        WorkplaceStore.Save(workplace,seed);
        // No browser. The fixture accepts the two synthetic readings through
        // WorkAcceptDetail, producing the real in-memory change markers.
        f.App.AcceptTicketCacheFixture(prior);
        var copy=WorkplaceStore.Load(workplace).Tickets.Single(t=>t.Key==Key("42"));
        var delta=WorkplaceStore.ObserveRead(copy,active);
        f.App.AcceptTicketCacheFixture(active);
        var changes=new Dictionary<string,object>{{Key("42"),new{delta.PreviousReadAt,delta.RowComparisonComplete,delta.NewOrChangedRows}}};
        var details=new[]{active,offline,empty}.ToDictionary(d=>WorkplaceStore.TicketKey(d.Ticket),d=>new{
            d.Ticket,d.Title,d.ReadAt,sections=d.Sections.Select(s=>new{s.TabKey,s.Name,s.Kind,
                data=new{s.Data.Headers,s.Data.Rows,s.Data.Warnings,s.Data.Complete}}).ToArray()
        });
        var before=File.ReadAllBytes(workplace);
        var doc=new{tickets=WorkplaceStore.Load(workplace).Tickets.Select(t=>new{t.Key,t.Id,t.Url,t.Title,t.Offline,t.LastReadAt}).ToArray()};
        var revision=f.App.Revision;
        var calls=new List<object>();
        async Task Step(string op,object args,string id="42",string role="tech")
        {
            var input=JsonSerializer.SerializeToNode(args,Json)!.AsObject();
            if(!input.ContainsKey("ticketKey"))input["ticketKey"]=Key(id);
            f.App.UseOperatorFixture(role);
            f.Events.Clear();
            JsonNode? result=null;
            string error="";
            try{result=JsonSerializer.SerializeToNode(await f.Call(op,input),Json);}
            catch(Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            if(f.App.Revision!=revision||f.Events.Any(e=>e.Name.StartsWith("workplace.",StringComparison.Ordinal))||
                !File.ReadAllBytes(workplace).SequenceEqual(before))
                throw new InvalidDataException("Reading unexpectedly changed a ticket");
            if(result?.ToJsonString().Contains("NOTE-PRIVEE",StringComparison.Ordinal)??false)
                throw new InvalidDataException("Personal notes escaped the reader");
            calls.Add(new{op,role,input,result,error});
        }

        foreach(var op in new[]{Section,Cell,Search})
        {
            await Step(op,new{sectionIndex=0,readAt=Stamp,rowIndex=0,columnIndex=0,search="suivi"},role:"user");
            await Step(op,new{ticketKey="inconnu"});
            await Step(op,new{ticketKey=new string('x',65)});
            await Step(op,new{},"45");
        }
        await Step(Section,new{});
        await Step(Section,new{page=0,pageSize=2,focusRowIndex=5});
        await Step(Section,new{type="sUiVi",page=0,pageSize=1,focusRowIndex=4});
        await Step(Section,new{type="Suivi",author="elodie",from="2026-10-21",to="2026-10-21"});
        await Step(Section,new{author="ana",to="2026-10-22T23:59:59-05:00"});
        await Step(Section,new{search="ECRAN",from="2026-10-22",focusRowIndex=0});
        await Step(Section,new{type="Tache"});
        await Step(Section,new{search="  ecran  "});
        await Step(Section,new{sectionIndex=1,type="Suivi",from="2026-10-25",author="Ana"});
        await Step(Section,new{sectionIndex=2});
        await Step(Section,new{sectionIndex=3,focusRowIndex=0});
        await Step(Section,new{},"43");
        await Step(Section,new{},"44");
        await Step(Section,new{sectionIndex=4});
        await Step(Section,new{page=-1});
        await Step(Section,new{pageSize=101});
        await Step(Section,new{from="2026-11-02",to="2026-11-01"});
        await Step(Section,new{from="hier"});
        await Step(Section,new{to="jamais"});
        await Step(Section,new{author=new string('x',201)});
        await Step(Section,new{type=new string('x',101)});
        await Step(Section,new{search=new string('x',501)});
        await Step(Section,new{focusRowIndex=-2});
        await Step(Section,new{focusRowIndex=8});
        await Step(Cell,new{});
        await Step(Cell,new{readAt=Stamp.AddSeconds(-1),sectionIndex=9});
        await Step(Cell,new{readAt="invalide"});
        await Step(Cell,new{readAt=Stamp});
        await Step(Cell,new{readAt=Stamp,sectionIndex=0});
        await Step(Cell,new{readAt=Stamp,sectionIndex=0,rowIndex=1});
        await Step(Cell,new{readAt=Stamp,sectionIndex=0,rowIndex=9,columnIndex=0});
        await Step(Cell,new{readAt=Stamp,sectionIndex=3,rowIndex=0,columnIndex=0});
        await Step(Cell,new{readAt=Stamp,sectionIndex=0,rowIndex=7,columnIndex=0});
        await Step(Cell,new{readAt=Stamp,sectionIndex=1,rowIndex=1,columnIndex=1});
        await Step(Cell,new{readAt=Stamp,sectionIndex=1,rowIndex=2,columnIndex=2});
        await Step(Cell,new{readAt="2026-10-22T12:00:00+02:00",sectionIndex=0,rowIndex=1,columnIndex=3});
        await Step(Cell,new{readAt=Stamp,sectionIndex=2,rowIndex=0,columnIndex=0});
        await Step(Cell,new{readAt=Stamp,sectionIndex=0,rowIndex=0,columnIndex=3},"43");
        await Step(Cell,new{readAt=Stamp,sectionIndex=0,rowIndex=0,columnIndex=3},"44");
        foreach(var search in new[]{"","   ","  eCrAn ","echanges","identite","fin","Élodie","introuvable",new string('x',501)})
            await Step(Search,new{search});
        await Step(Search,new{search="locale"},"43");
        await Step(Search,new{search="abc"},"44");
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{doc,details,changes,calls},Json);
    }
}
