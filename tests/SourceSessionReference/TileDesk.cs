using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class TileDesk
{
    // Test only the grant state. No browser, image load or network request.
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:false);
        typeof(PilotApplication).GetField("_assignment",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        f.App.UseOperatorFixture("tech");
        var tokens=new List<string>();
        var calls=new List<object>();
        const string tile="https://tile.openstreetmap.org/2/2/1.png";
        async Task Preview(int count)
        {
            for(int i=0;i<count;i++){
                var preview=await f.Call("maps.preview",new{kind="sites",ids=Array.Empty<string>()});
                var token=preview.GetProperty("token").GetString()!;
                if(!Guid.TryParseExact(token,"N",out var key)||key==Guid.Empty||tokens.Contains(token))throw new IOException("Bad preview");
                tokens.Add(token);
            }
        }
        async Task Step(int which,bool enabled)
        {
            var token=which==0?"unknown":tokens[which-1];
            string error="";JsonNode? result=null;
            try{result=JsonSerializer.SerializeToNode(await f.Call("maps.tiles",new{token,enabled}),PilotApplication.Json);}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException){error=e.Message;}
            if(f.App.AllowsMapTileRequest("https://tiles.invalid/2/2/1.png"))throw new IOException("Outside tile URL");
            calls.Add(new{created=tokens.Count,which,enabled,result,error,allowed=f.App.AllowsMapTileRequest(tile)});
        }
        await Step(0,true);
        await Preview(2);await Step(1,true);await Step(2,false);await Step(0,true);
        await Step(2,true);await Step(1,false);await Step(2,false);await Step(2,false);
        await Preview(48);await Step(1,true);
        await Preview(1);await Step(1,true);await Step(51,true);
        await Step(1,false);await Step(51,false);await Step(2,true);
        await Preview(1);await Step(2,true);await Step(2,false);
        if(f.App.AllowsMapTileRequest(tile))throw new IOException("Unrevoked tile grant");
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{calls},PilotApplication.Json));
    }
}
