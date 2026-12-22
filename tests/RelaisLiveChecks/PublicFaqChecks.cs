using GlpiPilot.Core;
using GlpiPilot.Runtime;
using System.Text.Json;
using Microsoft.Playwright;
using System.Net;

internal static class PublicFaqChecks
{
    // withModel: the CI step that installs real weights; the User request then goes through that model once.
    internal static async Task RunAsync(IBrowser browser, bool withHarness = false, bool withHistory = false, bool withModel = false)
    {
        // Every text of a reply, unescaped: its raw JSON writes « réservés » as réservés, where a search never matches.
        static IEnumerable<string> Texts(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.String => new[] { e.GetString()! },
            JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Texts(p.Value)),
            JsonValueKind.Array => e.EnumerateArray().SelectMany(Texts),
            _ => Enumerable.Empty<string>()
        };
        const string baseUrl="https://faq.invalid/glpi/front/",faq=baseUrl+"helpdesk.faq.php", badge="Cet élément fait partie de la FAQ";
        await using var context=await browser.NewContextAsync();
        string mode="",previous="clavier",who="Aurore";bool menu=true;int unexpected=0;var requests=new List<string>();var details=new List<string>();
        static string E(string x)=>WebUtility.HtmlEncode(x);
        await context.RouteAsync("**/*",async route=>{
            var u=new Uri(route.Request.Url);
            if(u.Host!="faq.invalid"||route.Request.Method!="GET"){unexpected++;await route.AbortAsync();return;}
            requests.Add(u.PathAndQuery);
            var q=System.Web.HttpUtility.ParseQueryString(u.Query); string? id=q["id"];
            string account=mode=="scope"&&id!=null?"Autre compte":who;
            string header=$"<div id='header_top'>Profil Assistance · {E(account)}</div><a href='logout.php'>Quitter</a>";
            Task Html(string body)=>route.FulfillAsync(new(){ContentType="text/html; charset=utf-8",Body="<!doctype html><meta charset=utf-8>"+header+body});
            if(u.AbsolutePath.EndsWith("helpdesk.public.php")||u.AbsolutePath.EndsWith("ticket.php"))
            {
                await Html("<div id='c_menu'><ul id='menu'><li>"+(menu?"<a href='helpdesk.faq.php'>FAQ</a>":"Accueil")+"</li></ul></div>"
                    +(u.AbsolutePath.EndsWith("ticket.php") ? UserHelpChecks.TicketList(u) : ""));return;
            }
            if(u.AbsolutePath.EndsWith("ticket.form.php") && id=="42") { await Html(UserHelpChecks.TicketDetail(mode!="solution-private")); return; }
            if(!u.AbsolutePath.EndsWith("helpdesk.faq.php")){unexpected++;await route.AbortAsync();return;}
            if(mode=="forbidden"){await route.FulfillAsync(new(){Status=403,Body="Forbidden"});return;}
            if(id!=null)
            {
                details.Add(id);bool good=mode!="negative"&&id!="3";
                string footer=good?badge:"Cet élément ne fait pas partie de la FAQ";
                string answer=good?"Rebranchez le câble USB."+(mode=="long"?" "+new string('x',1050)+" QUEUE-HORS-PASSAGE":""):"Éléments d’administration réservés.";
                string title=mode=="mismatch"?"Autre document":"Imprimante "+id+(mode=="long"?" "+new string('é',290):"");
                await Html($"<table class='tab_cadre_fixe'><tr><th>Catégorie</th></tr><tr><td class='left'><h2>Sujet</h2>{title}</td></tr><tr><td class='left'><h2>Contenu</h2><div class='rich_text_container' id='kbanswer'>{answer}</div></td></tr><tr><th class='tdkb'>Auteur privé</th><th class='tdkb'>{(mode=="unpublished"?"<span class='red'>Non publié</span>":"")}<br>2 vues<br>{E(footer)}</th></tr></table>");return;
            }
            if(q["contains"]!=null && mode!="ignored")previous=q["contains"]!;
            string form=$"<form method='get' action='helpdesk.faq.php'><input type='text' name='contains' value='{E(previous)}'><input type='submit' value='Rechercher'></form>";
            string Row(int i,bool open)=>$"<tr><td><div class='kb'><i class='fa fa-fw {(open?"fa-question-circle faq":"fa-eye-slash not-published")}' title='{(open?badge:"Pas publié")}'></i> <a href='helpdesk.faq.php?id={i}'>Imprimante {i}{(mode=="long"?" "+new string('é',290):"")}</a></div><div class='kb_resume'>extrait non prouvé</div></td></tr>";
            await Html(form+"<table>"+(mode=="empty"||mode.StartsWith("solution",StringComparison.Ordinal)?"":Row(44,false)+string.Concat(Enumerable.Range(1,6).Select(i=>Row(i,true))))+"</table>");
        });
        var anchor=await context.NewPageAsync();await anchor.GotoAsync(baseUrl+"ticket.php");
        var client=new BrowserService(); client.AttachForTesting(context,anchor.Url);
        var settings=new AppSettings{PortalUrl=anchor.Url,TimeoutSeconds=5,ListTimeoutSeconds=3,DetailTimeoutSeconds=3};
        int passed=0;
        // The journey goes on after a miss and says what it saw, so that one run tells everything. It fails at its end.
        var missed=new List<string>();Func<string> seen=()=>"";
        void Require(bool ok,string s)
        {
            if(ok){Console.WriteLine("PASS FAQ · "+s);passed++;return;}
            missed.Add(s);Console.WriteLine("FAIL FAQ · "+s+" · "+seen());
        }
        async Task Reject(Func<Task> call,string label)
        {try{await call();}catch(InvalidOperationException){Require(true,label);return;}throw new Exception(label);}
        Task<IReadOnlyList<RelaisPublicFaqHit>> Read()=>client.SearchPublicFaqAsync(settings,"imprimante USB",default);
        await Reject(()=>Read(),"une session self-service attestée est obligatoire");
        menu=false;await client.ConnectRelaisSupportAsync(settings,default);int old=requests.Count;
        Require((await Read()).Count==0&&requests.Count==old,"menu sans FAQ, aucune tentative de lecture");
        menu=true;await client.ConnectRelaisSupportAsync(settings,default);var tabs=context.Pages.Select(p=>p.Url).ToArray();
        var articles=await Read();
        Require(articles.Count==2&&articles[0]==new RelaisPublicFaqHit("Imprimante 1","Rebranchez le câble USB.",faq+"?id=1")
            &&details.SequenceEqual(new[]{"1","2","3"}),"trois ouvertures maximum et seuls les articles publiés sont cités");
        Require(articles.All(x=>!x.Text.Contains("Auteur")&&!x.Text.Contains("prouvé"))&&previous=="clavier"&&tabs.SequenceEqual(context.Pages.Select(p=>p.Url)),"contenu de la fiche, onglets et filtre initial conservés");
        foreach(string variant in new[]{"negative","unpublished","mismatch","empty","ignored","forbidden"})
        {
            mode=variant;details.Clear();var hits=await Read(); Require(hits.Count==0,"aucune source inventée pour "+variant);
            if(variant is "empty" or "ignored" or "forbidden")Require(details.Count==0,"aucune fiche lue pour "+variant);
        }
        mode="scope";await Reject(()=>Read(),"changement de profil en ouvrant l’article refusé");
        Require(!client.HasRelaisSupportSession(settings),"un autre compte impose une nouvelle connexion");
        await client.ForgetRelaisSupportSessionAsync();Require(context.Pages.Count==1&&anchor.Url==baseUrl+"ticket.php","onglet initial préservé en fin de session");
        mode="";menu=true;
        var oldRoot=Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_ROOT");
        var oldMode=Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_MODE");
        string scratch=Path.Combine(Path.GetTempPath(),"GLPI-Pilot-Checks-PublicFaq-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE","1");
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",scratch);
            await using var app=new PilotApplication(new AgentJourney.NoDialogs(),(_,_)=>{},settings,client);
            async Task<JsonElement> Call(string name,object input)=>JsonSerializer.SerializeToElement(await app.ExecuteAsync(name,JsonSerializer.SerializeToElement(input)),PilotApplication.Json);
            await Call("profile.select",new{audience="user"});
            await Call("relais.agent.connect",new{});
            int start=requests.Count;
            // What a User reply may show, whichever path answered: published FAQ cards quoted word for word, a public sheet of the
            // application at most beside them, the FAQ step in the answer or else a draft to send, and no ticket read since from.
            static string S(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:"";
            static JsonElement[] Items(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Array?v.EnumerateArray().ToArray():[];
            static bool Sheet(JsonElement p)=>p.TryGetProperty("sheet",out var v)&&v.ValueKind==JsonValueKind.Object;
            // OpenCode alone writes: where it cannot, the reply has no text, says why and keeps its verified sources.
            static bool Unwritten(JsonElement r)=>S(r,"answer")==""&&S(r,"draftIssue").Length>0;
            static bool Drafted(JsonElement r)=>r.TryGetProperty("ticketDraft",out var v)&&v.ValueKind==JsonValueKind.Object;
            bool Faithful(JsonElement r,int from)
            {
                var shown=Items(r,"sources");var points=Items(r,"points");
                return shown.All(s=>s.TryGetProperty("verifiedSolution",out var v)&&v.ValueKind==JsonValueKind.True&&S(s,"label").StartsWith("FAQ GLPI · ",StringComparison.Ordinal)
                        &&S(s,"ticketId")==""&&S(s,"url")==""&&S(s,"text").Contains("Rebranchez le câble USB.",StringComparison.Ordinal))
                    &&points.All(p=>Sheet(p)||S(p,"quote").Length>0&&shown.Any(s=>S(s,"text").Contains(S(p,"quote"),StringComparison.Ordinal)))
                    &&(shown.Length>0?Unwritten(r)||S(r,"answer").Contains("câble USB",StringComparison.Ordinal):Drafted(r)||points.Length>0&&points.All(Sheet))
                    &&Items(r,"similar").Length==0&&!Texts(r).Any(t=>t.Contains("réservés",StringComparison.Ordinal)||t.Contains("Diagnostic technique privé",StringComparison.Ordinal)
                        ||t.Contains(UserHelpChecks.PrivateTitle,StringComparison.Ordinal)||t.Contains(UserHelpChecks.PublicSolution,StringComparison.Ordinal))
                    &&unexpected==0&&requests.Skip(from).All(u=>u.StartsWith("/glpi/front/helpdesk.faq.php",StringComparison.Ordinal)||u=="/glpi/front/helpdesk.public.php");
            }
            string Shown(JsonElement r)=>$"{(S(r,"mode") is { Length: > 0 } how?how:"réponse sans rédaction")}, {Items(r,"sources").Length} source(s) FAQ, "
                +$"{Items(r,"points").Count(Sheet)} fiche(s), brouillon {(Drafted(r)?"oui":"non")}";
            // Without a model, said explicitly as in UserHelpChecks: the User profile otherwise uses the installed model, which the
            // CI step with real weights provides (113 s instead of 2 s, and other sources once, run 48875406242).
            var reply=await Call("relais.agent.ask",new{question="Mon imprimante USB ne fonctionne plus",audience="user",reasoning="fast",modelId=RelaisModelCatalog.ExpertId,useModel=false});
            seen=()=>"fidèle "+Faithful(reply,start)+" · routes imprévues "+unexpected+" · pages "+string.Join(" ",requests.Skip(start).Distinct())+" · réponse "+reply.GetRawText();
            var sources=reply.GetProperty("sources");
            bool cited=sources.GetArrayLength()==2&&sources.EnumerateArray().All(s=>s.GetProperty("verifiedSolution").GetBoolean()
                &&s.GetProperty("text").GetString()=="Rebranchez le câble USB." && s.GetProperty("ticketId").GetString()=="");
            Require(cited,"la demande Utilisateur cite deux articles FAQ vérifiés sans précédent privé"+(cited?"":" · sources reçues : "+sources));
            Require(Unwritten(reply)
                &&(!reply.TryGetProperty("ticketDraft",out var draft)||draft.ValueKind==JsonValueKind.Null)
                &&Faithful(reply,start),"sans modèle : aucun texte inventé, la raison est dite, ni brouillon ni appel métier en écriture ou aux tickets");
            // With the local model: it writes from what the FAQ publishes, and says nothing on its own when that does not answer.
            var said=new List<string>();string output="Utiles : 1\nRebranchez le câble USB [1].";
            app.ScriptRelaisModelFixture((kind,_,_)=>{said.Add(kind);return Task.FromResult(kind switch{"understand"=>"""{"objet":"imprimante USB","genre":"recherche","recherche":"Imprimante USB inactive (câble)"}""","write"=>output,_=>""});});
            Task<JsonElement> Written()=>Call("relais.agent.ask",new{question="Mon imprimante USB ne fonctionne plus",audience="user",reasoning="fast",modelId=RelaisModelCatalog.ExpertId,sheets=false});
            start=requests.Count;reply=await Written();
            var written=reply.GetProperty("sources").EnumerateArray().Single();
            // Its wording does not copy the article whole: the application quotes the step of the article it chose instead.
            Require(reply.GetProperty("mode").GetString()=="written"&&reply.GetProperty("answer").GetString()!.Contains("\n1. Rebranchez le câble USB.",StringComparison.Ordinal)
                &&reply.GetProperty("steps").EnumerateArray().Any(s=>s.GetProperty("label").GetString()==RelaisAnswer.Refused)&&said.SequenceEqual(new[]{"understand","write"})
                &&written.GetProperty("label").GetString()!.StartsWith("FAQ GLPI · Imprimante",StringComparison.Ordinal)&&written.GetProperty("ticketId").GetString()==""&&written.GetProperty("url").GetString()==""
                &&reply.GetProperty("points").EnumerateArray().Single().GetProperty("quote").GetString()=="Rebranchez le câble USB."
                &&reply.GetProperty("unverified").GetArrayLength()==0&&Faithful(reply,start),"avec le modèle local, seules les cartes de FAQ vérifiées étayent la réponse protégée");
            // A model that only reads: the application quotes the published FAQ, never an unsure sheet beside it, and writes nothing.
            app.QuoteRelaisFixture(true);said.Clear();start=requests.Count;
            reply=await Call("relais.agent.ask",new{question="Mon imprimante USB ne fonctionne plus",audience="user",reasoning="fast",modelId=RelaisModelCatalog.ExpertId});
            var quotedFaq=reply.GetProperty("sources").EnumerateArray().ToArray();
            Require(said.SequenceEqual(new[]{"understand"})&&reply.GetProperty("answer").GetString()!.Contains("Rebranchez le câble USB.",StringComparison.Ordinal)&&quotedFaq.Length>0
                &&quotedFaq.All(s=>s.GetProperty("verifiedSolution").GetBoolean()&&s.GetProperty("label").GetString()!.StartsWith("FAQ GLPI · ",StringComparison.Ordinal))
                &&reply.GetProperty("points").EnumerateArray().All(p=>p.GetProperty("sheet").ValueKind==JsonValueKind.Null)
                &&(!reply.TryGetProperty("ticketDraft",out var quotedDraft)||quotedDraft.ValueKind==JsonValueKind.Null)&&Faithful(reply,start),"avec un modèle qui cite, la FAQ publiée est citée telle quelle, sans fiche incertaine");
            app.QuoteRelaisFixture(false);
            output="Utiles : aucun";said.Clear();start=requests.Count;reply=await Written();
            Require(!said.Contains("general")&&reply.GetProperty("ticketDraft").ValueKind==JsonValueKind.Object&&reply.GetProperty("sources").GetArrayLength()==0&&Faithful(reply,start),"sans article utile, un brouillon à transmettre et aucun conseil général");
            app.ScriptRelaisModelFixture(null);
            // The installed model, asked as the User screen asks by default (model and sheets on). Whether it writes, has its wording
            // refused, falls silent or finds nothing useful, the reply shows only the published FAQ (or a public sheet of the
            // application), quotes it word for word and reads no ticket. Run 48875406242 failed here without saying what it showed.
            if (withModel)
            {
                var root=RelaisModelCatalog.PackDirectory;var id=RelaisModelCatalog.SelectedId(root);
                Require(new RelaisLocalModel(root,id).Installed,"vrai modèle installé pour la demande Utilisateur : "+id);
                start=requests.Count;var clock=System.Diagnostics.Stopwatch.StartNew();
                reply=await Call("relais.agent.ask",new{question="Mon imprimante USB ne fonctionne plus",audience="user"});
                clock.Stop();
                bool faithful=Faithful(reply,start)&&clock.Elapsed<TimeSpan.FromMinutes(5);
                Require(faithful,$"vrai modèle {id} : la demande Utilisateur ne montre que la FAQ publiée, citée mot pour mot, sans lire de ticket"
                    +$" ({Shown(reply)}, {clock.Elapsed.TotalSeconds:0} s)"+(faithful?"":" · réponse reçue : "+string.Join(" | ",Texts(reply))));
            }
            if (withHistory) await UserHelpHistoryChecks.RunAsync(app, Call, value => mode = value, scratch,
                () => requests.Count(url => url.StartsWith("/glpi/front/helpdesk.faq.php", StringComparison.Ordinal)));
            await UserHelpChecks.RunAsync(app, Call, value => mode = value, value => who = value, scratch, () => requests.Count,
                () => requests.Count(url => url.Contains("/ticket", StringComparison.Ordinal)), withHarness);
            Require(unexpected == 0, "les outils Utilisateur et reçus n’ouvrent aucune route arbitraire et n’effectuent aucune écriture");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE",oldMode);
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",oldRoot);
            Directory.Delete(scratch,true);
        }
        missed.AddRange(UserHelpChecks.Missed);
        if(missed.Count>0)throw new Exception("Parcours Utilisateur : "+string.Join(" ; ",missed));
        Console.WriteLine($"{passed} contrôles FAQ terminés.");
    }
}
