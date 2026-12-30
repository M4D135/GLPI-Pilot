using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class AgendaTime {
    public static async Task Run(string path) {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:false);
        var database=Path.GetFullPath(new LibraryPreferences().DatabasePath);
        if(!database.StartsWith(Path.GetFullPath(f.Root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Calendar database outside the temporary workspace");
        var store=new TeamWorkspaceStore(database);
        var calls=new List<object>();
        var documents=new List<JsonNode>();
        const string timeZoneId="Europe/Paris";
        foreach (var (id,date) in new[]{("33333333333333333333333333333333","2028-03-19"),("44444444444444444444444444444444","2028-10-22")}){
            var visit=new CalendarIntervention{Id=id,Title="Vérification du passage horaire",TimeZoneId=timeZoneId,
                StartLocal=date+"T02:15",EndLocal=date+"T03:45",ParticipantKeys=["ASTREINTE"],ReminderMinutes=15,
                Recurrence=new CalendarRecurrence{Frequency="weekly",Count=3}};
            var saved=await store.SaveAsync(CalendarWorkspaceDocuments.ForIntervention(visit,"Alice"),null);
            documents.Add(JsonSerializer.SerializeToNode(CalendarWorkspaceDocuments.ReadIntervention(saved),PilotApplication.Json)!);
        }
        foreach(var (from,to) in new[]{("2028-03-18","2028-04-04"),("2028-10-20","2028-11-06"),("2028-03-26","2028-03-27"),("2028-05-01","2028-05-04")}){
            foreach(var technicians in new[]{Array.Empty<string>(),new[]{"ASTREINTE"},new[]{"AUTRE"}}){
                var args=new{from,to,timeZoneId,technicians};
                var result=await f.Call("calendar.get",args);
                var answer=JsonNode.Parse(result.GetRawText())!.AsObject();
                answer.Remove("dueReminders"); // Wall clock dependent.
                calls.Add(new{args,answer});
            }
        }
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new{documents,calls}));
    }
}
