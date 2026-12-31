using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Use only a temporary profile. No browser, recipe run, timer or network access.
internal static class RoutineDesk
{
    const BindingFlags Fields=BindingFlags.NonPublic|BindingFlags.Instance;
    const string Get="automation.get", Save="automation.save";
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("New output required");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Temporary profile required");
        var app=typeof(PilotApplication);
        app.GetField("_assignment",Fields)!.SetValue(f.App,new AdministrationCapabilities.Assignment("admin","tech",false));
        var health=(CollectionHealthStore)app.GetField("_health",Fields)!.GetValue(f.App)!;
        if(health.Entries.Count!=0)throw new InvalidDataException("Empty journal required");
        AppSettings Active()=>f.App.Settings;
        var s=Active();
        s.Automation=new();s.Dashboard.PersonalTechnician="";
        var selected=s.Sources.Single(x=>x.Id==SessionFixture.ProfileA);
        foreach(var item in s.Sources)item.IncludedInCampaign=item==selected;
        var calls=new List<object>();
        var phase=0;
        var json=PilotApplication.Json;
        async Task Invoke(string op,object? args=null,string role="tech")
        {
            f.App.UseOperatorFixture(role);
            var input=args??new{};
            var before=JsonSerializer.Serialize(Active().Automation,json);
            JsonNode? result=null;var error="";
            var started=DateTimeOffset.Now;
            try{result=JsonNode.Parse((await f.Call(op,input)).GetRawText());}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException)
            {error=e.Message;}
            var ended=DateTimeOffset.Now;
            if(error!="" && JsonSerializer.Serialize(Active().Automation,json)!=before)
                throw new InvalidDataException("Refusal changed the policy");
            if(result?["next"]!=null)
            {
                var next=result["next"]!.GetValue<DateTimeOffset>();
                if(op==Save&&(next<AutomationPolicy.Next(Active().Automation,started)||next>AutomationPolicy.Next(Active().Automation,ended)))
                    throw new InvalidDataException($"Unexpected deadline {next:O} vs {AutomationPolicy.Next(Active().Automation,started):O}..{AutomationPolicy.Next(Active().Automation,ended):O}");
                result["next"]=true;
            }
            calls.Add(new{phase,role,op,input,result,error,after=JsonSerializer.SerializeToElement(Active().Automation,json)});
        }
        await Invoke(Get);
        await Invoke(Get,null,"user");
        await Invoke(Save,new{scheduledExtraction=false,collectOnStartup=false},"user");
        await Invoke(Save,new{collectOnStartup=false,fixedTimes="14:05; 09:00,09:00",weekDays="1,3,7",quietStartHour=-2,
            quietEndHour=27,freshnessHours=730,failureAlertThreshold=0,ssoAutomationMaxActions=20,intervalMinutes=1});
        await Invoke(Get,null,"admin");
        await Invoke("automation.tick");
        await Invoke("automation.tick",null,"user");
        foreach(var a in new object[]{
            new{fixedTimes="7:30"},new{fixedTimes="24:00"},new{fixedTimes=string.Join(";",Enumerable.Repeat("12:45",25))},
            new{weekDays=",, "},new{weekDays="1,0"},new{steps=Array.Empty<object>()},
            new{steps=new[]{new{kind="extract",enabled=false}}},new{steps=new[]{new{kind="extract"},new{kind="extract"}}},
            new{steps=new[]{new{kind="extract",minimumRows=1}}},new{steps=new[]{new{kind="extract"},new{kind="remote"}}},
            new{steps=new object[]{new{kind="extract"},new{condition="never"}}},
            new{steps=new object[]{new{kind="extract"},new{minimumRows=1000001}}}
        })await Invoke(Save,a);
        await Invoke(Get);
        await Invoke(Save,new{collectOnStartup=false,intervalMinutes=13000,failureAlertThreshold=2,useRecipe=true,
            steps=new object[]{new{kind="extract"},new{condition="complete",minimumRows=2},new{kind="archive",enabled=false},new{kind="alerts"}}},"admin");
        await Invoke(Get);
        var at=new DateTimeOffset(2021,1,1,9,0,0,TimeSpan.Zero);
        foreach(var ok in new[]{true,false,false,true})
        {
            phase++;
            health.Record(selected.Id,selected.Name,ok,"Relevé incomplet",at.AddMinutes(phase));
            await Invoke(Get);
        }
        Active().Dashboard.PersonalTechnician="Fictive";
        phase++;
        await Invoke(Get,null,"admin");
        await Invoke(Save,new{scheduledExtraction=false,collectOnStartup=false});
        await Invoke(Get);
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(output,new{calls},json);
    }
}
