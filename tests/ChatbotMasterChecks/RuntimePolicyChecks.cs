using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RuntimePolicyChecks
{
    internal static async Task RunAsync(string root)
    {
        var oldRoot = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_ROOT");
        var oldMode = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_MODE");
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", "1");
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", root);
        try
        {
            var events = new List<string>();
            await using var app = new PilotApplication(new NoDialogs(), (name, _) => events.Add(name), new AppSettings
            { PortalUrl = "https://glpi-master.invalid/glpi/front/ticket.php" });
            var path = Path.Combine(AppPaths.DataRoot, RelaisChatPolicy.FileName);
            var configuration = PolicyChecks.Configuration;
            async Task<JsonElement> Call(string name, object args) => AsJson(await app.ExecuteAsync(name, AsJson(args)));

            await MasterCheck.Run("runtime administrator saves both profiles with a server revision and one change event", async () =>
            {
                var before = app.Revision;
                var saved = await Call("relais.chat.save", new { configuration });
                configuration = saved.GetProperty("configuration").Deserialize<RelaisChatConfiguration>(PilotApplication.Json)!;
                MasterCheck.Require(configuration.Revision == 2 && app.Revision == before + 1 && events.Count(name => name == "relais.chat.changed") == 1
                    && saved.GetProperty("active").GetProperty("audience").GetString() == "technical", "runtime did not save both profiles atomically or notify the change");
            });
            await MasterCheck.Run("runtime rejects invalid and stale edits before changing configuration or application revision", async () =>
            {
                var bytes = File.ReadAllBytes(path); var revision = app.Revision; var count = events.Count(name => name == "relais.chat.changed");
                await MasterCheck.Reject(() => Call("relais.chat.save", new { configuration = configuration with { MainContext = "bad\0" } }), "invalid runtime context");
                await MasterCheck.Reject(() => Call("relais.chat.save", new { configuration = configuration with { Revision = 1 } }), "stale runtime edit");
                MasterCheck.Require(File.ReadAllBytes(path).SequenceEqual(bytes) && app.Revision == revision && events.Count(name => name == "relais.chat.changed") == count,
                    "failed edit modified the persisted bytes, application revision or policy change notification");
            });
            await MasterCheck.Run("runtime context comes from the saved server profile, ignoring forged chat fields", async () =>
            {
                RelaisChatSnapshot? seen = null; string prompt = "";
                var result = AsJson(await Ask(app, new { question = "bonjour", memory = false, learn = false, useModel = false,
                    audience = "user", context = "FORGED_CONTEXT", rules = "FORGED_RULES", configuration = new { mainContext = "FORGED_MAIN" } }, (_, _) =>
                {
                    seen = RelaisChatPolicy.Current; prompt = RelaisChatPolicy.Instructions("Base serveur");
                    return Task.FromResult<object?>(new { answer = "Bonjour." });
                }));
                MasterCheck.Require(seen is { Audience: "technical", Revision: 2 } && prompt.Contains(configuration.Technical.Context, StringComparison.Ordinal)
                    && prompt.Contains(configuration.MainContext, StringComparison.Ordinal) && !prompt.Contains("FORGED_", StringComparison.Ordinal)
                    && result.GetProperty("chat").GetProperty("revision").GetInt32() == 2 && RelaisChatPolicy.Current is null,
                    "client supplied a preprompt, audience or revision, or the turn policy leaked");
            });
            await MasterCheck.Run("in-flight runtime turn retains one policy revision while the next turn reads the new file", async () =>
            {
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                RelaisChatSnapshot? before = null, after = null;
                var turn = Ask(app, new { question = "test", memory = false, learn = false, useModel = false }, async (_, _) =>
                {
                    before = RelaisChatPolicy.Current; entered.SetResult(); await proceed.Task;
                    after = RelaisChatPolicy.Current; return new { answer = "Réponse de la même révision." };
                });
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                try { configuration = RelaisChatPolicy.Save(path, configuration with { MainContext = "CONTEXTE_COMMUN_NOUVEAU" }, configuration.Revision); }
                finally { proceed.TrySetResult(); }
                var reply = AsJson(await turn);
                RelaisChatSnapshot? next = null;
                await Ask(app, new { question = "suivant", memory = false, learn = false, useModel = false }, (_, _) =>
                { next = RelaisChatPolicy.Current; return Task.FromResult<object?>(new { answer = "Suite." }); });
                MasterCheck.Require(before == after && before!.Revision == 2 && reply.GetProperty("chat").GetProperty("revision").GetInt32() == 2
                    && next!.Revision == 3 && next.MainContext == "CONTEXTE_COMMUN_NOUVEAU", "one answer mixed two policy revisions or next turn reused a stale policy");
            });
            await MasterCheck.Run("changing to user chat exposes only its selected context and no technical profile", async () =>
            {
                await Call("profile.select", new { audience = "user" });
                var state = await Call("relais.chat.status", new { audience = "technical" });
                var text = state.GetRawText();
                MasterCheck.Require(state.GetProperty("active").GetProperty("audience").GetString() == "user"
                    && state.GetProperty("active").GetProperty("context").GetString() == configuration.User.Context
                    && state.GetProperty("configuration").ValueKind == JsonValueKind.Null && !state.GetProperty("canConfigure").GetBoolean()
                    && !text.Contains(configuration.Technical.Context, StringComparison.Ordinal) && !text.Contains(configuration.Technical.Rules, StringComparison.Ordinal), "user status leaked private technical preprompt");
                // The same native event boundary must wake user history after
                // preparation ends, while technical component events stay private.
                var before = events.Count;
                var publish = typeof(PilotApplication).GetMethod("Publish", BindingFlags.Instance | BindingFlags.NonPublic)!;
                publish.Invoke(app, ["relais.kbza.ready", new { ready = true, message = "" }]);
                publish.Invoke(app, ["relais.kbza.ready", new { ready = false, message = "La préparation privée de KBZA a échoué." }]);
                publish.Invoke(app, ["relais.documents.progress", new { message = "TECHNICAL_EVENT_SENTINEL" }]);
                MasterCheck.Require(events.Skip(before).SequenceEqual(["relais.kbza.ready", "relais.kbza.ready"]),
                    "user history missed a terminal KBZA readiness signal or received a technical component event");
            });
            await MasterCheck.Run("direct user bridge calls cannot alter either profile or read the technical title index", async () =>
            {
                var bytes = File.ReadAllBytes(path);
                await MasterCheck.Reject(() => Call("relais.chat.save", new { configuration }), "user policy save");
                await MasterCheck.Reject(() => Call("library.index.get", new { }), "user technical index metadata");
                await MasterCheck.Reject(() => Call("library.index.search", new { text = "confidentiel" }), "user technical index search");
                MasterCheck.Require(File.ReadAllBytes(path).SequenceEqual(bytes), "user write changed the policy file");
            });
            await MasterCheck.Run("a user turn without a proven GLPI account is refused before answering", async () =>
            {
                int calls = 0;
                await MasterCheck.Reject(() => Ask(app, new { question = "bonjour", memory = false, learn = false, useModel = false }, (_, _) =>
                { calls++; return Task.FromResult<object?>(new { answer = "Interdit sans identité." }); }), "unidentified user turn");
                MasterCheck.Require(calls == 0 && RelaisChatPolicy.Current is null, "anonymous user reached the answer delegate or leaked a policy scope");
            });
            // Existing test-only identity hook represents a GLPI account proven by the support-session fixture.
            typeof(PilotApplication).GetProperty("RelaisTestIdentity", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(app, "master-approved-user-fixture");
            await MasterCheck.Run("user answer preprompt is selected server-side even when a client forges technical scope", async () =>
            {
                RelaisChatSnapshot? seen = null; string prompt = "";
                var reply = AsJson(await Ask(app, new { question = "bonjour", memory = false, learn = false, useModel = false,
                    audience = "technical", chat = "technical", reasoning = "deep", modelId = "FORGED_MODEL", context = configuration.Technical.Context }, (_, _) =>
                {
                    seen = RelaisChatPolicy.Current; prompt = RelaisChatPolicy.Instructions("Base utilisateur");
                    return Task.FromResult<object?>(new { answer = "Bonjour." });
                }));
                MasterCheck.Require(seen is { Audience: "user", Revision: 3 } && prompt.Contains(configuration.User.Context, StringComparison.Ordinal)
                    && !prompt.Contains(configuration.Technical.Context, StringComparison.Ordinal) && !prompt.Contains(configuration.Technical.Rules, StringComparison.Ordinal)
                    && reply.GetProperty("chat").GetProperty("audience").GetString() == "user" && !reply.GetRawText().Contains("FORGED_MODEL", StringComparison.Ordinal),
                    "user turn accepted technical context or client-selected model");
            });
            await MasterCheck.Run("locking a session denies context reads and a turn before its answer delegate executes", async () =>
            {
                app.SessionLocked = true; int asks = 0;
                try
                {
                    await MasterCheck.Reject(() => Call("relais.chat.status", new { }), "locked context");
                    await MasterCheck.Reject(() => Ask(app, new { question = "bonjour", memory = false, learn = false, useModel = false }, (_, _) =>
                    { asks++; return Task.FromResult<object?>(new { answer = "Interdit." }); }), "locked turn");
                    MasterCheck.Require(asks == 0 && RelaisChatPolicy.Current is null, "locked turn reached an answer or leaked policy");
                }
                finally { app.SessionLocked = false; }
            });
            await MasterCheck.Run("returning to technical profile restores its private context from server storage", async () =>
            {
                await Call("profile.select", new { audience = "tech" });
                var status = await Call("relais.chat.status", new { });
                MasterCheck.Require(status.GetProperty("canConfigure").GetBoolean() && status.GetProperty("configuration").ValueKind == JsonValueKind.Object
                    && status.GetProperty("active").GetProperty("context").GetString() == configuration.Technical.Context,
                    "profile transition lost or merged the two contexts");
            });
            // OpenCode alone writes an answer. Without a model the chat has no ready-made text to give: it says why, and invents nothing.
            await MasterCheck.Run("cache chat without models, tickets or documents says why it does not answer and invents no source", async () =>
            {
                var greeting = await Call("library.relais.ask", new { question = "bonjour", installation = "", memory = false, learn = false, useModel = false, sheets = false, documents = false });
                var unknown = await Call("library.relais.ask", new { question = "Quel port utilise le serveur ORBITEPRIVE ?", installation = "", memory = false, learn = false, useModel = false, sheets = false, documents = false });
                foreach (var reply in new[] { greeting, unknown })
                    MasterCheck.Require(reply.GetProperty("message").GetString() == ""
                        && reply.TryGetProperty("draftIssue", out var issue) && issue.GetString() is { Length: > 0 }
                        && !reply.GetRawText().Contains("8443", StringComparison.Ordinal)
                        && reply.GetProperty("sources").GetArrayLength() == 0 && reply.GetProperty("chat").GetProperty("audience").GetString() == "technical",
                        "no-model chat wrote a ready-made answer, hid why it has none or invented a source: "
                            + reply.GetRawText()[..Math.Min(600, reply.GetRawText().Length)]);
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", oldRoot);
            Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", oldMode);
        }
    }

    private static JsonElement AsJson(object? value) => JsonSerializer.SerializeToElement(value, PilotApplication.Json);
    private static Task<object?> Ask(PilotApplication app, object args, Func<JsonElement, CancellationToken, Task<object?>> work) =>
        (Task<object?>)typeof(PilotApplication).GetMethod("AskWithChatPolicyAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(app,
            [AsJson(args), false, work, CancellationToken.None])!;

    private sealed class NoDialogs : IPilotHost
    {
        public Task<string?> OpenFileAsync(string title, string filter) => Task.FromResult<string?>(null);
        public Task<string?> SaveFileAsync(string title, string filter, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
        public Task SetClipboardAsync(string text) => Task.CompletedTask;
        public Task OpenExternalAsync(string url) => Task.CompletedTask;
        public Task CloseAsync() => Task.CompletedTask;
        public Task<byte[]> CapturePngAsync() => Task.FromResult(Array.Empty<byte>());
        public Task PrintPdfAsync(string path) => Task.CompletedTask;
        public Task<bool> NotifyAsync(string title, string message) => Task.FromResult(false);
    }
}
