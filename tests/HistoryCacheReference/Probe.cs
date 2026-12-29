// 6.3.1 history validation, small fictional SQLite files only.
using System.Text.Json;
using GlpiPilot.Core;
using Microsoft.Data.Sqlite;
var dir=Path.Combine(Path.GetTempPath(),"GLPI-Pilot-Simulation-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
var results=new List<object>();
try{
 using var scope=AppPaths.EnterSimulation(dir);
 foreach(var kind in new[]{"valid","passages","missing","future","wrongScope","wrongCount","duplicate","missingModel","wrongSchema","unknownFormat"}){
 var path=Path.Combine(dir,kind+".sqlite");
 var ticket=new TicketReference("7","https://glpi.invalid/front/ticket.form.php?id=7");
 var seed=new TicketLibrarySeed{Ticket=ticket,Title="Papier coincé",ObservedAt=DateTimeOffset.Parse("2026-03-16T10:00:00Z")};
 var info=new HistoryPackInfo(kind=="unknownFormat"?2:1,"https://glpi.invalid",kind=="wrongScope"?"bad":new string('A',64),kind=="wrongCount"?2:1,0,1,null,kind=="future"?DateTimeOffset.Parse("2099-12-10T00:00:00Z"):null,null,""){PassageModel=kind is "passages" or "wrongSchema"?"bge-m3/1":""};
 var statements=new List<string>{
    "CREATE TABLE pack_info(metadata TEXT NOT NULL)",
    "CREATE TABLE pack_titles(ticket_key TEXT PRIMARY KEY,seed_json TEXT NOT NULL, stamp TEXT NOT NULL, ready INTEGER NOT NULL, vector BLOB)",
    "CREATE TABLE pack_bodies(ticket_key TEXT PRIMARY KEY,document_json TEXT NOT NULL)"};
 if(kind is "passages" or "missingModel") statements.Add("CREATE TABLE pack_passages(ticket_key TEXT NOT NULL,hash TEXT NOT NULL,vector BLOB NOT NULL,PRIMARY KEY(ticket_key,hash))");
 if(kind=="wrongSchema") statements.Add("CREATE TABLE pack_passages(ticket_key TEXT,hash TEXT,vector BLOB)");
 var metadata=JsonSerializer.Serialize(info,TicketLibraryRules.Json);
 var row=JsonSerializer.Serialize(seed,TicketLibraryRules.Json);
 var key=TicketLibraryRules.Key(ticket);
 using(var c=new SqliteConnection("Data Source="+path+";Pooling=False")){
 c.Open();
 foreach(var statement in statements){
 using var make=c.CreateCommand();make.CommandText=statement;make.ExecuteNonQuery();}
 using var cmd=c.CreateCommand();cmd.CommandText="INSERT INTO pack_info VALUES($m)";cmd.Parameters.AddWithValue("$m",metadata);cmd.ExecuteNonQuery();
 if(kind=="duplicate")cmd.ExecuteNonQuery();
 if(kind!="missing"){cmd.CommandText="INSERT INTO pack_titles VALUES($k,$s,'a',0,NULL)";cmd.Parameters.AddWithValue("$k",key);cmd.Parameters.AddWithValue("$s",row);cmd.ExecuteNonQuery();}
 }
 bool accepted;
 try{TicketLibraryStore.ReadHistoryPackInfo(path);accepted=true;}catch(InvalidDataException){accepted=false;}
 results.Add(new{kind,statements,metadata,key,row,accepted});
 }
}finally{Directory.Delete(dir,true);}
File.WriteAllText(args.Single(),JsonSerializer.Serialize(results,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
