using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class KbzaRankingChecks
{
    private static void Check(bool yes, string message) { if (!yes) throw new InvalidOperationException(message); }
    private static JsonElement Payload(string query = "Comment débloquer le copieur ?", object? texts = null, string profile = RelaisKbza.RankingProfile) =>
        JsonSerializer.SerializeToElement(new { profile, query, texts = texts ?? new[] { "Vider la file du copieur.", "Les congés se posent dans le portail RH." } });
    private static async Task Refuse(Func<Task<object?>> call)
    {
        try { await call(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("The unconfirmed ranking callback was accepted.");
    }

    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais memory: ranking requires its flag and an available resident provider", async () =>
        {
            await using var f = new SessionFixture(loadResult: false);
            Check(!f.App.KbzaRankingEnabledFixture(false) && !f.App.KbzaRankingEnabledFixture(true),
                "An empty profile must not advertise ranking weights.");
            var calls = 0;
            f.App.ScriptRelaisRankingFixture((_, _, _, _) => { calls++; return Task.FromResult<float[]?>([4, -2]); });
            Check(!f.App.KbzaRankingEnabledFixture(false) && f.App.KbzaRankingEnabledFixture(true),
                "The explicit setting must remain necessary with a scripted provider.");
            await Refuse(() => f.App.KbzaRankingCallbackFixture(Payload(), enabled: false));
            Check(calls == 0, "A bridge callback without --rerank reached the provider.");
            using (RelaisLocalModel.UseShortProcess(true))
                Check(!f.App.KbzaRankingEnabledFixture(true), "The short-process trial must not announce resident ranking.");
            using (await RelaisLocalModel.WritingPackAsync(default))
                Check(!f.App.KbzaRankingEnabledFixture(true), "Ranking must not read weights while the pack is being replaced.");
            Action otherEngine = () => { };
            await RelaisLocalModel.HandOverAsync(otherEngine, default);
            try
            {
                var (scores, components) = await f.App.RelaisRankTurnFixture(true, ["VPN", "Courrier"]);
                Check(f.App.KbzaRankingEnabledFixture(true) && RelaisLocalModel.HandedOver && scores is [4, -2]
                    && components["rerank"] is { State: "used", Calls: 1, Texts: 2 },
                    "A warm OpenCode model must not disable or be displaced by ranking.");
            }
            finally { RelaisLocalModel.TakenBack(otherEngine); }
            Check(f.App.KbzaRankingEnabledFixture(true), "The temporary engine guards did not release ranking.");
        }),
        ("Relais memory: ranking transmits the exact profile, ordered scores and background priority", async () =>
        {
            await using var f = new SessionFixture(loadResult: false);
            var calls = 0;
            f.App.ScriptRelaisRankingFixture((question, passages, ct, background) =>
            {
                ct.ThrowIfCancellationRequested();
                Check(question == "Comment débloquer le copieur ?" && passages.SequenceEqual(new[] { "Vider la file du copieur.", "Les congés se posent dans le portail RH." }),
                    "Ranking changed or reordered its input pairs.");
                Check(background == (calls > 0), "The ranking callback lost its foreground/background priority.");
                calls++;
                return Task.FromResult<float[]?>([4.25f, -2.5f]);
            });
            foreach (var background in new[] { false, true })
            {
                var result = JsonSerializer.SerializeToElement(await f.App.KbzaRankingCallbackFixture(Payload(), background: background));
                Check(result.GetProperty("profile").GetString() == RelaisKbza.RankingProfile
                    && result.GetProperty("scores").EnumerateArray().Select(value => value.GetSingle()).SequenceEqual(new[] { 4.25f, -2.5f }),
                    "The callback changed the score vector or its profile.");
            }
            Check(calls == 2, "The callback did not invoke the score provider once per batch.");
        }),
        ("Relais memory: ranking rejects malformed or oversized pairs before inference", async () =>
        {
            await using var f = new SessionFixture(loadResult: false);
            var calls = 0;
            f.App.ScriptRelaisRankingFixture((_, passages, _, _) => { calls++; return Task.FromResult<float[]?>(new float[passages.Count]); });
            var invalid = new[]
            {
                Payload(profile: "another-model/1"), Payload(query: ""), Payload(query: new string('q', 4097)),
                Payload(texts: Array.Empty<string>()), Payload(texts: Enumerable.Repeat("passage", 65).ToArray()),
                Payload(texts: new[] { new string('p', 1201) }), Payload(texts: new object?[] { null }),
                Payload(texts: new object[] { 5 }), Payload(texts: "not-an-array"), JsonSerializer.SerializeToElement(new { }),
                JsonSerializer.SerializeToElement(new { profile = RelaisKbza.RankingProfile, query = 3, texts = new[] { "texte" } }),
                JsonSerializer.SerializeToElement(new { profile = false, query = "question", texts = new[] { "texte" } }),
                JsonSerializer.SerializeToElement(Array.Empty<string>())
            };
            foreach (var payload in invalid) await Refuse(() => f.App.KbzaRankingCallbackFixture(payload));
            Check(calls == 0, "An invalid profile or pair reached the provider.");
            await f.App.KbzaRankingCallbackFixture(Payload(new string('q', 4096), Enumerable.Repeat(new string('p', 1200), 64).ToArray()));
            Check(calls == 1, "The documented maximum batch was rejected.");
        }),
        ("Relais memory: ranking refuses missing, miscounted and non-finite score vectors", async () =>
        {
            await using var f = new SessionFixture(loadResult: false);
            float[]?[] invalid = [null, [], [1], [1, 2, 3], [float.NaN, 1], [1, float.PositiveInfinity], [float.NegativeInfinity, 1]];
            foreach (var scores in invalid)
            {
                f.App.ScriptRelaisRankingFixture((_, _, _, _) => Task.FromResult(scores));
                await Refuse(() => f.App.KbzaRankingCallbackFixture(Payload()));
            }
        }),
        ("Relais memory: ranking rechecks identity and preserves caller cancellation", async () =>
        {
            await using var f = new SessionFixture(loadResult: false);
            var identityChanged = false;
            var identityChecks = 0;
            f.App.ScriptRelaisRankingFixture((_, _, _, _) =>
            {
                identityChanged = true;
                return Task.FromResult<float[]?>([1, 0]);
            });
            void Current()
            {
                identityChecks++;
                if (identityChanged) throw new InvalidDataException("Synthetic identity changed during inference.");
            }
            await Refuse(() => f.App.KbzaRankingCallbackFixture(Payload(), current: Current));
            Check(identityChecks == 2, "Identity was not rechecked after the asynchronous score provider.");
            using var cancel = new CancellationTokenSource();
            f.App.ScriptRelaisRankingFixture((_, _, _, _) => { cancel.Cancel(); return Task.FromResult<float[]?>([1, 0]); });
            try
            {
                await f.App.KbzaRankingCallbackFixture(Payload(), ct: cancel.Token);
                throw new InvalidOperationException("The callback returned scores after caller cancellation.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }),
        ("Relais answer: the reranker of a question reports what it did and keeps the search order otherwise", async () =>
        {
            await using var f = new SessionFixture(loadResult: false);
            string[] two = ["Vider la file du copieur.", "Les congés se posent dans le portail RH."];
            var (quiet, untouched) = await f.App.RelaisRankTurnFixture(false, two);
            Check(quiet is null && !untouched.ContainsKey("rerank"), "A question without the explicit choice reached the reranker or reported it.");
            var (_, idle) = await f.App.RelaisRankTurnFixture(true, []);
            Check(idle.GetValueOrDefault("rerank") is { State: "skipped", Calls: 0 },
                "A list without candidates must not announce a ranking failure.");
            var (missing, unavailable) = await f.App.RelaisRankTurnFixture(true, two);
            Check(missing is null && unavailable.GetValueOrDefault("rerank") is { State: "fallback", Calls: 0 },
                "A reranker asked for but not installed must say that the search order is kept.");
            var calls = 0;
            f.App.ScriptRelaisRankingFixture((question, passages, ct, background) =>
            {
                calls++;
                Check(!background && question == "Comment débloquer le copieur ?" && passages.SequenceEqual(two), "The answer ranking changed its pairs or its priority.");
                return Task.FromResult<float[]?>([0.25f, 0.75f]);
            });
            var (scores, used) = await f.App.RelaisRankTurnFixture(true, two);
            Check(calls == 1 && scores is [0.25f, 0.75f] && used.GetValueOrDefault("rerank") is { State: "used", Calls: 1, Texts: 2 },
                "The ranking of a question must be applied and counted.");
            foreach (var broken in new Func<string, IReadOnlyList<string>, CancellationToken, bool, Task<float[]?>>[]
            {
                (_, _, _, _) => Task.FromResult<float[]?>(null),
                (_, _, _, _) => Task.FromResult<float[]?>([1f]),
                (_, _, _, _) => Task.FromResult<float[]?>([1f, float.PositiveInfinity]),
                (_, _, _, _) => throw new InvalidDataException("Synthetic engine failure.")
            })
            {
                f.App.ScriptRelaisRankingFixture(broken);
                var (none, kept) = await f.App.RelaisRankTurnFixture(true, two);
                Check(none is null && kept.GetValueOrDefault("rerank") is { State: "fallback", Calls: 1, Texts: 0 },
                    "An unusable ranking must keep the search order and say so.");
            }
            using var cancel = new CancellationTokenSource();
            f.App.ScriptRelaisRankingFixture((_, _, _, _) => { cancel.Cancel(); return Task.FromResult<float[]?>([1, 0]); });
            try
            {
                await f.App.RelaisRankTurnFixture(true, two, cancel.Token);
                throw new InvalidOperationException("The answer ranking returned scores after caller cancellation.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        })
    ];
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void ScriptRelaisRankingFixture(Func<string, IReadOnlyList<string>, CancellationToken, bool, Task<float[]?>> ranking) => RelaisTestRanking = ranking;
        internal bool KbzaRankingEnabledFixture(bool requested) => KbzaRerankEnabled(requested);
        // One question that asks the reranker of the answer once, with the components that question reports.
        internal Task<(float[]? Value, IReadOnlyDictionary<string, RelaisComponent> Components)> RelaisRankTurnFixture(bool requested,
            IReadOnlyList<string> passages, CancellationToken ct = default) =>
            RunRelaisComponentsAsync<float[]?>("", async () => RelaisRankerOf(requested) is { } rank
                && passages.Count > 0 ? await rank("Comment débloquer le copieur ?", passages, ct).ConfigureAwait(false) : null,
                rerank: requested);
        internal Task<object?> KbzaRankingCallbackFixture(JsonElement payload, bool enabled = true, bool background = false, CancellationToken ct = default, Action? current = null) =>
            RelaisKbza.InvokeCallbackAsync("rerank", payload, enabled,
                (_, arguments, step) => KbzaRankAsync(arguments, enabled, background, current ?? (() => { }), step), ct);
    }
}
