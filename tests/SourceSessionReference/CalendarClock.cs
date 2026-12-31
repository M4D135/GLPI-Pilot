// Only the clock record is injected. All calendar and library projections
// are produced by the 6.4 application against a disposable local workspace.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CalendarClock
{
    const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    public static async Task Run(string path)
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
        var store=new TeamWorkspaceStore(db);
        var visits=new List<object>();
        var next=DateTimeOffset.Parse("2040-01-03T11:00:00+00:00");
        var success=DateTimeOffset.Parse("2026-01-02T10:00:00+00:00");
        var window=new{from="2040-01-03",to="2040-01-10",timeZoneId="Europe/Paris"};
        async Task Compare(string phase,string role="tech"){
            foreach(var op in new[]{"calendar.get","calendar.summary"}){
                f.App.UseOperatorFixture(role);f.Events.Clear();
                var rev=f.App.Revision;
                var count=await store.CalendarPendingCountAsync(default);
                JsonNode? sync=null;var error="";
                try{
                    var response=JsonNode.Parse((await f.Call(op,window)).GetRawText())!.AsObject();
                    sync=response["sync"]?.DeepClone()??throw new IOException("No clock returned");
                }
                catch(Exception e)when(e is InvalidDataException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
                {error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                if(rev!=f.App.Revision||count!=await store.CalendarPendingCountAsync(default)
                    ||f.Events.Any(e=>e.Name is "calendar.changed" or "library.changed" or "session.changed"))
                    throw new IOException("Unexpected mutation");
                visits.Add(new{phase,role,op,sync,error});
            }
        }
        void Reset(){
            type.GetMethod("ResetLibrarySharing",Fields)!.Invoke(f.App,null);
            type.GetMethod("LoadLibrarySyncRecord",Fields)!.Invoke(f.App,null);
        }
        settings.AutoSync=false;
        settings.SyncMode="local";Reset();await Compare("local");
        settings.SharedFolder=Path.Combine(root,"synthetic");
        settings.SyncMode="folder";
        await TeamWorkspaceSyncService.SynchronizeAsync(store,new InMemoryTeamWorkspaceReplica());
        Reset();await Compare("first");await Compare("denied","user");
        var record=type.GetField("_librarySyncRecord",Fields)!.GetValue(f.App)!;
        record.GetType().GetProperty("LastSuccess")!.SetValue(record,success);
        type.GetMethod("SaveLibrarySyncRecord",Fields)!.Invoke(f.App,null);
        Reset();await Compare("reopen");
        settings.AutoSync=true;
        type.GetField("_nextLibrarySync",Fields)!.SetValue(f.App,next);
        await Compare("scheduled");
        settings.AutoSync=false;
        await Compare("manual");
        settings.SharedFolder=Path.Combine(root,"changed");Reset();
        await Compare("other");
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        await JsonSerializer.SerializeAsync(output,new{visits},PilotApplication.Json);
    }
}
