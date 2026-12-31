using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Drafting
{
    const string Home="https://drafting.invalid/glpi/";
    const string Compose="workplace.draft.compose", Copy="workplace.draft.copy";
    const string Sentinel="Presse-papiers de test inchangé";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static readonly DateTimeOffset Stamp=new(2026,1,16,15,0,0,TimeSpan.FromHours(1));
    static TicketReference Ref(string id)=>new(id,Home+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));

    static TicketDetailResult Detail(string id,string body)=>new()
    {
        Ticket=Ref(id),Title="Titre lu différent du dossier",ReadAt=Stamp,
        Sections=new(){
            new(){Name="Échanges",Kind="timeline",Data=new(){
                Headers=new(){"Type","Date","Auteur","Contenu"},
                Rows=new(){new[]{"Suivi","15/01/2026 10:45","Zoé",body}},Complete=true,ExtractedAt=Stamp}},
            new(){Name="Champs",Kind="fields",Data=new(){
                Headers=new(){"Champ","Valeur"},Rows=new(){new[]{"Échéance","Vendredi"}},Complete=true,ExtractedAt=Stamp}}
        },
        Tabs=new(){new(){Name="Historique",Key="historical",Loaded=false}}
    };

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","file","noSource"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Drafts must stay in the disposable test profile");
            var workplace=Path.Combine(root,"workplace.json");
            var cache=Path.Combine(root,"TicketCache");
            if(File.Exists(workplace)||Directory.Exists(cache))throw new InvalidDataException("A fresh fixture is required");
            var seed=new WorkplaceDocument();
            PersonalTicket Add(string id,string title,bool offline=false)
            {
                var t=WorkplaceStore.Remember(seed,Ref(id),title,open:false);
                t.Notes="NOTE-PRIVÉE";t.Offline=offline;
                return t;
            }
            Add("11","Poste");
            Add("12","Deuxième dossier").FollowupDraft="Mon début\r\nde texte";
            Add("13","Écran",true);
            Add("14","Copie absente",true);
            var bodies=new List<TicketDetailResult>{Detail("13","Réseau vérifié")};
            if(mode=="browser")
            {
                Add("15","Brouillon long").FollowupDraft=new string('x',2200);
                Add("16","Long suivi",true);
                bodies.Add(Detail("16",new string('y',2200)));
            }
            foreach(var body in bodies)WorkplaceStore.SaveOffline(cache,body);
            WorkplaceStore.Save(workplace,seed);
            var data=SessionFixture.Data();
            data.Provenance.SourceKind=mode=="file"?"file":"browser";
            data.Provenance.RequestedUrl=data.SourceUrl=mode=="file"?"":Home+"front/ticket.php";
            f.App.Settings.PortalUrl=Home+"front/ticket.php";
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            if(mode!="noSource")f.App.LoadSessionFixture(data);
            f.App.UseOperatorFixture("tech");
            if(mode=="browser"){
                var memory=Detail("42","Suivi en mémoire");
                f.App.AcceptTicketCacheFixture(memory);
                bodies.Add(memory);
            }
            var doc=new{tickets=WorkplaceStore.Load(workplace).Tickets.Select(t=>new{
                t.Key,t.Id,t.Url,t.Title,t.Notes,t.Offline,t.FollowupDraft
            }).ToArray()};
            var details=bodies.ToDictionary(d=>WorkplaceStore.TicketKey(d.Ticket),d=>new{
                d.Ticket,d.Title,d.ReadAt,d.Tabs,sections=d.Sections.Select(s=>new{
                    s.Kind,s.Name,data=new{s.Data.Headers,s.Data.Rows,s.Data.Complete,s.Data.ExtractedAt}
                }).ToArray()
            });
            var revision=f.App.Revision;
            var calls=new List<object>();
            string Normalized(WorkplaceDocument d)
            {
                d.LastSessionStartedAt=null;
                return JsonSerializer.Serialize(d,Json);
            }
            async Task Step(string op,string id,object args,string role="tech",bool large=false)
            {
                var input=JsonSerializer.SerializeToNode(args,Json)!.AsObject();
                if(!input.ContainsKey("ticketKey"))input["ticketKey"]=Key(id);
                var actual=input.DeepClone().AsObject();
                if(large)foreach(var field in new[]{"findings","action","nextStep"})actual[field]=new string('z',6000);
                var before=WorkplaceStore.Load(workplace);
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                await f.Host.SetClipboardAsync(Sentinel);
                JsonNode? result=null;
                string error="";
                try{result=JsonSerializer.SerializeToNode(await f.Call(op,actual),Json);}
                catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException)
                {error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                var events=f.Events.Where(e=>e.Name.StartsWith("workplace.",StringComparison.Ordinal)).Select(e=>new{e.Name,e.Data}).ToArray();
                var after=WorkplaceStore.Load(workplace);
                var saved=op==Compose&&error=="";
                if(saved)
                {
                    var draft=after.Tickets.Single(t=>t.Key==Key(id)).FollowupDraft;
                    if(result?["text"]?.GetValue<string>()!=draft)
                        throw new InvalidDataException("Draft returned differs from persisted text");
                    before.Tickets.Single(t=>t.Key==Key(id)).FollowupDraft=draft;
                }
                var copied=op==Copy&&error=="";
                var expected=copied?after.Tickets.Single(t=>t.Key==Key(id)).FollowupDraft:Sentinel;
                if(f.App.Revision!=revision||Normalized(before)!=Normalized(after)||events.Length!=(saved?1:0)||
                    f.Host.Clipboard!=expected||expected.Contains("NOTE-PRIVÉE",StringComparison.Ordinal))
                    throw new InvalidDataException("Unexpected side effect of draft operation");
                calls.Add(new{role,op,input,large,error,result,events,clipboard=f.Host.Clipboard});
            }

            await Step(Copy,"11",new{text="Ne pas copier ce texte"});
            await Step(Copy,"12",new{},"user");
            await Step(Compose,"12",new{findings="Interdit"},"user");
            await Step(Compose,"12",new{template="Diagnostic et prochaine action",findings="  Constat\r\navec retour  ",
                action="  \t ",nextStep="  Relancer  "});
            await Step(Copy,"12",new{});
            await Step(Compose,"13",new{template="Passation technique",action="  Terminé  ",
                contextRows=new[]{4,1,3,4,0}});
            await Step(Copy,"13",new{});
            await Step(Compose,"14",new{contextRows=new[]{0}});
            await Step(Compose,"14",new{findings="Sans copie lisible"});
            if(mode=="browser")
            {
                await Step(Compose,"11",new{});
                await Step(Compose,"11",new{template="Demande de complément",findings=(string?)null,nextStep="Téléphoner"});
                await Step(Compose,"11",new{template=(string?)null,action="À faire\taujourd’hui"});
                await Step(Copy,"11",new{});
                await Step(Compose,"42",new{contextRows=new[]{0,2,3,5,6,7}});
                await Step(Copy,"42",new{});
                await Step(Compose,"13",new{contextRows=Enumerable.Repeat(1,60).ToArray()});
                await Step(Compose,"13",new{contextRows=Enumerable.Repeat(1,61).ToArray()});
                await Step(Compose,"13",new{contextRows=new[]{-1}});
                await Step(Compose,"13",new{contextRows=new[]{8}});
                await Step(Compose,"13",new{contextRows=(object?)null});
                await Step(Compose,"11",new{contextRows=new[]{0}});
                await Step(Compose,"12",new{template=""});
                await Step(Compose,"12",new{template="Passation technique "});
                await Step(Compose,"12",new{template=new string('x',151)});
                await Step(Compose,"12",new{findings=new string('x',5999)+"😀"});
                await Step(Compose,"12",new{action=new string('x',6001)});
                await Step(Compose,"12",new{nextStep=42});
                await Step(Compose,"12",new{action="abc\u0007def"});
                await Step(Compose,"15",new{},large:true);
                await Step(Compose,"16",new{contextRows=new[]{3}},large:true);
                foreach(var op in new[]{Compose,Copy})
                {
                    await Step(op,"404",new{});
                    await Step(op,"11",new{ticketKey=new string('x',65)});
                    await Step(op,"11",new{ticketKey=(string?)null});
                }
                await Step(Copy,"12",new{});
            }
            cases.Add(new{mode,revision,doc,details,calls});
        }
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{cases},Json);
    }
}
