// Run only with the synthetic inventory in rust/parity/index.json.
using GlpiPilot.Core;
using System.Text.Json;
const string source="https://scope.example/glpi/front/ticket.php";
var settings=new DashboardSettings{DateCulture="fr-FR",SourceTimeZone="UTC"};
using var fixture=JsonDocument.Parse(File.ReadAllBytes(args[0]));
var seed=fixture.RootElement.GetProperty("inventory");
var table=new ExtractionResult{
    Headers=seed.GetProperty("Headers").Deserialize<List<string>>()!,
    Rows=seed.GetProperty("Rows").Deserialize<List<string[]>>()!,
    SourceUrl=source, ExtractedAt=DateTimeOffset.UnixEpoch,Complete=true,ExpectedTotal=4,
    Provenance=new(){SearchVerified=true,ScopeVerified=true,ScopeFingerprint="fixture",SourceKind="glpi",RequestedUrl=source}
};
var dir=Directory.CreateTempSubdirectory("glpi-rows-").FullName;
try{
    var csv=Path.Combine(dir,"test.csv");
    ExportService.WriteCsv(table,csv);
    var basket=new SelectionBasket(Path.Combine(dir,"basket.json"));
    var added=basket.Add(table,[0,3,3,0],settings);
    var rows=basket.Find(table,settings);
    basket.Clear();
    var cleared=basket.Find(table,settings);
    var key=PreviewViewPreferences.Fingerprint(table.Headers);
    var named=new NamedPreviewStore(Path.Combine(dir,"views.json"));
    var view=new NamedPreview{Name="Écrans",HeaderFingerprint=key,ColumnsCount=table.Headers.Count,Search="écran"};
    named.Save(view);var first=named.List(key).Single().Search;
    view.Search="vpn";named.Save(view);var edited=named.List(key).Single().Search;
    var wrong=named.List(new string('A',64)).Count;
    named.Remove(view.Id);var removed=named.List(key).Count;
    bool Accepts(string name,string search){
       try{named.Save(new(){Name=name,Search=search,HeaderFingerprint=key,ColumnsCount=table.Headers.Count});return true;}
       catch(InvalidDataException){return false;}
    }
    var data=new{
       basket=new{added,rows,cleared},
       views=new{first,edited,wrong,removed,valid=new[]{Accepts("", "ok"),Accepts(new string('x',120),""),Accepts(new string('x',121),""),Accepts("ok",new string('y',2001))}},
       queries=new[]{"","vpn","ACCES","alice est","« accès VPN »","#102","Support imprimante","2025-01-31 Résolu","inconnu","vpn refusé","Infra;Alice","vpn Alice"}.Select(q=>new{q,ids=PreviewQueryService.Query(table,q).SourceIndices}),
       quality=DataQualityService.Analyze(table,settings).Columns.Select(c=>new[]{c.Present,c.Empty,c.Invalid,c.Distinct}),
       csv=Convert.ToBase64String(File.ReadAllBytes(csv)),
       fingerprint=key,
       schemas=new string[][]{["ID","Titre"],["ID","ID","Titre"],["Titre","ID","ID"],["Titre","ID","Nom"],["Titre","Nom"],["ID","Titre","ID"]}.Select(h=>{
          var change=SourceSchemaStore.Compare(["ID","Titre","ID"],h);
          return new{h,change.Added,change.Removed,change.Reordered};
       })
    };
    File.WriteAllBytes(args[1],JsonSerializer.SerializeToUtf8Bytes(data,new JsonSerializerOptions{WriteIndented=true,NewLine="\n"}));
}finally{Directory.Delete(dir,true);}
