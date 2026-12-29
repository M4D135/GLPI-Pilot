// Isolated fixture. Compile with the pinned 6.3.1 core in AssistantChecks.
using GlpiPilot.Core;
using System.Text.Json;
var dir=Directory.CreateTempSubdirectory("glpi-archive-").FullName;
var ticket=new TicketReference("42","https://one.example/front/ticket.form.php?id=42");
var doc=new TicketObservedItem{Kind="document",Identity="7",Title="Note.PDF",Url="https://one.example/front/document.send.php?docid=7&tickets_id=42"};
var digest=new string('A',64);
var item=new ObjectDocumentRef(ticket,doc,digest);
int calls=0;
Task Download(string file,CancellationToken cancel){calls++;return File.WriteAllBytesAsync(file,"fiction"u8.ToArray(),cancel);}
Task<bool> Save()=>GlpiAttachmentArchive.SaveAsync(dir,item,Download,default);
try{
 var created=await Save();
 var file=Directory.GetFiles(dir,"*",SearchOption.AllDirectories).Single();
 var reused=!await Save();
 File.WriteAllText(file,"changed");
 var repaired=await Save();
 var again=!await Save();
 var distinct=Directory.GetFiles(dir,"*",SearchOption.AllDirectories).Length;
 var before=File.ReadAllText(file);
 bool cancelled=false;
 using var stop=new CancellationTokenSource();
 try{await GlpiAttachmentArchive.SaveAsync(dir,item with { SourceHash=new string('B',64) },(p,_)=>{File.WriteAllText(p,"test");stop.Cancel();return Task.CompletedTask;},stop.Token);}
 catch(OperationCanceledException){cancelled=true;}
 var remaining=Directory.GetFiles(dir,"*",SearchOption.AllDirectories).Length;
 File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{created,reused,repaired,again,calls,distinct,before,cancelled,remaining,name=Path.GetRelativePath(dir,file).Replace('\\','/')},new JsonSerializerOptions{WriteIndented=true})+"\n");
}finally{Directory.Delete(dir,true);}
