// Compare the published list policy, SQLite archive, search ordering and JSONL export.
using GlpiPilot.Core;
using System.Text.Json;
using System.Text.Json.Nodes;

const string site="https://glpi.invalid/support";
var dir=Directory.CreateTempSubdirectory("glpi-objects-");
try {
    var urls=new List<object>();
    foreach(string key in BrowserService.ObjectKeys().Concat(new[]{"ticket","Computer","../computer","plugin","computer.php","user?x=1",""})) {
        string url="";
        try {url=BrowserService.ObjectListUrl(site+"/front/ticket.php",key);} catch(InvalidDataException){}
        urls.Add(new{key,url});
    }
    var store=new TicketLibraryStore(Path.Combine(dir.FullName,"library.sqlite"));
    var ct=CancellationToken.None;
    string[] headers=["Nom","Ville"];
    GlpiArchiveObject Row(int n)=>new(n.ToString(),"Poste "+n,["Poste "+n,n%2==0?"Évry":"Nantes"]);
    var rows=Enumerable.Range(1,53).Reverse().Select(Row).ToArray();
    var first=new GlpiObjectListPage(0,53,30,"A",headers,rows[..30]);
    var second=new GlpiObjectListPage(30,53,30,"A",headers,rows[30..]);
    var state=await store.StartObjectArchiveAsync(site,"computer",first,false,ct);
    state=await store.SaveObjectPageAsync(site,"computer",state,first,ct);
    async Task<object[]> Summary()=> (await store.ObjectArchiveListAsync(site,ct)).Select(s=>(object)new{s.Module,s.Records,s.Expected,s.Complete}).ToArray();
    var partial=await Summary();
    string duplicate="";
    try {await store.SaveObjectPageAsync(site,"computer",state,second with {Rows=[rows[0],..second.Rows[1..]]},ct);}
    catch(InvalidDataException ex){duplicate=ex.Message;}
    var unchanged=await Summary();
    await store.SaveObjectPageAsync(site,"computer",state,second,ct);
    var monitor=new GlpiObjectListPage(0,1,30,"A",headers,[new("31","Écran",["Écran","Tours"])]);
    var other=await store.StartObjectArchiveAsync(site,"monitor",monitor,false,ct);
    await store.SaveObjectPageAsync(site,"monitor",other,monitor,ct);
    var full=await Summary();
    var searches=new List<object>();
    foreach(var (module,query,offset) in new[]{("","",0),("","",50),("computer","poste 1",0),("","ÉVRY",1),("","évry",0),("monitor","31",0),("monitor","Tours",1),("computer","NANTES",2),("","Tours",0)}) {
        var items=await store.FindObjectsAsync(site,module,query,offset,ct);
        searches.Add(new{module,query,offset,ids=items.Select(r=>r.Module+"#"+r.Id)});
    }
    var path=Path.Combine(dir.FullName,"export.jsonl");
    long count=await store.ExportObjectArchiveAsync(site,"",path,ct);
    var sample=File.ReadLines(path).Select(s=>JsonNode.Parse(s)!.AsObject()).ToList();
    foreach(var node in sample)node.Remove("observedAt");
    File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{urls,partial,duplicate,unchanged,full,searches,count,sample})+"\n");
} finally { dir.Delete(true); }
namespace GlpiPilot.Core {
public sealed partial class BrowserService {
    public static IEnumerable<string> ObjectKeys()=>ObjectLists.Order(StringComparer.Ordinal);
}
}
