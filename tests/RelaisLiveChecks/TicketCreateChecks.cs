using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;
using System.Net;
using System.Text.Json;

internal static class TicketCreateChecks
{
    internal static async Task RunAsync(IBrowser browser, IPilotHost host)
    {
        const string prefix="https://create.invalid/glpi/front/", title="Panne <atelier>", description="Écran noir\nVérifier <HDMI> & câble.";
        await using var context=await browser.NewContextAsync();
        string mode="", identity="Technicien Nord"; bool simple=false; int posts=0,passed=0;
        var posted=new List<string>();
        // Observe only this isolated synthetic fixture; never collect request bodies or headers.
        // Log only synthetic navigation metadata when a receipt assertion fails.
        var timeline=new System.Collections.Concurrent.ConcurrentQueue<object>();
        var requestIds=new System.Collections.Concurrent.ConcurrentDictionary<IRequest,int>();
        var pageIds=new System.Collections.Concurrent.ConcurrentDictionary<IPage,int>();
        var traceClock=System.Diagnostics.Stopwatch.StartNew();
        int nextRequest=0,nextPage=0; bool tracing=true;
        int RequestId(IRequest request)=>requestIds.GetOrAdd(request,_=>Interlocked.Increment(ref nextRequest));
        int PageId(IPage page)=>pageIds.GetOrAdd(page,_=>Interlocked.Increment(ref nextPage));
        object RequestInfo(IRequest request)=>new
        {
            id=RequestId(request),page=PageId(request.Frame.Page),request.Method,request.Url,request.IsNavigationRequest,
            redirectedFrom=request.RedirectedFrom is { } previous ? (int?)RequestId(previous) : null
        };
        void Trace(string kind,Func<object> data)
        {
            if(!Volatile.Read(ref tracing))return;
            try { timeline.Enqueue(new{elapsedMilliseconds=traceClock.Elapsed.TotalMilliseconds,kind,data=data()}); }
            catch(Exception) { } // A diagnostic must not affect the browser event or the original assertion.
        }
        context.Request+=(_,request)=>Trace("request",()=>RequestInfo(request));
        context.Response+=(_,response)=>Trace("response",()=>new{request=RequestInfo(response.Request),response.Status});
        context.RequestFailed+=(_,request)=>Trace("requestfailed",()=>new{request=RequestInfo(request),request.Failure});
        context.Page+=(pageSender,page)=>
        {
            if(!Volatile.Read(ref tracing))return;
            try
            {
                Trace("page",()=>new{id=PageId(page),page.Url});
                page.FrameNavigated+=(_,frame)=>Trace("navigation",()=>new{page=PageId(page),mainFrame=frame==page.MainFrame,frame.Url});
            }
            catch(Exception) { }
        };
        const string header="<div id='header_top'>Profil ";
        string Header()=>header+WebUtility.HtmlEncode(identity)+"</div><a href='logout.php'>Déconnexion</a>";
        string Encode(string s)=>WebUtility.HtmlEncode(s);
        string Form()
        {
            string operation=mode=="update"?"update":"add", id=mode=="existing"?"42":"0";
            string action=mode=="alien"?"https://outside.invalid/front/ticket.form.php":simple?"tracking.injector.php":"ticket.form.php";
            string mandatory=mode=="mandatory"?"<label>Valeur confidentielle fictive<select name='custom' required><option value=''></option></select></label>":"";
            if(mode=="category") mandatory="<select name='itilcategories_id' required><option value='0'>---</option></select>";
            if(mode=="duplicate") mandatory="<input type='hidden' name='content' value='contenu fictif'>";
            if(mode=="promoted") mandatory="<input type='hidden' name='_promoted_fup_id' value='781'>";
            if(mode=="fromTask") mandatory="<input type='hidden' name='_promoted_task_id' value='781'>";
            if(mode=="login") return "<form><input type='password'></form>";
            if(mode=="native") return Header()+"""
              <form action="ticket.php"><input type="text" name="name"></form>
              <form id="itil-form" class="new-itil-object" style="display:contents" method="POST" action="ticket.form.php" enctype="multipart/form-data">
                <input type="hidden" name="_glpi_csrf_token" value="fixture-only">
                <input type="text" name="name"><textarea name="content"></textarea>
                <input type="file" name="_filename[]" multiple>
                <input type="email" multiple name="notification">
                <select multiple name="options[]"><option selected value="1">Exemple</option></select>
              </form>
              <button type="submit" name="add" form="itil-form">Ajouter</button>
              """;
            string actors="<select multiple data-actor-type='requester'><option selected data-text='Atelier local' value='User_23'>Atelier local</option></select>";
            string encoding=simple ? "multipart/form-data" : "application/x-www-form-urlencoded";
            string csrf=mode=="csrf"?"":"<input type='hidden' name='_glpi_csrf_token' value='fixture-only'>";
            return Header()+$"""
              <form method='post' action='{action}' enctype='{encoding}' name='{(simple?"helpdeskform":"form")}'>
                {csrf}<input type='hidden' name='id' value='{id}'>
                <input type='hidden' name='entities_id' value='781'><input type='text' maxlength='250' name='name'><textarea name='content'></textarea>
                <label>Urgence<select name='urgency'><option value='3'>Moyenne</option><option value='4'>Haute</option></select></label>
                {actors}{mandatory}<input type='submit' name='{operation}' value='Ajouter'>
              </form>
              """;
        }
        await context.RouteAsync("**/*",async r=>
        {
            var uri=new Uri(r.Request.Url);
            if(uri.Host!="create.invalid")throw new InvalidDataException("La fixture ne doit contacter aucun tiers.");
            Task Html(string value)=>r.FulfillAsync(new(){Body="<!doctype html><meta charset=utf-8>"+value,ContentType="text/html; charset=utf-8"});
            Task Redirect(string dest)=>r.FulfillAsync(new(){Status=303,Headers=new Dictionary<string,string>{{"Location",dest}}});
            if(r.Request.Method=="POST")
            {
                posts++; posted.Add(r.Request.PostData??"");
                if(mode=="forbidden"){await r.FulfillAsync(new(){Status=403,Body="Forbidden"});return;}
                if(mode=="notice"||mode=="unknown"){await Html("<script>location.replace('ticket.form.php')</script>");return;}
                await Redirect(prefix+"ticket.form.php?id=431");return;
            }
            if(uri.AbsolutePath.EndsWith("ticket.php")) {await Html(Header());return;}
            if(uri.Query=="?id=431")
            {
                await Html(Header()+"<form action='ticket.form.php'><input type='hidden' name=id value='431'><input type=text name=name value='"+Encode(mode=="wrong"?"Autre titre":title)+"'><textarea name='content'>"+Encode(description)+"</textarea></form>");return;
            }
            if(mode=="revoked"){await r.FulfillAsync(new(){Status=403,Body="Forbidden"});return;}
            if(simple&&uri.AbsolutePath.EndsWith("ticket.form.php")) { await Html("<script>location.replace('helpdesk.public.php?create_ticket=1')</script>");return; }
            var notice = mode=="notice" && posts>0 ? "<div class='alert-success'><a href='ticket.form.php?id=431'>Ticket ajouté</a></div>" : "";
            await Html(Form()+notice);
        });
        var anchor=await context.NewPageAsync(); await anchor.GotoAsync(prefix+"ticket.php");
        var app=new BrowserService(); app.AttachForTesting(context,anchor.Url);
        var settings=new AppSettings{PortalUrl=anchor.Url,DetailTimeoutSeconds=3,ListTimeoutSeconds=3,TimeoutSeconds=5};
        void Assert(bool condition,string label) { if(!condition)throw new Exception(label);Console.WriteLine("PASS create · "+label);passed++; }
        async Task Reject(Func<Task> action,string label)
        { try { await action(); } catch(InvalidOperationException) {Assert(true,label);return;}throw new Exception(label); }
        Task<TicketCreatePreview> Prepare(string scope="")=>app.PrepareNewTicketAsync(settings,title,description,scope,default);
        Task<TicketCreateResult> Confirm(TicketCreatePreview p)=>app.ConfirmNewTicketAsync(settings,p.Token,true,default);
        var preview=await Prepare();
        Assert(preview.Title==title&&preview.Description==description&&preview.Fields.Any(x=>x.Label=="Urgence"&&x.Value=="Moyenne")&&preview.Fields.Any(x=>x.Label=="Demandeur"&&x.Value=="Atelier local")&&posts==0&&!JsonSerializer.Serialize(preview).Contains("fixture-only"),"lecture seule et aperçu des données métier sans jeton natif");
        await Reject(()=>app.ConfirmNewTicketAsync(settings,preview.Token,false,default),"confirmation explicite obligatoire");
        Trace("confirm-start",()=>new{posts});
        var created=await Confirm(preview);
        Trace("confirm-returned",()=>new{posts});
        var centralCreated=created.State=="created"&&created.TicketId=="431"&&created.Url==prefix+"ticket.form.php?id=431"&&posts==1;
        if(!centralCreated)
        {
            try { Console.Error.WriteLine("CREATE CHECKPOINT FAILURE "+JsonSerializer.Serialize(new{created,posts,timeline=timeline.ToArray()},PilotApplication.Json)); }
            catch(Exception error)
            {
                try { Console.Error.WriteLine("Create checkpoint diagnostic unavailable: "+error); }
                catch(Exception) { }
            }
        }
        Assert(centralCreated,"création centrale relue avec numéro et URL");
        Volatile.Write(ref tracing,false);
        var values=System.Web.HttpUtility.ParseQueryString(posted.Single());
        Assert(values["name"]==title&&values["content"]?.Replace("\r\n","\n")==description&&values["add"]=="Ajouter"&&values["urgency"]=="3","vrai POST natif avec texte littéral, choix, bouton et accents");
        await Reject(()=>Confirm(preview),"jeton consommé après succès");
        var cancel=await Prepare(); await app.CancelNewTicketAsync(cancel.Token,default); await Reject(()=>Confirm(cancel),"annulation sans envoi");
        var rights=await Prepare();mode="revoked";await Reject(()=>Confirm(rights),"droit retiré après l’aperçu");mode="";
        var scopeChange=await Prepare();identity="Technicien Sud";await Reject(()=>Confirm(scopeChange),"changement d’identité serveur malgré l’onglet initial inchangé");identity="Technicien Nord";
        var changed=await Prepare();await context.Pages.Single(p=>p!=anchor).Locator("[name=urgency]").SelectOptionAsync("4");
        await Reject(()=>Confirm(changed),"valeur du formulaire modifiée depuis l’aperçu");
        await Reject(()=>Prepare("foreign-session"),"périmètre étranger à la conversation");
        Assert(posts==1,"aucun envoi après refus de droit, de cible ou de valeur");
        mode="native";
        var native=await Prepare();
        await app.CancelNewTicketAsync(native.Token,default);
        Assert(posts==1&&context.Pages.Count==1,"aperçu sans envoi du formulaire natif avec pièces jointes multiples vides et bouton associé");
        foreach(var (variant,reason) in new[]{("existing","ticket existant"),("update","modification"),("csrf","protection"),("alien","destination"),
            ("mandatory","obligatoire"),("category","catégorie"),("promoted","relation"),("fromTask","relation"),("duplicate","Plusieurs"),
            ("login","Reconnectez-vous"),("revoked","droit")})
        {
            mode=variant;
            try { await Prepare(); throw new Exception("Le formulaire aurait dû être refusé "+variant); }
            catch(InvalidOperationException ex)
            {
                Assert(ex.Message.Contains(reason,StringComparison.OrdinalIgnoreCase)&&!ex.Message.Contains("confidentielle")
                    &&!ex.Message.Contains("fixture-only")&&!ex.Message.Contains(".invalid")&&posts==1&&context.Pages.Count==1,
                    "refus motivé sans donnée du formulaire ni envoi "+variant);
            }
        }
        mode="";simple=true;var help=await Prepare();var simpleResult=await Confirm(help);
        Assert(help.FormUrl.EndsWith("helpdesk.public.php?create_ticket=1")&&simpleResult.State=="created"&&posts==2,"formulaire simplifié et injection GLPI authentifiée");
        Assert(posted[1].Contains("name=\"add\"")&&posted[1].Contains(title)&&posted[1].Contains("name=\"_glpi_csrf_token\""),
            "formulaire simplifié multipart, bouton et champs cachés natifs conservés");
        simple=false; mode="";
        timeline.Clear();
        traceClock.Restart();
        Volatile.Write(ref tracing,true);
        app.Log += s => { if (s.StartsWith("CRÉATION · résultat non confirmé (", StringComparison.Ordinal)) Trace("unverified",()=>s); };
        var noticePreview=await Prepare();mode="notice";var fromNotice=await Confirm(noticePreview);
        Volatile.Write(ref tracing,false);
        if (fromNotice.State != "created" || fromNotice.TicketId != "431")
            Console.Error.WriteLine("NOTICE FAILURE "+JsonSerializer.Serialize(new{posts, timeline=timeline.ToArray()}, PilotApplication.Json));
        Assert(posts==3 && fromNotice.State=="created"&&fromNotice.TicketId=="431","notice native après redirection vers la même URL et un seul POST");
        foreach(string failure in new[]{"wrong","unknown","forbidden"})
        {
            mode="";var draft=await Prepare();mode=failure;var answer=await Confirm(draft);
            Assert(answer.State=="unverified"&&answer.Url==""&&answer.TicketId=="","aucun faux reçu après une réponse "+failure);
            await Reject(()=>Confirm(draft),"aucun nouvel envoi après "+failure);
        }
        Assert(posts==6&&context.Pages.Count==1,"six soumissions explicites uniques et nettoyage de tous les aperçus");
        mode="";
        var savedRoot=Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_ROOT");
        var savedMode=Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_MODE");
        string scratch=Path.Combine(Path.GetTempPath(),"GLPI-Pilot-Checks-Create-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE","1");
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",scratch);
            await using var runtime=new PilotApplication(host,(_,_)=>{},settings,app);
            async Task<JsonElement> Call(string name,object args)=>JsonSerializer.SerializeToElement(await runtime.ExecuteAsync(name,JsonSerializer.SerializeToElement(args)),PilotApplication.Json);
            string installation=ObjectIdentity.Installation(anchor.Url), prepare="relais.ticket.create.prepare",confirm="relais.ticket.create.confirm";
            var args=new{installation,title,description};
            await Reject(()=>Call(prepare,new{installation="https://elsewhere.invalid",title,description}),"bridge refuse une autre installation");
            await Reject(()=>Call(prepare,new {installation,title,description,conversationId="ancienne"}),"bridge refuse une conversation périmée");
            var tech=await Call(prepare,args);await Call("profile.select",new{audience="user"});
            await Reject(()=>Call(confirm,new{token=tech.GetProperty("token").GetString(),confirmed=true}),"changer d’audience invalide l’aperçu précédent");
            async Task<string> Account()=>(await Call("relais.agent.connect",new{})).GetProperty("session").GetProperty("account").GetString()??"";
            var north=await Account();
            var userArgs=new{installation=ObjectIdentity.InstallationKey(anchor.Url),title,description};
            identity="Technicien Sud";
            await Reject(()=>Call(prepare,userArgs),"l’identité du formulaire doit égaler celle attestée au portail Utilisateur");
            var south=await Account();identity="Technicien Nord";var again=await Account();var told=(await Call("session.get",new{})).GetRawText();
            Assert(north.Length>0&&south.Length>0&&south!=north&&again==north&&!told.Contains("Technicien Nord",StringComparison.Ordinal),"la page distingue deux comptes GLPI sans les nommer");
            await Reject(()=>Call(prepare,new{installation=ObjectIdentity.InstallationKey("https://elsewhere.invalid"),title,description}),"clé opaque étrangère refusée");
            await Reject(()=>Call(prepare,args),"URL technique refusée dans le profil Utilisateur");
            var bootstrap=await Call("app.bootstrap",new{});
            Assert(!bootstrap.GetRawText().Contains("create.invalid")&&!bootstrap.TryGetProperty("operations",out _),"bootstrap Utilisateur sans détails GLPI ni journal");
            var draft=await Call(prepare,userArgs);string? token=draft.GetProperty("token").GetString();
            Assert(draft.GetProperty("fields").GetArrayLength()>0&&posts==6&&!draft.GetRawText().Contains("create.invalid")
                &&!draft.GetProperty("fields").EnumerateArray().Any(f=>f.GetProperty("value").GetString()=="781")&&draft.GetProperty("formUrl").GetString()=="","brouillon Utilisateur sans URL de formulaire, identifiant d’entité ni envoi");
            var receipt=await Call(confirm,new{token,confirmed=true});
            Assert(receipt.GetProperty("state").GetString()=="created"&&receipt.GetProperty("ticketId").GetString()=="431"&&posts==7,"confirmation du bridge Utilisateur jusqu’à la fiche GLPI prouvée");
            await Reject(()=>Call(confirm,new{token,confirmed=true}),"bridge Utilisateur refuse la réutilisation");
            var abandoned=await Call(prepare,userArgs);var last=abandoned.GetProperty("token").GetString();
            await Call("relais.ticket.create.cancel",new{token=last});await Reject(()=>Call(confirm,new{token=last,confirmed=true}),"annulation depuis le bridge Utilisateur");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE",savedMode); Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",savedRoot);
            Directory.Delete(scratch,true);
        }
        Console.WriteLine($"{passed} contrôles de création GLPI terminés.");
        await NativeReceiptNavigationAsync(browser);
    }

    private static async Task NativeReceiptNavigationAsync(IBrowser browser)
    {
        const string prefix="https://create-race.invalid/glpi/front/", ticketUrl=prefix+"ticket.form.php?id=432";
        const string title="Reçu concurrent",description="Création synthétique unique avec navigation native.";
        const string header="<div id='header_top'>Profil Technicien Nord</div><a href='logout.php'>Déconnexion</a>";
        const string nativeMarker="fixture-native-receipt-follow";
        await using var context=await browser.NewContextAsync();
        var firstReadStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nativeReadStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeline=new System.Collections.Concurrent.ConcurrentQueue<object>();
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var handoffLimit=TimeSpan.FromSeconds(5);
        int posts=0,reads=0,readyRequests=0,nativeScriptRan=0;
        void Trace(string kind,object data)=>timeline.Enqueue(new{elapsedMilliseconds=clock.Elapsed.TotalMilliseconds,kind,data});
        context.Page+=(pageSender,page)=>page.Console+=(_,message)=>
        {
            if(message.Text==nativeMarker)
            {
                Interlocked.Exchange(ref nativeScriptRan,1);
                Trace("native-script",new{message.Text});
            }
        };
        await context.RouteAsync("**/*",async route=>
        {
            var request=route.Request;
            Trace("request",new{request.Method,request.Url});
            try
            {
                var uri=new Uri(request.Url);
                if(uri.Host!="create-race.invalid")throw new InvalidDataException("La fixture ne doit contacter aucun tiers.");
                Task Html(string body)=>route.FulfillAsync(new(){ContentType="text/html; charset=utf-8",Body="<!doctype html><meta charset=utf-8>"+body});
                if(request.Method=="POST")
                {
                    Interlocked.Increment(ref posts);
                    await Html(header+"<div class='alert-success'><a href='ticket.form.php?id=432'>Ticket ajouté</a></div>"
                        +"<script>fetch('receipt-ready').then(()=>{console.log('"+nativeMarker+"');location.replace('ticket.form.php?id=432');});</script>");
                    return;
                }
                if(uri.AbsolutePath.EndsWith("/receipt-ready",StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref readyRequests);
                    await firstReadStarted.Task.WaitAsync(handoffLimit);
                    Trace("native-follow-released",new{reads});
                    await route.FulfillAsync(new(){ContentType="text/plain",Body="ready"});
                    return;
                }
                if(request.Url==ticketUrl)
                {
                    var ordinal=Interlocked.Increment(ref reads);
                    if(ordinal==1)
                    {
                        // Hold the application's first read until the native script starts its own navigation.
                        firstReadStarted.TrySetResult();
                        await nativeReadStarted.Task.WaitAsync(handoffLimit);
                    }
                    else nativeReadStarted.TrySetResult();
                    Trace("ticket-read-released",new{ordinal});
                    await Html(header+"<form action='ticket.form.php'><input type='hidden' name='id' value='432'>"
                        +"<input type='text' name='name' value='"+WebUtility.HtmlEncode(title)+"'><textarea name='content'>"
                        +WebUtility.HtmlEncode(description)+"</textarea></form>");
                    return;
                }
                if(uri.AbsolutePath.EndsWith("/ticket.php",StringComparison.Ordinal)) {await Html(header);return;}
                if(uri.AbsolutePath.EndsWith("/ticket.form.php",StringComparison.Ordinal))
                {
                    await Html(header+"""
                        <form method='post' action='ticket.form.php' name='form'>
                          <input type='hidden' name='_glpi_csrf_token' value='fixture-only'><input type='hidden' name='id' value='0'>
                          <input type='hidden' name='entities_id' value='781'><input type='text' maxlength='250' name='name'><textarea name='content'></textarea>
                          <label>Urgence<select name='urgency'><option value='3'>Moyenne</option></select></label>
                          <input type='submit' name='add' value='Ajouter'>
                        </form>
                        """);
                    return;
                }
                await route.FulfillAsync(new(){Status=404,Body="Unknown synthetic route"});
            }
            catch(Exception error)
            {
                Trace("route-error",new{request.Url,error=error.Message});
                try {await route.AbortAsync();}catch(PlaywrightException) { }
            }
        });
        var anchor=await context.NewPageAsync();await anchor.GotoAsync(prefix+"ticket.php");
        var app=new BrowserService();app.AttachForTesting(context,anchor.Url);
        var settings=new AppSettings{PortalUrl=anchor.Url,DetailTimeoutSeconds=3,ListTimeoutSeconds=3,TimeoutSeconds=5};
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var preview=await app.PrepareNewTicketAsync(settings,title,description,"",deadline.Token);
        var created=await app.ConfirmNewTicketAsync(settings,preview.Token,true,deadline.Token);
        var succeeded=created.State=="created"&&created.TicketId=="432"&&created.Url==ticketUrl&&posts==1
            &&readyRequests==1&&Volatile.Read(ref nativeScriptRan)==1&&nativeReadStarted.Task.IsCompletedSuccessfully&&reads>=2
            &&context.Pages.Count==1&&ReferenceEquals(context.Pages.Single(),anchor)&&anchor.Url==prefix+"ticket.php";
        if(!succeeded)throw new InvalidOperationException("La navigation native concurrente doit conserver le reçu vérifié, un POST unique et l’onglet initial seul : "
            +JsonSerializer.Serialize(new{created,posts,reads,readyRequests,nativeScriptRan,nativeReadStarted=nativeReadStarted.Task.IsCompletedSuccessfully,
                pages=context.Pages.Select(page=>page.Url).ToArray(),timeline=timeline.ToArray()},PilotApplication.Json));
        Console.WriteLine("PASS create · reçu relu malgré la navigation native concurrente, POST unique et nettoyage complet");
        Console.WriteLine("1/1 contrôles de navigation native concurrente après création réussis.");
    }
}
