using GlpiPilot.Core;
using GlpiPilot.Runtime;
using System.Text.Json;
using System.Text.Json.Nodes;

// The agent loop on the synthetic portal with a scripted planner and writer in place of the local model.
internal static class AgentHarnessJourney
{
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
            if (name == "relais.agent.progress") steps.Add(JsonSerializer.SerializeToElement(data,PilotApplication.Json).GetProperty("tool").GetString()!);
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
        static void Ensure(bool condition,string message) { if (!condition) throw new InvalidDataException(message); }
        var prompts = new List<(string Kind,JsonObject Input)>();
        // Search by title, read the first ticket, finish. The first answer paraphrases its quote; the retry copies it.
        app.ScriptRelaisModelFixture((kind,input,_) =>
        {
            var prompt = JsonNode.Parse(input)!.AsObject(); prompts.Add((kind,prompt));
            // The agent declares its instructions as the constant head of each request: only then may the engine keep that head.
            Ensure(input.StartsWith(RelaisLocalModel.StableHead(prompt["instructions"]!.GetValue<string>()),StringComparison.Ordinal),"A request of the agent must start with its declared head: " + kind);
            if (kind == "plan")
            {
                var seen = prompt["observations"]!.AsArray().Select(o => o!["tool"]!.GetValue<string>()).ToArray();
                return Task.FromResult(seen.Length == 0 ? """{"tool":"search","text":"Imprimante"}""" : seen[^1] == "search" ? """{"tool":"read","ticketId":"1"}""" : """{"tool":"finish"}""");
            }
            var detail = prompt["sources"]!.AsArray().FirstOrDefault(s => s!["text"]!.GetValue<string>().Contains("Diagnostic visible",StringComparison.Ordinal));
            var key = (detail ?? prompt["sources"]![0])!["source"]!.GetValue<string>();
            var exact = detail is not null && prompt["instructions"]!.GetValue<string>().Contains(RelaisAgentHarness.AnswerReminder,StringComparison.Ordinal);
            return Task.FromResult(JsonSerializer.Serialize(new { answer = "La fiche indique un diagnostic vérifié.", source = key, quote = exact ? "Diagnostic visible et vérifié" : "Diagnostic vérifié et visible" }));
        });
        async Task<(JsonElement Result,string[] Requests)> Ask(string reasoning)
        {
            steps.Clear(); prompts.Clear(); var before = calls.Count;
            var result = JsonSerializer.SerializeToElement(await app.ExecuteAsync("relais.agent.ask",JsonSerializer.SerializeToElement(new {
                question = "Quel diagnostic figure dans la fiche de l’imprimante ?", reasoning, modelId = RelaisModelCatalog.ExpertId, requestId = reasoning })),PilotApplication.Json);
            return (result,calls.Skip(before).Select(Request).ToArray());
        }

        var (balanced,glpi) = await Ask("balanced");
        // Title search and filter restore, the read's ticket lookup and detail page, then the closing scope check.
        const string search = "ticket.php?reset=reset&is_deleted=0&as_map=0&browse=0&start=0&criteria[0][field]=1&criteria[0][searchtype]=contains&criteria[0][value]=Imprimante";
        const string restore = "ticket.php?reset=reset&criteria[0][field]=12&criteria[0][searchtype]=equals&criteria[0][value]=notold&is_deleted=0";
        const string shown = "ticket.php?reset=reset&is_deleted=0&criteria[0][field]=2&criteria[0][searchtype]=contains&criteria[0][value]=1";
        const string byId = "ticket.php?reset=reset&is_deleted=0&as_map=0&browse=0&start=0&criteria[0][field]=2&criteria[0][searchtype]=contains&criteria[0][value]=1";
        Ensure(glpi.SequenceEqual([search,restore,shown,byId,restore,"ticket.form.php?id=1","ticket.php"]),"Unexpected GLPI requests: " + string.Join(" | ",glpi));
        var cited = balanced.GetProperty("sources").EnumerateArray().First(s => s.GetProperty("text").GetString()!.Contains("Diagnostic visible",StringComparison.Ordinal));
        Ensure(cited.GetProperty("ticketId").GetString() == "1","The read ticket is not the first search hit.");
        Ensure(balanced.GetProperty("answer").GetString() == "La fiche indique un diagnostic vérifié.\n\n« Diagnostic visible et vérifié » [" + cited.GetProperty("key").GetString() + "]",
            "The answer does not quote the read detail: " + balanced.GetProperty("answer").GetString());
        Ensure(balanced.GetProperty("stopReason").GetString() == "finish" && balanced.GetProperty("toolsUsed").GetInt32() == 2 && balanced.GetProperty("toolBudget").GetInt32() == 3,
            "Unexpected stop: " + balanced.GetRawText());
        Ensure(steps.Where(s => s != "decision").SequenceEqual(["plan","search","plan","read","plan","answer"]),"Unexpected steps: " + string.Join(",",steps));
        Ensure(prompts.Select(p => p.Kind).SequenceEqual(["plan","plan","plan","answer","answer"]),"Unexpected model calls: " + string.Join(",",prompts.Select(p => p.Kind)));
        Ensure(prompts[1].Input["observations"]!.ToJsonString() == """[{"tool":"search","results":25,"total":180000}]"""
            && prompts[2].Input["observations"]![1]!["tool"]!.GetValue<string>() == "read" && prompts[2].Input["observations"]![1]!["tickets"]!.GetValue<string>() == "1"
            && prompts[2].Input["observations"]![1]!["sections"]!.GetValue<int>() > 0 && prompts[2].Input["toolsLeft"]!.GetValue<int>() == 1,
            "The planner did not see the structured observations: " + prompts[2].Input["observations"]!.ToJsonString());
        Ensure(prompts.Max(p => p.Input.ToJsonString().Length) < 9000,"A prompt is too long for a 4,096-token context.");
        Console.WriteLine("PASS Balanced agent: live search, read of the best ticket, finish and an answer quoting its detail after one quote retry");

        var (fast,fastGlpi) = await Ask("fast");
        Ensure(fastGlpi.SequenceEqual([search,restore,"ticket.php"]),"Unexpected GLPI requests in fast mode: " + string.Join(" | ",fastGlpi));
        var fastSources = fast.GetProperty("sources").EnumerateArray().ToArray();
        Ensure(fast.GetProperty("stopReason").GetString() == "done" && fast.GetProperty("toolsUsed").GetInt32() == 1 && fast.GetProperty("toolBudget").GetInt32() == 1,
            "Unexpected fast stop: " + fast.GetRawText());
        Ensure(prompts.Select(p => p.Kind).SequenceEqual(["plan","answer"]),"Fast mode asked the model more than once per step.");
        // The refused quote falls back to the plain list of the first four sources, as before.
        Ensure(fast.GetProperty("answer").GetString() == string.Join("\n",fastSources.Take(4).Select(s => s.GetProperty("label").GetString() + " — " + s.GetProperty("text").GetString())),
            "Fast mode no longer falls back to the source list: " + fast.GetProperty("answer").GetString());
        Console.WriteLine("PASS Fast agent: one planned search, no read, no answer retry and the same source-list fallback");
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
        internal void ScriptRelaisModelFixture(Func<string,string,CancellationToken,Task<string>> model) => RelaisTestModel = model;
    }
}
