// Exercise the cache handlers against a disposable store. No login or browser.
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class BrowserCache
{
    internal static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a fresh reference path");
        var cases=new List<object>();
        foreach(var complete in new[]{true,false})
        {
            await using var f=new SessionFixture(loadResult:false);
            if(Path.GetFullPath(f.Root)!=Path.GetFullPath(AppPaths.DataRoot) || AppPaths.TestDataRoot!=f.Root)
                throw new InvalidDataException("A fresh isolated session is required");
            f.App.UseOperatorFixture("tech");
            var settings=f.App.Settings;
            settings.PortalUrl="https://cache.invalid/desk/front/ticket.php";
            settings.TicketDetails.AutoReadTreatment=false;
            settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(settings);
            var data=SessionFixture.Data();
            data.Provenance.SourceKind="browser";
            data.SourceUrl=data.Provenance.RequestedUrl=settings.PortalUrl+"?query=private-filter";
            data.Title="Recherche affichée";
            data.Complete=complete;
            data.ExpectedTotal=complete?1:3;
            data.Provenance.ScopeFingerprint=new string('a',64);
            var calls=new List<object>();
            async Task Step(string op, object? args=null)
            {
                JsonNode? result=null;var error="";
                try{result=JsonNode.Parse((await f.Call(op,args)).GetRawText());}
                catch(Exception e)when(e is InvalidOperationException or InvalidDataException){error=e.Message;}
                if(result is not null && op=="cache.restore")
                {
                    var projection=new JsonObject();
                    foreach(var name in new[]{"loaded","cachedSource","title","source","installation","fileName","fileSource","historical","rows","columns","complete","expectedTotal","cachedRecovered"})
                        projection[name]=result[name]?.DeepClone();
                    projection["sourceKind"]=result["provenance"]?["sourceKind"]?.DeepClone();
                    projection["automaticCollection"]=result["capabilities"]?["automaticCollection"]?.DeepClone();
                    result=projection;
                }
                else if(result?["savedAt"] is not null)
                {
                    if(!DateTimeOffset.TryParse(result["savedAt"]!.ToString(),out _))throw new InvalidDataException("Missing cache timestamp");
                    result["savedAt"]="observed";
                }
                if(result?.ToJsonString().Contains("private-filter")==true)throw new InvalidDataException("Request leaked");
                calls.Add(new{op,result,error});
            }
            await Step("cache.state");
            new LastSourceCacheStore().Save(data,settings);
            await Step("cache.state");
            await Step("cache.restore");
            await Step("cache.state");
            await Step("cache.clear",new{confirmed=false});
            await Step("cache.clear",new{confirmed=true});
            await Step("cache.state");
            await Step("cache.restore");
            cases.Add(new{complete,calls});
        }
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(cases,PilotApplication.Json));
    }
}
