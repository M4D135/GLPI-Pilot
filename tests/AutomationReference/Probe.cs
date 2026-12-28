using GlpiPilot.Core;
using System.Text.Json;
var zone=TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");
var cases=new List<object>();
void Test(AutomationSettings settings, string iso="2026-03-23T09:00:00+01:00") {
    var at=DateTimeOffset.Parse(iso);
    var recipe=settings.Copy();
    try {
        var times=AutomationPolicy.Times(recipe.FixedTimes).Select(v=>v.ToString("HH:mm")).ToArray();
        var days=AutomationPolicy.Days(recipe.WeekDays).Order().ToArray();
        AutomationPolicy.ValidateRecipe(recipe.Steps);
        recipe.Normalize();
        var due=AutomationPolicy.Next(recipe,at,zone).ToUnixTimeSeconds();
        var quiet=AutomationPolicy.IsQuiet(recipe,at,zone);
        var steps=new List<bool[]>();
        foreach(bool complete in new[]{false,true})
            foreach(int n in new[]{0,2,3}){
                var data=new ExtractionResult{Complete=complete,Rows=Enumerable.Range(0,n).Select(i=>new[]{"x"}).ToList()};
                steps.Add(recipe.Steps.Select(step=>AutomationPolicy.ShouldRun(step,step.Kind=="extract"?null:data)).ToArray());
            }
        cases.Add(new{settings,at=at.ToUnixTimeSeconds(),recipe,times,days,due,quiet,steps});
    } catch (Exception e) when (e is InvalidDataException or InvalidOperationException){
        cases.Add(new{settings,at=at.ToUnixTimeSeconds(),error=e.Message});
    }
}
Test(new());
Test(new(){IntervalMinutes=-1,FailureAlertThreshold=0,QuietStartHour=26,QuietEndHour=-2,FreshnessHours=0,SsoAutomationMaxActions=50,CollectOnStartup=false});
Test(new(){IntervalMinutes=10200,FailureAlertThreshold=90,FreshnessHours=800,SsoAutomationMaxActions=-10,ScheduledExtraction=true,RunCampaign=true,QuietHours=false});
Test(new(){FixedTimes="10:00 09:00;09:00,01:00",WeekDays="1,2,7,2",QuietStartHour=9,QuietEndHour=11});
Test(new(){FixedTimes="09:00",WeekDays="1",QuietStartHour=10,QuietEndHour=10});
Test(new(){FixedTimes="02:30",WeekDays="7"},"2026-03-28T15:00:00Z");
Test(new(){FixedTimes="02:30",WeekDays="7"},"2026-10-25T00:40:00Z");
Test(new(){FixedTimes="08:00",WeekDays="1,3",QuietStartHour=7,QuietEndHour=9},"2026-06-01T07:00:00Z");
Test(new(){FixedTimes="08:00",WeekDays="1,3"},"2026-05-31T23:30:00Z");
Test(new(){UseRecipe=true,Steps=[new(){Kind="xlsx",Enabled=false},new(){Kind="extract"},new(){Kind="quality",MinimumRows=3},new(){Kind="alerts",Condition="complete"},new(){Kind="archive",Condition="incomplete"},new(){Kind="csv",MinimumRows=2,Condition="complete"}]});
foreach(string text in new[]{"9:00","09:1","24:00","12:60","10:00:00",string.Join(";",Enumerable.Repeat("12:00",25))}) Test(new(){FixedTimes=text});
foreach(string text in new[]{"",",,","0","8","3;2"}) Test(new(){WeekDays=text});
Test(new(){Steps=[]});
Test(new(){Steps=[new(){Kind="extract",Enabled=false}]});
Test(new(){Steps=[new(){Kind="extract"},new(){Kind="extract"}]});
Test(new(){Steps=[new(){Kind="extract",Condition="complete"}]});
Test(new(){Steps=[new(){Kind="extract",MinimumRows=1}]});
Test(new(){Steps=[new(){Kind="quality"},new(){Kind="extract"}]});
Test(new(){Steps=[new(){Kind="extract"},new(){Kind="unknown",Enabled=false}]});
Test(new(){Steps=[new(){Kind="extract"},new(){Condition="never"}]});
Test(new(){Steps=[new(){Kind="extract"},new(){MinimumRows=1000001}]});
Test(new(){Steps=[new(){Kind="extract"},new(){MinimumRows=-1}]});
Test(new(){Steps=Enumerable.Range(0,21).Select(i=>new AutomationRecipeStep{Kind=i==0?"extract":"csv"}).ToList()});
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(cases,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
