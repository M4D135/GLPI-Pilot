using GlpiPilot.Core;
using System.Text.Json;
var cases = new List<object>();
var instant = DateTimeOffset.Parse("2025-03-30T01:15:00Z");
foreach (var zone in new[]{"UTC","Romance Standard Time","Zone-Inconnue"})
foreach (var delay in new[]{99,100,999,1000,60000,60001})
foreach (var large in new[]{false,true}){
    var o=new LibraryCollectionOptions{TimeZone=zone,LargeInventory=large,DelayMilliseconds=delay,StartMinute=180,EndMinute=240};
    bool? allowed=null;
    try{allowed=o.Allows(instant);}catch(InvalidDataException){}
    cases.Add(new{options=o,allowed});
}
var held=new[]{"idle","running","paused","stopped","interrupted","attention","completed","budget"}.Select(state=>new{state,held=new LibraryCollectionState{State=state}.Held});
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{instant,cases,held},new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
