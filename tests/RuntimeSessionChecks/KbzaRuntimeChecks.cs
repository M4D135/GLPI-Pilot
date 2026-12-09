using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class KbzaRuntimeChecks
{
    private static string Pack => Environment.GetEnvironmentVariable("GLPI_KBZA_PACK") is { Length: > 0 } path && Directory.Exists(path)
        ? path : throw new InvalidOperationException("GLPI_KBZA_PACK must name the verified private source-only pack. No skipped KBZA check is a passing qualification.");
    private static string? Python => OperatingSystem.IsWindows() ? null : Environment.GetEnvironmentVariable("GLPI_KBZA_PYTHON") ?? "/usr/bin/python3";
    private static void Check(bool yes, string message) { if (!yes) throw new InvalidOperationException(message); }
    private static async Task Refuse(Func<Task> work)
    {
        try { await work(); }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { return; }
        throw new InvalidOperationException("An inaccessible KBZA source/scope was accepted.");
    }
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("KBZA: scopes preserve legacy technical ownership and separate proven users and installations", () =>
        {
            var technical = RelaisKbzaScope.Of("", false, "");
            Check(technical.Installation == "poste-local" && technical.Owner == "", "Local memory requires a stable normalized installation.");
            Check(technical.Id == RelaisKbzaScope.Of("poste-local", false, "new-technical-owner").Id,
                "A new owner must not hide old technical memories.");
            var user = RelaisKbzaScope.Of("https://fixture.test/glpi", true, "proven-one");
            Check(user.Id != RelaisKbzaScope.Of("https://fixture.test/glpi", true, "proven-two").Id
                && user.Id != RelaisKbzaScope.Of("https://other.test/glpi", true, "proven-one").Id
                && user.Id != RelaisKbzaScope.Of("https://fixture.test/glpi", false, "proven-one").Id, "KBZA scope collision.");
            return Refuse(() => Task.FromResult(RelaisKbzaScope.Of("", true, "")));
        }),
        ("KBZA: actual isolated Python pipe captures and reopens exact history without a model", async () =>
        {
            await using var f = new SessionFixture();
            var host = new RelaisKbza(Pack, Path.Combine(f.Root, "kbza"), Python);
            var scope = RelaisKbzaScope.Of("", false, "");
            Task<object?> Callback(string action, JsonElement value, CancellationToken _) => action == "visible"
                ? Task.FromResult<object?>(value.GetProperty("candidates").EnumerateArray().Select(row => row.GetProperty("id").GetString()).ToArray())
                : throw new InvalidOperationException("This fixture uses no model or external source.");
            var receipt = await host.CallAsync(scope, "glpi-capture", new { conversation = "pipe-1", turn = "turn-1",
                question = "Je préfère examiner les journaux de diagnostic avant de redémarrer les services.", answer = "Proposition : comparer les journaux.",
                model = "sans-modele", sources = Array.Empty<object>(), learn = false }, false, Callback, default);
            Check(receipt["receipt"]?["stored"]?.GetValue<int>() == 2, receipt.ToJsonString());
            host = new RelaisKbza(Pack, Path.Combine(f.Root, "kbza"), Python);
            var recalled = await host.CallAsync(scope, "glpi-conversation-search", new { query = "journaux diagnostic" }, false, Callback, default);
            Check(recalled["matches"]?.AsArray().Count > 0 && recalled["backend"]?.GetValue<string>() == "lexical", recalled.ToJsonString());
            var status = await host.CallAsync(scope, "glpi-status", new { }, false, Callback, default);
            Check(status["learning"]?["proposals"]?.GetValue<int>() == 0, "History with learning disabled produced a knowledge proposal.");
        }),
        ("KBZA: runtime keeps a stable history id across ephemeral chats and distinguishes history from learning", async () =>
        {
            await using var f = new SessionFixture();
            var dataRoot = Path.Combine(f.Root, "kbza");
            f.App.SealRelaisMemoryFixture(); f.App.UseKbzaFixture(Pack, dataRoot, Python);
            if (OperatingSystem.IsWindows())
            {
                // Hold the real preparation lock to observe the first-start
                // fallback deterministically. No fake RuntimeReady or Python
                // executable bypasses the production Windows bootstrap.
                Directory.CreateDirectory(dataRoot + "-runtime");
                using (var prepareLock = new FileStream(Path.Combine(dataRoot + "-runtime", "prepare.lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var preparing = await f.Call("relais.kbza.status", new { source = "cache", installation = "poste-local" });
                    Check(watch.Elapsed < TimeSpan.FromSeconds(5) && preparing.GetProperty("state").GetString() == "preparing"
                        && !preparing.GetProperty("available").GetBoolean(), preparing.GetRawText());
                    var pending = await f.Call("library.relais.ask", new { question = "Question synthétique pendant la préparation.", installation = "",
                        useModel = false, memory = false, learn = false, history = true, sheets = false, historyConversationId = "not-yet-retained" });
                    Check(pending.GetProperty("learning").GetProperty("state").GetString() == "preparing"
                        && pending.GetProperty("learning").GetProperty("message").GetString()!.Contains("n’est pas conservé", StringComparison.Ordinal),
                        "Preparing must never claim that this turn was stored: " + pending.GetRawText());
                }
            }
            await f.App.PrepareKbzaFixture();
            var empty = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "glpi-conversations", arguments = new { } });
            Check(empty.GetProperty("sessions").GetArrayLength() == 0, "A preparation fallback must not invent a stored conversation.");
            var first = await f.Call("library.relais.ask", new { question = "La recherche ne retourne aucun ticket, que faut-il contrôler ?", installation = "",
                useModel = false, memory = false, learn = false, history = true, sheets = false, conversationId = "volatile-1", historyConversationId = "stable-history", requestId = Guid.NewGuid().ToString("N") });
            Check(first.GetProperty("learning").GetProperty("state").GetString() == "stored", first.GetRawText());
            Check(first.GetProperty("historyConversationId").GetString() == "stable-history", "Stable history id was lost.");
            await f.Call("library.relais.ask", new { question = "Vérifions ensuite les journaux de diagnostic.", installation = "",
                useModel = false, memory = false, learn = false, history = true, sheets = false, conversationId = "volatile-2", historyConversationId = "stable-history", requestId = Guid.NewGuid().ToString("N") });
            var list = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "glpi-conversations", arguments = new { } });
            Check(list.GetProperty("sessions").GetArrayLength() == 1 && list.GetProperty("sessions")[0].GetProperty("messages").GetInt32() == 4, list.GetRawText());
            await f.Call("library.relais.ask", new { question = "Ce tour ne doit pas être conservé.", installation = "",
                useModel = false, memory = false, learn = true, history = false, sheets = false, historyConversationId = "stable-history" });
            var read = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "glpi-conversation-read", arguments = new { conversation = "stable-history" } });
            Check(read.GetProperty("messages").GetArrayLength() == 4 && !read.GetRawText().Contains("Ce tour ne doit"), read.GetRawText());
            var learning = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "learn-status", arguments = new { } });
            Check(learning.GetProperty("proposals").GetInt32() == 0, learning.GetRawText());
        }),
        ("KBZA: archive tools revalidate exact sources and user profile cannot read technical history", async () =>
        {
            await using var f = new SessionFixture();
            f.App.SealRelaisMemoryFixture(); f.App.UseKbzaFixture(Pack, Path.Combine(f.Root, "kbza"), Python);
            await f.App.PrepareKbzaFixture();
            await f.Call("library.relais.ask", new { question = "Notre copieur de test conserve le papier dans sa file.", installation = "",
                useModel = false, memory = true, learn = true, history = true, sheets = false, historyConversationId = "archive-1" });
            var scope = JsonSerializer.SerializeToElement(new { installation = "poste-local", memory = true });
            var archive = f.App.KbzaArchiveFixture(scope, "cache") ?? throw new InvalidOperationException("Archive was not provided.");
            var hits = await archive.Search("copieur papier", default);
            Check(hits.Count > 0 && hits.All(item => item.Key.StartsWith(RelaisConversationSource.Prefix, StringComparison.Ordinal)), "Conversation references must be distinct from tickets.");
            Check(await archive.Current(hits, default), "Newly read sources were not current.");
            var window = await archive.Read(hits[0].Key, default);
            Check(window.Count > 0 && window.Count <= 8 && window.Any(item => item.Role == "user"), "Read must open the relevant bounded conversation window.");
            var answer = await f.Call("library.relais.ask", new { question = "Retrouve ce qu’on s’était dit sur le copieur et le papier.", installation = "",
                useModel = false, memory = true, learn = false, history = true, sheets = false, historyConversationId = "archive-recalled" });
            Check(answer.GetProperty("points").GetArrayLength() > 0 && answer.GetProperty("learning").GetProperty("state").GetString() == "stored", answer.GetRawText());
            var reopened = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "glpi-conversation-read",
                arguments = new { conversation = "archive-recalled" } });
            var kept = reopened.GetProperty("messages").EnumerateArray().Single(row => row.GetProperty("role").GetString() == "assistant").GetProperty("content").GetString()!;
            Check(kept.Contains("Notre copieur de test conserve le papier dans sa file.", StringComparison.Ordinal)
                && kept.Contains("déclaration de l’utilisateur", StringComparison.Ordinal) && kept.Contains("Conversation «", StringComparison.Ordinal),
                "Reopened deterministic answers must include the visible dated and attributed passages, not just their introduction: " + kept);
            await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "glpi-conversation-delete", confirmed = true,
                arguments = new { conversation = "archive-1", mode = "all" } });
            Check(!await archive.Current(hits, default), "Forgotten sources still validated.");
            var erasedCopy = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "glpi-conversation-read",
                arguments = new { conversation = "archive-recalled" } });
            Check(erasedCopy.GetProperty("messages").EnumerateArray().All(row => row.GetProperty("withheld").GetBoolean()),
                "A later answer must not resurrect the exact copied passage after its source conversation is forgotten.");
            f.App.UseOperatorFixture("user"); f.App.UseRelaisIdentityFixture("proven-user");
            var other = await f.Call("relais.kbza.operation", new { source = "live", action = "glpi-conversations", arguments = new { } });
            Check(other.GetProperty("sessions").GetArrayLength() == 0, "End-user history exposed the technical scope.");
            await Refuse(() => archive.Search("copieur", default));
        })
    ];
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void UseKbzaFixture(string pack, string data, string? python) => RelaisKbzaTest = new(pack, data, python);
        internal Task<RelaisKbzaRuntime> PrepareKbzaFixture() => Kbza.PrepareRuntimeAsync(default);
        internal RelaisConversationArchive? KbzaArchiveFixture(JsonElement args, string where) => KbzaArchive(args, where);
    }
}
