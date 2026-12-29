// Compare the preflight rules without starting a browser or collecting anything.
using GlpiPilot.Core;
using System.Text.Json;
var results=new List<object>();
foreach (var policy in new[]{"disabled","simulation","local-source","history-source","already-collected","session-locked","editor-open","busy","configuration-incomplete","browser-unavailable","offline","ready"}){
  var s=new AppSettings{PortalUrl=policy=="configuration-incomplete"?"":"https://simulation.glpi-pilot.invalid/front/ticket.php",ExportFolder=Environment.CurrentDirectory};
  s.Automation.CollectOnStartup=policy!="disabled";
  var c=new StartupCollectionContext{Simulation=policy is "simulation" or "disabled",LocalSource=policy=="local-source",HistoricalSource=policy=="history-source",
    AlreadyCollected=policy=="already-collected",SessionLocked=policy=="session-locked",EditorOpen=policy=="editor-open",Busy=policy=="busy",BrowserAvailable=policy!="browser-unavailable",NetworkAvailable=policy!="offline"};
  var decision=StartupCollectionPolicy.Evaluate(s,c);
  if(decision.Reason!=policy)throw new InvalidDataException(policy+" / "+decision.Reason);
  results.Add(new{configured=s.PortalUrl.Length>0,enabled=s.Automation.CollectOnStartup,context=c,decision});
}
File.WriteAllText(args.Single(),JsonSerializer.Serialize(results,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
