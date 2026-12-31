// Real 6.4 handlers in a private Windows fixture. Never call install on an idle
// scheduler. No program, valid archive, server, engine or downloadable input.
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class HarnessDesk
{
    const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    const string H="relais.harness.", G="relais.graphics.";
    static JsonSerializerOptions Json=>PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:false);
        string root=Path.GetFullPath(f.Root);
        string app=Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        var component=Path.Combine(root,"Relais","assistant");
        var choice=Path.Combine(root,"Relais","puce-graphique");
        var active=Path.Combine(component,"actif");
        var archive=Path.Combine(root,"invalid.zip");
        void Private()
        {
            if(!OperatingSystem.IsWindows()||root.StartsWith(@"\\",StringComparison.Ordinal)
                ||!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
                ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
                ||File.Exists(Path.Combine(app,"GLPI-Pilot.exe"))||File.Exists(Path.Combine(app,"wad","version.json"))
                ||Directory.Exists(Path.Combine(app,"wad","components"))||Directory.Exists(Path.Combine(app,"wad","relais"))
                ||Directory.Exists(Path.Combine(component,"opencode-2.4.2")))
                throw new IOException("Expected isolated Windows fixture without any bundled or installed component");
            foreach(string folder in new[]{Path.Combine(root,"Relais"),component})
                if(Directory.Exists(folder)&&(File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Unexpected link under fixture");
        }
        Private();
        if(File.Exists(active)||File.Exists(choice)||File.Exists(archive))throw new IOException("Expected a fresh fixture");
        // This ceiling is local to the synthetic instance. Never set workstation policy.
        typeof(PilotApplication).GetField("_assignment",Fields)!.SetValue(f.App,
            new AdministrationCapabilities.Assignment("admin","tech",false));
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>throw new IOException("Unexpected model invocation"));
        string role="user";
        void Profile(string r)
        {
            role=r;f.App.UseOperatorFixture(role);
            if(typeof(PilotApplication).GetProperty("CurrentAudience",Fields)!.GetValue(f.App)?.ToString()!=role)
                throw new IOException("Wrong profile");
        }
        File.WriteAllBytes(archive,[0x50,0x4b,0x00,0x01]);
        var jobField=typeof(PilotApplication).GetField("_relaisHarnessInstall",Fields)!;
        if(jobField.GetValue(f.App)!=null)throw new IOException("Unexpected real installer");
        using var cancel=new CancellationTokenSource();
        var job=Activator.CreateInstance(jobField.FieldType,Fields|BindingFlags.Public,null,new object[]{cancel},null)
            ?? throw new IOException("Missing task holder");
        var state=job.GetType().GetField("State")!;
        var message=job.GetType().GetField("Message")!;
        var received=job.GetType().GetField("Received")!;
        var calls=new List<object>();
        string phase="idle", seed="";
        void Stage(string name,string text)
        {
            phase=name;
            state.SetValue(job,name);
            message.SetValue(job,text);
            received.SetValue(job,42_001L);
            jobField.SetValue(f.App,job);
        }
        async Task Call(string command,object? raw=null,bool pick=false)
        {
            Private();
            var args=JsonSerializer.SerializeToNode(raw??new{},Json)!.AsObject();
            f.Host.OpenPath=pick?archive:null;
            if(command==H+"install"&&(!ReferenceEquals(jobField.GetValue(f.App),job)
                ||(string?)state.GetValue(job)!="downloading"))
                throw new IOException("The install handler must reject a duplicate. Idle installs are forbidden.");
            var revision=f.App.Revision;
            JsonNode? answer=null;
            string error="";
            try{answer=JsonNode.Parse((await f.Call(command,args)).GetRawText());}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException){error=e.Message;}
            if((command==H+"install"||command==H+"import"&&pick)&&error=="")
                throw new IOException("Unexpected successful installation");
            Private();
            if(File.ReadAllBytes(archive).Length!=4||answer?["running"]?.ToString()=="true"
                ||answer?["installed"]?.ToString()=="true"||answer?["active"]?.ToString()=="true")
                throw new IOException("Unexpected component activity");
            string graphics=File.Exists(choice)?File.ReadAllText(choice):"auto";
            string accepted=File.Exists(active)?File.ReadAllText(active):"";
            calls.Add(new{role,command,args,pick,seed,phase,answer,error,graphics,accepted,
                cancelled=cancel.IsCancellationRequested,changed=revision!=f.App.Revision});
            seed="";
        }

        Profile("user");
        await Call(H+"status");await Call(H+"enable",new{on=true});await Call(H+"import",pick:true);
        await Call(H+"remove");await Call(H+"install.cancel");await Call(G+"status");await Call(G+"use",new{use="toujours"});
        Profile("tech");
        await Call(H+"status");await Call(H+"install.cancel");await Call(H+"remove");
        await Call(H+"import",new{path="invalid.zip"});await Call(H+"import",pick:true);
        await Call(H+"enable",new{on=true});await Call(H+"enable",new{on="yes"});
        await Call(H+"enable",new{on=(bool?)null});await Call(H+"enable",new{on=false});await Call(H+"status");
        Directory.CreateDirectory(component);
        // Accepted version marker only, as if files were lost. Never create an executable.
        foreach(string value in new[]{"1.0.0","2.4.2"})
        {
            Private();
            seed=value;File.WriteAllText(active,value);
            await Call(H+"status");await Call(H+"enable",new{on=true});await Call(H+"enable");await Call(H+"status");
        }
        Profile("admin");
        await Call(H+"remove");await Call(H+"remove");await Call(H+"import");await Call(H+"import",pick:true);
        await Call(H+"enable",new{on=true});await Call(H+"enable",new{on=false});await Call(H+"status");

        // A task holder without any worker. Test duplicate/busy protection,
        // real token cancellation and rendering of terminal phases separately.
        Stage("downloading","");
        foreach(var r in new[]{"user","tech","admin"})
        {
            Profile(r);
            await Call(H+"status");await Call(H+"install");await Call(H+"remove");
            await Call(H+"install.cancel");await Call(H+"status");
        }
        if(!cancel.IsCancellationRequested)throw new IOException("Cancellation was ignored");
        Stage("cancelled","Téléchargement interrompu. Il reprendra où il s’est arrêté.");
        await Call(H+"status");await Call(H+"install.cancel");await Call(H+"enable",new{on=false});await Call(H+"remove");
        Stage("failed","Archive de test refusée.");
        await Call(H+"status");await Call(H+"install.cancel");await Call(H+"remove");
        jobField.SetValue(f.App,null);

        Profile("tech");
        await Call(G+"status");await Call(G+"use",new{use="toujours"});await Call(G+"status");
        await Call(G+"use");await Call(G+"use",new{use=42});await Call(G+"use",new{use="AUTO"});
        await Call(G+"use",new{use="toujours "});await Call(G+"use",new{use=string.Concat(Enumerable.Repeat("😀",9))});
        await Call(G+"use",new{use="jamais"});await Call(G+"status");
        Profile("user");await Call(G+"use",new{use="auto"});await Call(G+"status");
        Profile("admin");
        await Call(G+"status");await Call(G+"use",new{use="auto"});await Call(G+"status");
        await Call(G+"use",new{use="toujours"});await Call(G+"use",new{use="jamais"});await Call(G+"use",new{use="auto"});
        await Call(G+"status");await Call(H+"status");
        if(f.Events.Any(e=>e.Name=="relais.harness.progress"))throw new IOException("Unexpected live installation");
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{calls},Json);
    }
}
