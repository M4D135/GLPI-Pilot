// Two real journal passes before the preview. Only synthetic tickets, no browser.
using System.Reflection;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CollectionPlanner
{
    internal record Failure(string Id, string Reason);
    internal static readonly Failure[][] Passes = [
        [new("42","access-denied"), new("7","read-timeout")],
        [new("42","read-timeout"), new("7","read-timeout"), new("9","invalid-content")]
    ];

    internal static async Task Prepare(SessionFixture f, string root)
    {
        var prefs=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",
            BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.App)!;
        var db=Path.GetFullPath(prefs.DatabasePath);
        if(prefs.SharingEnabled || !db.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected a disposable local workspace");
        prefs.AutoSync=false;
        var context=TicketLibraryCaptureContext.FromSettings(f.App.Settings,prefs);
        if(context.Installation!="https://scopes.invalid/glpi")throw new InvalidOperationException("Unexpected test site");
        var journal=new TicketLibraryStore(db);
        var at=new DateTimeOffset(2026,10,20,9,0,0,TimeSpan.Zero);
        foreach(var pass in Passes){
            var run=await journal.BeginCaptureAsync(context,"all");
            try{
                var seeds=pass.Select(x=>new TicketLibrarySeed {
                    Ticket=new(x.Id,context.Installation+"/front/ticket.form.php?id="+x.Id),
                    Title="Fiche "+x.Id,ObservedAt=at,Status="Nouveau",StatusCode=1,
                    IndexHeaders=["ID","Titre"],IndexValues=[x.Id,"Fiche "+x.Id]
                }).ToList();
                await journal.SetCaptureIndexAsync(run,new(){
                    SourceUrl=f.App.Settings.PortalUrl,AllStatuses=true,Complete=true,ObservedAt=at,
                    ScopeDescription="Équipe locale fictive",ScopeFingerprint="entity-synthetic",Tickets=seeds
                });
                foreach(var (seed,issue) in seeds.Zip(pass))
                    await journal.RecordCaptureFailureAsync(run,TicketLibraryRules.Key(seed.Ticket),issue.Reason);
                await journal.FinishCaptureVerificationAsync(run,true,true);
                await journal.FinishCaptureAsync(run,"completed",Array.Empty<string>());
            }finally{TicketLibraryStore.ReleaseCapture(run);}
        }
    }
}
