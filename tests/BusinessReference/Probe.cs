// Run only in the isolated AssistantChecks project of the pinned reference.
using GlpiPilot.Core;
using System.Text.Json;

var scratch = Directory.CreateTempSubdirectory("gp-commun-");
try {
    var store = new TeamWorkspaceStore(Path.Combine(scratch.FullName,"equipe.db"));
    var date = DateTimeOffset.Parse("2024-03-01T10:00:00+00:00");
    TeamWorkspaceItem Technician(string skill) {
        var item = SharedBusinessDocuments.Create("team-technician","NORA EXEMPLE","Compétences",
            new SharedTechnicianBusiness { Skills = new(){skill}, DailyCapacityMinutes = 180 },"Exemple");
        item.CreatedAt=date;item.UpdatedAt=date;return item;
    }
    var a=Technician("Réseau");var b=Technician("Stockage");
    var first=await store.StageBusinessAsync(a,null,null);
    var second=await store.StageBusinessAsync(b,0,0);
    var conflicts=await store.BusinessConflictsAsync();
    var conflict=conflicts.Single();
    var versions=await store.GetConflictAsync(second.Id,conflict.ConflictId);
    if(versions==null)throw new Exception("Le conflit est absent.");
    var next=second.Copy();
    var doc=SharedBusinessDocuments.Read(next);
    doc.AcknowledgedConflicts.Add(conflict.ConflictId);
    next.Payload=JsonSerializer.SerializeToElement(doc,SharedBusinessDocuments.Json);
    var resolved=await store.SaveAsync(next,second.Revision);
    var visible=(await store.BusinessConflictsAsync()).Count;
    var table=new ExtractionResult {
        Headers=new(){"ID","Titre","Suivis"}, Rows=new(){new[]{"4","VPN en panne","Reprise\nDeuxième suivi"}, new[]{"7","Impression","Papier chargé"}},
        SourceUrl="https://simulation.glpi-pilot.invalid/front/ticket.php?z=2&start=50&a=1",
        Title="Observations fictives", ExtractedAt=date, Pages=1, ExpectedTotal=2, Complete=true,
        Provenance=new(){RunId="observation-a",StartedAt=date,FinishedAt=date,SearchVerified=true,ScopeVerified=true,ScopeFingerprint="perimetre-42"}
    };
    var data=SharedBusinessDocuments.Dataset(table,new DashboardSettings());
    var shared=SharedBusinessDocuments.Create("team-dataset",data.SourceKey,table.Title,data,"Exemple");
    shared.CreatedAt=date;shared.UpdatedAt=date;
    var opened=SharedBusinessDocuments.OpenDataset(shared);
    await store.StageBusinessAsync(shared,null,null);
    var summaries=await store.BusinessDatasetsAsync();
    data.Sha256=new string('a',64);
    var wrong=SharedBusinessDocuments.Create("team-dataset",data.SourceKey,table.Title,data);
    string? mismatch=null;
    try{SharedBusinessDocuments.OpenDataset(wrong);}catch(InvalidDataException e){mismatch=e.Message;}
    if(mismatch==null)throw new Exception("Empreinte invalide acceptée.");
    var proof=new { first=a, second=b, hash=SharedBusinessDocuments.Hash(SharedBusinessDocuments.Read(a).Data),
        conflict=new {conflict.Id, conflict.ConflictId, conflict.Revision,conflict.Title,conflict.Kind,conflict.Label},
        count=(await store.BusinessMetadataAsync()).Count,
        saved=new{resolved.Revision,resolved.Pending,visible}, shared,opened,summaries,mismatch };
    File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(proof,TeamWorkspaceCodec.Json));
    Console.WriteLine("OK métier • base SQLite, versions, décision, observation gzip, intégrité");
}finally{ Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();scratch.Delete(true); }
