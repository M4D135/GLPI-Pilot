using Microsoft.Data.Sqlite;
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

    const string site="https://glpi.invalid/support";
    var file=Path.Combine(folder,"test.relais");
    var preview=await db.PreviewRelaisExportAsync(site);
    var result=await db.ExportRelaisAsync(file,site);
    if(args.Length==2)file=args[1];
    using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
    c.Open();
    List<Dictionary<string,object?>> Rows(string sql){
        using var q=c.CreateCommand();q.CommandText=sql;
        using var reader=q.ExecuteReader();
        var rows=new List<Dictionary<string,object?>>();
        while(reader.Read()){
            var row=new Dictionary<string,object?>();
            for(int i=0;i<reader.FieldCount;i++)row[reader.GetName(i)]=reader.IsDBNull(i)?null:reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }
    var tickets=Rows("SELECT * FROM ticket_library_knowledge_v1_tickets ORDER BY ticket_key");
    var texts=Rows("SELECT * FROM ticket_library_knowledge_v1_texts ORDER BY ticket_key,source_path");
    var manifest=Rows("SELECT * FROM relais_manifest").Single();
    foreach(var key in manifest.Keys.Where(k=>k.Contains("exported_at")).ToArray())manifest.Remove(key);
    if(args.Length==2){
        var source=JsonNode.Parse(File.ReadAllText(args[0]))!;
        if(!JsonNode.DeepEquals(source["tickets"],JsonSerializer.SerializeToNode(tickets)) ||
           !JsonNode.DeepEquals(source["texts"],JsonSerializer.SerializeToNode(texts))) throw new InvalidDataException("rows");
        if(manifest["application_version"]?.ToString()!="6.4.0")throw new InvalidDataException("version");
        source["manifest"]!["application_version"]="6.4.0";
        if(!JsonNode.DeepEquals(source["manifest"],JsonSerializer.SerializeToNode(manifest))) throw new InvalidDataException("manifest");
        if(Rows("PRAGMA integrity_check").Single().Values.Single()?.ToString()!="ok")throw new InvalidDataException("integrity");
        Console.WriteLine("Read-only verification OK. 2 tickets, 14 fragments, exact rows, manifest and SQLite integrity.");
        return;
    }
    File.WriteAllText(args[0],JsonSerializer.Serialize(new{tickets,texts,manifest,preview,sql=RelaisExportFormat.SchemaSql},new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
} finally { Directory.Delete(folder,true); }
