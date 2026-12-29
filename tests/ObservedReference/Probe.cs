// In-memory fixture exported from isolated 6.3.1 storage. No GLPI connection.
using System.Text.Json;
using GlpiPilot.Core;
var dir=Path.Combine(Path.GetTempPath(),"GLPI-Pilot-Simulation-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
try {
 using var scope=AppPaths.EnterSimulation(dir);
 var db=new TicketLibraryStore(Path.Combine(dir,"observations.db"));
 var when=DateTimeOffset.Parse("2026-03-16T10:00:00Z");
 string url="https://glpi.invalid";
 RelaisLiveHit Row(string id)=>new(id,"Test fictif "+id,"Résolu",url+"/front/ticket.form.php?id="+id);
 await db.ObserveRelaisTitlesAsync(url,"A",[Row("1"),Row("2"),Row("1")],when,default);
 await db.ObserveRelaisTitlesAsync(url,"B",[Row("1")],when,default);
 var counts=new List<int>();
 foreach(var key in new[]{"A","A","B"}) counts.Add(await db.ForgetRelaisObservedAsync(url,key,null,default));
 File.WriteAllText(args.Single(),JsonSerializer.Serialize(counts)+"\n");
} finally{Directory.Delete(dir,true);}
