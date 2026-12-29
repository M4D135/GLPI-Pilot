// Exact 6.3.1 handler. A recording test host prevents any browser or network access.
using System.Text.Json;
var p=new Probe();
p.RegisterLicence();
var reply=await p.Action(default,default);
File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{p.Url,reply},new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
class Probe{
 public string Url="";
 public Probe Host=>this;
 public Task OpenExternalAsync(string url){Url=url;return Task.CompletedTask;}
 public Func<JsonElement,CancellationToken,Task<object>> Action=null!;
 void Register(string name,Func<JsonElement,CancellationToken,Task<object>> call){if(name!="relais.cuda.licence")throw new InvalidOperationException(); Action=call;}
 public void RegisterLicence(){
        Register("relais.cuda.licence", async (_, _) =>
        {
            await Host.OpenExternalAsync("https://docs.nvidia.com/cuda/eula/index.html");
            return new { opened = true };
        });
 }
}
