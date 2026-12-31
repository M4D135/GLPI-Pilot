// Real 6.4 exchanges against a disposable shared folder. Only the stored
// success time is pinned. No network, account or central database.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CalendarFaults
{
    const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    // With library, the same exchanges are read back through library.get.
    public static async Task Run(string path,bool library=false)
    {
        if(File.Exists(path))throw new IOException("New output required");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var type=typeof(PilotApplication);
        var settings=(LibraryPreferences)type.GetProperty("LibrarySettings",Fields)!.GetValue(f.App)!;
        var db=Path.GetFullPath(settings.DatabasePath);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Temporary calendar expected");
        var share=Path.Combine(root,"synthetic");var away=share+"-away";
        var visits=new List<object>();
        var success=DateTimeOffset.Parse("2026-01-02T10:00:00+00:00");
        var window=new{from="2040-01-03",to="2040-01-10",timeZoneId="Europe/Paris"};
        void Pin(){
            var record=type.GetField("_librarySyncRecord",Fields)!.GetValue(f.App)!;
            var last=record.GetType().GetProperty("LastSuccess")!;
            if(last.GetValue(record)!=null)last.SetValue(record,success);
        }
        async Task Compare(string phase){
            foreach(var op in library?new[]{"library.get"}:new[]{"calendar.get","calendar.summary"}){
                Pin();
                var response=JsonNode.Parse((await f.Call(op,library?new{}:window)).GetRawText())!.AsObject();
                var sync=response["sync"]?.DeepClone()??throw new IOException("No clock returned");
                if(library){
                    // The attempt time and the parser detail of a damaged register vary. Keep their presence.
                    if(sync["lastAttempt"] is JsonValue attempt){
                        if(!DateTimeOffset.TryParse(attempt.ToString(),out _))throw new InvalidDataException("Invalid attempt time");
                        sync["lastAttempt"]="@time";
                    }
                    if(sync["state"]?.ToString()=="attention"&&sync["lastError"]?.ToString().Length>0)sync["lastError"]="@detail";
                }
                visits.Add(new{phase,op,sync,message="",failed=false,cancelled=false});
            }
        }
        async Task Exchange(string phase,CancellationToken ct=default){
            const string op="library.sync";
            var message="";var failed=false;var cancelled=false;
            try{
                var raw=await f.Call(op,new{},ct);
                message=raw.GetProperty("message").GetString()??throw new IOException("No outcome returned");
            }
            catch(OperationCanceledException){cancelled=true;}
            // The text of a failure may quote the .NET parser. Its label is read back from the calendar.
            catch(InvalidOperationException){failed=true;}
            visits.Add(new{phase,op,sync=(JsonNode?)null,message,failed,cancelled});
            await Compare(phase);
        }
        settings.AutoSync=false;settings.SharedFolder=share;settings.SyncMode="folder";
        Directory.CreateDirectory(share);
        type.GetMethod("ResetLibrarySharing",Fields)!.Invoke(f.App,null);
        type.GetMethod("LoadLibrarySyncRecord",Fields)!.Invoke(f.App,null);
        await Compare("idle");
        await Exchange("ready");
        var visit=new{intervention=new{id="11111111111111111111111111111111",revision=0,seriesId="",occurrenceOffset=0,title="Entretien",kind="intervention",
            startLocal="2040-01-03T10:00",endLocal="2040-01-03T11:00",timeZoneId="Europe/Paris",startOffsetMinutes=(int?)null,endOffsetMinutes=(int?)null,
            allDay=false,participantKeys=new[]{"ESSAI AGENDA"},tickets=Array.Empty<string>(),siteId="",location="",address="",remote=false,state="planned",
            notes="",contact="",equipment="",requiredSkills=Array.Empty<string>(),travelBeforeMinutes=0,travelAfterMinutes=0,reminderMinutes=(int?)null,
            recurrence=(object?)null,exceptions=Array.Empty<object>(),history=Array.Empty<object>()},expectedRevision=0};
        var saved=JsonNode.Parse((await f.Call("calendar.save",visit)).GetRawText())!;
        if(saved["saved"]?.GetValue<bool>()!=true)throw new IOException("The visit was not stored");
        await Compare("queued");
        using(var stop=new CancellationTokenSource()){stop.Cancel();await Exchange("cancelled",stop.Token);}
        Directory.Move(share,away);File.WriteAllText(share,"");
        await Exchange("unavailable");
        File.Delete(share);Directory.Move(away,share);
        await Exchange("sent");
        foreach(var file in Directory.GetFiles(share,"*.json",SearchOption.AllDirectories))File.WriteAllText(file,"{");
        await Exchange("damaged");
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        await JsonSerializer.SerializeAsync(output,new{visits},PilotApplication.Json);
    }
}
