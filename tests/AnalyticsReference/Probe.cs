// Standalone test entry point linked to the unchanged 6.3.1 Core via AssistantChecks.
using GlpiPilot.Core;
using System.Text.Json;
using System.Globalization;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var a = new string('a',32); var b = new string('b',32);
SitePopulationEntry Row(string id, int n, string from="2024-02-01", string until="2024-02-29",string unit="people")
    => new(){SourceKey="fixture",SiteId=id,SiteLabel=id==a?"Nord":"Est",Unit=unit,Count=n,FromDate=from,UntilDate=until};
var rows = new[]{Row(a,25),Row(b,75)};
bool Valid(Action check) { try {check();return true;} catch(InvalidDataException) {return false;} }
object Rate(bool filtered,string date) {
    var snapshot=new DashboardSnapshot{ExtractedAt=DateTimeOffset.Parse(date+"T10:00:00Z"),RowCount=3,ScopeRows=[0,1,2],IsFiltered=filtered};
    var report=new CityEnrichmentResult {Matches=[new(0,null,null,CityMatchState.SiteOnly,[]){SiteId=a},
        new(1,null,null,CityMatchState.Matched,[]){SiteId=a},new(4,null,null,CityMatchState.SiteOnly,[]){SiteId=b}]};
    var geo=new CitySettings{Sites=[new(){Id=a,Name="Nord"},new(){Id=b,Name="Est"}]};
    AnalyticsPopulationStore.Append(snapshot,report,geo,"fixture",rows);
    var metric=snapshot.Metric("site-per100-people")!;
    return new{filtered,date,metric.Value,metric.Rows,metric.Sample};
}
SavedQuery Q(string id,string probe)=>new(){Id=id,Name="File",BaseProbe=probe};
var query=Q(a,"active");
var current=new QueryLibrarySettings{Queries=[query]};
var pack=new QueryPack{Name="Test",ExportedAt=DateTimeOffset.UnixEpoch,Queries=[Q(a,"pending"),Q(b,"closed")]};
var merged=QueryPackService.PreviewMerge(current,pack);
var identical=QueryPackService.PreviewMerge(current,new(){Name="Test",Queries=[query.Copy()]});
var sets=new SitePopulationEntry[][] {rows,[Row(a,0)],[Row(a,1000000000)],[Row(a,1000000001)],[Row(a,2,"2023-02-29")],
    [Row(a,2,"2024-02-29")],[Row(a,2,"2024-03-01")],[Row(a,1),Row(a,2,"2024-02-29","2024-03-01")],
    [Row(a,1),Row(a,2,"2024-03-01","2024-04-01")],[Row(a,1),Row(a,20,unit:"workstations")],[Row(a,1,unit:"missing")]};
DashboardLayoutSettings Layout(int count) => new(){
    ActiveBoardId="b0",Boards=Enumerable.Range(0,count).Select(i=>new DashboardBoardSettings{Id="b"+i,Name="File "+i,Widgets=[new(){Id="w",SourceKey="total"}]}).ToList()
};
var append=DashboardLayoutSettings.AppendBoards(Layout(1),Layout(1)).Layout;
object Slide(int x, int w, string target){
    var deck=new DashboardPresentationSettings{Slides=[new(){Id="s",Title="Service",Items=[new(){Id="i",WidgetId=target,X=x,Width=w}]}]};
    return new{deck,ok=Valid(()=>deck.Validate(["w"]))};
}
SnapshotDocument Observation(int day,string[][] data) => new(){
    Metadata=new(){Id="r"+day,SourceKey="fixture",CapturedAt=DateTimeOffset.UnixEpoch.AddDays(day),Rows=data.Length,Columns=4,
        IdColumn=0,StatusColumn=2,Complete=true,SearchVerified=true,ScopeVerified=true,IdentityReliable=true},
    Data=new(){Headers=["ID","Titre","Statut","Date d'ouverture"],Rows=data.ToList(),Complete=true}
};
var first=Observation(1,[["1","Écran","Nouveau",""],["2","=a;b","Clos",""],["3","Wifi","En attente",""],["4","Bureau","Résolu",""]]);
var last=Observation(2,[["1","Écran bleu","Résolu",""],["2","=a;b","Nouveau",""],["4","Bureau","Résolu",""],["8","@Alpha","Nouveau",""]]);
var diff=SnapshotStore.Compare(first,last);
var badOrder=SnapshotStore.Compare(last,first).Compatible;
var temp=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".csv");
string csv;
try {ExportService.WriteCsv(last.Data,temp);csv=Convert.ToBase64String(File.ReadAllBytes(temp));}
finally {if (File.Exists(temp)) File.Delete(temp);}
var x=Observation(3,[["1","Écran","Nouveau","","Anne","Nord"],["2","Wifi","Nouveau","","Anne","Nord"]]);
var y=Observation(4,[["1","Écran","Résolu","","Luc","Est"],["2","Wifi","Nouveau","","Luc","Nord"]]);
foreach (var obs in new[]{x,y}){
    obs.Data.Headers.AddRange(["Attribué à - Technicien","Attribué à - Groupe de techniciens"]);
    obs.Metadata.AssigneeColumn=4;obs.Metadata.Columns=6;
}
var movements=SnapshotAnalytics.Analyze([x,y],TimeSpan.FromHours(24));
File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(new {
    transfers=new{start=x.Data.Rows,end=y.Data.Rows,movements.Transfers},
    history=new{first=first.Data.Rows,last=last.Data.Rows,diff.Compatible,diff.Added,diff.Absent,diff.Changed,diff.Unchanged,
        diff.ResolutionsObserved,diff.ReopeningsObserved,diff.ActiveStock,diff.Changes,badOrder,csv},
    layouts=new[]{0,1,12,13}.Select(n=>new{n,ok=Valid(()=>Layout(n).Validate())}),
    appended=append.Boards.Select(board=>board.Name),active=append.ActiveBoardId==append.Boards.Last().Id,
    slides=new[]{Slide(0,1000,"w"),Slide(920,80,"w"),Slide(921,80,"w"),Slide(0,79,"w"),Slide(0,80,"absent")},
    cases=sets.Select(entries=>new{entries,ok=Valid(()=>AnalyticsPopulationStore.Validate(entries))}),
    rates=new[]{Rate(false,"2024-02-29"),Rate(true,"2024-02-29"),Rate(false,"2024-03-01")},
    query, pack, merged.Added,merged.Conflicts,identical.Identical, merged.Names,
    duplicate=Valid(()=>QueryPackService.Validate(new(){Name="Test",Queries=[query,query.Copy()]})),
    probes=new[]{"total","active","new","processing","pending","resolved","closed","unknown-status","bogus"}.Select(p=>new{p,ok=Valid(()=>Q(a,p).Validate())})
},new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
