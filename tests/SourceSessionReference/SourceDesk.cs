// Only fictitious search profiles, no browser, file paths or account data in the result.
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class SourceDesk
{
    const string A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string Missing="eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";
    const string One="https://one.invalid/glpi/front/ticket.php", Two="https://two.invalid/glpi/front/ticket.php";
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("New output required");
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(AppPaths.TestDataRoot!=root||Path.GetFullPath(AppPaths.DataRoot)!=root)
            throw new InvalidOperationException("Temporary profile required");
        var app=f.App;
        typeof(PilotApplication).GetField("_assignment",BindingFlags.Instance|BindingFlags.NonPublic)!
            .SetValue(app,new AdministrationCapabilities.Assignment("admin","tech",false));
        var s=app.Settings;
        s.Sources.Clear();s.ActiveSourceId="";s.PortalUrl=One;
        s.AutoMode="native";s.BrowserChannel="msedge";s.ColumnPreparationMode="current";
        s.MaxPages=53;s.MaxRows=230;s.ExpectedTotal=170;
        s.ListTimeoutSeconds=42;s.DetailTimeoutSeconds=28;s.ReconnectAttempts=1;
        var json=PilotApplication.Json;var calls=new List<object>();
        var aliases=new Dictionary<string,string>();
        string Id(string key)=>aliases.GetValueOrDefault(key,key);
        object Project(SourceProfile p)=>new{id=Id(p.Id),p.Name,p.Url,p.Browser,p.Mode,p.IncludedInCampaign,p.RestoreWorkspace,
            acquisition=p.Acquisition.Where(k=>k.Key is "MaxRows" or "MaxPages" or "ExpectedTotal" or "ListTimeoutSeconds" or "DetailTimeoutSeconds" or "ReconnectAttempts" or "ColumnPreparationMode")
            .ToDictionary(k=>k.Key,k=>k.Value)};
        object State(AppSettings a)=>new{a.PortalUrl,a.AutoMode,a.BrowserChannel,a.ColumnPreparationMode,a.MaxPages,a.MaxRows,a.ExpectedTotal,
             a.ListTimeoutSeconds,a.DetailTimeoutSeconds,a.ReconnectAttempts,activeSourceId=Id(a.ActiveSourceId),sources=a.Sources.Select(Project).ToArray()};
        var initial=State(s);
        async Task Call(string role,string kind,object args,bool stale=false)
        {
            app.UseOperatorFixture(role);
            var prior=app.Revision;
            var input=JsonSerializer.SerializeToNode(args,json)!.AsObject();
            var sent=input.DeepClone().AsObject();sent["revision"]=prior-(stale?1:0);
            var op="sources."+kind;string error="";object? result=null;
            try{
                var raw=await f.Call(op,sent);
                if(kind is "save" or "capture"){
                    string id=raw.GetProperty("id").GetString()!;
                    if(id!=A&&id!=B&&Guid.TryParseExact(id,"N",out _))aliases.TryAdd(id,"new"+aliases.Count);
                    result=Project(raw.Deserialize<SourceProfile>(json)!);
                }else if(kind=="select")result=Id(raw.GetProperty("activeSourceId").GetString()!);
                else result=raw.EnumerateArray().Select(p=>Id(p.GetProperty("id").GetString()!)).ToArray();
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException)
            {error=e.Message;}
            calls.Add(new{role,op,input,stale,result,error,changed=app.Revision!=prior,after=State(app.Settings)});
        }
        var a=new{source=new{id=A,name="  Accueil  ",url=One,mode="native",browser="msedge",includedInCampaign=false,restoreWorkspace=true}};
        var b=new{source=new{id=B,name="Atelier",url=Two,mode="pagination",browser="chrome",acquisition=new{MaxPages="14",MaxRows="82",ExpectedTotal="62",ColumnPreparationMode="all",ReconnectAttempts="3",DetailTimeoutSeconds="37",ListTimeoutSeconds="53"}}};
        foreach(var role in new[]{"user","tech","admin"}){
            await Call(role,"save",a,true);await Call(role,"select",new{id=Missing});
            await Call(role,"capture",new{id=Missing,name="Autre"});
            await Call(role,"remove",new{id=Missing});
            await Call(role,"save",a);
            await Call(role,"select",new{id=A});
            await Call(role,"capture",new{id=A,name=" Réception "});
        }
        await Call("admin","save",b);
        var search=new{source=new{id=B,name="Atelier",url=Two,mode="pagination",browser="chrome",
            acquisition=new Dictionary<string,string>{{"MaxPages","14"},{"MaxRows","82"},{"ExpectedTotal","62"},
                {"ColumnPreparationMode","all"},{"ReconnectAttempts","3"},{"DetailTimeoutSeconds","37"},{"ListTimeoutSeconds","53"}}}};
        await Call("tech","save",search);
        await Call("admin","select",new{id=B},true);
        await Call("tech","select",new{id=B});
        await Call("admin","capture",new{id=A,name="   "});
        await Call("tech","capture",new{id=A},true);
        await Call("admin","capture",new{id=A,name=" Copie "});
        await Call("tech","select",new{id=A});
        await Call("tech","save",new{source=new{id=A,url=One,name=""}});
        await Call("tech","save",new{source=new{id=A,url="",name="Sans URL"}});
        await Call("tech","save",a);
        await Call("admin","capture",new{name="Nouvelle"});
        await Call("admin","remove",new{id=B},true);
        await Call("tech","remove",new{id=B});
        await Call("admin","select",new{id=A});
        await Call("user","remove",new{id=A});
        await Call("tech","remove",new{id=A});
        await Call("tech","select",new{id=A});
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{initial,calls},json));
    }
}
