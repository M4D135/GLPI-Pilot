using GlpiPilot.Core;
using System.Text.Json;
using Catalog = GlpiPilot.Core.RelaisModelCatalog;
var rows=new List<object>();
string[] legacy = [Catalog.FastId, Catalog.DefaultId, Catalog.PortableId, Catalog.BalancedId, Catalog.BonsaiId, Catalog.ExpertId];
foreach(var id in Catalog.ChatIds.Concat(legacy)){
 foreach(var pair in new[]{("auto","fast"),("off","balanced"),("high","deep"),("low","balanced"),("xhigh","fast")}){
   double? temperature = pair.Item1=="low" ? 0.125 : null;
   var d=RelaisGenerationSettings.Describe(id,RelaisGenerationSettings.Create(pair.Item1,temperature),pair.Item2);
   rows.Add(new {id,reasoning=pair.Item2,generation=d});
 }
}
var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
var checks=new List<bool>();
Directory.CreateDirectory(Path.Combine(root,"upstream"));
var names=new[]{"glpi_bridge.py","runtime.json","upstream/upstream.json"};
try{
 using var k=new RelaisKbza(root,Path.Combine(root,"private"));
 checks.Add(k.Installed);
 foreach(var name in names){File.WriteAllText(Path.Combine(root,name),"");checks.Add(k.Installed);}
}finally{
 foreach(var name in names){File.Delete(Path.Combine(root,name));}
 Directory.Delete(Path.Combine(root,"upstream"));Directory.Delete(root);
}
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new {rows,checks,folder=RelaisKbza.Folder,upstream=RelaisKbza.UpstreamCommit},new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
