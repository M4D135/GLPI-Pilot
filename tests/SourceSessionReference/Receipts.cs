using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class Receipts
{
    const string Home="https://receipts.invalid/glpi/";
    const string Invalidate="workplace.actions.invalidate", Review="workplace.actions.review", Read="workplace.actions.get";
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static readonly DateTimeOffset Stamp=new(2026,1,16,15,0,0,TimeSpan.FromHours(1));
    static TicketReference Ref(string id)=>new(id,Home+"front/ticket.form.php?id="+id);
    static string Key(string id)=>WorkplaceStore.TicketKey(Ref(id));
    static string Id(char c)=>new(c,32);
    static object Row(char id,string ticket,string state,int minutes,bool reviewed=false)=>new{
        id=Id(id),ticketKey=Key(ticket),ticketId=ticket,operation="Opération de la maquette",
        before="Avant",after="Après",otherFields="",requestedAt=Stamp.AddMinutes(minutes),
        finishedAt=state=="pending"?(DateTimeOffset?)null:Stamp.AddMinutes(minutes+1),
        state,message="Exemple local",reviewedAt=reviewed?Stamp.AddHours(1):(DateTimeOffset?)null
    };

    // No action, preview or bearer value is created. Two inert dictionary
    // positions exercise the actual invalidation branch in the isolated app.
    static Dictionary<string,TicketActionPreview> Slots(PilotApplication app)
    {
        const BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var slots=(Dictionary<string,TicketActionPreview>)typeof(PilotApplication)
            .GetField("_workplacePreviews",Flags)!.GetValue(app)!;
        if(slots.Count!=0)throw new InvalidOperationException("A fresh fixture is required");
        slots.Add("first",null!);slots.Add("second",null!);
        return slots;
    }
    static object Invalidation(string shape)=>shape switch{
        "omitted"=>new{},"null"=>new{token=(string?)null},"empty"=>new{token=""},
        "wrongType"=>new{token=1},"tooLong"=>new{token=new string('x',63)+"😀"},
        "first"=>new{token="first"},"absent"=>new{token="absent"},
        _=>throw new InvalidDataException("Unknown test shape")
    };
    static JsonNode? Compared(JsonNode? response)
    {
        if(response is not JsonObject obj)return response;
        if(obj["receipts"] is JsonArray rows)
        {
            foreach(var row in rows)if(row?["reviewedAt"]!=null)row["reviewedAt"]=true;
        }
        else if(obj["reviewedAt"]!=null)obj["reviewedAt"]=true;
        return response;
    }

    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        var cases=new List<object>();
        foreach(var mode in new[]{"browser","file","cached","noSource","archive","invalid","duplicate","empty"})
        {
            await using var f=new SessionFixture(loadResult:false);
            var root=Path.GetFullPath(f.Root);
            if(!string.Equals(AppPaths.TestDataRoot,root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.DataRoot),root,StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile),Path.Combine(root,"settings.json"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Receipts require a disposable profile");
            var workplace=Path.Combine(root,"workplace.json");
            var journal=Path.Combine(root,"workplace-action-receipts.json");
            var profiles=Path.Combine(root,"ticket-action-adapters.json");
            if(File.Exists(workplace)||File.Exists(journal)||File.Exists(profiles))throw new InvalidDataException("A fresh fixture is required");
            var seed=new WorkplaceDocument{DesktopReminders=false};
            foreach(var id in new[]{"41","42","43"})
            {
                var t=WorkplaceStore.Remember(seed,Ref(id),"Dossier "+id,false);
                t.LastActionReceipt="Justificatif antérieur "+id;
            }
            WorkplaceStore.Save(workplace,seed);
            var doc=new{tickets=seed.Tickets.Select(t=>new{t.Key,t.Id,t.Url,t.Title,t.LastActionReceipt}).ToArray()};
            var data=SessionFixture.Data();
            data.Provenance.SourceKind=mode=="file"?"file":"browser";
            var portalUrl=f.App.Settings.PortalUrl=Home+"front/ticket.php";
            data.SourceUrl=data.Provenance.RequestedUrl=mode=="file"?"":portalUrl;
            f.App.Settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(f.App.Settings);
            f.App.UseOperatorFixture("tech");
            if(mode=="cached")
            {
                new LastSourceCacheStore().Save(data,f.App.Settings);
                await f.Call("cache.restore");
                if(!f.App.IsCachedSource)throw new InvalidDataException("Offline receipt was not restored");
            }
            else if(mode=="archive")
                f.App.LoadSessionFixture(data,new SnapshotDocument{Data=data,Dashboard=f.App.Settings.Dashboard,Cities=new(),Queries=QueryLibrarySettings.CreateDefault()});
            else if(mode!="noSource")f.App.LoadSessionFixture(data);
            var revision=f.App.Revision;
            var calls=new List<object>();
            var receipts=new List<object>();
            if(mode!="empty")receipts.Add(Row('a',"41","unknown",3));
            if(mode=="browser")
            {
                receipts.Add(Row('b',"41","pending",8));
                receipts.Add(Row('c',"41","verified",7,true));
                receipts.Add(Row('d',"41","notSent",8));
                receipts.Add(Row('a',"42","unknown",5));
            }
            if(mode=="invalid")receipts.Add(Row('f',"42","other",2));
            if(mode=="duplicate")receipts.Add(Row('a',"41","pending",2));
            if(receipts.Count!=0)File.WriteAllText(journal,JsonSerializer.Serialize(receipts,Json));
            var slots=Slots(f.App);
            string Stable()
            {
                var d=WorkplaceStore.Load(workplace);
                d.LastSessionStartedAt=null;
                return JsonSerializer.Serialize(d,Json);
            }
            JsonArray Registry()=>File.Exists(journal)?JsonNode.Parse(File.ReadAllText(journal))!.AsArray():new JsonArray();
            async Task Step(string op,object input,string role="tech",string shape="")
            {
                var before=Registry();
                var present=File.Exists(journal);
                var stable=Stable();
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                JsonNode? result=null;
                string error="";
                var start=DateTimeOffset.UtcNow;
                try{result=JsonSerializer.SerializeToNode(await f.Call(op,op==Invalidate?Invalidation(shape):input),Json);}
                catch(Exception e) when(e is InvalidDataException or InvalidOperationException or ArgumentException)
                {error=e.Message;}
                finally{f.App.UseOperatorFixture("tech");}
                var end=DateTimeOffset.UtcNow;
                var after=Registry();
                int? changed=null;
                if(op==Review&&error=="")
                {
                    var r=result!.AsObject();
                    var key=r["ticketKey"]!.GetValue<string>();
                    var id=r["id"]!.GetValue<string>();
                    changed=Enumerable.Range(0,after.Count).Single(i=>after[i]!["ticketKey"]!.GetValue<string>()==key&&after[i]!["id"]!.GetValue<string>()==id);
                    var stamp=r["reviewedAt"]!.GetValue<DateTimeOffset>();
                    if(stamp<start||stamp>end||!JsonNode.DeepEquals(after[changed.Value],r))
                        throw new InvalidDataException("Review timestamp or persisted receipt is inconsistent");
                    before[changed.Value]!["reviewedAt"]=r["reviewedAt"]!.DeepClone();
                }
                if(!JsonNode.DeepEquals(before,after)||present!=File.Exists(journal)||File.Exists(profiles)
                    ||f.App.Revision!=revision||stable!=Stable()||f.Events.Any(e=>e.Name.StartsWith("workplace.",StringComparison.Ordinal)))
                    throw new InvalidDataException($"{mode} {op}: unexpected local change");
                calls.Add(new{role,op,input,shape,error,result=Compared(result),changed,
                    remaining=new[]{slots.ContainsKey("first"),slots.ContainsKey("second")}});
            }
            var key=Key("41");
            var accepted=new{ticketKey=key,receiptId=Id('a'),confirmed=true};
            if(mode=="browser")
            {
                await Step(Invalidate,new{},"user","first");
                foreach(var shape in new[]{"wrongType","tooLong","absent","first","first","omitted"})
                    await Step(Invalidate,new{},shape:shape);
                await Step(Review,accepted,"user");
                await Step(Review,new{ticketKey=Key("404"),receiptId=Id('a')});
                await Step(Review,new{ticketKey=new string('x',65),confirmed=true});
                await Step(Review,new{ticketKey=key,confirmed=false});
                await Step(Review,new{ticketKey=key,confirmed="oui"});
                await Step(Review,new{ticketKey=key,confirmed=(bool?)null});
                await Step(Review,new{ticketKey=key,confirmed=true});
                await Step(Review,new{ticketKey=key,receiptId=Id('e'),confirmed=true});
                await Step(Review,new{ticketKey=key,receiptId=Id('A'),confirmed=true});
                await Step(Review,new{ticketKey=key,receiptId=new string('x',65),confirmed=true});
                await Step(Review,new{ticketKey=key,receiptId=1,confirmed=true});
                await Step(Review,new{ticketKey=Key("43"),receiptId=1,confirmed=true});
                await Step(Review,new{ticketKey=Key("42"),receiptId=Id('b'),confirmed=true});
            }
            else await Step(Invalidate,new{},shape:mode switch{
                "cached"=>"null","file"=>"empty","noSource"=>"omitted",_=>"first"
            });
            await Step(Review,new{ticketKey=key,receiptId=Id('a')});
            await Step(Read,new{ticketKey=key});
            await Step(Review,accepted);
            if(mode=="browser")
            {
                await Step(Review,accepted);
                foreach(var c in new[]{'b','c','d'})
                    await Step(Review,new{ticketKey=key,receiptId=Id(c),confirmed=true,revision=0});
                await Step(Read,new{ticketKey=Key("42")});
            }
            await Step(Read,new{ticketKey=key});
            var session=new{historical=f.App.IsHistorical,data.SourceUrl,provenance=new{
                data.Provenance.RequestedUrl,data.Provenance.SourceKind,
                data.Provenance.SearchVerified,data.Provenance.ScopeVerified
            }};
            cases.Add(new{mode,revision,portalUrl,cached=f.App.IsCachedSource,doc,session,
                registry=new{receipts,adapters=Array.Empty<object>()},calls});
        }
        await using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await JsonSerializer.SerializeAsync(target,new{cases},Json);
    }
}
