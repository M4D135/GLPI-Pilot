using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class FieldCatalogue
{
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        // Set only the disposable application's ceiling. A preferred role alone
        // is capped by the profile that happened to start this test process.
        typeof(PilotApplication).GetField("_assignment",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        if(!string.Equals(Path.GetFullPath(f.Root),AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The shared workspace must be disposable");
        var calls=new List<object>();var json=PilotApplication.Json;
        var id=FieldPreparationDocuments.CatalogueId;
        var initial=FieldMaterialDefaults.Create();
        var catalogues=new List<JsonNode>();
        int Catalog(JsonNode? n){
            if(n is null)throw new IOException("Missing catalogue");
            var i=catalogues.FindIndex(x=>JsonNode.DeepEquals(x,n));
            if(i>=0)return i;
            catalogues.Add(n.DeepClone());
            return catalogues.Count-1;
        }
        int change(Action<JsonNode> edit){
            var v=JsonSerializer.SerializeToNode(initial,json)!;
            edit(v);return Catalog(v);
        }
        var original=change(_=>{});
        var updated=change(v=>v["references"]![0]!["note"]="À vérifier avant la visite · essai");
        var invalid=change(v=>v["schemaVersion"]=999);
        var duplicate=change(v=>v["categories"]!.AsArray().Add(v["categories"]![0]!.DeepClone()));
        var unknown=change(v=>v["references"]![0]!["categoryId"]=new string('a',32));
        var empty=change(v=>v["references"]![0]!["label"]=" ");
        var archived=change(v=>v["references"]![0]!["archived"]=true);
        async Task Step(string command,object? raw=null,string role="tech",int? catalogue=null){
            var input=JsonSerializer.SerializeToNode(raw??new{},json)!.AsObject();
            var sent=input.DeepClone().AsObject();
            if(catalogue is int index)sent["catalogue"]=catalogues[index].DeepClone();
            JsonNode? result=null;string error="";
            f.App.UseOperatorFixture(role);f.Events.Clear();
            try{
                var x=await f.Call("field."+command,sent);
                result=JsonSerializer.SerializeToNode(x,json);
                if(result?["catalogue"] is JsonNode value) result["catalogue"]=Catalog(value);
            }catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException){
                error=e.Message;
            }finally{f.App.UseOperatorFixture("tech");}
            var state=JsonSerializer.SerializeToNode(await f.Call("field.catalogue.get",new{}),json)!;
            state["catalogue"]=Catalog(state["catalogue"]);
            calls.Add(new{command,input,catalogue,role,result,error,state});
        }
        foreach(var role in new[]{"user","tech","admin"}){
            await Step("catalogue.get",role:role);
            await Step("kits",role:role);
            await Step("close",new{token="absent"},role);
            await Step("versions",new{id=new string('b',32)},role);
            await Step("conflict.resolve",new{id,confirmed=false},role);
            await Step("catalogue.save",role:role);
        }
        await Step("catalogue.save",new{expectedRevision=0},"user",updated);
        await Step("catalogue.save",catalogue:original);
        await Step("catalogue.save",new{expectedRevision=-1},catalogue:updated);
        foreach(var n in new[]{invalid,duplicate,unknown,empty})
            await Step("catalogue.save",new{expectedRevision=0},"admin",n);
        await Step("catalogue.save",new{expectedRevision=0},catalogue:updated);
        await Step("catalogue.save",new{expectedRevision=0},"admin",original);
        await Step("catalogue.save",new{expectedRevision=1},"admin",archived);
        await Step("catalogue.get");
        await Step("conflict.resolve",new{id,confirmed=true});
        await Step("conflict.resolve",new{id,confirmed=true,expectedRevision=2,choice="bad",conflictId="no"});
        await Step("conflict.resolve",new{id,confirmed=true,expectedRevision=2,choice="local",conflictId="no"});
        await Step("catalogue.get",role:"admin");
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{id,catalogues,calls},json));
    }
}
