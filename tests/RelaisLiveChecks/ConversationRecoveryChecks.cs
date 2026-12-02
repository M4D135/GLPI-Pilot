using GlpiPilot.Core;
using GlpiPilot.Runtime;
using System.Text.Json;

// A failed turn must not destroy an existing conversation unless the GLPI session or scope changed.
internal static class ConversationRecoveryChecks
{
    internal static async Task RunAsync(Microsoft.Playwright.IBrowserContext context,string source,AppSettings settings,Action<string> changeScope)
    {
        var root = Path.Combine(Path.GetTempPath(),"GLPI-Pilot-Checks-Recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE","1");
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",root);
        // A second service on the same synthetic portal: disposing this application must not close the shared context.
        var browser = new BrowserService(); browser.AttachForTesting(context,source);
        var stopOnRead = new StrongBox<CancellationTokenSource?>();
        var app = new PilotApplication(new AgentJourney.NoDialogs(),(name,data) =>
        {
            if (name == "relais.agent.progress" && JsonSerializer.SerializeToElement(data,PilotApplication.Json).GetProperty("tool").GetString() == "read") stopOnRead.Value?.Cancel();
        },settings,browser);
        try { await CheckAsync(app,stopOnRead,changeScope); }
        finally
        {
            changeScope("Nord");
            browser.DetachForTesting(); await app.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root,true);
        }
    }

    private static async Task CheckAsync(PilotApplication app,StrongBox<CancellationTokenSource?> stopOnRead,Action<string> changeScope)
    {
        async Task<JsonElement> Call(string name,object input,CancellationToken ct = default) =>
            JsonSerializer.SerializeToElement(await app.ExecuteAsync(name,JsonSerializer.SerializeToElement(input),ct),PilotApplication.Json);
        static void Ensure(bool condition,string message) { if (!condition) throw new InvalidDataException(message); }
        static async Task<Exception> Fails(Func<Task> call)
        {
            try { await call(); } catch (Exception error) { return error; }
            throw new InvalidDataException("The failing turn was accepted.");
        }
        var modelId = RelaisModelCatalog.ExpertId;
        var first = await Call("relais.agent.ask",new { question="Lis le ticket #42",reasoning="fast",modelId });
        var id = first.GetProperty("conversationId").GetString()!;
        var kept = app.RelaisConversationFixture(id);
        Ensure(kept.Keys.Length > 0 && kept.Selected == "42","The first turn did not cite ticket #42.");

        // A ticket outside the scope is a GLPI refusal, not a session change.
        await Fails(() => Call("relais.agent.ask",new { question="Lis le ticket #404",reasoning="fast",modelId,conversationId=id }));
        var after = app.RelaisConversationFixture(id);
        Ensure(after.Found && after.Keys.SequenceEqual(kept.Keys) && after.Selected == "42",
            "A refused read destroyed the conversation or kept the citations of the failed turn.");
        // The operator stops a turn while the ticket is being read.
        using (var stop = new CancellationTokenSource())
        {
            stopOnRead.Value = stop;
            var stopped = await Fails(() => Call("relais.agent.ask",new { question="Lis le ticket #42",reasoning="fast",modelId,conversationId=id },stop.Token));
            stopOnRead.Value = null;
            Ensure(stopped is OperationCanceledException && app.RelaisConversationFixture(id).Keys.SequenceEqual(kept.Keys),
                "A cancelled turn destroyed the conversation or kept partial citations: " + stopped.GetType().Name);
        }
        var resumed = await Call("relais.agent.ask",new { question="Lis le ticket #42",reasoning="fast",modelId,conversationId=id });
        var resumedKeys = resumed.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("key").GetString()!).ToArray();
        Ensure(resumed.GetProperty("conversationId").GetString() == id && resumedKeys.Length > 0 && !resumedKeys.Intersect(kept.Keys).Any()
            && app.RelaisConversationFixture(id).Keys.Length == kept.Keys.Length + resumedKeys.Length,
            "The conversation did not resume after the failed turns.");
        Console.WriteLine("PASS A refused read or a cancelled turn keeps the conversation and drops only that turn's citations");

        // A failed first turn leaves no conversation behind.
        var before = app.RelaisConversationFixture(id).Chats;
        await Fails(() => Call("relais.agent.ask",new { question="Lis le ticket #404",reasoning="fast",modelId }));
        Ensure(app.RelaisConversationFixture(id).Chats == before,"A failed new conversation was kept.");
        // A scope change still ends the conversation, even once the original scope is back.
        changeScope("Sud");
        await Fails(() => Call("relais.agent.ask",new { question="Lis le ticket #42",reasoning="fast",modelId,conversationId=id }));
        changeScope("Nord");
        Ensure(!app.RelaisConversationFixture(id).Found,"A conversation survived a change of GLPI scope.");
        var expired = await Fails(() => Call("relais.agent.ask",new { question="Lis le ticket #42",reasoning="fast",modelId,conversationId=id }));
        Ensure(expired is InvalidOperationException && expired.Message.Contains("expiré",StringComparison.Ordinal),"Unexpected refusal: " + expired.Message);
        Console.WriteLine("PASS A failed first turn or a GLPI scope change still ends the conversation");
    }

    private sealed class StrongBox<T> { public T? Value; }
}

namespace GlpiPilot.Core
{
    public sealed partial class BrowserService
    {
        internal void DetachForTesting() => _context = null;
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal (bool Found,int Chats,string[] Keys,string Selected) RelaisConversationFixture(string id) =>
            _relaisChats.TryGetValue(id,out var chat) ? (true,_relaisChats.Count,chat.Citations.Select(c => c.Key).ToArray(),chat.SelectedTicket) : (false,_relaisChats.Count,[],"");
    }
}
