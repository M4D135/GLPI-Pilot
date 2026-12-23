using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class KbzaRuntimeChecks
{
    private static string Pack => Environment.GetEnvironmentVariable("GLPI_KBZA_PACK") is { Length: > 0 } path && Directory.Exists(path)
        ? path : throw new InvalidOperationException("GLPI_KBZA_PACK must name the verified private component. No skipped KBZA check is a passing qualification.");
    private static string? Python => OperatingSystem.IsWindows() ? null : Environment.GetEnvironmentVariable("GLPI_KBZA_PYTHON") ?? "/usr/bin/python3";
    private static void Check(bool yes, string message) { if (!yes) throw new InvalidOperationException(message); }
    private static async Task Refuse(Func<Task> work)
    {
        try { await work(); }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { return; }
        throw new InvalidOperationException("An inaccessible KBZA source/scope was accepted.");
    }
    /// <summary>What needs no component: these always run.</summary>
    internal static IReadOnlyList<(string, Func<Task>)> CreateWithoutComponent() => [
        ("KBZA: the component of an earlier version leaves an updated pack, and nothing else does", async () =>
        {
            const string receipt = """{"schema":"glpi-kbza-component/1"}""";
            await using var f = new SessionFixture();
            var shelf = Path.Combine(f.Root, "wad", "components");
            string Folder(string name, string? declared = receipt)
            {
                var folder = Path.Combine(shelf, name);
                Directory.CreateDirectory(Path.Combine(folder, "upstream"));
                File.WriteAllText(Path.Combine(folder, "upstream", "noyau.py"), "# essai");
                if (declared is not null) File.WriteAllText(Path.Combine(folder, "component.json"), declared);
                return folder;
            }
            var current = Folder(RelaisKbza.Folder);
            string[] earlier = [Folder("kbza"), Folder("kbza-2.36.2")];
            string[] others = [current, Folder("kbza-99.0.0"), Folder("kbza-notes"), Folder("kbza-1.0.0", null), Folder("kbza-1.0.1", "{}"), Folder("kbza-1.0.2", "illisible"), Folder("opencode-2.4.2")];
            foreach (var folder in earlier) File.SetAttributes(Path.Combine(folder, "upstream", "noyau.py"), FileAttributes.ReadOnly);
            RelaisKbzaWindows.RemoveFormerComponents(Path.Combine(shelf, "kbza-2.36.2"));
            Check(earlier.All(Directory.Exists), "Another version than the running one decided what to remove.");
            RelaisKbzaWindows.RemoveFormerComponents(current);
            Check(!earlier.Any(Directory.Exists), "The former component still weighs on the pack.");
            Check(others.All(folder => File.Exists(Path.Combine(folder, "upstream", "noyau.py"))), "Something other than an earlier KBZA component was removed.");
        }),
        ("KBZA: an exchange whose storing breaks is told, and the next one is stored", async () =>
        {
            await using var f = new SessionFixture(loadResult: false);
            f.App.KeepKbzaFixture("broken", () => throw new KeyNotFoundException("invented"));
            f.App.KeepKbzaFixture("next", () => Task.FromResult<object>(new { state = "stored" }));
            await f.App.KeptKbzaFixture();
            var told = f.Events.Where(item => item.Name == "relais.kbza.stored").Select(item => JsonSerializer.SerializeToElement(item.Data, PilotApplication.Json))
                .Select(item => item.GetProperty("turn").GetString() + "=" + item.GetProperty("learning").GetProperty("state").GetString());
            Check(told.SequenceEqual(["broken=unavailable", "next=stored"]), "A page keeps « Conservation de l’échange en cours » for ever: " + string.Join(", ", told));
        }),
        ("KBZA: protocol frames preserve Unicode across buffers and enforce a byte limit including LF", async () =>
        {
            var first = new string('a', 8191) + "é";
            using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(first + "\r\nseconde\n"));
            var reader = new RelaisKbza.FrameReader(input);
            Check(await reader.ReadAsync(default) == first, "A split UTF-8 character was lost.");
            Check(await reader.ReadAsync(default) == "seconde", "A buffered line was lost.");
            var value = new string('é', RelaisKbza.MaximumWireBytes / 2);
            using var over = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(value + "\n"));
            await Refuse(() => new RelaisKbza.FrameReader(over).ReadAsync(default));
        }),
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
        })
    ];
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("KBZA: the real pipe advertises optional ranking and preserves fusion after a refused score", RankingHostAsync),
        ("KBZA: actual isolated Python pipe captures and reopens exact history without a model", async () =>
        {
            await using var f = new SessionFixture();
            using var host = new RelaisKbza(Pack, Path.Combine(f.Root, "kbza"), Python);
            var scope = RelaisKbzaScope.Of("", false, "");
            Task<object?> Callback(string action, JsonElement value, CancellationToken _) => action == "visible"
                ? Task.FromResult<object?>(value.GetProperty("candidates").EnumerateArray().Select(row => row.GetProperty("id").GetString()).ToArray())
                : throw new InvalidOperationException("This fixture uses no model or external source.");
            var receipt = await host.CallAsync(scope, "glpi-capture", new { conversation = "pipe-1", turn = "turn-1",
                question = "Je préfère examiner les journaux de diagnostic avant de redémarrer les services.", answer = "Proposition : comparer les journaux.",
                model = "sans-modele", sources = Array.Empty<object>(), learn = false }, false, Callback, default);
            Check(receipt["receipt"]?["stored"]?.GetValue<int>() == 2, receipt.ToJsonString());
            await host.StopAsync(); // The journal is read again by another process.
            var recalled = await host.CallAsync(scope, "glpi-conversation-search", new { query = "journaux diagnostic" }, false, Callback, default);
            Check(recalled["matches"]?.AsArray().Count > 0 && recalled["backend"]?.GetValue<string>() == "lexical", recalled.ToJsonString());
            var status = await host.CallAsync(scope, "glpi-status", new { }, false, Callback, default);
            Check(status["learning"]?["proposals"]?.GetValue<int>() == 0, "History with learning disabled produced a knowledge proposal.");
        }),
        ("KBZA: one process serves every call, dies with a cancelled one and is replaced without losing or repeating a write", ResidentProcessAsync),
        ("KBZA: runtime keeps a stable history id across ephemeral chats and distinguishes history from learning", async () =>
        {
            await using var f = new SessionFixture();
            f.App.SealRelaisMemoryFixture(); f.App.UseKbzaFixture(Pack, Path.Combine(f.Root, "kbza"), Python);
            f.App.Way = AnswerWay.Engine; // Without a model, this way keeps the answer of the search; the other one refuses the turn.
            var empty = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "glpi-conversations", arguments = new { } });
            Check(empty.GetProperty("sessions").GetArrayLength() == 0, "A new journal must not invent a stored conversation.");
            var first = await f.Call("library.relais.ask", new { question = "La recherche ne retourne aucun ticket, que faut-il contrôler ?", installation = "",
                useModel = false, memory = false, learn = false, history = true, sheets = false, conversationId = "volatile-1", historyConversationId = "stable-history", requestId = Guid.NewGuid().ToString("N") });
            Check(first.GetProperty("learning").GetProperty("state").GetString() == "saving", "The answer must be shown before its exchange is kept: " + first.GetRawText());
            Check((await KeptAsync(f, first)).GetProperty("state").GetString() == "stored", "The exchange was not confirmed after its display.");
            Check(first.GetProperty("historyConversationId").GetString() == "stable-history", "Stable history id was lost.");
            await f.Call("library.relais.ask", new { question = "Vérifions ensuite les journaux de diagnostic.", installation = "",
                useModel = false, memory = false, learn = false, history = true, sheets = false, conversationId = "volatile-2", historyConversationId = "stable-history", requestId = Guid.NewGuid().ToString("N") });
            var list = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "glpi-conversations", arguments = new { } });
            Check(list.GetProperty("sessions").GetArrayLength() == 1 && list.GetProperty("sessions")[0].GetProperty("messages").GetInt32() == 4, list.GetRawText());
            await f.Call("library.relais.ask", new { question = "Ce tour ne doit pas être conservé.", installation = "",
                useModel = false, memory = false, learn = true, history = false, sheets = false, historyConversationId = "stable-history" });
            var read = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "glpi-conversation-read", arguments = new { conversation = "stable-history" } });
            Check(read.GetProperty("messages").GetArrayLength() == 4 && !read.GetRawText().Contains("Ce tour ne doit"), read.GetRawText());
            // The page may go on with an older exchange than the last one: « merci », or a text to copy, came between.
            Task<RelaisThread?> After(object? thread) => f.App.KbzaHistoryThreadFixture(JsonSerializer.SerializeToElement(new { installation = "poste-local", history = true, historyConversationId = "stable-history", thread }), false);
            var (latest, earlier) = (await After(null), await After(new { question = "La recherche ne retourne aucun ticket, que faut-il contrôler ?" }));
            Check(latest?.Question.StartsWith("Vérifions ensuite", StringComparison.Ordinal) == true && earlier?.Question.StartsWith("La recherche ne retourne", StringComparison.Ordinal) == true
                && earlier.ConversationSources.Count == 4, "The history must give back the exchange that the page goes on with: " + latest?.Question + " / " + earlier?.Question);
            var learning = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "learn-status", arguments = new { } });
            Check(learning.GetProperty("proposals").GetInt32() == 0, learning.GetRawText());
            await MemoryCardsAsync(f);
        }),
        ("KBZA: the assistant keeps its exchanges from the first one, before any ticket of the open GLPI is kept here", async () =>
        {
            await using var f = new SessionFixture();
            f.App.SealRelaisMemoryFixture(); f.App.UseKbzaFixture(Pack, Path.Combine(f.Root, "kbza"), Python);
            var installation = ObjectIdentity.Installation(SessionFixture.SourceA);
            var answer = await f.Call("assistant.ask", new { question = "Bonjour", useModel = false, memory = false, learn = false, sheets = false, conversationId = "premier", requestId = Guid.NewGuid().ToString("N") });
            var kept = await KeptAsync(f, answer);
            Check(kept.GetProperty("state").GetString() == "stored" && kept.GetProperty("events").GetInt32() == 2, answer.GetRawText() + " ‖ " + kept.GetRawText());
            var read = await f.Call("relais.kbza.operation", new { source = "cache", installation, action = "glpi-conversation-read", arguments = new { conversation = "premier" } });
            Check(read.GetProperty("messages").GetArrayLength() == 2, read.GetRawText());
            var status = await f.Call("relais.kbza.status", new { source = "cache", installation });
            Check(status.GetProperty("installation").GetString() == installation && status.GetProperty("spaces").EnumerateArray().Any(space => space.GetString() == installation), status.GetRawText());
        }),
        ("KBZA: archive tools revalidate exact sources and user profile cannot read technical history", async () =>
        {
            await ForegroundHistoryPriorityAsync();
            await using var f = new SessionFixture();
            f.App.SealRelaisMemoryFixture(); f.App.UseKbzaFixture(Pack, Path.Combine(f.Root, "kbza"), Python);
            f.App.Way = AnswerWay.Engine; // Without a model, this way keeps the answer of the search; the other one refuses the turn.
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
            Check(answer.GetProperty("points").GetArrayLength() > 0 && (await KeptAsync(f, answer)).GetProperty("state").GetString() == "stored", answer.GetRawText());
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

    private static async Task RankingHostAsync()
    {
        await using var f = new SessionFixture(loadResult: false);
        f.App.SealRelaisMemoryFixture();
        var host = new RelaisKbza(Pack, Path.Combine(f.Root, "kbza-ranking"), Python);
        f.App.UseKbzaFixture(host);
        var scope = RelaisKbzaScope.Of("", false, "");
        foreach (var (conversation, question) in new[]
        {
            ("rank-paper", "Le papier reste coincé dans le bac de l’imprimante du service comptable."),
            ("rank-driver", "L’imprimante réseau ne répond plus depuis la mise à jour du pilote."),
            ("rank-white", "Le copieur de l’accueil imprime des pages blanches.")
        })
            // Captured as the app does once BGE is installed: the capture sets the vector engine that engine-run fills.
            // A capture without it leaves the engine lexical, and engine-run then projects nothing.
            await host.CallAsync(scope, "glpi-capture", new { conversation, turn = "one", question, answer = "Observation conservée.",
                model = "sans-modele", sources = Array.Empty<object>(), learn = false }, true,
                (_, _, _) => throw new InvalidOperationException("Seeding history must not request a model."), default);
        f.App.ScriptRelaisVectorsFixture((texts, _) => Task.FromResult<byte[][]?>(texts.Select(text =>
        {
            var vector = new byte[1024];
            vector[text.Contains("papier", StringComparison.OrdinalIgnoreCase) || text.Contains("imprimante", StringComparison.OrdinalIgnoreCase)
                || text.Contains("copieur", StringComparison.OrdinalIgnoreCase) ? 0 : 1] = 127;
            return vector;
        }).ToArray()));
        var projected = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "engine-run", confirmed = true,
            arguments = new { operation_id = "ranking-projection" } });
        Check(projected.GetProperty("backend").GetString() == "local_native" && projected.GetProperty("processed").GetInt32() > 0
            && projected.GetProperty("remaining").GetInt32() == 0, "The seeded history was not projected into vectors: " + projected.GetRawText());
        var rankingCalls = 0;
        f.App.ScriptRelaisRankingFixture((query, texts, _, background) =>
        {
            Check(query == "imprimante bloquée" && texts.Count >= 2 && !background && f.App.KbzaDocumentPausesFixture > 0,
                "Foreground ranking lost its exact pairs or the pause of ordinary background work.");
            rankingCalls++;
            return Task.FromResult<float[]?>(texts.Select(text => text.Contains("pilote", StringComparison.Ordinal) ? 5f : -5f).ToArray());
        });
        Task<JsonElement> Status(bool rerank) => f.Call("relais.kbza.status", new { source = "cache", installation = "poste-local", rerank });
        Task<JsonElement> Recall(bool rerank) => f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local",
            action = "glpi-recall", rerank, arguments = new { query = "imprimante bloquée" } });
        Check(!(await Status(false)).GetProperty("capabilities").GetProperty("rerank").GetBoolean()
            && (await Status(true)).GetProperty("capabilities").GetProperty("rerank").GetBoolean(),
            "The real bridge did not receive the exact --rerank setting of each call.");
        var fusion = await Recall(false);
        var order = fusion.GetProperty("sources").EnumerateArray().Select(row => row.GetProperty("id").GetString()).ToArray();
        Check(order.Length > 0 && rankingCalls == 0 && fusion.GetProperty("rerank").GetString() == "disabled",
            $"An unannounced reranker was called ({rankingCalls}) or the baseline search was empty: " + fusion.GetRawText());
        var ranked = await Recall(true);
        Check(rankingCalls > 0 && ranked.GetProperty("rerank").GetString() == "applied"
            && ranked.GetProperty("sources")[0].GetProperty("text").GetString()!.Contains("pilote", StringComparison.Ordinal),
            "The host scores did not reach the actual KBZA search: " + ranked.GetRawText());
        foreach (var timedOut in new[] { false, true })
        {
            f.App.ScriptRelaisRankingFixture((_, _, _, _) => timedOut
                ? throw new TimeoutException("Synthetic ranking deadline.") : Task.FromResult<float[]?>([]));
            var fallback = await Recall(true);
            Check(fallback.GetProperty("rerank").GetString() == "failed"
                && fallback.GetProperty("sources").EnumerateArray().Select(row => row.GetProperty("id").GetString()).SequenceEqual(order),
                "A refused count or ranking timeout did not preserve the exact fusion order: " + fallback.GetRawText());
        }
        Check(f.App.KbzaDocumentPausesFixture == 0, "A ranking callback left background work paused.");
    }

    private static async Task ForegroundHistoryPriorityAsync()
    {
        await using var f = new SessionFixture(loadResult: false);
        f.App.SealRelaisMemoryFixture();
        var host = new RelaisKbza(Pack, Path.Combine(f.Root, "kbza-priority"), Python);
        f.App.UseKbzaFixture(host);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int batches = 0, foregroundVectors = 0;
        var index = f.App.UseKbzaBackgroundFixture(async (texts, ct) =>
        {
            if (Interlocked.Increment(ref batches) == 1)
            {
                entered.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
                finally { if (ct.IsCancellationRequested) stopped.TrySetResult(); }
            }
            resumed.TrySetResult();
            return texts.Select(_ => new byte[] { 1, 2, 3 }).ToArray();
        });
        await host.CallAsync(RelaisKbzaScope.Of("", false, ""), "glpi-capture", new
        {
            conversation = "foreground-priority", turn = "one", question = "Bonjour, priorité à la recherche dans l’historique.",
            answer = "Échange synthétique conservé.", model = "sans-modele", sources = Array.Empty<object>(), learn = false
        }, false, (name, value, _) => name == "visible"
            ? Task.FromResult<object?>(value.GetProperty("candidates").EnumerateArray().Select(row => row.GetProperty("id").GetString()).ToArray())
            : throw new InvalidOperationException("The seed must not request a model."), default);
        // The lexical seed has no vector projection. Build that projection
        // explicitly so the subsequent real search must request a query vector.
        await host.CallAsync(RelaisKbzaScope.Of("", false, ""), "glpi-rebuild", new { id = "priority-vectors" }, true,
            (name, value, _) => name == "embed" ? Task.FromResult<object?>(new
            {
                profile = RelaisKbza.VectorProfile,
                vectors = value.GetProperty("texts").EnumerateArray().Select(_ =>
                { var vector = new byte[1024]; vector[0] = 127; return Convert.ToBase64String(vector); }).ToArray()
            }) : name == "visible" ? Task.FromResult<object?>(value.GetProperty("candidates").EnumerateArray().Select(row => row.GetProperty("id").GetString()).ToArray())
            : throw new InvalidOperationException("The synthetic projection requested an unexpected capability."), default);

        index.Wake();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.App.ScriptRelaisVectorsFixture(async (texts, ct) =>
        {
            Check(index.Paused && f.App.KbzaDocumentPausesFixture > 0,
                "Foreground history must pause the index and documents before asking for BGE.");
            await stopped.Task.WaitAsync(ct);
            while (index.Working) await Task.Delay(10, ct);
            Check(Volatile.Read(ref batches) == 1, "Background embeddings resumed inside a foreground journal call.");
            Interlocked.Increment(ref foregroundVectors);
            return texts.Select(_ => { var vector = new byte[1024]; vector[0] = 127; return vector; }).ToArray();
        });
        var found = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local",
            action = "glpi-conversation-search", arguments = new { query = "priorité historique", limit = 12 } });
        Check(found.GetProperty("matches").EnumerateArray().Any(row => row.GetProperty("conversation").GetString() == "foreground-priority")
            && Volatile.Read(ref foregroundVectors) > 0 && stopped.Task.IsCompletedSuccessfully,
            "The real journal search must interrupt the active background batch and verify its own vector callback: "
            + $"vectors={foregroundVectors}, stopped={stopped.Task.IsCompletedSuccessfully}, batches={batches}; " + found.GetRawText());
        await resumed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using (var observation = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            while (index.Working) await Task.Delay(10, observation.Token);
        Check(!index.Paused && f.App.KbzaDocumentPausesFixture == 0 && Volatile.Read(ref batches) == 2,
            "The interrupted background batch must resume once after the history call releases its pause.");

        using (f.App.QuietKbzaFixture())
        {
            await Refuse(() => f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local",
                action = "glpi-conversation-search", arguments = new { query = "" } }));
            Check(index.Paused && f.App.KbzaDocumentPausesFixture == 1,
                "A refused history call must release only its own foreground pause.");
        }
        Check(!index.Paused && f.App.KbzaDocumentPausesFixture == 0, "A failed history call leaked a pause.");

        var cancelling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.App.ScriptRelaisVectorsFixture(async (_, ct) =>
        {
            Check(index.Paused && f.App.KbzaDocumentPausesFixture > 0, "The cancelled history callback lost its foreground pause.");
            cancelling.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return null;
        });
        using var cancel = new CancellationTokenSource();
        var search = f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local",
            action = "glpi-conversation-search", arguments = new { query = "annulation de la recherche", limit = 12 } }, cancel.Token);
        var observed = await Task.WhenAny(cancelling.Task, search).WaitAsync(TimeSpan.FromSeconds(25));
        if (ReferenceEquals(observed, search))
        {
            await search;
            throw new InvalidOperationException("The cancellable history search never requested its vector.");
        }
        cancel.Cancel();
        try { await search; throw new InvalidOperationException("The foreground history search ignored cancellation."); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Check(!index.Paused && f.App.KbzaDocumentPausesFixture == 0, "Cancelling history left background work paused.");
    }

    private static async Task<JsonElement> KeptAsync(SessionFixture f, JsonElement answer)
    {
        var learning = answer.GetProperty("learning");
        if (learning.GetProperty("state").GetString() != "saving") return learning;
        await f.App.KeptKbzaFixture();
        var turn = learning.GetProperty("turn").GetString();
        return f.Events.Where(item => item.Name == "relais.kbza.stored").Select(item => JsonSerializer.SerializeToElement(item.Data, PilotApplication.Json))
            .Single(item => item.GetProperty("turn").GetString() == turn).GetProperty("learning");
    }

    private static async Task ResidentProcessAsync()
    {
        await using var f = new SessionFixture(loadResult: false);
        using var host = new RelaisKbza(Pack, Path.Combine(f.Root, "kbza-resident"), Python);
        var scope = RelaisKbzaScope.Of("", false, "");
        static object Visible(JsonElement value) => value.GetProperty("candidates").EnumerateArray().Select(row => row.GetProperty("id").GetString()).ToArray();
        Task<object?> Plain(string name, JsonElement value, CancellationToken _) => name == "visible" ? Task.FromResult<object?>(Visible(value))
            : throw new InvalidOperationException("This fixture uses no model.");
        Task<JsonObject> Capture(string turn) => host.CallAsync(scope, "glpi-capture", new { conversation = "resident", turn,
            question = "Le télécopieur de l’étage essai refuse le papier recyclé, passage " + turn + ".", answer = "Observation conservée.",
            model = "sans-modele", sources = Array.Empty<object>(), learn = false }, true, Plain, default);
        async Task<int> Messages() => (await host.CallAsync(scope, "glpi-conversation-read", new { conversation = "resident" }, false, Plain, default))["messages"]!.AsArray().Count;

        await Capture("one");
        var process = host.ProcessId ?? throw new InvalidOperationException("No process stayed after the first call.");
        Check(await Messages() == 2 && host.ProcessId == process, "Each call started another process.");

        // Killed from outside between two calls, then during one: the reading is asked again and the capture is not doubled.
        System.Diagnostics.Process.GetProcessById(process).Kill();
        await Capture("two"); await Capture("two");
        Check(await Messages() == 4 && host.ProcessId is { } second && second != process, "A dead process lost or repeated an exchange.");
        var killed = 0;
        var found = await host.CallAsync(scope, "glpi-conversation-search", new { query = "télécopieur papier recyclé" }, false, async (name, value, step) =>
        {
            if (name == "visible" && killed++ == 0)
            {
                using var victim = System.Diagnostics.Process.GetProcessById(host.ProcessId!.Value);
                victim.Kill(); await victim.WaitForExitAsync(step);
            }
            return Visible(value);
        }, default);
        Check(killed > 1 && found["matches"]!.AsArray().Count > 0, "A process that died while reading did not answer after its replacement.");

        // A question never waits for the vectors of the background: they give way and their process stays.
        await Capture("three"); // The searches above ran without vectors: a capture selects them again.
        var projecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var projection = host.CallAsync(scope, "engine-run", new { operation_id = "resident-background" }, true, async (name, _, step) =>
        {
            Check(name == "embed", "The projection asked for something else than vectors.");
            projecting.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, step);
            return null;
        }, default, TimeSpan.FromMinutes(2), background: true);
        Check(await Task.WhenAny(projecting.Task, projection).WaitAsync(TimeSpan.FromSeconds(20)) == projecting.Task, "The projection requested no vector.");
        process = host.ProcessId!.Value;
        Check(await Messages().WaitAsync(TimeSpan.FromSeconds(20)) == 6 && host.ProcessId == process, "A question waited for the background or lost its process.");
        try { await projection; throw new InvalidOperationException("An interrupted projection was reported as done."); }
        catch (OperationCanceledException) { }

        // Stopping an operation stops its process; the next one starts another and still finds everything.
        using var stop = new CancellationTokenSource();
        var asked = host.CallAsync(scope, "glpi-conversation-search", new { query = "télécopieur" }, false, async (_, _, step) =>
        { stop.Cancel(); await Task.Delay(Timeout.InfiniteTimeSpan, step); return null; }, stop.Token);
        try { await asked; throw new InvalidOperationException("The search ignored its cancellation."); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Check(host.ProcessId is null && await Messages() == 6, "A cancelled call left its process or damaged the journal.");
        await host.StopAsync();
        Check(host.ProcessId is null, "Sleep must free the process.");
        Check(await Messages() == 6, "The process did not come back after sleep.");
    }

    private static async Task MemoryCardsAsync(SessionFixture f)
    {
        Task<JsonElement> Ask(string question, string conversation, bool history = true) => f.Call("library.relais.ask", new
        {
            question, installation = "", useModel = false, memory = true, learn = true, history, sheets = false,
            conversationId = "memory-card-session", historyConversationId = conversation, requestId = Guid.NewGuid().ToString("N")
        });
        Task<JsonElement> Read(string conversation) => f.Call("relais.kbza.operation", new
        {
            source = "cache", installation = "poste-local", action = "glpi-conversation-read", arguments = new { conversation }
        });
        static string[] Contents(JsonElement page) => page.GetProperty("messages").EnumerateArray().Select(row => row.GetProperty("content").GetString()!).ToArray();
        static void Stored(JsonElement answer) => Check(answer.GetProperty("learning").GetProperty("state").GetString() == "stored"
            && answer.GetProperty("learning").GetProperty("proposals").GetInt32() == 0
            && answer.GetProperty("message").GetString()!.Contains(answer.GetProperty("learning").GetProperty("message").GetString()!, StringComparison.Ordinal),
            "Memory cards must show the exact persistence result even when their UI bypasses the ordinary footer: " + answer.GetRawText());

        const string request = "Retiens que les imprimantes Nacre se vérifient chaque mardi";
        var proposed = await Ask(request, "unconfirmed-memory");
        Stored(proposed);
        var token = proposed.GetProperty("memoryCard").GetProperty("token").GetString()!;
        Check(proposed.GetProperty("memoryCard").GetProperty("action").GetString() == "keep", proposed.GetRawText());
        var reopened = await Read("unconfirmed-memory");
        var messages = Contents(reopened);
        Check(messages.Length == 2 && messages[0] == request && messages[1].Contains("À confirmer", StringComparison.Ordinal)
            && messages[1].Contains("non confirmée", StringComparison.Ordinal)
            && !reopened.GetRawText().Contains(token, StringComparison.Ordinal) && !reopened.GetRawText().Contains("memoryCard", StringComparison.Ordinal),
            "The exact request must reopen as an unconfirmed observation without an action or confirmation token: " + reopened.GetRawText());
        Task<RelaisThread?> Thread(bool memory) => f.App.KbzaHistoryThreadFixture(JsonSerializer.SerializeToElement(new
        {
            installation = "poste-local", history = true, memory, historyConversationId = "unconfirmed-memory"
        }), false);
        Check(await Thread(memory: false) is null, "A question asked without memory must not reopen the previous exchange.");
        var restored = await Thread(memory: true);
        Check(restored is not null && restored.Question == request && restored.Answer.Contains("non confirmée", StringComparison.Ordinal)
            && restored.Cited.Count == 0 && restored.Said.Count == 0 && restored.ConversationSources.Count == 2,
            "Server-side reopening must restore only attributed conversation text.");
        var explicitMemory = await f.Call("relais.memory.list");
        Check(explicitMemory.GetProperty("items").GetArrayLength() == 0 && explicitMemory.GetProperty("pending").GetArrayLength() == 1,
            "History retention must not confirm an explicit instruction.");
        await f.Call("relais.memory.dismiss", new { token });
        await Read("unconfirmed-memory");
        Check((await f.Call("relais.memory.list")).GetProperty("pending").GetArrayLength() == 0,
            "Reopening an observed proposal must never recreate its dismissed action.");

        const string retained = "Les scanners Rigel se rangent dans le local Cobalt";
        await f.App.KeepRelaisMemoryFixture(new() { Kind = RelaisMemoryItem.Instruction, Text = retained, Installation = "poste-local" });
        var listed = await Ask("Qu’as-tu retenu ?", "memory-notices");
        Stored(listed);
        Check(listed.GetProperty("memoryCard").GetProperty("items").GetArrayLength() == 1, "The live card must still display the current explicit memory.");
        var forgotten = await Ask("Oublie que " + retained, "memory-notices");
        Stored(forgotten);
        Check(forgotten.GetProperty("memoryCard").GetProperty("action").GetString() == "forget", forgotten.GetRawText());
        var id = forgotten.GetProperty("memoryCard").GetProperty("items")[0].GetProperty("id").GetString()!;
        var preview = await f.Call("relais.memory.forget.preview", new { ids = new[] { id } });
        await f.Call("relais.memory.forget", new { token = preview.GetProperty("token").GetString(), confirmed = true });
        var absent = await Ask("Oublie que les scanners Vesper restent dans le dépôt Juvia", "memory-notices");
        Stored(absent);
        Check(absent.GetProperty("memoryCard").GetProperty("action").GetString() == "none", absent.GetRawText());
        Stored(await Ask("Oublie tout ce que tu as retenu", "memory-notices"));
        var notices = await Read("memory-notices");
        Check(notices.GetProperty("messages").GetArrayLength() == 8
            && !notices.GetRawText().Contains("Rigel", StringComparison.Ordinal) && !notices.GetRawText().Contains("Vesper", StringComparison.Ordinal)
            && Contents(notices).Any(text => text.Contains("n’a exécuté aucun effacement", StringComparison.Ordinal)),
            "Consultation, found/missing forget and clear notices must not recreate the values being forgotten: " + notices.GetRawText());

        var filtered = await f.Call("library.relais.ask", new
        {
            question = "Le mot de passe de la borne est Zephyr-2041!", installation = "", useModel = false,
            history = true, memory = false, learn = false, sheets = false, plain = true, historyConversationId = "filtered-turn"
        });
        var filter = filtered.GetProperty("learning");
        Check(filter.GetProperty("state").GetString() == "filtered" && filter.GetProperty("message").GetString()!.Contains("secret détecté", StringComparison.Ordinal)
            && Contents(await Read("filtered-turn")).Length == 0, "A detected secret in a regular chat turn must leave no journal entry.");

        var refusedSecret = await Ask("Retiens que le mot de passe de la borne est Zephyr-2041!", "secret-refusal");
        Stored(refusedSecret);
        Check(refusedSecret.GetProperty("memoryCard").GetProperty("action").GetString() == "refused", refusedSecret.GetRawText());
        var secretNotice = await Read("secret-refusal");
        Check(!secretNotice.GetRawText().Contains("Zephyr", StringComparison.Ordinal)
            && Contents(secretNotice).Any(text => text.Contains("aucun secret", StringComparison.Ordinal)),
            "The refusal reason, not the secret, must survive reopening: " + secretNotice.GetRawText());

        var prior = await f.App.KbzaHistoryThreadFixture(JsonSerializer.SerializeToElement(new
        {
            installation = "poste-local", history = true, historyConversationId = "stable-history"
        }), false) ?? throw new InvalidOperationException("The previous protected answer is missing.");
        var refusedCopy = await Ask("Retiens que " + prior.Answer, "stable-history");
        Stored(refusedCopy);
        Check(refusedCopy.GetProperty("memoryCard").GetProperty("action").GetString() == "refused"
            && refusedCopy.GetProperty("message").GetString()!.Contains("reprend un texte", StringComparison.Ordinal), refusedCopy.GetRawText());
        var copyNotice = Contents(await Read("stable-history")).TakeLast(2).ToArray();
        Check(copyNotice.Length == 2 && copyNotice.All(text => !text.Contains(prior.Answer, StringComparison.Ordinal))
            && copyNotice[1].Contains("reprend un texte", StringComparison.Ordinal), "A refused copied answer must not be duplicated as a user assertion.");

        var off = await Ask("Retiens que les bornes Syène se vérifient le jeudi", "disabled-memory-card", history: false);
        Check(off.GetProperty("learning").GetProperty("state").GetString() == "off"
            && off.GetProperty("message").GetString()!.Contains("Historique désactivé", StringComparison.Ordinal), off.GetRawText());
        var sessions = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "glpi-conversations", arguments = new { } });
        Check(!sessions.GetRawText().Contains("disabled-memory-card", StringComparison.Ordinal), "History disabled must still apply to memory commands.");
        var learning = await f.Call("relais.kbza.operation", new { source = "cache", installation = "poste-local", action = "learn-status", arguments = new { } });
        Check(learning.GetProperty("proposals").GetInt32() == 0, "Memory command observations must not produce automatic knowledge: " + learning.GetRawText());
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void UseKbzaFixture(string pack, string data, string? python) => RelaisKbzaTest = new(pack, data, python);
        internal void UseKbzaFixture(RelaisKbza component) => RelaisKbzaTest = component;
        internal Task KeptKbzaFixture() { lock (_kbzaGate) return _kbzaCapture; }
        internal void KeepKbzaFixture(string turn, Func<Task<object>> keep) => KeepAfterDisplay(turn, keep);
        internal IDisposable QuietKbzaFixture() => QuietRelais();
        internal int KbzaDocumentPausesFixture { get { lock (_relaisDocumentsGate) return _relaisDocumentPauses; } }
        internal RelaisVectorIndex UseKbzaBackgroundFixture(Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>> vectors)
        {
            lock (_relaisBackground)
            {
                if (_relaisIndex is not null) throw new InvalidOperationException("The bootstrap fixture must install its vector probe before background work exists.");
                return _relaisIndex = new(() => TicketLibrary, vectors) { Sheets = () => RelaisSheets.All.Take(1).ToArray() };
            }
        }
        internal RelaisConversationArchive? KbzaArchiveFixture(JsonElement args, string where) => KbzaArchive(args, where);
        internal Task<RelaisThread?> KbzaHistoryThreadFixture(JsonElement args, bool live) => KbzaHistoryThreadAsync(args, live, default);
    }
}
