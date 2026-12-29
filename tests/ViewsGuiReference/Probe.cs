// Run twice from a scratch AssistantChecks copy at the pinned release.
using GlpiPilot.Core;
using System.Globalization;
using System.Text.Json;
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
using var sample = JsonDocument.Parse(File.ReadAllBytes(args[0]));
var root=sample.RootElement;
var data=new ExtractionResult();
data.Headers.AddRange(root.GetProperty("Headers").Deserialize<string[]>()!);
foreach(var row in root.GetProperty("Rows").EnumerateArray())data.Rows.Add(row.Deserialize<string[]>()!);
var n=data.Headers.Count;
var fingerprint=PreviewViewPreferences.Fingerprint(data.Headers);
var columns=PreviewViewPreferences.Defaults(n);
foreach(var c in columns)c.Visible=false;
columns[0].DisplayIndex=7;
columns[2].DisplayIndex=0;
columns[1].Width=15;
columns[2].Width=2500;
columns[2].AutoWidth=true;
columns[^1].DisplayIndex=-1;
var normalized=PreviewViewPreferences.Normalize(columns.Append(new(){SourceIndex=1,Width=333}).Append(new(){SourceIndex=-2}),n);
var path=Path.GetFullPath(args[1])+".scratch";
if(File.Exists(path))throw new IOException();
var store=new NamedPreviewStore(path);
var first=new NamedPreview{Id=new string('a',32),Name="Zulu",HeaderFingerprint=fingerprint,ColumnsCount=n,Columns=columns,Search="réseau"};
store.Save(first);
var second=first.Copy();
second.Id=new string('b',32);
second.Name="Bravo";
store.Save(second);
var initial=store.List(fingerprint).Select(v=>v.Name).ToArray();
first.Name="Alpha";
store.Save(first);
var replaced=store.List(fingerprint).Select(v=>v.Name).ToArray();
var hidden=store.List(new string('F',64)).Count;
store.Remove(first.Id);
store.Remove(first.Id);
var remaining=store.List(fingerprint).Select(v=>v.Name).ToArray();
string Error(Action<NamedPreview> alter){
    var v=first.Copy();alter(v);
    try{store.Save(v);throw new Exception("validation");}
    catch(InvalidDataException ex){return ex.Message;}
}
var errors=new[]{ Error(v=>v.Id="bad"),Error(v=>v.Name=" "),Error(v=>v.Search=new string('x',2001)),Error(v=>v.Transform.Sorts=[new(),new()]) };
File.Delete(path);
var cases=new[]{("contains",2,"resolu"),("not-contains",2,"attente"),("eq",2,"résolu"),("ne",2,"nouveau"),("empty",7,""),("not-empty",7,""),("gt",0,"56"),("lt",0,"10"),("before",4,"28/02/2024"),("after",4,"20/02/2024")}.Select(p=>{
 var t=new PreviewTransform {Filters=[new(){Column=p.Item2,Operator=p.Item1,Value=p.Item3}],Sorts=[new(){Column=0,Type="number",Descending=true}]};
 return new {transform=t, rows=PreviewQueryService.Query(data,"",100,null,default,t,CultureInfo.CurrentCulture).SourceIndices};
});
File.WriteAllBytes(args[1],JsonSerializer.SerializeToUtf8Bytes(new{n,fingerprint,normalized,columns,initial,replaced,hidden,remaining,errors,cases},new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
data.SourceUrl="https://simulation.glpi-pilot.invalid/front/ticket.php";
data.Complete=true;
data.ExtractedAt=new DateTimeOffset(2024,3,1,16,0,0,TimeSpan.Zero);
var settings=new AppSettings{PortalUrl=data.SourceUrl,Dashboard=new(){SourceTimeZone="UTC",DateCulture="fr-FR"}};
var prefs=new LibraryPreferences{SourceTimeZone="UTC",SourceDateOrder="ymd"};
LibraryCollectionScope[] selections=[
 new(){Enabled=true,TicketIds=["004","10","6","6"]},
 new(){Enabled=true,Text="reseau inter"},
 new(){Enabled=true,SimilarSubject="indisponible application de formation"},
 new(){Enabled=true,FromDate="2024-02-25",ToDate="2024-02-27"},
 new(){Enabled=true,DateRole="updated",FromDate="2024-03-01",ToDate="2024-03-01"},
 new(){Enabled=true,Fields=[new(){Column="Statut",Values=["Résolu","Clos"]}]},
 new(){Enabled=true,Fields=[new(){Column="Statut",Values=["Résolu"]}],Text="indisponible",TicketIds=["4","10","11"]}
];
var sampled=selections.Select(scope=>new{scope,ids=LibraryCollectionScopePlanner.Build(data,settings,scope,prefs).Tickets.Select(x=>x.Ticket.Id).Order().ToArray()}).ToArray();
var catalog=LibraryCollectionScopePlanner.Catalog(data,settings,"Statut","",20);
File.WriteAllBytes(args[2],JsonSerializer.SerializeToUtf8Bytes(new{sampled,facets=catalog.Fields.Where(x=>x.ValuesLoaded).Select(x=>new{x.Column,x.Values}),catalog.DateRoles},new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
