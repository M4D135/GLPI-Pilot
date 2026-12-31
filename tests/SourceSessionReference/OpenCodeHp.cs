// Optional Windows bench. A published archive is provided by path; the test
// never launches the executable, opens a port or touches the installed profile.
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class OpenCodeHp
{
    const string Zip="f91dad3466d573dca1c359f1a9ba65801c4c4412a8ad619f2dc730db9f31c2db";
    const string Exe="b4b4cbf6270d5bfaac54c08933a3a7c6068f9288bdc20cbe435f7621d7d0eda6";
    static string Digest(string path){
        using var file=File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("New output required");
        string archive=Environment.GetEnvironmentVariable("GLPI_OPENCODE_ZIP")??"";
        if(!OperatingSystem.IsWindows()||!Path.IsPathFullyQualified(archive)||archive.StartsWith(@"\\",StringComparison.Ordinal)
           ||new FileInfo(archive).Length!=132591756||Digest(archive)!=Zip)throw new IOException("Expected pinned 2.4.2 archive");
        await using var f=new SessionFixture(loadResult:false);
        string root=Path.GetFullPath(f.Root);
        string component=Path.Combine(root,"Relais","assistant");
        string folder=Path.Combine(component,"opencode-2.4.2");
        string exe=Path.Combine(folder,"opencode.exe");
        string marker=Path.Combine(component,"actif");
        void Private(){
            if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
               ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
               ||Directory.Exists(Path.Combine(AppContext.BaseDirectory,"wad","components"))
               ||Directory.Exists(Path.Combine(AppContext.BaseDirectory,"wad","relais")))
                throw new IOException("A disposable profile without an engine is required");
            foreach(string item in new[]{root,Path.Combine(root,"Relais"),component,folder})
                if(Directory.Exists(item)&&(File.GetAttributes(item)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Unexpected link under test profile");
        }
        Private();
        if(Directory.Exists(folder)||File.Exists(marker))throw new IOException("Expected empty fixture");
        f.App.UseOperatorFixture("tech");
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>throw new IOException("No model allowed"));
        var calls=new List<object>();
        async Task Call(string command,object args){
            Private();
            f.Host.OpenPath=command=="import"?archive:null;
            var result=await f.Call("relais.harness."+command,JsonSerializer.SerializeToNode(args,PilotApplication.Json)!);
            var answer=JsonNode.Parse(result.GetRawText())!;
            Private();
            if(answer["running"]?.GetValue<bool>()==true)throw new IOException("Unexpected execution");
            bool installed=File.Exists(exe);
            if(installed&&(new FileInfo(exe).Length!=278504840||Digest(exe)!=Exe))throw new IOException("Unverified executable");
            string active=File.Exists(marker)?File.ReadAllText(marker):"";
            calls.Add(new{command,args,answer,installed,active});
        }
        await Call("status",new{});
        await Call("import",new{});
        await Call("status",new{});
        if(!File.Exists(exe))throw new IOException("Missing local component");
        await Call("enable",new{on=true});
        await Call("status",new{});
        await Call("enable",new{on=false});
        await Call("status",new{});
        await Call("remove",new{});
        await Call("status",new{});
        if(File.Exists(exe)||Directory.Exists(folder))throw new IOException("Cleanup failed");
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{archiveSha256=Zip,executableSha256=Exe,calls},PilotApplication.Json));
    }
}
