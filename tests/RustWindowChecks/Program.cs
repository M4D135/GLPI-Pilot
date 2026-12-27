// Compiled only into RustWindowChecks.exe. No remote debugger, local server or GLPI session.
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Web.WebView2.Core;

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void InstallRustFixture()
        {
            if (AppPaths.TestDataRoot is null) throw new InvalidOperationException();
            _assignment = new("tech", "tech", false);
            _preferredAudience = null;
            SetResult(new ExtractionResult
            {
                Title = "Relevé de test",
                Headers = ["ID","Titre","Statut","Priorité","Catégorie","Technicien","Échéance","Lieu"],
                Rows = [["90","Autre ticket","Nouveau","Normale","Réseau","","","Sud"],
                        ["42","Clavier de test","Nouveau","Haute","Matériel","Alice","","Nord"]],
                SourceUrl = Settings.PortalUrl, ExtractedAt = DateTimeOffset.UtcNow, Complete = true, ExpectedTotal = 2,
                Provenance = new() { RequestedUrl = Settings.PortalUrl, SearchVerified = true, ScopeVerified = true,
                    ScopeFingerprint = "fixture-rust", SourceKind = "glpi" }
            });
        }
    }
}

namespace GlpiPilot.Desktop
{
    internal static class RustWindowChecks
    {
        [STAThread]
        public static int Main()
        {
            var root = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-Rust-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE","1");
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",root);
            if (AppPaths.DataRoot != root) throw new InvalidOperationException("Profil de test non isolé.");
            ApplicationConfiguration.Initialize();
            StartupDiagnostics.Start(AppPaths.ApplicationVersion);
            new AppSettings { PortalUrl="https://rust-fixture.invalid/glpi/front/ticket.php",
                TicketDetails=new(){AutoLoadOnSelection=false},
                Dashboard=new(){ColumnMappings=new(){["id"]="ID",["title"]="Titre",["status"]="Statut"}} }.Save();
            using var form = new MainForm([],false);
            form.PrepareRustWindow();
            Application.Run(form);
            form.AfterMessageLoop();
            return form.RustPassed && form.ExitCode==0 ? 0 : 1;
        }
    }

    internal sealed partial class MainForm
    {
        internal bool RustPassed { get; private set; }

        internal void PrepareRustWindow()
        {
            _application.InstallRustFixture();
            Shown += async (_,_) =>
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                    var ct=timeout.Token;
                    while (!_ready && !_displayFailed) await Task.Delay(100,ct);
                    if (!_ready || !IsLocal(_web.CoreWebView2.Source)) throw new InvalidOperationException("bootstrap");
                    var core = _web.CoreWebView2;
                    Console.WriteLine("PASS app.bootstrap + app.ready / WebView2 " + core.Environment.BrowserVersionString);
                    foreach(var page in new[]{"home","records","interventions","pilot","assistant","relais","data","settings"})
                    {
                        var button = ".nav-item[data-page="+page+"]";
                        if (await core.ExecuteScriptAsync("!!document.querySelector('"+button+"')") != "true")
                            throw new InvalidOperationException("navigation " + page);
                        await core.ExecuteScriptAsync("document.querySelector('"+button+"').click()");
                        while (await core.ExecuteScriptAsync("!!document.querySelector('.page-content[data-page="+page+"]')")!="true")
                            await Task.Delay(100,ct);
                        await Task.Delay(400,ct);
                        await using var png = File.Open("rust-"+page+".png",FileMode.CreateNew);
                        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,png).WaitAsync(ct);
                        if(png.Length<1024) throw new InvalidOperationException("capture " + page);
                        Console.WriteLine("PASS page " + page);
                    }
                    async Task Probe(string code)
                    {
                        await core.ExecuteScriptAsync("window.rustProbe='pending';(async()=>{const {api}=await import('https://glpi-pilot.local/js/bridge.js');"
                            + code + "})().then(v=>window.rustProbe=v,()=>window.rustProbe='bridge');");
                        string result;
                        while ((result=await core.ExecuteScriptAsync("window.rustProbe"))=="\"pending\"") await Task.Delay(100,ct);
                        if (result!="\"ok\"") throw new InvalidOperationException("profil / ticket " + result);
                    }

