// Offline reference. The two conflict copies use the same item but independent
// conflict identifiers. An unrelated appointment must retain a count of zero.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Data.Sqlite;

internal static class CalendarPairs
{
    const string A="11111111111111111111111111111111",B="22222222222222222222222222222222";
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("New output required");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        var prefs=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(f.App)!;
        var db=Path.GetFullPath(prefs.DatabasePath);
        if(!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase)
            ||!db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Temporary calendar expected");
        prefs.AutoSync=false;prefs.SyncMode="folder";prefs.SharedFolder=Path.Combine(root,"synthetic");
        var store=new TeamWorkspaceStore(db);
        await TeamWorkspaceSyncService.SynchronizeAsync(store,new InMemoryTeamWorkspaceReplica());
        foreach(var id in new[]{A,B}) {
            var value=new CalendarIntervention{Id=id,Title="Entretien partagé",StartLocal="2040-01-03T10:00",EndLocal="2040-01-03T11:00",
                TimeZoneId="Europe/Paris",Location="Salle A",Notes="Version initiale"};
            await store.SaveAsync(CalendarWorkspaceDocuments.ForIntervention(value,"Technicien"),null);
        }
        var visits=new List<object>();
        async Task Read(string id,string role="tech"){
            f.App.UseOperatorFixture(role);f.Events.Clear();
            var rev=f.App.Revision;
            var count=await store.CalendarPendingCountAsync(default);
            JsonNode? record=null;var error="";
            try{
                var result=JsonNode.Parse((await f.Call("calendar.item",new{id})).GetRawText())!.AsObject();
                record=new JsonObject();
                foreach(var field in new[]{"conflicts","pending","deleted"})record[field]=result[field]!.DeepClone();
                if(result["intervention"]?["id"]?.ToString()!=id)throw new IOException("Wrong intervention");
            }
            catch(Exception e)when(e is InvalidDataException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
            {error=e.Message;}
            finally{f.App.UseOperatorFixture("tech");}
            if(rev!=f.App.Revision||count!=await store.CalendarPendingCountAsync(default)
                ||f.Events.Any(e=>e.Name is "calendar.changed" or "library.changed" or "session.changed"))
                throw new IOException("Unexpected mutation");
            visits.Add(new{id,role,record,error});
        }
        await Read(A);await Read(A,"user");
        await using var conn=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=db,Mode=SqliteOpenMode.ReadWrite,Pooling=false}.ConnectionString);
        await conn.OpenAsync();
        foreach(var mark in new[]{'a','b'}){
            await using var cmd=conn.CreateCommand();
            cmd.CommandText="INSERT INTO gp_team_conflicts(id,item_id,reason,recorded_at,current_json,incoming_json) SELECT @key,id,'Essai','2026-01-01T10:00:00+00:00',document_json,document_json FROM gp_team_items WHERE id=@item";
            cmd.Parameters.AddWithValue("@key",new string(mark,32));cmd.Parameters.AddWithValue("@item",A);
            if(await cmd.ExecuteNonQueryAsync()!=1)throw new IOException("Expected one synthetic item");
            await Read(A);await Read(B);
        }
        await Read(A,"admin");
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        await JsonSerializer.SerializeAsync(output,visits,PilotApplication.Json);
    }
}
