// Read and export a real 6.3.1 SQLite library built from fictitious values.
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
var folder=Directory.CreateTempSubdirectory("glpi-corpus-").FullName;
try{
    var db=new TicketLibraryStore(Path.Combine(folder,"test.sqlite"));
    var date=DateTimeOffset.Parse("2026-10-25T12:00:00+00:00");
    foreach(var id in new[]{"42","72"}){
        var ticket=new TicketReference(id,"https://glpi.invalid/support/front/ticket.form.php?id="+id);
        var seed=new TicketLibrarySeed{Ticket=ticket,Title="Exercice "+id,Status=id=="42"?"Résolu":"Nouveau",StatusCode=id=="42"?5:1,
            Category="Assistance",ObservedAt=date,Fields=new(){["Zone/~"]="Nord"},IndexHeaders=new(){"ID","Titre"},IndexValues=new(){id,"Exercice "+id}};
        var history=new TicketDetailSection{Name="Conversation",TabKey="history",Kind="timeline",Data=new ExtractionResult{
            Headers=new(){"Type","Date","Auteur","Commentaire"},Rows=new(){new[]{"Suivi","25/10/2026","Essai","Lecture"},
            new[]{"Solution","25/10/2026","Essai","Le câble Ethernet a été remplacé. Accès rétabli."}},Complete=true,ExtractedAt=date,Provenance=new(){RunId=id.PadLeft(32,'0'),StartedAt=date,FinishedAt=date}}};
        var detail=new TicketDetailResult{Ticket=ticket,Title=seed.Title,ReadAt=date,Sections=new(){history}};
        await db.SaveDetailAsync(seed,detail,new TicketLibraryCoverage{Complete=true},"test-reader");
    }
    var file=Path.Combine(folder,"exercice.jsonl");
    await db.ExportAsync(file);
    var records=new List<JsonObject>();
    foreach(var text in File.ReadLines(file)){
        var r=JsonNode.Parse(text)!.AsObject();
        if (r["recordType"]!.GetValue<string>()=="manifest") r["exportedAt"]=date;
        if (r["document"] is JsonObject doc) doc["confirmationId"]=new string('a',32);
        records.Add(r);
    }
    var folders=new List<object>();
    foreach(var path in new[]{@"C:\Temp\",@"C:\Temp\..\Temp",@"\\example.invalid\test\","relative","", "C:\\Temp\\x\ny"}){
        string? local=null,shared=null;
        try{local=LibraryPreferencesStore.ValidateLocalFolder(path);}catch(InvalidDataException){}
        try{shared=SharedFolderWorkspace.ValidatePath(path);}catch(InvalidDataException){}
        folders.Add(new{path,local,shared});
    }
    File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{records,folders}));
} finally { Directory.Delete(folder,true); }
