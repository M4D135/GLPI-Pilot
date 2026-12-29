// Run in a pinned 6.3.1 AssistantChecks build. No driver, download or external connection.
using System.Text.Json;
using GlpiPilot.Core;
var dir=Path.Combine(Path.GetTempPath(),"GLPI-Pilot-Simulation-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
var results=new List<object>();
try {
 using var scope=AppPaths.EnterSimulation(dir);
 var root=RelaisCudaRuntime.Root;
 void Snapshot(string stage)=>results.Add(new{stage,installed=RelaisCudaRuntime.Installed,enabled=RelaisCudaRuntime.Enabled,removable=RelaisCudaRuntime.Removable});
 Snapshot("initial");
 Directory.CreateDirectory(root);
 var id="abcdef0123456789abcdef0123456789";
 File.WriteAllText(Path.Combine(root,"installation"),id);
 var bin=Directory.CreateDirectory(Path.Combine(root,id,"bin")).FullName;
 File.WriteAllText(Path.Combine(bin,"intrus.dll"),"fixture");
 File.WriteAllText(Path.Combine(root,"tiers.txt"),"fixture");
 Snapshot("incomplete");
 try { await RelaisCudaRuntime.SelectAsync(true,default);throw new Exception("incomplete accepted"); }
 catch(InvalidDataException){Snapshot("rejected");}
 using var http=new HttpClient(new Offline());
 try { await RelaisCudaRuntime.InstallAsync(new CancellationToken(true),http);throw new Exception("uncancelled"); }
 catch(OperationCanceledException){Snapshot("cancelled");}
 File.WriteAllText(Path.Combine(root,"CUDA0"),"CUDA0");
 await RelaisCudaRuntime.SelectAsync(false,default);
 Snapshot("cpu");
 await RelaisCudaRuntime.RemoveAsync(default);
 if (!File.Exists(Path.Combine(root,"tiers.txt"))) throw new Exception("tiers");
 Snapshot("removed");
} finally { Directory.Delete(dir,true); }
object Archive(RelaisModelFile a, RelaisCudaRuntime.Entry[] entries)=>new{name=a.FileName,a.Bytes,a.Sha256,downloadUrl=a.Release,entries};
var data=new {states=results,archives=new[]{Archive(RelaisCudaRuntime.Engine,RelaisCudaRuntime.EngineFiles),Archive(RelaisCudaRuntime.Libraries,RelaisCudaRuntime.LibraryFiles)},fit=RelaisCudaRuntime.FitArguments};
File.WriteAllText(args.Single(),JsonSerializer.Serialize(data,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
class Offline : HttpMessageHandler {
 protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel)=>Task.FromCanceled<HttpResponseMessage>(new CancellationToken(true));
}
