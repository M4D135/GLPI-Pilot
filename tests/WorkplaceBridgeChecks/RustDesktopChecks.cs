#if GLPI_PILOT_RUST
using System.Text;
using System.Text.Json;
using GlpiPilot.Runtime;
using GlpiPilot.Core;
using static WorkAssert;

internal static partial class RustDesktopChecks
{
    internal static List<(string Name, Func<Task> Run)> Create() => new()
    {
        ("Rust day decisions match seven C# scopes across batches, offsets and tick boundaries", Day),
        ("Rust personal briefing matches the C# report for changes, history and limits", Briefing),
        ("Rust ticket numbers follow a refreshed result across batch boundaries", Rows),
        ("Rust profile persists, restricts operations and refuses elevation", Profiles),
        ("Rust WebView admission dispatches only registered, local, unambiguous calls", Admission),
        ("Rust desktop serves every byte of the original interface", Resources),
        ("Rust assistant separates ticket summaries, help and actions", Assistant),
        ("Rust ticket searches match SearchText over batches and French phrases", Search),
        ("Rust source profiles select by identity and fail closed for absent and duplicate IDs", Sources),
    };

    private static async Task Search()
    {
        string[][] rows=Enumerable.Range(0,1207).Select(i => new[]{ i.ToString(), "Cœur du bâtiment "+(i%2==0?"A":"B"), "RE\u0301SEAU nord", "l’été", "1\u202f234" }).ToArray();
        foreach (var query in new[]{"","site","«réseau nord»","reseau coeur","BATIMENT A","bâtiment C","ticket #00042","1 234","l'ete","nº 001234","œuf","réseau\nnord","\"du bâtiment A\""})
        {
            using var cs=new SearchText(query);
            Check(Enumerable.Range(0,rows.Length).Where(i=>cs.Matches(rows[i])).SequenceEqual(RustDesktop.Matching(rows,query)),query);
        }
        await using var f=new WorkFixture();
        var list=await f.Call("workplace.ticket.list",new { revision=f.App.Revision, search="reseau attente",pageSize=1 });
        Check(I(list,"total")==1 && S(list.GetProperty("rows")[0],"id")=="43");
    }

    private static async Task Sources()
    {
        var settings = new AppSettings { Sources=[new(){Id="first"},new(){Id="second"}] };
        Check(RustDesktop.SourceIndex(settings,"second",false)==1);
        Check(RustDesktop.SourceIndex(settings,"new",true)==2);
        await Refuse(()=>Task.FromResult(RustDesktop.SourceIndex(settings,"new",false)),"introuvable");
        settings.Sources.Add(new(){Id="first"});
        await Refuse(()=>Task.FromResult(RustDesktop.SourceIndex(settings,"first",true)),"ambigu");
        settings.Sources=Enumerable.Range(0,100).Select(i=>new SourceProfile{Id=i.ToString()}).ToList();
        Check(RustDesktop.SourceIndex(settings,"99",true)==99);
        await Refuse(()=>Task.FromResult(RustDesktop.SourceIndex(settings,"another",true)),"maximum");
    }

    private static Task Rows()
    {
        var rows = Enumerable.Range(0, 1300).Select(i => new[]{ "title", (i+1).ToString() }).ToList();
        rows[911] = ["dup", "Ticket #0042"];
        rows[1011] = [];
        string? Simulated(int i) => i == 1011 ? "59001" : null;
        Check(RustDesktop.Locate(rows,1,"42",911,Simulated)==911);
        Check(RustDesktop.Locate(rows,1,"42",910,Simulated)==41);
        Check(RustDesktop.Locate(rows,1,"59001",-1,Simulated)==1011);
        Check(RustDesktop.Locate(rows,1,"1012",-1,Simulated)==null);
        var selected=RustDesktop.NumberRows(rows,1,new(){"42","1199","59001"});
        Check(selected.Count==2 && selected["42"]==41 && selected["1199"]==1198);
        return Task.CompletedTask;
    }

    private static async Task Profiles()
    {
        await using var f=new WorkFixture();
        await Refuse(()=>f.Call("profile.select",new{audience="admin"}),"affectation");
        var user=await f.Call("profile.select",new{audience="user"});
        Check(S(user.GetProperty("profile"),"active")=="user");
        Check(!user.GetProperty("session").TryGetProperty("loaded",out _));
        await Refuse(()=>f.Open(0),"Technicien");
        var boot=await f.Call("app.bootstrap",new{});
        Check(!boot.GetProperty("capabilities").EnumerateArray().Any(a=>a.GetString()=="workplace.ticket.open"));
        await using (var restored=new PilotApplication(new WorkplaceTestHost(),(_,_)=>{}))
        {
            var state=await restored.ExecuteAsync("session.get",JsonSerializer.SerializeToElement(new{}));
            Check(S(JsonSerializer.SerializeToElement(state,PilotApplication.Json).GetProperty("profile"),"active")=="user");
        }
        await f.Call("profile.select",new{audience="tech"});
        Check(S(await f.Call("workplace.ticket.open",new {ticketId="#42"}),"listedNumber")=="42");
    }

    private static async Task Admission()
    {
        const string origin="https://glpi-pilot.local/index.html";
        const string request="""{"id":"ok","op":"session.get","args":{}}""";
        var complete=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replies=new List<string>();
        var count=0;
        await using var bridge=new WebBridge(["session.get"],(_,_,_)=>{
            Interlocked.Increment(ref count);
            return Task.FromResult<object?>(new{active="tech"});
        },response=>{replies.Add(response);if (response.Contains("\"ok\":true")) complete.TrySetResult(response);});
        bridge.ReceiveLocal("https://glpi-pilot.local.other.invalid",request);
        Check(replies.Count==0);
        bridge.ReceiveLocal(origin,"""{"id":"bad","op":"session.get","args":{"x":1,"x":2}}""");
        bridge.ReceiveLocal(origin,"""{"id":"bad2","op":"unknown","args":{}}""");
        Check(count==0 && replies.Count==2 && replies.All(s=>s.Contains("INVALID_REQUEST")));
        bridge.ReceiveLocal(origin,request);
        Check((await complete.Task.WaitAsync(TimeSpan.FromSeconds(5))).Contains("tech") && count==1);
    }

    private static Task Resources()
    {
        Check(RustDesktop.ReadAsset("../index.html")==null);
        Check(RustDesktop.ReadAsset("index.html?bad")==null);
        Check(Encoding.UTF8.GetString(RustDesktop.ReadAsset("index.html")!).Contains("js/app.js"));
        var root=Path.GetFullPath("web");
        var files=Directory.GetFiles(root,"*",SearchOption.AllDirectories);
        Check(files.Length>0);
        foreach (var file in files)
        {
            var name=Path.GetRelativePath(root,file).Replace('\\','/');
            Check(File.ReadAllBytes(file).SequenceEqual(RustDesktop.ReadAsset(name)!),name);
        }
        return Task.CompletedTask;
    }

    private static Task Assistant()
    {
        Check(PilotApplication.TicketToTell("Résume le ticket 42","17")=="42");
        Check(PilotApplication.TicketToTell("Crée un ticket","17")=="");
        Check(PilotApplication.TicketToTell("Ferme le ticket 42","17")=="");
        return Task.CompletedTask;
    }
}
#endif
