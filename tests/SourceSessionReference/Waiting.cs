using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Waiting
{
    static readonly DateTimeOffset Stamp=new(2026,1,16,15,0,0,TimeSpan.FromHours(1));
    static readonly TicketReference Ref=new("42","https://waiting.invalid/glpi/front/ticket.form.php?id=42");
    const string Earlier="12/01/2026 08:00", Recent="13/01/2026 11:10:30", Later="14/01/2026 16:00";

    static string[] Row(string at=Recent,string author="Ana",string message="Relance",string kind="Suivi")=>
        [kind,at,author,message];
    static TicketObservedItem Item(string role="requester",string date=Recent,string author="Ana",
        string title="En attente du fournisseur",string kind="followup")=>new()
    {
        Kind=kind,Date=date,Author=author,AuthorRole=role,Title=title,ObservedAt=Stamp
    };
    static TicketDetailSection Timeline(params string[][] rows)=>new()
    {
        Name="Échanges",Kind="timeline",Data=new()
        {
            Headers=new(){"Type","Date","Auteur","Contenu"},Rows=rows.ToList(),Complete=true,ExtractedAt=Stamp
        }
    };

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The waiting probe needs a disposable session");
        var store=Path.Combine(root,"workplace.json");
        if(File.Exists(store))throw new InvalidDataException("A fresh fixture is required");
        var seed=new WorkplaceDocument();
        var ticket=WorkplaceStore.Remember(seed,Ref,"Fiche fictive",open:false);
        ticket.WaitingFor="supplier";ticket.WaitingCorrectedAt=Stamp.DateTime.AddDays(-1);
        WorkplaceStore.Save(store,seed);
        var data=SessionFixture.Data();
        data.Provenance.RequestedUrl=data.SourceUrl=f.App.Settings.PortalUrl="https://waiting.invalid/glpi/front/ticket.php";
        f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
        f.App.LoadSessionFixture(data);
        f.App.UseOperatorFixture("tech");
        var cases=new List<object>();
        void Read(string name,TicketDetailSection[] sections,TicketObservedItem[] observed,bool main=true)
        {
            var detail=new TicketDetailResult{Ticket=Ref,Title="Fiche fictive",ReadAt=Stamp.AddMinutes(cases.Count),
                Sections=sections.ToList(),ObservedItems=observed.ToList()};
            f.App.AcceptTicketCacheFixture(detail,observeSource:main);
            var saved=WorkplaceStore.Load(store).Tickets.Single();
            if(saved.WaitingFor!=ticket.WaitingFor||saved.WaitingCorrectedAt!=ticket.WaitingCorrectedAt||saved.LastReadAt!=detail.ReadAt)
                throw new InvalidDataException("Unexpected change to the manual waiting correction");
            var input=new{
                detail.ReadAt,
                sections=detail.Sections.Select(s=>new{s.Kind,data=new{s.Data.Complete,s.Data.Rows}}).ToArray(),
                observedItems=detail.ObservedItems.Select(i=>new{i.Kind,i.Date,i.Author,i.AuthorRole,i.Title}).ToArray()
            };
            cases.Add(new{name,input,main,saved.LatestAction});
        }
        Read("empty",[],[]);
        Read("newest across sections",[Timeline(Row(Later,message:"En attente du demandeur")),Timeline(Row(Earlier))],[]);
        Read("followup in english",[Timeline(Row(author:"Éloïse / A.",kind:"FOLLOWUP privé",message:"Attente de votre réponse"))],[]);
        Read("short rows ignored",[Timeline(["Suivi","?"],Row())],[]);
        Read("incomplete older section",[Timeline(Row()),new(){Kind="timeline",Data=new(){Complete=false}}],[Item()]);
        Read("incomplete fields ignored",[new(){Kind="fields",Data=new(){Complete=false}}],[Item("technicien")]);
        Read("invalid old date",[Timeline(Row("inconnue"),Row(Later))],[Item()]);
        Read("tied rows across sections",[Timeline(Row()),Timeline(Row())],[]);
        Read("older tie ignored",[Timeline(Row(Earlier),Row(Later),Row(Earlier))],[]);
        Read("newer task",[Timeline(Row(Later,kind:"Tâche"))],[Item()]);
        Read("not a followup",[Timeline(Row(kind:"Validation"))],[]);
        Read("ambiguous latest observation",[],[Item(),Item("technician")]);
        Read("invalid observed date",[Timeline(Row(Later))],[Item(date:"?")]);
        Read("irrelevant observation",[Timeline(Row())],[Item(date:"?",kind:"document")]);
        Read("solution after followup",[Timeline(Row())],[Item(date:Later,kind:"solution")]);
        Read("older task",[Timeline(Row())],[Item(date:Earlier,kind:"task")]);
        Read("newer native followup",[Timeline(Row(Earlier,author:"Jo"))],[Item("supplier")]);
        Read("same date task",[Timeline(Row(kind:"Tâche"))],[Item()]);
        Read("same date solution",[Timeline(Row())],[Item(kind:"solution")]);
        Read("inconsistent authors",[Timeline(Row(author:"Jo"))],[Item()]);
        Read("same normalized authors",[Timeline(Row(author:"  ÉLOÏSE. A ",message:"Attente retour demandeur"))],
            [Item("Technicien",author:"Eloise-A",title:"Attente du fournisseur")]);
        Read("author from row",[Timeline(Row(message:"À traiter en interne"))],[Item("Fournisseur",author:"")]);
        Read("author from observation",[Timeline(Row(author:"  ",message:"Attente de notre équipe"))],[Item("Demandeur")]);
        Read("no author",[],[Item("other",author:"- /",title:"Rien à signaler")]);
        Read("supplier priority",[],[Item("technician",title:"Attente de votre réponse. Attente de la réponse du fournisseur")]);
        Read("supplier shorthand",[],[Item("fournisseur",title:"Attente retour fournisseur")]);
        Read("row priority",[Timeline(Row(message:"Attente de notre équipe"))],[Item()]);
        Read("ISO fractional seconds",[Timeline(Row("2026-01-13T11:10:30.1234000"))],[]);
        Read("explicit offset",[],[Item(date:"2026-01-13T10:10:30Z")]);
        Read("native tie with timeline",[Timeline(Row(Recent,message:"Attente du demandeur"))],[Item()]);
        Read("secondary tab preserves evidence",[Timeline(Row(Later,kind:"Solution"))],[],main:false);
        Read("main read clears evidence",[Timeline(Row(Later,kind:"Solution"))],[]);
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{cases},PilotApplication.Json);
    }
}
