// Windows reference from the unmodified LibraryPreferences.Validate method.
using GlpiPilot.Core;
using System.Text.Json;
var data=new List<object>();
foreach (var (mode,legacy,tls,zone,order) in new[]{
    ("folder",true,"Require","UTC","dmy"),
    ("postgres",false,"VerifyFull","Europe/Paris","ymd"),
    ("",true,"Disable","","mdy"),
    ("local",true,"VerifyFull","",""),
    ("local",false,"invalid","",""),
    ("invalid",false,"VerifyFull","",""),
    ("local",false,"VerifyFull","Etc/Unknown",""),
    ("local",false,"VerifyFull","UTC","other")
}) {
    var p=new LibraryPreferences{
        SyncMode=mode,PostgresEnabled=legacy,TlsMode=tls,SourceTimeZone=zone,SourceDateOrder=order,
        Host="replique-locale.simulation.invalid",Database="simulation_locale",Username="simulation",
        LocalFolder=Path.Combine(Environment.CurrentDirectory,"Library"),
        SharedFolder=Path.Combine(Environment.CurrentDirectory,"SharedReplica")};
    var input=new{syncMode=mode,postgresEnabled=legacy,tlsMode=tls,sourceTimeZone=zone,sourceDateOrder=order};
    try {
        p.Validate();
        data.Add(new{input,expected=new{p.SyncMode,p.PostgresEnabled,p.SharingEnabled,p.Port,p.Host,p.Database,p.Username,p.TlsMode,p.SourceTimeZone,p.SourceDateOrder,p.IntervalMinutes,p.AutoSync,p.MaxAgeDays,p.DisplayName}});
    } catch (InvalidDataException ex){data.Add(new{input,error=ex.Message});}
}
File.WriteAllText(args.Single(),JsonSerializer.Serialize(data,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
