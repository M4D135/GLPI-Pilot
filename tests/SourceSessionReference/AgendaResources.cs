using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

// Isolated 6.4 reference only. No desktop notifications and no shared folder.
internal static class AgendaResources {
    public static async Task Run(string path) {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:false);
        var database=Path.GetFullPath(new LibraryPreferences().DatabasePath);
        if(!database.StartsWith(Path.GetFullPath(f.Root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Calendar database outside the temporary workspace");
        var calls=new List<object>();
        async Task Read(string op,object args){
            var revision=f.App.Revision;
            string error="";
            JsonNode? answer=null;
            try{
                answer=JsonNode.Parse((await f.Call("calendar."+op,args)).GetRawText());
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){error=e.Message;}
            calls.Add(new{op,args,answer,error,delta=f.App.Revision-revision});
        }
        const string key="ATELIER OUEST";
        const string timeZoneId="Europe/Paris";
        var view=new{from="2040-01-03",to="2040-01-10",timeZoneId};
        var hours=new{day=2,startMinute=520,endMinute=600,capacityMinutes=60};
        var period=new{date="2040-01-04",morningMinutes=40,afternoonMinutes=0};
        var resource=new{key,label="Atelier Ouest",timeZoneId,teamKeys=new[]{"group:Support"},workPeriods=new[]{hours},capacityDays=new[]{period}};
        await Read("conflicts.list",new{});
        await Read("conflicts.list",new{limit=50,offset=100000});
        await Read("conflicts.list",new{limit=51});
        await Read("conflicts.list",new{offset=-1});
        await Read("conflicts.get",new{id="absent"});
        await Read("reminders.check",new{});
        await Read("reminders.check",new{scope="all",notify=false});
        await Read("reminders.check",new{scope="unknown"});
        await Read("identity",new{key});
        await Read("identity",new{});
        await Read("resource.save",new{});
        await Read("resource.save",new{resource=new{key,label="  ",timeZoneId}});
        await Read("resource.save",new{resource=new{key,label="Atelier",timeZoneId,workPeriods=new[]{hours,hours}}});
        await Read("resource.save",new{resource=new{key,label="Atelier",timeZoneId,capacityDays=new[]{period,period}}});
        await Read("resource.save",new{resource=new{key,label="Atelier",timeZoneId,workPeriods=new[]{new{day=0}}}});
        await Read("resource.save",new{resource,expectedRevision=-1});
        await Read("resource.save",new{resource,expectedRevision=4});
        await Read("get",view);
        await Read("resource.save",new{resource});
        await Read("get",view);
        await Read("resource.save",new{resource});
        await Read("resource.save",new{resource,expectedRevision=0});
        await Read("resource.save",new{resource,expectedRevision=1,chooseAsMe=true});
        await Read("identity",new{key});
        await Read("get",view);
        await Read("resource.save",new{resource=new{key,label="Interventions nord",timeZoneId,active=false},expectedRevision=2});
        await Read("get",view);
        await Read("reminders.check",new{scope="mine",notify=false});
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new{calls}));
    }
}
