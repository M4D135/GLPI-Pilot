// Resolving a ticket reference as in PilotApplication.LibraryResolution.cs.
// No browser and no GLPI service. One deliberately known ticket and misses.
using System.Text.Json;
using GlpiPilot.Core;
const string site="https://fixture.example/glpi",baseUrl=site+"/front/ticket.form.php?id=";
var known=new TicketReference("7",baseUrl+"7");
var rows=new List<object>();
foreach(var input in new[]{known,new TicketReference("007",baseUrl+"7"),new("17",baseUrl+"17"),new("9",baseUrl+"7"),new("7",baseUrl+"7&id=7"),new("7",baseUrl+"7&view=1"),new("7",site+"/front/user.form.php?id=7"),new("0",baseUrl+"0"),new("A",baseUrl+"A")}){
 try{
 var key=TicketLibraryRules.Key(input);
 var found=key==TicketLibraryRules.Key(known);
 rows.Add(new{input,output=new{found,key=found?key:null,ticket=found?known:input,installation=ObjectIdentity.Installation(input.Url)}});
 }catch(InvalidDataException){rows.Add(new{input,output=(object?)null});}
}
File.WriteAllText(args.Single(),JsonSerializer.Serialize(rows,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
