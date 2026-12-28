// Compile against the unchanged published GLPI-Pilot Core.
using System.Text.Json;
using GlpiPilot.Core;
static object Filter(string input) {
    var p=input.Split(';');
    var filter=new TicketSearchIndexFilter{Status=p[0],Text=p[1],DateFrom=p[2],DateTo=p[3],Category=p[4]};
    try {
        var f=filter.Normalize();
        return new{input,ok=true,f.Status,f.Text,f.DateFrom,f.DateTo,f.Category};
    } catch (InvalidDataException) {return new{input,ok=false};}
}
static object Id(string text){
    try {return new{text,normalized=TicketReferenceResolver.NormalizeId(text)};}
    catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException) {return new{text,normalized=(string?)null};}
}
static object Rate(int delay){
    try {new TicketSearchIndexSchedule{DelayMilliseconds=delay}.Validate();return new{delay,ok=true};}
    catch (InvalidDataException){return new{delay,ok=false};}
}
const string source="https://scope.example/glpi/front/ticket.php";
var settings=new AppSettings{PortalUrl=source,Dashboard=new(){SourceTimeZone="UTC",DateCulture="fr-FR"}};
var inventory=new ExtractionResult{
    Headers=["ID","Titre","Date d'ouverture","Dernière modification","Attribué à - Groupe","Attribué à - Technicien","Statut","Lieu"],
    Rows=[
        ["101","Panne VPN Bordeaux","2025-01-01 00:01","2025-02-01 11:00","Support;Infra","Alice","Nouveau","Est"],
        ["102","VPN accès refusé","2025-01-31 23:59","2025-02-01 11:00","Support","Eve","Résolu","Est"],
        ["103","Imprimante hors service","2024-12-31 23:59","2025-01-02 12:00","Infra","Alice","Clos","Ouest"],
        ["104","Échec accès VPN","Date inconnue","2025-02-01 11:00","Support","Eve","En attente","Nord"]],
    SourceUrl=source,ExtractedAt=DateTimeOffset.UnixEpoch,Complete=true,ExpectedTotal=4,
    Provenance=new(){SearchVerified=true,ScopeVerified=true,ScopeFingerprint="fixture",SourceKind="glpi",RequestedUrl=source}
};
object Selection(string input){
    var p=input.Split(';');string Part(int i)=>i<p.Length?p[i]:"";
    var s=new LibraryCollectionScope{Enabled=true,Text=Part(0),FromDate=Part(1),ToDate=Part(2),SimilarSubject=Part(3),DateRole=Part(4)==""?"created":Part(4)};
    if(Part(5)!="")s.TicketIds=Part(5).Split(',').ToList();
    if(Part(6)!="")s.Fields.Add(new(){Column=Part(6),Values=Part(7).Split(',').ToList()});
    try{
        var plan=LibraryCollectionScopePlanner.Build(inventory,settings,s,new(){SourceDateOrder="ymd",SourceTimeZone="UTC"});
        return new{input,ok=true,ids=plan.Tickets.Select(t=>t.Ticket.Id),unknown=plan.UnknownDates};
    }catch(InvalidDataException){return new{input,ok=false};}
}
static async Task<object> Cases()
{
    var root=Path.Combine(Path.GetTempPath(),"glpi-reference-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try {
        var store=new TicketLibraryStore(Path.Combine(root,"fixture.db"));
        var seeds=new[]{
            new{n=1,title="Erreur imprimante laser",status=2,category="Laser"},
            new{n=2,title="Imprimante laser",status=5,category="Laser"},
            new{n=3,title="Imprimante laser",status=6,category="Autre"},
            new{n=4,title="Écran noir",status=5,category="Laser"},
            new{n=5,title="Imprimante bourrage",status=5,category="Laser"},
            new{n=6,title="Imprimante laser",status=2,category="Laser"},
            new{n=7,title="Erreur E42",status=6,category="Autre"}
        };
        var at=new DateTimeOffset(2026,10,20,12,0,0,TimeSpan.Zero);
        foreach(var c in seeds){
            var seed=new TicketLibrarySeed{Ticket=new(c.n.ToString(),"https://fixture.example/glpi/front/ticket.form.php?id="+c.n),
                Title=c.title,StatusCode=c.status,Status=c.status==5?"Résolu":c.status==6?"Clos":"En cours",Category=c.category,
                LastModifiedRaw="2026-10-20 12:00:00",LastModifiedAt=at,LastModifiedReliable=true,LastModifiedPrecision="seconds",ObservedAt=at};
            var detail=new TicketDetailResult{Ticket=seed.Ticket,Title=c.title,ReadAt=at,Tabs=[new(){Key="timeline",Name="Traitement",Loaded=true}],
                Sections=[new(){Name="Chronologie",Kind="timeline",TabKey="timeline",Data=new(){Headers=["Type","Date","Auteur","Contenu"],Rows=[["Solution","2026-10-20","Fictif","Intervention effectuée"]],Complete=true}}]};
            await store.SaveDetailAsync(seed,detail,new(){Complete=true,TabsLoaded=1,TabsDiscovered=1},"fixture-v1");
        }
        var key=TicketLibraryRules.Key(new("1","https://fixture.example/glpi/front/ticket.form.php?id=1"));
        var result=new List<object>();
        foreach(var term in new string?[]{null,"imprimante","E42","bonjour merci","écran noir"}){
            var matches=await TicketLibraryResolutionService.FindAsync(store,key,term);
            result.Add(new{term,ids=matches.Matches.Select(m=>m.Ticket.Id).ToArray()});
        }
        return new{seeds,result};
    }finally{
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(root,true);
    }
}
var data=new{
    cases=await Cases(),
    inventory=new{inventory.Headers,inventory.Rows},
    selections=new[]{"vpn;2025-01-01;2025-01-31","acces vpn",";;;accès vpn refusé",";;;de la",";2025-02-01;2025-02-01;;updated",";;;;;00101,103",";;;;;;Statut;résolu,Clos",";;;;;;Attribué à - Groupe;Infra",";;;;;;autre;Est",";2025-03-20;2025-01-01"}.Select(Selection),
    filters=new[]{"all;;;;","active;  Écran ;2024-02-29;2024-02-29;  Matériel ","closed;;;;","6;;;;","notold;;;;","0;;;;","all;;2024-02-30;;","all;;9999-12-31;;","1;;2024-04-04;2024-04-02;","2;t\tv;;;","all;"+new string('x',201)+";;;"," all ;titre;;;Exemple"}.Select(Filter),
    ids=new[]{"42","001 234","0","4 2","18446744073709551616","-7","12\u202f345"}.Select(Id),
    rates=new[]{999,1000,3000,60000,60001}.Select(Rate)
};
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(data,new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
