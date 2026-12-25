using GlpiPilot.Core;
using GlpiPilot.Runtime;
using System.Text.Json;

internal static class AgentJourney
{
    internal static async Task RunAsync(BrowserService browser,AppSettings settings,List<string> calls,Action<string> changeScope,bool useModel)
    {
        var root = Path.Combine(Path.GetTempPath(),"GLPI-Pilot-Checks-Agent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE","1");
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",root);
        var steps = new List<string>();
        try
        {
            var host = new NoDialogs();
            await using var app = new PilotApplication(host,(name,data) => {
                if (name == "relais.agent.progress") steps.Add(JsonSerializer.SerializeToElement(data,PilotApplication.Json).GetProperty("tool").GetString()!);
            },settings,browser);
            async Task<JsonElement> Call(string name,object input) => JsonSerializer.SerializeToElement(await app.ExecuteAsync(name,JsonSerializer.SerializeToElement(input)),PilotApplication.Json);
            static void Ensure(bool condition,string message) { if (!condition) throw new InvalidDataException(message); }
            // Since 5.9.9 OpenCode alone writes: without it the reply has no text and says why.
            static bool Unwritten(JsonElement reply) => reply.GetProperty("answer").GetString() == ""
                && reply.TryGetProperty("draftIssue",out var issue) && issue.ValueKind == JsonValueKind.String && issue.GetString()!.Length > 0;
            var status = await Call("relais.agent.status",new {});
            Ensure(status.GetProperty("available").GetBoolean(), "Live assistant must work before collecting tickets.");
            // The real model is the one whose weights the qualification placed in the pack: the mini of the catalogue unless it names another.
            var qualified = Environment.GetEnvironmentVariable("RELAIS_MODEL") is { Length: > 0 } named
                && RelaisModelCatalog.ChatIds.Concat([RelaisModelCatalog.FastId]).Contains(named, StringComparer.Ordinal) ? named : RelaisModelCatalog.DistilledId;
            var modelId = useModel ? qualified : RelaisModelCatalog.ExpertId;
            // Since 5.9.9 the live chat writes through OpenCode alone, qualified with its own real engine by chatbot-58-models.yml. Here the
            // planner and the writer of the local engine are put behind the same chat, so that the real weights still drive the portal.
            if (useModel) app.ScriptRelaisModelFixture(Real(new RelaisLocalModel(RelaisModelCatalog.PackDirectory,modelId)));
            // « salut » reads nothing in GLPI: the local model replies when it is installed, the application otherwise.
            var greetingCalls = calls.Count; steps.Clear();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var hello = await Call("relais.agent.ask",new { question="salut", reasoning="fast",modelId,requestId="salut" });
            clock.Stop();
            Ensure(calls.Count == greetingCalls && hello.GetProperty("sources").GetArrayLength() == 0 && hello.GetProperty("talk").GetString() == RelaisMessage.Greeting
                && steps.All(s => s is "talk" or "stage"),"« salut » must get a conversation reply without reading GLPI: " + hello.GetRawText());
            var helloSteps = hello.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("label").GetString()!).ToArray();
            Ensure(!helloSteps.Any(s => s.Contains("echerche",StringComparison.Ordinal)),"A greeting must not show a search step: " + string.Join(" | ",helloSteps));
            if (useModel)
            {
                Ensure(hello.GetProperty("answer").GetString()!.Length > 0,"The real model must reply to « salut »: " + hello.GetRawText());
                Console.WriteLine($"PASS « salut » avec le modèle réel {modelId} : réponse de conversation sans ticket ni requête GLPI · {helloSteps[^1]} · {clock.Elapsed.TotalSeconds:F2} s de bout en bout · « {hello.GetProperty("answer").GetString()} »");
            }
            else
            {
                Ensure(Unwritten(hello),"Without a model, « salut » must say why nothing is written: " + hello.GetRawText());
                Console.WriteLine("PASS « salut » sans modèle : aucun texte inventé, la raison est dite, sans ticket ni requête GLPI");
            }
            // Courtesy around a request is removed before the search: the ticket is read as asked.
            steps.Clear();
            var polite = await Call("relais.agent.ask",new { question="Bonjour, lis le ticket #42 s’il vous plaît", reasoning="fast",modelId,requestId="bonjour" });
            Ensure(steps.Contains("read") && polite.GetProperty("sources").EnumerateArray().Any(s => s.GetProperty("ticketId").GetString()=="42"),
                "« Bonjour, lis le ticket #42 » must read ticket 42: " + polite.GetRawText());
            Console.WriteLine("PASS « Bonjour, lis le ticket #42 s’il vous plaît » : la politesse est retirée, le ticket 42 est lu");
            steps.Clear();
            var first = await Call("relais.agent.ask",new { question="Lis le ticket #42", reasoning="fast",modelId,requestId="1" });
            Ensure(steps.Contains("read") && first.GetProperty("sources").EnumerateArray().Any(s => s.GetProperty("ticketId").GetString()=="42"
                && s.GetProperty("text").GetString()!.Contains("Diagnostic visible")), "Missing detail or citation.");
            var conversationId = first.GetProperty("conversationId").GetString();
            Ensure(PilotApplication.SplitRelaisRequest("Trouve un ticket puis ferme-le").Action == "ferme ce ticket", "Compound command lost.");
            Ensure(PilotApplication.SplitRelaisRequest("Explique le message « puis ferme le ticket 42 »").Action == "", "Quoted text turned into a command.");
            // « Mes tickets » : the person chosen in the application is the technician that GLPI filters on, and no engine starts for a list.
            steps.Clear(); var unknown = calls.Count;
            var nobody = await Call("relais.agent.ask",new { question="Mes tickets clos", reasoning="fast",modelId,requestId="miens-0" });
            Ensure(calls.Count == unknown && nobody.GetProperty("answer").GetString()!.Contains("Choisir l’identité",StringComparison.Ordinal) && nobody.GetProperty("sources").GetArrayLength() == 0,
                "Without an identity, the application must say how to choose one: " + nobody.GetRawText());
            app.Settings.Dashboard.PersonalTechnician = "Atelier";
            foreach (var (question,filter) in new[] { ("Mes tickets clos","=6"), ("Combien ai-je de tickets clos ?","=6"), ("Quels tickets me sont attribués ?","=notold") })
            {
                steps.Clear(); var from = calls.Count;
                var mine = await Call("relais.agent.ask",new { question, reasoning="fast",modelId,requestId="miens" });
                var sent = calls.Skip(from).Select(url => Uri.UnescapeDataString(url)).ToArray();
                Ensure(!steps.Contains("plan") && mine.GetProperty("listed").GetBoolean() && mine.GetProperty("answer").GetString()!.Contains("tickets",StringComparison.Ordinal)
                    && sent.Any(url => url.Contains("[field]=5") && url.Contains("=17") && url.Contains(filter)), question + " : " + string.Join(" | ",sent) + " / " + mine.GetRawText());
            }
            app.Settings.Dashboard.PersonalTechnician = "";
            Console.WriteLine("PASS « Mes tickets » : l’identité choisie filtre GLPI, sans moteur ; sans identité, l’application dit comment la choisir");
            if (useModel)
            {
                // The model of the pack may have left the proposed list: its weights on the disk are what this journey needs.
                Ensure(RelaisModelCatalog.WeightsPath(RelaisModelCatalog.PackDirectory, RelaisModelCatalog.Language(modelId)) is not null,"The requested physical model must be installed.");
                steps.Clear(); var before = calls.Count;
                var result = await Call("relais.agent.ask",new { question="Recherche les tickets clos dont le titre contient Imprimante.", reasoning="fast",modelId,requestId="2",conversationId });
                var citations = result.GetProperty("sources").EnumerateArray().ToArray();
                var sent = calls.Skip(before).Select(url => Uri.UnescapeDataString(url)).ToArray();
                // A requested list is answered by its whole page, so every row the search returned is cited.
                Ensure(steps.Contains("plan") && steps.Contains("search") && citations.Length >= 2 && result.GetProperty("hasMore").GetBoolean(),
                    "The model did not use the live search tool: " + string.Join(",",steps) + " / " + result.GetRawText());
                Ensure(sent.Any(url => url.Contains("Imprimante",StringComparison.OrdinalIgnoreCase) && url.Contains("=6") && url.Contains("[field]=12")), "The model omitted the requested status or title: " + string.Join(" | ",sent));
                Ensure(result.GetProperty("answer").GetString()!.Length>0,"No grounded response.");
                var next = await Call("relais.agent.ask",new {question="La suite", modelId,reasoning="fast",requestId="3",conversationId});
                Ensure(next.GetProperty("sources").EnumerateArray().Any(s=>s.GetProperty("ticketId").GetString()=="26"), "The next turn lost or skipped the result cursor.");
                Console.WriteLine("PASS Agent GUI bridge + real planner " + modelId + " + native AND search + sourced answer + continuation");
                // Through the application, which declares the constant head of each request to the resident engine: a new conversation
                // with the same kind of request reads its head from the cache.
                Console.WriteLine($"Moteur résident dans le parcours : {RelaisLocalModel.ResidentAnswers} générations, {RelaisLocalModel.ReusedTokens} tokens repris du cache");
                long reused = RelaisLocalModel.ReusedTokens; int answered = RelaisLocalModel.ResidentAnswers;
                steps.Clear(); before = calls.Count;
                // In a new conversation the small planner wrote the requested title once more as a label that GLPI does not offer, and the
                // refusal ended the turn. The application now keeps a title out of the filters the request does not name.
                var fresh = await Call("relais.agent.ask",new { question="Recherche les tickets clos dont le titre contient Imprimante.", reasoning="fast",modelId,requestId="4" });
                var asked = calls.Skip(before).Select(url => Uri.UnescapeDataString(url)).ToArray();
                Ensure(steps.Contains("search") && fresh.GetProperty("sources").EnumerateArray().Any()
                    && asked.Any(url => url.Contains("Imprimante",StringComparison.OrdinalIgnoreCase) && url.Contains("=6") && url.Contains("[field]=12"))
                    // Technician, category, group and entity are the native labels: the request names none of them.
                    && !asked.Any(url => System.Text.RegularExpressions.Regex.IsMatch(url,@"\[field\]=(?:5|7|8|80)(?:&|$)")),
                    "A new conversation must run the requested native search, and only it: " + string.Join(" | ",asked));
                Ensure(steps.Contains("plan") && RelaisLocalModel.ResidentAnswers > answered && RelaisLocalModel.ReusedTokens > reused,
                    "A new conversation must take the constant head of the application from the cache of the resident engine.");
                Console.WriteLine($"PASS Nouvelle conversation : {RelaisLocalModel.ResidentAnswers - answered} générations du moteur résident, {RelaisLocalModel.ReusedTokens - reused} tokens repris du cache");
            }
            // The test bench replays its questions through this same live agent: it must time what the agent
            // really did, judge the answer, skip a change request and keep the ticket text out of its report.
            host.OpenPath = Path.Combine(root,"banc.json");
            await File.WriteAllTextAsync(host.OpenPath, """
                {"format":"glpi-aipilot-banc-questions/1","questions":[
                  {"id":"lecture","categorie":"lecture","question":"Lis le ticket #42",
                   "attendu":{"outil":"read","filtres":{"ticketId":"42"},"ticketsCites":["42"],"sourcesMin":1,"dureeMaxSecondes":120}},
                  {"id":"ecriture","question":"Ferme le ticket #42"}]}
                """);
            Ensure((await Call("relais.bench.load",new {})).GetProperty("count").GetInt32() == 2, "The bench questions were not loaded.");
            var benchRun = await Call("relais.bench.start",new { reasoning="fast",modelId });
            var benchId = benchRun.GetProperty("runId").GetString();
            var benchRows = new List<JsonElement>();
            for (var done = false; !done;)
            {
                var step = await Call("relais.bench.next",new { runId = benchId });
                done = step.GetProperty("done").GetBoolean(); benchRows.Add(step.GetProperty("row").Clone());
            }
            var benchReport = await Call("relais.bench.finish",new { runId = benchId });
            var read = benchRows[0]; var decision = read.GetProperty("decisions")[0];
            var timed = read.GetProperty("etapes").EnumerateArray().ToArray();
            Ensure(read.GetProperty("verdict").GetString() == "reussie" && decision.GetProperty("origine").GetString() == "direct"
                && decision.GetProperty("coup").GetProperty("tool").GetString() == "read" && decision.GetProperty("coup").GetProperty("ticketId").GetString() == "42"
                && timed.Any(s => s.GetProperty("outil").GetString() == "read") && timed.Last().GetProperty("outil").GetString() == "answer"
                && timed.All(s => s.GetProperty("ms").GetInt64() >= 0) && read.GetProperty("reponse").GetProperty("sources").GetInt32() >= 1,
                "The bench did not record the live read: " + read.GetRawText());
            Ensure(benchRows[1].GetProperty("verdict").GetString() == "ignoree" && benchReport.GetProperty("totals").GetProperty("reussies").GetInt32() == 1,
                "The bench replayed a change request or miscounted its verdicts.");
            var benchFolder = benchReport.GetProperty("folder").GetString()!;
            Ensure(!benchReport.GetProperty("report").GetString()!.Contains("Diagnostic visible",StringComparison.Ordinal)
                && (await File.ReadAllTextAsync(Path.Combine(benchFolder,"journal-complet-PRIVE.jsonl"))).Contains("Diagnostic visible",StringComparison.Ordinal),
                "The ticket text must stay in the private journal and out of the report to hand over.");
            Console.WriteLine("PASS Test bench replays the live agent, times its steps, skips change requests and keeps GLPI texts private");
            async Task Refused(string op, object args)
            {
                try { await Call(op,args); }
                catch (InvalidOperationException) { return; }
                throw new InvalidDataException("A restricted operation was accepted: " + op);
            }
            changeScope("Sud");
            await Refused("relais.agent.ask",new {question="Lis le ticket #42",modelId,reasoning="fast",conversationId});
            Console.WriteLine("PASS Expired GLPI scope cannot replay observed ticket context");
            changeScope("Nord");
            var user = await Call("profile.select",new {audience="user"});
            Ensure(user.GetProperty("profile").GetProperty("active").GetString()=="user","User profile selection failed.");
            var beforeSso = await Call("relais.agent.status",new {});
            Ensure(!beforeSso.GetProperty("available").GetBoolean() && beforeSso.GetProperty("canConnect").GetBoolean(),"An existing staff tab was mistaken for a fresh support login.");
            var initialCount = calls.Count;
            await Call("relais.agent.connect",new {});
            Ensure((await Call("relais.agent.status",new {})).GetProperty("available").GetBoolean() &&
                calls.Skip(initialCount).All(x=>!x.Contains("ticket.php")),"Support login used a staff ticket query or failed to prove the native session.");
            var bootstrap = await Call("app.bootstrap",new {});
            Ensure(!bootstrap.TryGetProperty("operations",out _) && !bootstrap.GetProperty("settings").TryGetProperty("sources",out _),"Staff information reached the user bootstrap.");
            await Refused("records.list",new {});
            // A capture is read for everybody: here its content is refused, not the operation.
            try { await Call("assistant.picture.read",new {picture="AAAA"}); throw new IOException("A picture that is none was accepted."); }
            catch (InvalidDataException error) { Ensure(error.Message=="Cette image n’a pas pu être lue.","The words of a picture were refused to the end user: " + error.Message); }
            await Refused("profile.select",new {audience="admin"});
            await Refused("relais.agent.ask",new {audience="tech",question="Lis le ticket 42"});
            var miss = await Call("relais.agent.ask",new {audience="user",question="Mon imprimante ne fonctionne plus",reasoning="fast",modelId});
            // Without a model, a draft. The real model may draw its answer from the sheets of the application or ask what fails, never from a ticket.
            var offered = miss.TryGetProperty("ticketDraft",out var missed) && missed.ValueKind==JsonValueKind.Object && missed.GetProperty("description").GetString()=="Mon imprimante ne fonctionne plus";
            var asksBack = miss.TryGetProperty("talk",out var said) && said.GetString()=="describe";
            var sheets = miss.TryGetProperty("points",out var points) && points.GetArrayLength()>0 && points.EnumerateArray().All(p=>p.TryGetProperty("sheet",out var sheet) && sheet.ValueKind==JsonValueKind.Object);
            Ensure((offered || useModel && (asksBack || sheets)) && miss.GetProperty("sources").GetArrayLength()==0
                && !(miss.TryGetProperty("hasMore",out var more) && more.GetBoolean()),"An unverified or internal answer was offered to the end user: " + miss.GetRawText());
            if (useModel) Console.WriteLine("Profil Utilisateur avec le modèle réel : " + (offered ? "brouillon" : asksBack ? "demande de précision" : "réponse tirée des fiches intégrées") + " · « " + miss.GetProperty("answer").GetString() + " »");
            var n = calls.Count;
            var draft = await Call("relais.agent.ask",new {audience="user",question="Crée un ticket",conversationId=miss.GetProperty("conversationId").GetString(),reasoning="fast",modelId});
            Ensure(draft.GetProperty("ticketDraft").GetProperty("description").GetString()=="Mon imprimante ne fonctionne plus","The draft lost the original problem: " + draft.GetRawText());
            Ensure(calls.Count==n,"The draft caused GLPI traffic: " + string.Join(" | ",calls.Skip(n)));
            if (!asksBack)
            {
                var retry = await Call("relais.agent.ask",new {audience="user",question="Le problème persiste",conversationId=miss.GetProperty("conversationId").GetString()});
                var details = retry.GetProperty("ticketDraft").GetProperty("description").GetString()!;
                Ensure(details.Contains("Mon imprimante ne fonctionne plus") && details.Contains("Le problème persiste") && calls.Count==n,"Follow-up lost the original problem or opened a new ticket.");
            }
            Console.WriteLine("PASS Restricted user session, explicit draft, grounded escalation and no automatic submission");
            // Courtesy gets a reply without GLPI. Without a model, so does a question about the answer.
            var quiet = calls.Count;
            var hi = await Call("relais.agent.ask",new {audience="user",question="bonjour",reasoning="fast",modelId});
            Ensure(hi.GetProperty("talk").GetString() == RelaisMessage.Greeting && hi.GetProperty("sources").GetArrayLength() == 0
                && (useModel ? RelaisMessage.Replies("greeting","user").Contains(hi.GetProperty("answer").GetString()) : Unwritten(hi)),"An end user's « bonjour » must get a conversation reply: " + hi.GetRawText());
            if (!useModel)
            {
                var explained = await Call("relais.agent.ask",new {audience="user",question="Explique-moi la réponse",conversationId=miss.GetProperty("conversationId").GetString()});
                Ensure(explained.GetProperty("talk").GetString() == RelaisMessage.Explain
                    && Unwritten(explained),"An end user's question about the answer: " + explained.GetRawText());
            }
            Ensure(calls.Count == quiet,"A conversation turn of an end user read GLPI.");
            Console.WriteLine("PASS Profil Utilisateur : politesse et question sur la réponse sans GLPI");
        }
        finally
        {
            changeScope("Nord");
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root,true);
        }
    }

    private static Func<string,string,CancellationToken,Task<string>> Real(RelaisLocalModel model) => (kind,text,ct) =>
    {
        if (kind is "plan" or "answer")
        {
            using var request = JsonDocument.Parse(text);
            var head = RelaisLocalModel.StableHead(request.RootElement.GetProperty("instructions").GetString()!);
            return kind == "plan" ? model.GeneratePlanAsync(text,RelaisAgentProtocol.PlanSchema,ct,"fast","",head)
                : model.GenerateSynthesisAsync(text,RelaisAgentProtocol.AnswerSchema,ct,"fast","",head);
        }
        var writing = kind switch
        {
            "understand" => text.StartsWith("Fil :",StringComparison.Ordinal) ? RelaisPrompts.UnderstandThread : RelaisPrompts.Understand,
            "talk" => RelaisPrompts.Talk, "general" => RelaisPrompts.General, "same" => RelaisPrompts.SameProblem,
            _ => RelaisPrompts.Answer(Math.Max(1,System.Text.RegularExpressions.Regex.Matches(text,@"(?m)^\[\d+\] ").Count),true)
        };
        return model.WriteAsync(writing,text,ct,null);
    };

    internal sealed class NoDialogs : IPilotHost
    {
        public string? OpenPath { get; set; }
        public Task<string?> OpenFileAsync(string t,string f) => OpenPath is null ? throw new NotSupportedException() : Task.FromResult<string?>(OpenPath);
        public Task<string?> SaveFileAsync(string t,string f,string n) => throw new NotSupportedException();
        public Task<string?> PickFolderAsync(string t) => throw new NotSupportedException();
        public Task SetClipboardAsync(string t) => throw new NotSupportedException();
        public Task OpenExternalAsync(string u) => throw new NotSupportedException();
        public Task CloseAsync() => Task.CompletedTask;
        public Task<byte[]> CapturePngAsync() => throw new NotSupportedException();
        public Task PrintPdfAsync(string p) => throw new NotSupportedException();
        public Task<bool> NotifyAsync(string t,string m) => Task.FromResult(false);
    }
}
