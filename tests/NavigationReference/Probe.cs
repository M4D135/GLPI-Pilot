using System.Text.Json;
using GlpiPilot.Core;
var baseSettings=new AppSettings();
for(int n=1;n<=4;n++)baseSettings.Sources.Add(new(){Id=n.ToString("x32"),Name="Site "+n,Url="https://glpi"+n+".example/",IncludedInCampaign=true});
var results=new List<object>();
var health=new CollectionHealthStore(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json"));
foreach(int[] pick in new int[][]{[1,2,3,4],[4,2],[],[3]}){
    var settings=baseSettings.Copy();
    foreach(var item in settings.Sources)item.IncludedInCampaign=pick.Any(n=>n.ToString("x32")==item.Id);
    settings.Normalize();
    var replay=settings.Copy();
    results.Add(new{pick,selected=replay.Sources.Select(s=>s.IncludedInCampaign),
        alerts=health.Alerts(replay.Sources,new AutomationSettings(),DateTimeOffset.UnixEpoch)});
}
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(results));
