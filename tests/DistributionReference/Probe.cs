// Empty test profile. The production folders and registry are never read.
using GlpiPilot.Core;
using System.Text.Json;
using System.Text.Json.Nodes;
var root=Path.Combine(Path.GetTempPath(),"GLPI-Pilot-Checks-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE","1");
Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",root);
try{
 var cfg=DeploymentConfigurationService.Capture(new AppSettings(),root);
 cfg.AppVersion="6.3.1";
 cfg.Settings.Theme="light";
 cfg.Settings.InterfaceZoomPercent=115;
 var original=DeploymentConfigurationService.Serialize(cfg);
 var doc=JsonNode.Parse(original)!.AsObject();
 var tmp=Path.Combine(root,"pack.json");
 var checks=new List<object>();
 void Check(string name, string text){
  File.WriteAllText(tmp,text);
  try{
   var actual=DeploymentConfigurationService.Read(tmp,root);
   checks.Add(new {name,valid=true,theme=actual.Configuration.Settings.Theme,zoom=actual.Configuration.Settings.InterfaceZoomPercent});
  }catch(Exception e)when(DeploymentConfigurationService.StorageError(e)){checks.Add(new{name,valid=false});}
 }
 var json=doc.ToJsonString();
 Check("original",json);
 Check("repeat",json.Insert(1,"\"schema\":\"glpi-pilot.deployment\","));
 void Change(string name, Action<JsonObject> change){var copy=doc.DeepClone().AsObject();change(copy);Check(name,copy.ToJsonString());}
 Change("schema",d=>d["SchemaVersion"]=2);
 Change("old",d=>d["AppVersion"]="old");
 Change("missing",d=>d.Remove("Options"));
 Change("unsigned",d=>d["UpdatePolicy"]!.AsObject().Remove("RequireSignature"));
 Change("dark",d=>d["Settings"]!["Theme"]="dark");
 if(json.Contains(root,StringComparison.OrdinalIgnoreCase)||json.Contains("GLPI-Pilot-Checks-",StringComparison.OrdinalIgnoreCase)||json.Contains(@"Users\\",StringComparison.OrdinalIgnoreCase))throw new Exception("Test profile leaked");
 // Stable projection only. Query IDs and export paths are private to the temp profile.
 var appearance=new{Theme=cfg.Settings.Theme,InterfaceZoomPercent=cfg.Settings.InterfaceZoomPercent,Interface=doc["Settings"]!["Interface"]};
 File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{appearance,checks},new JsonSerializerOptions{WriteIndented=true}).Replace("\r\n","\n")+"\n");
}finally{Directory.Delete(root,true);}