                    // Switching profile reloads the document. Never await a JS
                    // promise in the old context or treat a reload as a refusal.
                    async Task Switch(string audience, string selector)
                    {
                        var previous = Interlocked.Read(ref _desktopSession);
                        await core.ExecuteScriptAsync("import('https://glpi-pilot.local/js/bridge.js').then(({api})=>api.call('profile.select',{audience:'"+audience+"'}));");
                        while (Interlocked.Read(ref _desktopSession)==previous ||
                            await core.ExecuteScriptAsync("!!document.querySelector('"+selector+"')")!="true")
                            await Task.Delay(100,ct);
                    }

                    const string ticket = """
                        const t=await api.call('workplace.ticket.open',{ticketId:'#42',rowIndex:0});
                        return t.personal.id==='42'&&t.rowIndex===1?'ok':'ticket';
                        """;
                    await Probe(ticket);
                    await Probe("""
                        const t=await api.call('workplace.ticket.open',{ticketId:'42'});
                        const ticketKey=t.personal.key;
                        await api.call('workplace.personal.save',{ticketKey,pinned:true,queued:true,
                            reminderAt:new Date(Date.now()-60000).toISOString()});
                        const day=scope=>api.call('workplace.day.get',{scope});
                        const due=await day(4);
                        if(due.total!==1||due.rows[0].id!=='42'||!due.rows[0].reminderDue) return 'reminder';
                        if((await day(2)).total!==1||(await day(3)).total!==1) return 'queue';
                        return 'ok';
                        """);
                    await core.ExecuteScriptAsync("document.querySelector('.nav-item[data-page=home]').click()");
                    await Probe("""
                        const pause=()=>new Promise(resolve=>setTimeout(resolve,100));
                        for(let i=0;i<150;i++){
                            const b=[...document.querySelectorAll('button')].find(x=>x.textContent.trim()==='File personnelle');
                            if(!b||b.disabled){await pause();continue}
                            b.click();
                            break;
                        }
                        for(let i=0;i<150;i++){
                            const row=[...document.querySelectorAll('.home-ticket-row')].find(x=>x.textContent.includes('#42'));
                            if(row&&row.textContent.includes('Rappel à traiter')&&row.textContent.includes('Épinglé')){
                                row.scrollIntoView({block:'center',behavior:'instant'});
                                return 'ok';
                            }
                            await pause();
                        }
                        return 'personal queue';
                        """);
                    await Task.Delay(400,ct);
                    await using (var png = File.Open("rust-day.png",FileMode.CreateNew))
                        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,png).WaitAsync(ct);
                    await Probe("""
                        const day=scope=>api.call('workplace.day.get',{scope});
                        const ticketKey=(await day(4)).rows[0].ticketKey;
                        await api.call('workplace.personal.save',{ticketKey,snoozedUntil:new Date(Date.now()+3600000).toISOString()});
                        if((await day(4)).total!==0||(await day(5)).total!==1) return 'snooze';
                        await api.call('workplace.personal.save',{ticketKey,snoozedUntil:'',acknowledge:true});
                        return (await day(4)).total===0 && (await day(5)).total===0 ? 'ok' : 'ack';
                        """);
                    Console.WriteLine("PASS day queue, pins, reminder, snooze, acknowledgement");
                    await Switch("user",".relais-user-main");
                    await Probe("""
                        const session=await api.call('session.get');
                        if(session.profile.active!=='user'||'loaded' in session) return 'profile';
                        try{await api.call('workplace.ticket.open',{ticketId:'42'});return 'leak'}catch{}
                        try{await api.call('profile.select',{audience:'admin'});return 'elevation'}catch{}
                        return 'ok';
                        """);
                    await Switch("tech",".page-content[data-page=home]");
                    await Probe(ticket);
                    Console.WriteLine("PASS ticket 42 + user / tech + refus admin");
                    RustPassed = true;
                }
                catch(Exception e) { Console.WriteLine("FAIL " + e.GetType().Name + " " + e.Message); }
                finally { Close(); }
            };
        }
    }
}
