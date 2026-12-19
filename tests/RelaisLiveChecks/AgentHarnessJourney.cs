using GlpiPilot.Core;
using GlpiPilot.Runtime;
using System.Text.Json;
using System.Text.Json.Nodes;

// The agent loop on the synthetic portal with a scripted planner and writer in place of the local model.
internal static class AgentHarnessJourney
{
    // Every expectation is checked before the journey fails, so that one run reports all of them.
    private static readonly List<string> Failures = new();
    private static int Reported;

    // Since 5.9, « Quels tickets parlent de… » is answered by the search of incidents: a title and a status are still the agent's.
    private const string Listed = "Recherche les tickets clos dont le titre contient Imprimante.";

    internal static async Task RunAsync(Microsoft.Playwright.IBrowserContext context,string source,AppSettings settings,List<string> calls)
    {
        var root = Path.Combine(Path.GetTempPath(),"GLPI-Pilot-Checks-Harness-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE","1");
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",root);
        var browser = new BrowserService(); browser.AttachForTesting(context,source);
        var steps = new List<string>();
        var app = new PilotApplication(new AgentJourney.NoDialogs(),(name,data) =>
        {
            if (name != "relais.agent.progress") return;
            var progress = JsonSerializer.SerializeToElement(data,PilotApplication.Json);
            // The counters of the consultation, published after each read, are no step.
            if (!progress.TryGetProperty("searches",out _)) steps.Add(progress.GetProperty("tool").GetString()!);
        },settings,browser);
        try { await CheckAsync(app,calls,steps); }
        finally
        {
            browser.DetachForTesting(); await app.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root,true);
        }
    }

    private static async Task CheckAsync(PilotApplication app,List<string> calls,List<string> steps)
    {
        Failures.Clear(); Reported = 0;
        static void Ensure(bool condition,string message) { if (!condition) { Failures.Add(message.Length > 120 ? message[..120] : message); Console.WriteLine("FAIL Agent harness · " + message); } }
        // A group passes only when none of its expectations failed.
        static void Pass(string label) { if (Failures.Count == Reported) Console.WriteLine("PASS " + label); Reported = Failures.Count; }
        var prompts = new List<(string Kind,JsonObject Input)>();
        // What a written answer asks of the model, and what the model says: how it reads the message, then what it writes of the pieces.
        var texts = new List<(string Kind,string Text)>(); var understood = ""; var wrote = ""; var finishes = false;
        // Search by title, read the first ticket, finish. The first answer paraphrases its quote; the retry copies it.
        app.ScriptRelaisModelFixture((kind,input,_) =>
        {
            if (kind is not ("plan" or "answer"))
            {
                texts.Add((kind,input));
                return Task.FromResult(kind switch { "understand" => understood, "talk" => "Bonjour, décrivez le problème rencontré.", "general" => "Vérifiez le câble et redémarrez l’appareil.", _ => wrote });
            }
            var prompt = JsonNode.Parse(input)!.AsObject(); prompts.Add((kind,prompt));
            // The agent declares its instructions as the constant head of each request: only then may the engine keep that head.
            Ensure(input.StartsWith(RelaisLocalModel.StableHead(prompt["instructions"]!.GetValue<string>()),StringComparison.Ordinal),"A request of the agent must start with its declared head: " + kind);
            if (kind == "plan")
            {
                var seen = prompt["observations"]!.AsArray().Select(o => o!["tool"]!.GetValue<string>()).ToArray();
                return Task.FromResult(finishes ? """{"tool":"finish"}""" : seen.Length == 0 ? """{"tool":"search","text":"Imprimante"}""" : seen[^1] == "search" ? """{"tool":"read","ticketId":"1"}""" : """{"tool":"finish"}""");
            }
            var detail = prompt["sources"]!.AsArray().FirstOrDefault(s => s!["text"]!.GetValue<string>().Contains("Diagnostic visible",StringComparison.Ordinal));
            var key = (detail ?? prompt["sources"]![0])!["source"]!.GetValue<string>();
            var exact = detail is not null && prompt["instructions"]!.GetValue<string>().Contains(RelaisAgentHarness.AnswerReminder,StringComparison.Ordinal);
            return Task.FromResult(JsonSerializer.Serialize(new { answer = "La fiche indique un diagnostic vérifié.", source = key, quote = exact ? "Diagnostic visible et vérifié" : "Diagnostic vérifié et visible" }));
        });
        async Task<(JsonElement Result,string[] Requests)> Ask(string reasoning)
        {
            // A list of tickets asked of GLPI: the model reads no message, the agent answers.
            steps.Clear(); prompts.Clear(); texts.Clear(); var before = calls.Count;
            var result = JsonSerializer.SerializeToElement(await app.ExecuteAsync("relais.agent.ask",JsonSerializer.SerializeToElement(new {
                question = Listed, reasoning, modelId = RelaisModelCatalog.ExpertId, requestId = reasoning })),PilotApplication.Json);
            Ensure(texts.Count == 0,"A list of tickets must be left to the agent: " + string.Join(",",texts.Select(t => t.Kind)));
            return (result,calls.Skip(before).Select(Request).ToArray());
        }

        var (balanced,glpi) = await Ask("balanced");
        // Title search and filter restore, the read's ticket lookup and detail page, then the closing scope check.
        const string search = "ticket.php?reset=reset&is_deleted=0&as_map=0&browse=0&start=0&criteria[0][field]=1&criteria[0][searchtype]=contains&criteria[0][value]=Imprimante&criteria[1][field]=12&criteria[1][searchtype]=equals&criteria[1][value]=6&criteria[1][link]=AND";
        const string restore = "ticket.php?reset=reset&criteria[0][field]=12&criteria[0][searchtype]=equals&criteria[0][value]=notold&is_deleted=0";
        // The native ID probe and the verified lookup both ask for all statuses, even when the displayed tab is active-only.
        const string byId = "ticket.php?reset=reset&is_deleted=0&as_map=0&browse=0&start=0&criteria[0][field]=2&criteria[0][searchtype]=contains&criteria[0][value]=1&criteria[1][field]=12&criteria[1][searchtype]=equals&criteria[1][value]=all&criteria[1][link]=AND";
        Ensure(glpi.SequenceEqual([search,restore,byId,byId,restore,"ticket.form.php?id=1&forcetab=Ticket$main","ticket.php"]),"Unexpected GLPI requests: " + string.Join(" | ",glpi));
        var cited = balanced.GetProperty("sources").EnumerateArray().First(s => s.GetProperty("text").GetString()!.Contains("Diagnostic visible",StringComparison.Ordinal));
        Ensure(cited.GetProperty("ticketId").GetString() == "1","The read ticket is not the first search hit.");
        // Since 5.8 (RelaisChatPolicy.StrictEvidence), the sentence written by the model is not shown: the whole passage read is quoted.
        Ensure(balanced.GetProperty("answer").GetString() == "Passage de la source lue :\n\n« " + cited.GetProperty("text").GetString() + " » [" + cited.GetProperty("key").GetString() + "]",
            "The answer does not quote the read detail: " + balanced.GetProperty("answer").GetString() + " / " + cited.GetRawText());
        Ensure(balanced.GetProperty("stopReason").GetString() == "finish" && balanced.GetProperty("toolsUsed").GetInt32() == 2 && balanced.GetProperty("toolBudget").GetInt32() == 3,
            "Unexpected stop: " + balanced.GetRawText());
        Ensure(steps.Where(s => s != "decision").SequenceEqual(["plan","search","plan","read","plan","answer"]),"Unexpected steps: " + string.Join(",",steps));
        Ensure(prompts.Select(p => p.Kind).SequenceEqual(["plan","plan","plan","answer","answer"]),"Unexpected model calls: " + string.Join(",",prompts.Select(p => p.Kind)));
        Ensure(prompts[1].Input["observations"]!.ToJsonString() == """[{"tool":"search","results":25,"total":180000}]"""
            && prompts[2].Input["observations"]![1]!["tool"]!.GetValue<string>() == "read" && prompts[2].Input["observations"]![1]!["tickets"]!.GetValue<string>() == "1"
            && prompts[2].Input["observations"]![1]!["sections"]!.GetValue<int>() > 0 && prompts[2].Input["toolsLeft"]!.GetValue<int>() == 1,
            "The planner did not see the structured observations: " + prompts[2].Input["observations"]!.ToJsonString());
        Ensure(prompts.Max(p => p.Input.ToJsonString().Length) < 9000,"A prompt is too long for a 4,096-token context.");
        Pass("Balanced agent: live search, read of the best ticket, finish and an answer quoting its detail after one quote retry");

        var (fast,fastGlpi) = await Ask("fast");
        Ensure(fastGlpi.SequenceEqual([search,restore,"ticket.php"]),"Unexpected GLPI requests in fast mode: " + string.Join(" | ",fastGlpi));
        var fastSources = fast.GetProperty("sources").EnumerateArray().ToArray();
        Ensure(fast.GetProperty("stopReason").GetString() == "done" && fast.GetProperty("toolsUsed").GetInt32() == 1 && fast.GetProperty("toolBudget").GetInt32() == 1,
            "Unexpected fast stop: " + fast.GetRawText());
        Ensure(prompts.Select(p => p.Kind).SequenceEqual(["plan"]),"Fast mode asked the model more than once per step.");
        // A requested list is its whole page, each row with its citation: the model is not asked to pick one of them.
        var page = fast.GetProperty("answer").GetString()!.Split('\n');
        Ensure(fastSources.Length > 2 && page.Length == fastSources.Length
            && fastSources.Zip(page).All(p => p.Second.EndsWith(" [" + p.First.GetProperty("key").GetString() + "]",StringComparison.Ordinal)),
            "Fast mode no longer shows the whole page of a requested list: " + fast.GetRawText());
        Pass("Fast agent: one planned search, no read, no answer generation and the whole page of the list");

        // What the model reads of a message decides what is done with it.
        async Task<JsonElement> Say(string question,string? conversationId,string reading,string answer = "")
        {
            steps.Clear(); prompts.Clear(); texts.Clear(); (understood,wrote) = (reading,answer);
            return JsonSerializer.SerializeToElement(await app.ExecuteAsync("relais.agent.ask",JsonSerializer.SerializeToElement(new {
                question, reasoning = "balanced", modelId = RelaisModelCatalog.ExpertId, requestId = "say", conversationId = conversationId ?? "", sheets = false })),PilotApplication.Json);
        }
        // Courtesy and a message naming nothing read nothing in GLPI: no source, no search step.
        const string courtesy = """{"objet":"rien","genre":"conversation","recherche":""}""";
        async Task<JsonElement> Talk(string question,string? conversationId,string reading,string expectedKind,params string[] expectedTexts)
        {
            var before = calls.Count;
            var result = await Say(question,conversationId,reading);
            Ensure(calls.Count == before,"« " + question + " » read GLPI: " + string.Join(" | ",calls.Skip(before).Select(Request)));
            Ensure(result.GetProperty("talk").GetString() == expectedKind && result.GetProperty("sources").GetArrayLength() == 0
                && !result.TryGetProperty("observedAt",out _) && result.GetProperty("stopReason").GetString() == "conversation","Unexpected conversation reply: " + result.GetRawText());
            Ensure(steps.All(s => s is "stage" or "talk") && prompts.Count == 0 && texts.Select(t => t.Kind).SequenceEqual(expectedTexts),
                "« " + question + " » asked the model for something else: " + string.Join(",",steps) + " / " + string.Join(",",texts.Select(t => t.Kind)));
            Ensure(!result.GetProperty("steps").EnumerateArray().Any(s => s.GetProperty("label").GetString()!.Contains("echerche",StringComparison.Ordinal)),
                "A conversation reply must not show a search step: " + result.GetProperty("steps").GetRawText());
            return result;
        }
        // A missing generation or property fails its expectation instead of ending the journey.
        string Text(int index) => index < texts.Count ? texts[index].Text : "";
        string Kinds() => string.Join(",",texts.Select(t => t.Kind));
        static string Field(JsonElement result,string name) => result.TryGetProperty(name,out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        static bool Cites(JsonElement result,string ticket) => result.TryGetProperty("sources",out var given) && given.ValueKind == JsonValueKind.Array
            && given.EnumerateArray().ToArray() is [var only] && only.GetProperty("ticketId").GetString() == ticket;
        // Since 5.8 (RelaisChatPolicy.StrictEvidence), the model writes neither a conversation reply nor general advice, and a sentence it
        // writes is shown only when it repeats a whole passage of the source it cites: otherwise the verified passages are shown.
        const string verified = "Voici les passages vérifiés des sources trouvées.";
        var hello = await Talk("salut",null,"",RelaisMessage.Greeting);
        Ensure(RelaisMessage.Replies("greeting","live").Contains(hello.GetProperty("answer").GetString()),"A greeting alone is answered at once: " + hello.GetRawText());
        var joke = await Talk("t’es nul",null,courtesy,RelaisMessage.Greeting,"understand");
        Ensure(Field(joke,"answer") == RelaisChatPolicy.Unknown && Text(0) == RelaisPrompts.UnderstandText(null,"t’es nul"),
            "The reply to « t’es nul » is wrong: " + joke.GetRawText() + " / " + Text(0));
        var vague = await Talk("ça marche pas",null,"""{"objet":"rien","genre":"vague","recherche":""}""","describe");
        Ensure(vague.GetProperty("answer").GetString() == "Quel problème avez-vous rencontré et quelle solution avez-vous déjà essayée ?","A message naming nothing must be asked for more: " + vague.GetRawText());
        Pass("« salut » sans modèle, « t’es nul » et « ça marche pas » : réponse de conversation, aucune requête GLPI, aucune source, aucune étape de recherche");

        // A question about the answer of the agent: the ticket it read is the first piece, beside what GLPI holds about it.
        var balancedId = balanced.GetProperty("conversationId").GetString();
        var counted = calls.Count;
        var about = await Say("C’est quoi un diagnostic vérifié ?",balancedId,"""{"objet":"diagnostic","genre":"suite","echec":"non","recherche":"Imprimante, diagnostic vérifié"}""",
            "Utiles : 1\nLe diagnostic est noté visible et vérifié dans la fiche [1].");
        var searched = calls.Skip(counted).Select(Request).ToArray();
        // The model rewords the ticket: its sentence is refused, and the verified passage of the ticket read is shown.
        Ensure(Field(about,"mode") == "written" && Field(about,"answer") == verified && Cites(about,"1"),"The follow-up must show the ticket read: " + about.GetRawText());
        Ensure(Text(0).StartsWith("Fil :\nSujet : " + Listed + "\nQuestion : " + Listed + "\nRéponse : ",StringComparison.Ordinal)
            && Text(0).Contains("Diagnostic visible et vérifié",StringComparison.Ordinal)
            && Text(1).StartsWith("Cas résolus",StringComparison.Ordinal) && Text(1).Contains("[1] Ticket #1",StringComparison.Ordinal) && Text(1).Contains("Diagnostic visible et vérifié",StringComparison.Ordinal)
            && Text(1).EndsWith("Message : C’est quoi un diagnostic vérifié ?\n(Le message précise la situation ou demande un détail.)",StringComparison.Ordinal)
            && texts.Count == 2 && prompts.Count == 0,"The follow-up must read the previous exchange: " + string.Join("\n---\n",texts.Select(t => t.Text)));
        Ensure(searched.Count(r => r.Contains("[field]=1&",StringComparison.Ordinal)) <= 4 && searched.Count(r => r.StartsWith("ticket.form.php",StringComparison.Ordinal)) <= RelaisThresholds.Tickets,
            "Too many GLPI requests: " + string.Join(" | ",searched));
        // Courtesy after the answer leaves the exchange as it was.
        await Talk("merci",balancedId,"",RelaisMessage.Greeting);
        await Talk("tant pis",balancedId,courtesy,RelaisMessage.Greeting,"understand");
        // It did not help: GLPI holds no other ticket about it, and the agent, asked once, finds nothing either. The application says
        // that it has nothing else, without general advice.
        finishes = true;
        var after = await Say("Et si ça ne marche pas ?",balancedId,"""{"objet":"rien","genre":"suite","echec":"oui","recherche":"Imprimante, diagnostic"}""","Utiles : aucun");
        Ensure(Text(0).StartsWith("Fil :\nSujet : Imprimante, diagnostic vérifié\nQuestion : C’est quoi un diagnostic vérifié ?\nRéponse : " + verified + "\n\n",StringComparison.Ordinal),
            "The exchange must keep the question about the answer and leave courtesy out: " + Text(0));
        Ensure(Field(after,"mode") == "advice" && Field(after,"mark") == "" && Field(after,"answer") == RelaisPrompts.UnknownAgain
            && after.GetProperty("sources").GetArrayLength() == 0 && prompts.Select(p => p.Kind).SequenceEqual(["plan"]) && Kinds() == "understand"
            && !texts.Any(t => t.Kind == "general"), "Nothing else after a failure: " + after.GetRawText() + " / " + Kinds() + " / " + Text(1));
        Pass("Suite d’une réponse : le modèle lit l’échange, ce qui a été cité vient d’abord, sa reformulation est refusée ; après un échec, l’application dit qu’elle n’a rien d’autre, sans conseil général");

        // Nothing solves it, in the kept tickets or in GLPI, and the agent finds nothing: the application says that it does not know,
        // without general advice and without source.
        var unknown = await Say("Mon traceur Zorglub ne fonctionne plus",null,"""{"objet":"traceur Zorglub","genre":"recherche","recherche":"Traceur Zorglub en panne (alimentation)"}""","Utiles : aucun");
        Ensure(steps.Contains("search") && prompts.Select(p => p.Kind).SequenceEqual(["plan"]) && Field(unknown,"mode") == "advice" && unknown.GetProperty("sources").GetArrayLength() == 0
            && Field(unknown,"mark") == "" && Field(unknown,"answer") == RelaisPrompts.Unknown && texts.All(t => t.Kind != "general"),
            "No solution and no general advice: " + unknown.GetRawText() + " / " + Kinds());
        finishes = false;
        Pass("Aucune solution dans GLPI : l’agent cherche, puis l’application dit qu’elle ne sait pas, sans conseil général ni source");

        // A question that only looks like a list of GLPI is answered first; without a useful piece, the agent lists.
        var listed = await Say("Donne-moi la liste des imprimantes",null,"""{"objet":"imprimantes","genre":"recherche","recherche":"Liste des imprimantes"}""","Utiles : aucun");
        Ensure(prompts.Any(p => p.Kind == "plan") && listed.GetProperty("sources").GetArrayLength() > 0 && !listed.TryGetProperty("mode",out _) && texts.All(t => t.Kind != "general"),
            "A list must come back to the agent: " + listed.GetRawText());
        Pass("Liste demandée à GLPI : l’agent la donne quand aucun ticket n’y répond");
        if (Failures.Count > 0) throw new InvalidDataException(Failures.Count + " expectations failed: " + string.Join(" ‖ ", Failures));
    }

    // Path and decoded query: enough to compare request sequences.
    private static string Request(string pathAndQuery)
    {
        var decoded = Uri.UnescapeDataString(pathAndQuery);
        return decoded[(decoded.IndexOf("/front/",StringComparison.Ordinal) + 7)..];
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void ScriptRelaisModelFixture(Func<string,string,CancellationToken,Task<string>>? model) => RelaisTestModel = RelaisReadingFakes.Lines(model);
        internal void QuoteRelaisFixture(bool quotes) => RelaisTestQuotes = quotes;
        internal void ScriptRelaisVectorsFixture(Func<IReadOnlyList<string>,CancellationToken,Task<byte[][]?>>? vectors) => RelaisTestVectors = vectors;
        internal TicketLibraryStore RelaisLibraryFixture => TicketLibrary;
        internal RelaisDocumentStore RelaisDocumentLibraryFixture => RelaisDocuments;
    }
}
