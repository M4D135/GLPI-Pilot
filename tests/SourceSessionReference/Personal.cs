using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Personal
{
    static JsonSerializerOptions Json => PilotApplication.Json;

    public static async Task Run(string path)
    {
        if(File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","noSource"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The private document must be isolated");
            var file=Path.Combine(root,"workplace.json");
            if(File.Exists(file)) throw new InvalidDataException("A fresh profile is required");
            var data=SessionFixture.Data();
            data.Rows.Add(["56"," Postes \n et écrans ","En attente","106",""]);
            data.Rows.Add(["57","Ancienne valeur","Résolu","107",""]);
            data.Rows.Add(["?","Sans référence","Nouveau","108",""]);
            if(mode=="browser") f.App.LoadSessionFixture(data);
            f.App.UseOperatorFixture("tech");
            var revision=f.App.Revision;
            var calls=new List<object>();
            string Key(string id)=>WorkplaceStore.TicketKey(new TicketReference(id,"http://session-glpi.test/glpi/front/ticket.form.php?id="+id));
            string a=Key("42"),b=Key("56"),c=Key("57");
            async Task Step(string command,object args,string role="tech")
            {
                string op="workplace."+command;
                var input=JsonSerializer.SerializeToNode(args,Json)!.AsObject();
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                JsonNode? result=null;
                string error="";
                try{ result=JsonSerializer.SerializeToNode(await f.Call(op,input),Json); }
                catch(Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
                { error=e.Message; }
                finally{f.App.UseOperatorFixture("tech");}
                var events=f.Events.Where(e=>e.Name.StartsWith("workplace.",StringComparison.Ordinal)).Select(e=>new{e.Name,e.Data}).ToArray();
                if(f.App.Revision!=revision)throw new InvalidOperationException("Unexpected revision");
                var doc=WorkplaceStore.Load(file);
                calls.Add(new{op,role,input,result,error,events,order=doc.Tickets.Select(t=>new{t.Id,t.QueueOrder}).ToArray()});
            }
            await Step("get",new{});
            await Step("preferences.save",new{defaultSection=" résumé ",favoriteSections=new[]{"  a ","a","B","a"},sectionOrder=new[]{"x","x","y"},
                daySearch=" panne ",dayScope=4,daySelectedKey=a,desktopReminders=false,groupTimelineByDay=false,activeWorkspace=" my "});
            await Step("preferences.save",new{dayScope=8});
            await Step("preferences.save",new{daySearch=new string('x',301)});
            await Step("preferences.save",new{favoriteSections=Enumerable.Range(1,61).Select(i=>i.ToString()).ToArray()});
            await Step("template.save",new{name=" Essai ",items=new[]{"  A  ","","B"}});
            await Step("template.save",new{name=" ",items=new[]{"A"}});
            await Step("template.remove",new{name="Essai"});
            await Step("queue.add",new{revision,rows=new[]{1,0,1,2,3}});
            if(mode=="browser")
            {
                await Step("queue.add",new{revision,rows=new[]{0,1}});
                await Step("queue.add",new{revision,rows=new[]{1,10}});
                await Step("queue.add",new{revision,rows=Array.Empty<int>()});
                await Step("queue.add",new{revision=revision+1,rows=new[]{0}});
                await Step("queue.move",new{ticketKey=a,direction=-1});
                await Step("queue.move",new{ticketKey=c,direction=1});
                await Step("personal.save",new{ticketKey=b,pinned=true,notes="  Note\r\nlocale ",queued=false,checklist=new[]{new{text=" un ",done=true},new{text="deux",done=false}},
                    reminderAt="2026-07-14T09:00:00+02:00",reminderContact="Nina",reminderZone="Sud",snoozeReason=" motif "});
                await Step("personal.save",new{ticketKey=b,snoozedUntil="2098-01-01T10:00:00+01:00",queued=true});
                await Step("reminders.check",new{});
                await Step("personal.save",new{ticketKey=b,snoozedUntil=""});
                await Step("reminders.check",new{});
                await Step("personal.save",new{ticketKey=b,reminderAt="",offline=false});
                await Step("personal.save",new{ticketKey=b,reminderAt="hier"});
                await Step("personal.save",new{ticketKey=b,notes=new string('x',8001)});
                await Step("personal.save",new{ticketKey=b,offline=true});
                await Step("personal.remove",new{ticketKey=b});
                await Step("personal.remove",new{ticketKey=b,confirmed=true});
                await Step("personal.remove",new{ticketKey=b,confirmed=true});
                await Step("get",new{});
            }
            foreach(var command in new[]{"get","preferences.save","personal.save","personal.remove","queue.add","queue.move","reminders.check","template.save","template.remove"})
                await Step(command,new{ticketKey=a,confirmed=true,revision,rows=new[]{0}},"user");
            cases.Add(new{mode,revision,data.Headers,data.Rows,data.SourceUrl,calls});
        }
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{cases},Json);
    }
}
