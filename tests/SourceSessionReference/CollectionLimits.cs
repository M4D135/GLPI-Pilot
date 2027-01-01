// Observe both the UI summary and startup admission on one disposable 6.4
// installation. No GLPI read, no browser and no workstation configuration.
using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class CollectionLimits
{
    const string Site="https://limits.invalid/glpi";
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        await using var f=new SessionFixture(loadResult:false);
        var app=f.App;var settings=app.Settings;
        var root=Path.GetFullPath(f.Root);
        var prefs=(LibraryPreferences)typeof(PilotApplication).GetProperty("LibrarySettings",Hidden)!.GetValue(app)!;
        if(root!=AppPaths.TestDataRoot || root!=Path.GetFullPath(AppPaths.DataRoot) || prefs.SharingEnabled ||
            !Path.GetFullPath(prefs.DatabasePath).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A fresh isolated session is required");
        prefs.AutoSync=false;
        typeof(PilotApplication).GetField("_assignment",Hidden)!.SetValue(app,new AdministrationCapabilities.Assignment("admin","tech",false));
        app.UseOperatorFixture("tech");
        settings.PortalUrl=Site+"/front/ticket.php";settings.BrowserChannel="msedge";
        settings.Automation.CollectOnStartup=true;
        settings.Sources.Single(x=>x.Id==SessionFixture.ProfileA).Capture(settings);
        var library=new TicketLibraryStore(prefs.DatabasePath);
        var journals=new TemporaryColumnJournalStore();
        var file=journals.PathFor(settings);
        if(!Path.GetFullPath(file).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Unexpected recovery location");
        var key=ObjectIdentity.InstallationKey(settings.PortalUrl);
        var record=new TemporaryColumnJournalRecord{
            SessionId=new string('a',32),InstallationKey=key,BrowserChannel=settings.BrowserChannel,Origin="https://limits.invalid",
            PreferencesUrl=Site+"/front/displaypreference.form.php?itemtype=Ticket",UsersId="1",Layout="modern",
            SourceScopeFingerprint=new string('a',64),ContextFingerprint=new string('b',64),
            CreatedAt=DateTimeOffset.UnixEpoch,UpdatedAt=DateTimeOffset.UnixEpoch,
            State="pending"
        };
        // Observe the timer decision without exchanging any data with a team.
        var handlers=(Dictionary<string,Func<JsonElement,CancellationToken,Task<object?>>>)typeof(PilotApplication).GetField("_handlers",Hidden)!.GetValue(app)!;
        handlers["library.tick"]=(_,_)=>Task.FromResult<object?>(new { skipped=true });
        settings.Automation.ScheduledExtraction=false;
        var calls=new List<object>();
        async Task Read(string journal,int rows,bool large,bool automatic,bool enabled)
        {
            settings.MaxRows=rows;
            var context=TicketLibraryCaptureContext.FromSettings(settings,prefs);
            var prior=await library.CollectionStateAsync(context.Fingerprint);
            prior.Options.LargeInventory=large;prior.Options.Automatic=automatic;
            prior.Scope.Enabled=enabled;
            await library.SaveCollectionStateAsync(context.Fingerprint,prior,prior.Revision);
            var v=await f.Call("library.collection.get");
            var state=v.GetProperty("state");
            if(state.GetProperty("options").GetProperty("automatic").GetBoolean()!=automatic ||
                state.GetProperty("scope").GetProperty("enabled").GetBoolean()!=enabled)
                throw new IOException("Policy did not persist");
            var start=typeof(PilotApplication).GetMethod("EvaluateStartupCollection",Hidden)!.Invoke(app,new object[]{"app.bootstrap"});
            var decision=JsonSerializer.SerializeToElement(start,PilotApplication.Json);
            var routine=await f.Call("automation.get");
            var suspended=routine.GetProperty("suspended").GetBoolean();
            string? tickReason=null;
            if(suspended)
            {
                var tick=await f.Call("automation.tick");
                if(!tick.GetProperty("skipped").GetBoolean()||!tick.GetProperty("message").GetString()!.Equals(routine.GetProperty("suspensionReason").GetString(),StringComparison.Ordinal))
                    throw new InvalidDataException("A recovery must prevent an automatic read");
                tickReason=tick.GetProperty("reason").GetString();
            }
            calls.Add(new{journal,rows,large,automatic,enabled,suspended,tickReason,
                maxRows=v.GetProperty("maxRows"),windowSize=v.GetProperty("windowSize"),
                automaticBlocked=v.GetProperty("automaticBlocked"),automaticBlockReason=v.GetProperty("automaticBlockReason"),
                startupBlocked=decision.GetProperty("reason").GetString()=="restoration-pending"});
        }
        await Read("absent",1,false,false,false);await Read("absent",9,true,true,false);
        await Read("absent",24,false,true,true);await Read("absent",100000,false,true,true);
        journals.Create(settings,record);
        await Read("pending",25,false,true,true);await Read("pending",7,false,false,true);
        record.State="restored";journals.Save(settings,record);
        await Read("restored",17,false,true,true);
        var completed=await File.ReadAllTextAsync(file);
        await File.WriteAllTextAsync(file,"{}");
        await Read("invalid",12,true,true,true);
        await File.WriteAllTextAsync(file,completed.Replace(key,new string('d',24),StringComparison.Ordinal));
        await Read("foreign",13,false,true,true);
        // The journal writer supplies this timestamp from the machine clock.
        var stable=JsonSerializer.Deserialize<TemporaryColumnJournalRecord>(completed)!;
        if(stable.UpdatedAt<=DateTimeOffset.UnixEpoch)throw new IOException("Missing recovery timestamp");
        stable.UpdatedAt=DateTimeOffset.UnixEpoch;
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(
            new{site=Site,channel=settings.BrowserChannel,name=Path.GetFileName(file),completed=JsonSerializer.SerializeToElement(stable),calls},PilotApplication.Json));
    }
}
