using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class TerrainCsv
{
    static JsonSerializerOptions Json=>PilotApplication.Json;
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cases=new List<object>();
        const string text="Type;Id;Nom;CodePostal\r\nVille;11111111111111111111111111111111;École d’été;00200\r\nVille;22222222222222222222222222222222;\"Le Port ; Hôtel\";00700\r\n";
        foreach(var (label,encoding) in new (string,Encoding)[]{
            ("utf8",new UTF8Encoding(true)),("le",Encoding.Unicode),("be",Encoding.BigEndianUnicode),
            ("ansi",Encoding.GetEncoding(1252)),("utf32",Encoding.UTF32)})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(AppPaths.TestDataRoot!=root||Path.GetFullPath(AppPaths.DataRoot)!=root)
                throw new InvalidDataException("A fresh fixture is required");
            f.App.UseOperatorFixture("tech");
            var revision=f.App.Revision;
            string name=label+".csv";
            var input=f.Host.OpenPath=Path.Combine(root,name);
            File.WriteAllText(input,text,encoding);
            var state=await f.Call("terrain.reference.state",new{});
            int draftVersion=state.GetProperty("draftVersion").GetInt32();
            JsonObject? preview=null;
            string error="",csv="";
            int rows=0;
            try{
                preview=JsonSerializer.SerializeToNode(await f.Call("terrain.reference.import",new{draftVersion}),Json)!.AsObject();
            }catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or IOException){error=e.Message;}
            if(preview is not null){
                var token=preview["token"]!.GetValue<string>();
                if(!Guid.TryParseExact(token,"N",out _))throw new InvalidDataException("Bad preview");
                preview["token"]="e0000000000000000000000000000001";
                var merged=await f.Call("terrain.reference.importApply",new{draftVersion,token,confirmed=true});
                var result=f.Host.SavePath=Path.Combine(root,"export.csv");
                var saved=await f.Call("terrain.reference.export",new{draftVersion=merged.GetProperty("draftVersion").GetInt32()});
                rows=saved.GetProperty("rows").GetInt32();
                if(saved.GetProperty("path").GetString()!=result||rows!=2)throw new InvalidDataException("Wrong export");
                csv=Encoding.UTF8.GetString(File.ReadAllBytes(result));
            }
            if(f.App.Revision!=revision||((label=="utf32")!=(error.Length>0)))throw new InvalidDataException("Bad draft "+label+" "+error);
            cases.Add(new{label,name,bytes=File.ReadAllBytes(input).Select(b=>(int)b).ToArray(),revision,draftVersion,preview,error,rows,csv});
        }
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{cases},Json));
    }
}
