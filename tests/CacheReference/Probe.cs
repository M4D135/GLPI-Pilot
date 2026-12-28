// Published 6.3.1 storage, synthetic data and a fresh directory only.
using GlpiPilot.Core;
using System.Text.Json;
var dir=Directory.CreateTempSubdirectory("glpi-cache-proof-");
try {
    var instant=DateTimeOffset.Parse("2026-10-12T10:00:00Z");
    var file="Import.csv";
    ExtractionResult Input(string title,string kind="file")=>new(){
        Title=file,SourceUrl="",Complete=true,ExtractedAt=instant,
        Headers=["ID","Titre","Statut"],ExpectedTotal=2,
        Rows=[["11",title,"Clos"],["12","Laser A4","Nouveau"]],
        Provenance=new(){SourceKind=kind,OriginalFileName=file}
    };
    var steps=new List<object>();
    LastSourceCacheStore Fresh()=>new(dir.FullName);
    void Read(string op) {
        try {
            var r=Fresh().Load();
            var e=r?.Entry;
            steps.Add(new{op,available=e!=null,recovered=r?.Recovered??false,kind=e?.SourceKind,name=e?.FileName,rows=e?.Rows??0,columns=e?.Columns??0,complete=e?.Complete??false,data=r?.Document.Data.Rows});
        }catch(InvalidDataException){steps.Add(new{op,invalid=true});}
    }
    void Damage(LastSourceCacheEntry entry) {
        var path=Path.Combine(dir.FullName,entry.Generation,entry.SnapshotId+".json.gz");
        if(!File.Exists(path))throw new Exception("Fixture generation absent");
        File.WriteAllText(path,"invalid synthetic fixture");
    }
    Read("empty");
    var a=Fresh().Save(Input("État 1"),new());
    Read("save1");
    try{Fresh().Save(Input("Exercice","simulation"),new());throw new Exception("simulation accepted");}
    catch(InvalidOperationException){Read("simulation");}
    var b=Fresh().Save(Input("État 2"),new());
    Read("save2");
    try{Fresh().Save(Input("Interruption"),new(),ct:new CancellationToken(true));throw new Exception("cancellation");}
    catch(OperationCanceledException){Read("cancel");}
    Damage(b);
    Read("fallback");
    Damage(a);
    Read("corrupt");
    Fresh().Clear();
    Read("clear");
    Fresh().Save(Input("État 3"),new());
    Read("save3");
    Fresh().Clear();Fresh().Clear();Read("clear2");
    File.WriteAllText(args[0],JsonSerializer.Serialize(steps,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    Console.WriteLine($"{steps.Count} cache checks.");
}finally{dir.Delete(true);}
