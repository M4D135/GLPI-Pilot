using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Planning
{
    static JsonSerializerOptions Json => PilotApplication.Json;
    public static Task Run(string path) => Coverage.Run(path, Trace);

    // Reuse the fixed archive, identity and roster of the coverage comparison.
    static async Task Trace(SessionFixture f,string mode,string home,List<object> calls)
    {
        var path = Path.Combine(f.Root,"dispatch-scenario.json");
        if(File.Exists(path)) throw new IOException("A fresh fixture is required.");
        var revision=f.App.Revision;
        string Key(string id) => WorkplaceStore.TicketKey(new TicketReference(id,home+"front/ticket.form.php?id="+id));
        async Task Step(string command,object args,bool stale=false,bool cancel=false,string role="tech")
        {
            var op="workplace.planning."+command;
            var input=JsonSerializer.SerializeToNode(args,Json)!.AsObject();
            if(command is not ("save" or "remove")) input["revision"]=revision+(stale?1:0);
            var output=Path.Combine(f.Root,$"scenario-{calls.Count}.csv");
            f.Host.SavePath=cancel?null:output;
            var before=File.Exists(path)?File.ReadAllText(path):"";
            var clip=f.Host.Clipboard;
            f.App.UseOperatorFixture(role);
            f.Events.Clear();
            JsonElement? result=null;
            string error="";
            try {result=await f.Call(op,input);}
            catch(Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException) {error=e.Message;}
            finally {f.App.UseOperatorFixture("tech");}
            var state=TechnicianPlanningService.Load(path);
            bool changed=File.ReadAllText(path)!=before;
            var csv=File.Exists(output)?Encoding.UTF8.GetString(File.ReadAllBytes(output)):null;
            var copy=clip==f.Host.Clipboard?null:f.Host.Clipboard;
            if(f.App.Revision!=revision || (error!=""&&(changed||copy!=null||csv!=null))) throw new InvalidDataException("Unexpected side effect");
            calls.Add(new{op,input,role,result,error,state,changed,cancel,csv,copy});
        }
        await Step("save",new{name="Équipe du jeudi",date="2026-10-22"});
        await Step("get",new{pageSize=3});
        await Step("assign",new{ticketKey=Key("12"),technicianKey="bob",minutes=45,note="Ligne 1\nLigne 2"});
        await Step("recommend",new{ticketKey=Key("12"),requiredSkills=new[]{"Réseau","réseau"}});
        await Step("handover",new{technicianKey="ana"});
        await Step("export",new{});
        await Step("remove",new{ticketKey=Key("12")});
        if(mode!="browser")return;
        await Step("save",new{clear=true});
        await Step("save",new{name="  "});
        await Step("save",new{date="2026-20-20"});
        await Step("assign",new{ticketKey=Key("12"),technicianKey="ABSENT"});
        await Step("assign",new{ticketKey=Key("12"),technicianKey="Ana"});
        await Step("assign",new{ticketKey=Key("12"),technicianKey="Ana",overrideConfirmed=true,note="=Test"});
        await Step("assign",new{ticketKey=Key("13"),technicianKey="Bob",minutes=0});
        await Step("assign",new{ticketKey=Key("13"),technicianKey="Bob",minutes=30});
        await Step("assign",new{ticketKey=Key("12"),technicianKey="Jo",minutes=20,note="=Test"});
        await Step("get",new{search="Sud",pageSize=1,proposalPage=1});
        await Step("recommend",new{ticketKey=Key("13")});
        await Step("recommend",new{ticketKey=Key("12"),requiredSkills=new[]{"\r"}});
        await Step("recommend",new{ticketKey="absent"});
        await Step("export",new{},cancel:true);
        await Step("export",new{});
        await Step("remove",new{ticketKey="absent"});
        await Step("handover",new{technicianKey="INCONNU"});
        await Step("handover",new{technicianKey="Ana",copy=true,save=true});
        await Step("get",new{pageSize=2,page=1});
        foreach(var cmd in new[]{"get","recommend","assign","handover","save","export","remove"})
        {
            await Step(cmd,new{},role:"user");
            if(cmd is not ("save" or "remove"))await Step(cmd,new{},stale:true);
        }
        await Step("save",new{confirmed=true,clear=true});
        await Step("get",new{page=0,pageSize=101});
        await Step("get",new{page=0,pageSize=2});
    }
}
