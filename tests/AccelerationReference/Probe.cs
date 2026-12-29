// Pinned GLPI 6.3.1 storage rules. No process, driver or download.
using System.Text.Json;
using GlpiPilot.Core;
var dir=Path.Combine(Path.GetTempPath(),"GLPI-Pilot-Simulation-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
var results=new List<object>();
try{
 using var scope=AppPaths.EnterSimulation(dir);
 var graphics=Path.Combine(dir,"Relais","puce-graphique");
 var root=RelaisCudaRuntime.Root;
 Directory.CreateDirectory(root);
 File.WriteAllText(Path.Combine(root,"ignored.lock"),"");
 var id="ABCDEF0123456789ABCDEF0123456789";
 void Snapshot(string stage)=>results.Add(new{stage,use=RelaisGraphicsRuntime.Use,installed=RelaisCudaRuntime.Installed,enabled=RelaisCudaRuntime.Enabled,removable=RelaisCudaRuntime.Removable,bundled=RelaisCudaRuntime.Bundled});
 Snapshot("empty");
 File.WriteAllText(graphics,"toujours");
 File.WriteAllText(Path.Combine(root,"installation"),id);
 File.WriteAllText(Path.Combine(root,"CUDA0"),"CUDA0");
 Snapshot("choice");
 Directory.CreateDirectory(Path.Combine(root,id.ToLowerInvariant(),"bin"));
 File.WriteAllText(graphics,"jamais");
 Snapshot("installed");
 File.WriteAllText(Path.Combine(root,"installation"),id+"\n");
 File.WriteAllText(Path.Combine(root,"CUDA0"),"CUDA0\n");
 File.WriteAllText(graphics,"toujours\n");
 Snapshot("invalid");
 File.WriteAllText(Path.Combine(root,"installation"),new string('Z',32));
 Snapshot("not-guid");
}finally{Directory.Delete(dir,true);}
File.WriteAllText(args.Single(),JsonSerializer.Serialize(results,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
