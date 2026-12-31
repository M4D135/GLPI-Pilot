using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class TeamDesk
{
    const BindingFlags Fields=BindingFlags.NonPublic|BindingFlags.Instance;
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var app=typeof(PilotApplication);
        var prefs=(LibraryPreferences)app.GetProperty("LibrarySettings",Fields)!.GetValue(f.App)!;
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!Path.GetFullPath(prefs.DatabasePath).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A fresh isolated session is required");
        prefs.AutoSync=false;
        prefs.DisplayName="Atelier";
        app.GetField("_assignment",Fields)!.SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        var calls=new List<object>();
        var ids=new List<string>();
        var created=new Dictionary<string,DateTimeOffset>();
        void Clean(JsonObject item)
        {
            var id=item["id"]!.ToString();
            if(!Guid.TryParseExact(id,"N",out _)||item["author"]!.ToString()!="Atelier")
                throw new InvalidDataException("Only temporary contributions expected");
            if(!ids.Contains(id))ids.Add(id);
            var first=DateTimeOffset.Parse(item["createdAt"]!.ToString());
            var last=DateTimeOffset.Parse(item["updatedAt"]!.ToString());
            if(!created.TryAdd(id,first)&&created[id]!=first||first>last)throw new InvalidDataException("Unexpected dates");
            item.Remove("updatedAt");item.Remove("createdAt");item["id"]=ids.IndexOf(id);
        }
        async Task Step(string op,object? args=null,string role="tech")
        {
            f.App.UseOperatorFixture(role);
            var input=JsonSerializer.SerializeToNode(args??new{},Json)!.AsObject();
            JsonNode? result=null;var error="";
            try{result=JsonSerializer.SerializeToNode(await f.Call("workspace."+op,input),Json);}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or KeyNotFoundException)
            {error=e.Message;}
            if(result is JsonObject obj)
            {
                if(obj["items"] is JsonArray items)foreach(var row in items)Clean(row!.AsObject());
                else if(obj["id"] is not null)Clean(obj);
            }
            foreach(var value in new[]{input,input["item"] as JsonObject})
                if(value?["id"] is JsonNode id&&ids.Contains(id.ToString()))value["id"]=ids.IndexOf(id.ToString());
            calls.Add(new{role,op="workspace."+op,input,result,error});
        }
        await Step("list");
        foreach(var kind in new[]{"note","comment","assignment","knowledge"})
        {
            await Step("save",new{item=new{kind,title="  Écran du bureau "+kind+"  ",body="Conseil d’installation",assignee="Aline"}});
            if(ids.Count==0)throw new InvalidDataException("Unexpected save rejection");
        }
        await Step("list",new{text="ecran bureau"});
        await Step("list",new{text="ALINE installation"});
        await Step("list",new{kind="note"});
        await Step("list",new{ticketKey="absent"});
        await Step("list",new{offset=1,limit=2},"admin");
        await Step("list",new{offset=10});
        await Step("list",new{offset=-1});
        await Step("list",new{limit=0});
        await Step("list",new{limit=101});
        await Step("list",new{text=new string('x',1001)});
        await Step("list",new{text=new string('x',2001)});
        var id=ids[0];
        await Step("get",new{id});
        await Step("get",new{id="absent"});
        await Step("save",new{});
        await Step("save",new{item=new{kind="configuration",title="Refus"}});
        await Step("save",new{item=new{title="Introuvable",ticketKey="absent"}});
        var edit=new{id,title="Diagnostic",body=new string('a',1201),status="done"};
        await Step("save",new{item=edit});
        await Step("save",new{item=edit,expectedRevision=2});
        await Step("save",new{item=new{id,kind="assignment",title="Type"},expectedRevision=1});
        await Step("save",new{item=edit,expectedRevision=1},"admin");
        await Step("save",new{item=edit,expectedRevision=2});
        await Step("list",new{kind="note"});
        await Step("get",new{id});
        foreach(var op in new[]{"list","get","save","remove"})await Step(op,new{id,item=edit,expectedRevision=2},"user");
        await Step("remove",new{id});
        await Step("remove",new{id,expectedRevision=1});
        await Step("remove",new{id="absent",expectedRevision=2});
        await Step("remove",new{id,expectedRevision=2});
        await Step("get",new{id});
        await Step("list");
        if(ids.Count!=4)throw new InvalidDataException("Missing contributions");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(calls,Json));
    }
}
