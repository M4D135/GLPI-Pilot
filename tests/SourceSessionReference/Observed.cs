using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Observed
{
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static readonly DateTimeOffset Stamp=new(2026,1,16,15,0,0,TimeSpan.FromHours(1));
    static readonly TicketReference Ref=new("42","https://observed.invalid/glpi/front/ticket.form.php?id=42");

    static TicketDetailSection Part(string tab,string name,string kind,string[] headers,params string[][] rows)=>new()
    {
        TabKey=tab,Name=name,Kind=kind,
        Data=new(){Headers=headers.ToList(),Rows=rows.ToList(),Complete=true,ExtractedAt=Stamp}
    };

    static object State(PersonalTicket p)=>new{
        p.LastReadAt,p.RowsFullyCompared,p.SectionFingerprints,
        rows=p.RowFingerprints.ToDictionary(k=>k.Key,k=>new{
            count=k.Value.Count,
            digest=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Concat(k.Value)))).ToLowerInvariant()
        })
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
            throw new InvalidOperationException("The readings must stay inside the disposable profile");
        var store=Path.Combine(root,"workplace.json");
        if(File.Exists(store))throw new InvalidDataException("A fresh fixture is required");
        var seed=new WorkplaceDocument();
        var ticket=WorkplaceStore.Remember(seed,Ref,"Fiche fictive",open:false);
        ticket.Notes="NOTE-PRIVÉE";
        ticket.Pinned=true;
        WorkplaceStore.Save(store,seed);
        var steps=new List<object>();
        void Read(string name,TicketDetailSection[] sections,int repeat=0)
        {
            var before=File.ReadAllBytes(store);
            var doc=WorkplaceStore.Load(store);
            var record=doc.Tickets.Single();
            var detail=new TicketDetailResult{Ticket=Ref,Title="Ne doit pas remplacer le titre",ReadAt=Stamp.AddMinutes(steps.Count),Sections=sections.ToList()};
            // Keep the 10,000 row boundaries reproducible without storing a
            // copy of the large table or its repeated hashes in the reference.
            var input=new{detail.Ticket,detail.ReadAt,detail.Title,sections=sections.Select(s=>new{
                s.TabKey,s.Name,s.Kind,data=new{s.Data.Headers,rows=s.Data.Rows.ToArray(),s.Data.Complete}
            }).ToArray()};
            if(repeat>0)
            {
                var cell=sections[0].Data.Rows.Single();
                sections[0].Data.Rows=Enumerable.Repeat(cell,repeat).ToList();
            }
            TicketReadChanges? changes=null;
            string error="";
            try
            {
                changes=WorkplaceStore.ObserveRead(record,detail);
                WorkplaceStore.Save(store,doc);
            }
            catch(InvalidDataException e)
            {
                changes=null;error=e.Message;
                if(!File.ReadAllBytes(store).SequenceEqual(before))throw new InvalidDataException("A refused observation changed the store");
            }
            var restored=WorkplaceStore.Load(store).Tickets.Single();
            if(restored.Title!=ticket.Title||!restored.Pinned||restored.Notes!=ticket.Notes)
                throw new InvalidDataException("A read changed personal content");
            steps.Add(new{name,input,repeat,changes,error,state=State(restored)});
        }

        string[] columns=["Type","Date","Auteur","Contenu"];
        string[] first=["Suivi","12/01/2026","Zoé","écran 😀 + < > & ' \" \u0060 \n \r \t \\"];
        string[] second=["Tâche","13/01/2026","Ana","Action"];
        string[] updated=["Suivi","12/01/2026","Zoé","Autre texte"];
        TicketDetailSection A()=>Part("principal","A","timeline",columns,first,second);
        TicketDetailSection B()=>Part("","B","fields",["Champ","Valeur"],["Échéance","Vendredi"]);
        TicketDetailSection More()=>Part("principal","A","timeline",columns,updated,updated);
        TicketDetailSection Mass()=>Part("","Volume","table",["Test"],["x"]);
        Read("first",[A(),B()]);
        Read("same with new clock",[A(),B()]);
        Read("additional rows in a repeated section",[A(),B(),More()]);
        Read("reordered and repeated rows",[More(),A()]);
        var partial=A();partial.Data.Complete=false;
        Read("partial coverage",[partial,B()]);
        var renamed=B();renamed.Data.Headers[0]="Clé";
        Read("header only",[partial,renamed]);
        Read("missing and empty sections",[Part("","","table",["Vide"])]);
        Read("empty detail",[]);
        Read("exact limit",[Mass()],10000);
        Read("limit crossed in next section",[Mass(),B()],10000);
        Read("past limit in one section",[Mass()],10001);
        Read("after partial baseline",[A()]);
        Read("comparison restored",[A(),More()]);
        Read("case sensitive identity",[A(),Part("principal","a","timeline",columns,first)]);
        Read("key too large",[Part("",new string('x',1001),"table",[])]);
        Read("invalid section key",[Part("","A\nB","fields",[])]);
        Read("too many sections",Enumerable.Range(1,101).Select(i=>Part("","Partie "+i,"table",[])).ToArray());
        Read("after rejected saves",[B()]);
        var personal=new{ticket.Key,ticket.Id,ticket.Url,ticket.Title,ticket.Pinned};
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{personal,steps},Json);
    }
}
