using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class ArchiveBook
{
    static JsonSerializerOptions Json=>PilotApplication.Json;
    const string Url="https://recurrence.invalid/glpi/front/ticket.php";
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        await using var f=new SessionFixture(loadResult:false);
        var root=Path.GetFullPath(f.Root);
        if(AppPaths.TestDataRoot!=root||Path.GetFullPath(AppPaths.DataRoot)!=root)
            throw new InvalidOperationException("ArchiveBook requires disposable storage");
        var settings=f.App.Settings;
        settings.History.RetentionDays=3650;
        settings.PortalUrl=Url;
        settings.Dashboard.ColumnMappings["assignee"]="Technicien";
        settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(settings);
        var calls=new List<object>();var sources=new List<object>();
        var ids=new Dictionary<string,string>();
        var store=new SnapshotStore(Path.Combine(root,"history"));
        string Mask(string id)
        {
            if(!Guid.TryParseExact(id,"N",out var guid)||guid==Guid.Empty)throw new InvalidDataException("Invalid snapshot ID");
            if(!ids.TryGetValue(id,out var alias)) ids[id]=alias=(ids.Count+1).ToString("x32");
            return alias;
        }
        JsonNode? Clean(object? value)
        {
            var node=JsonSerializer.SerializeToNode(value,Json);
            void Visit(JsonNode? n){
                if(n is JsonArray a)foreach(var entry in a)Visit(entry);
                if(n is not JsonObject row)return;
                foreach(var k in new[]{"id","snapshotId"})
                    if(row[k] is JsonValue field && !field.ToString().Contains("..") && field.ToString().Length==32 && !field.ToString().All(v=>v=='0'))
                        row[k]=Mask(field.ToString());
                if(row.ContainsKey("compressedBytes")){
                    if(row["compressedBytes"]!.GetValue<long>()<=0||row["rulesFingerprint"]!.ToString().Length!=64)
                        throw new InvalidDataException("Missing receipt");
                    row.Remove("compressedBytes");row.Remove("rulesFingerprint");
                }
                foreach(var e in row)Visit(e.Value);
            }
            Visit(node);return node;
        }
        int source=-1;
        string key="";
        async Task Step(string name,object input,string role="tech")
        {
            f.App.UseOperatorFixture(role);f.Events.Clear();
            var rev=f.App.Revision;
            JsonNode? result=null;string error="";
            try{result=Clean(await f.Call("history."+name,input));}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or IOException){error=e.Message;}
            if(rev!=f.App.Revision)throw new InvalidDataException("Read replaced source");
            var list=store.List();
            foreach(var entry in list) if(store.Load(entry.Id).Data.ExtractedAt!=entry.CapturedAt)throw new InvalidDataException("Snapshot cannot reopen");
            var state=list.Select(m=>new{id=Mask(m.Id),m.Protected}).ToArray();
            var events=f.Events.Where(e=>e.Name=="history.changed").Select(e=>Clean(e.Data)).ToArray();
            calls.Add(new{role,source,rev,name,input=Clean(input),result,error,state,events});
        }
        await Step("list",new{});
        await Step("archive",new{revision=f.App.Revision});
        for(int i=1;i<=4;i++){
            var data=SessionFixture.Data();
            data.SourceUrl=data.Provenance.RequestedUrl=Url;
            data.Provenance.SourceKind="browser";
            data.Provenance.RunId=(100+i).ToString("x32");
            data.Provenance.ScopeVerified=i!=4;
            data.ExtractedAt=new DateTimeOffset(2026,1,i,15,0,0,TimeSpan.FromHours(1));
            data.Headers=["ID","Titre","Statut","Technicien"];
            data.Rows=[["42","Réseau",i==1?"Nouveau":"En cours","A"],[i==3?"42":"75","Impression","Nouveau","B"]];
            data.ExpectedTotal=2;
            if(i==2)data.Complete=false;
            f.App.LoadSessionFixture(data);
            source=sources.Count;
            sources.Add(new{data.Headers,data.Rows,data.SourceUrl,data.Provenance.RequestedUrl,data.Provenance.ScopeFingerprint,
                data.Provenance.RunId,data.Provenance.Method,data.Provenance.ScopeVerified,data.ExtractedAt,data.Complete,data.ExpectedTotal});
            var expected=new{revision=f.App.Revision};
            if(i==1){
                await Step("archive",new{revision=f.App.Revision+1});
                await Step("archive",expected,"user");
                await Step("list",new{},"user");
            }
            await Step("archive",expected);
            if(i==1)await Step("archive",expected,"admin");
            await Step("list",new{});
            key=SnapshotStore.SourceKey(data);
            await Step("ticket",new{sourceKey=key,ticketId="0042"});
        }
        if(store.List().Count!=3)throw new InvalidDataException("Expected 3 unique snapshots, got "+store.List().Count);
        var id=store.List().Last().Id;
        await Step("protect",new{id,protect=true},"user");
        await Step("protect",new{id,protect=true});
        await Step("list",new{sourceKey=key,offset=1,limit=1});
        await Step("list",new{sourceKey="other"});
        await Step("list",new{limit=201});
        await Step("list",new{offset=-1});
        await Step("protect",new{id,protect=false},"admin");
        await Step("protect",new{id,protect="yes"});
        await Step("protect",new{id="../unknown"});
        await Step("protect",new{id=new string('0',32)});
        await Step("protect",new{id=new string('b',32)});
        await Step("ticket",new{sourceKey=key,ticketId="75",limit=1});
        await Step("ticket",new{sourceKey=key,ticketId="75",limit=3},"admin");
        await Step("ticket",new{sourceKey=key,ticketId="42"},"user");
        await Step("ticket",new{sourceKey=key,ticketId="0"});
        await Step("ticket",new{sourceKey=key,ticketId="42x"});
        await Step("ticket",new{sourceKey=key,ticketId="42",limit=501});
        await Step("ticket",new{ticketId="42"});
        await Step("list",new{});
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{calls,sources,settings.Dashboard.ColumnMappings,settings.History},Json));
    }
}
