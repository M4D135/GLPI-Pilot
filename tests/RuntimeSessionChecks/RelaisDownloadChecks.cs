using System.Net;
using System.Net.Http;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RelaisDownloadChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais catalogue: current models and the bundled legacy 2B remain eligible for OpenCode", () =>
        {
            var bundled = RelaisModelCatalog.Language(RelaisModelCatalog.FastId);
            Require(!RelaisModelCatalog.IsCurrent(bundled.Id) && bundled.Quotes && PilotApplication.RelaisHarnessFits(bundled),
                "Removing the extractive 2B from current choices must not disable OpenCode for the shipped pack.");
            Require(RelaisModelCatalog.ChatIds.All(id => PilotApplication.RelaisHarnessFits(RelaisModelCatalog.Language(id)))
                && PilotApplication.RelaisHarnessFits(RelaisModelCatalog.Language(RelaisModelCatalog.BalancedId)),
                "The current models and the compatible legacy 9B must remain eligible for the harness.");
            Require(!PilotApplication.RelaisHarnessFits(RelaisModelCatalog.Language(RelaisModelCatalog.BonsaiId))
                && !PilotApplication.RelaisHarnessFits(RelaisModelCatalog.Language(RelaisModelCatalog.ExpertId)),
                "Catalogue migration must not admit the formerly excluded slow legacy models to the harness.");
            return Task.CompletedTask;
        }),
        ("Relais downloads: preparation is visible before a byte arrives and cancellation releases the installer", async () =>
        {
            await using var f = new SessionFixture();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.App.UseRelaisInstallerFixture(async (_, _, ct, _) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            });
            await f.Call("relais.agent.install", new { modelId = RelaisModelCatalog.DistilledId });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var status = await f.Call("relais.agent.status");
            Require(!status.GetProperty("vectors").GetProperty("paused").GetBoolean() && RelaisLocalModel.PackWrites == 0, "Network preparation must leave BGE available.");
            var current = status.GetProperty("install");
            Require(current.GetProperty("state").GetString() == "downloading" && current.GetProperty("received").GetInt64() == 0
                && current.GetProperty("message").GetString()!.Contains("Vérification", StringComparison.Ordinal),
                "Checking an existing model must leave a visible explanation before the first byte.");
            await f.Call("relais.agent.install.cancel");
            await LastAsync(f, "cancelled");
            Require(RelaisLocalModel.PackWrites == 0, "Cancelling preparation must release the engine.");
            Require(!(await f.Call("relais.agent.status")).GetProperty("vectors").GetProperty("paused").GetBoolean(),
                "Cancelling preparation must also release the index.");
        }),
        ("Relais downloads: HTTP, proxy, DNS and TLS failures stay readable and never expose response details", async () =>
        {
            const string privateDetail = "https://private.invalid/path?access_token=secret-response token-secret";
            foreach (var (error, expected) in new (HttpRequestException, string)[]
            {
                (new(privateDetail, null, HttpStatusCode.ProxyAuthenticationRequired), "HTTP 407"),
                (new(privateDetail, null, HttpStatusCode.Unauthorized), "HTTP 401"),
                (new(privateDetail, null, HttpStatusCode.Forbidden), "HTTP 403"),
                (new(privateDetail, null, HttpStatusCode.NotFound), "HTTP 404"),
                (new(privateDetail, null, HttpStatusCode.TooManyRequests), "HTTP 429"),
                (new(privateDetail, null, HttpStatusCode.ServiceUnavailable), "HTTP 503"),
                (new(HttpRequestError.NameResolutionError, privateDetail), "DNS"),
                (new(HttpRequestError.SecureConnectionError, privateDetail), "certificats"),
                (new(HttpRequestError.ProxyTunnelError, privateDetail), "proxy"),
                (new(HttpRequestError.ConnectionError, privateDetail, new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostNotFound)), "DNS"),
                (new(HttpRequestError.ConnectionError, privateDetail), "proxy"),
                (new(privateDetail), "injoignable")
            })
            {
                await using var f = new SessionFixture();
                f.App.UseRelaisInstallerFixture((_, _, _, _) => throw error);
                await f.Call("relais.agent.install", new { modelId = RelaisModelCatalog.DistilledId });
                var failed = await LastAsync(f, "failed");
                var message = failed.GetProperty("message").GetString()!;
                Require(message.Contains(expected, StringComparison.Ordinal) && message.Contains("reprenable", StringComparison.Ordinal)
                    && !message.Contains("private.invalid", StringComparison.Ordinal) && !message.Contains("secret", StringComparison.Ordinal),
                    "The failure must identify " + expected + " without forwarding the exception text.");
                var snapshot = (await f.Call("relais.agent.status")).GetProperty("install");
                Require(snapshot.GetProperty("message").GetString() == message, "Reopening settings must retain the failure cause.");
                var log = await File.ReadAllTextAsync(AppPaths.LogFile);
                Require(log.Contains(expected, StringComparison.Ordinal) && !log.Contains("private.invalid", StringComparison.Ordinal)
                    && !log.Contains("token-secret", StringComparison.Ordinal), "The diagnostic log must retain only the safe cause.");
            }
        }),
        ("Relais downloads: ranking installation shares cancellation and blocks removal until the download stops", async () =>
        {
            await using var f = new SessionFixture();
            var entered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.App.UseRelaisInstallerFixture(async (_, id, ct, _) =>
            {
                entered.TrySetResult(id);
                await Task.Delay(Timeout.Infinite, ct);
            });
            await f.Call("relais.agent.install", new { modelId = RelaisModelCatalog.RankingId, withMeaning = true });
            Require(await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)) == RelaisModelCatalog.RankingId,
                "The ranker must use the existing installer under its own catalogue ID.");
            try { await f.Call("relais.agent.remove", new { modelId = RelaisModelCatalog.RankingId, confirmed = true }); throw new Exception("Removal during installation accepted."); }
            catch (InvalidOperationException) { }
            await f.Call("relais.agent.install.cancel");
            var cancelled = await LastAsync(f, "cancelled");
            Require(cancelled.GetProperty("modelId").GetString() == RelaisModelCatalog.RankingId && RelaisLocalModel.PackWrites == 0,
                "Ranker cancellation must report its component and release the resident engine.");
            var installedIds = new List<string>();
            f.App.UseRelaisInstallerFixture((_, id, _, _) => { installedIds.Add(id); return Task.CompletedTask; });
            await f.Call("relais.agent.install", new { modelId = RelaisModelCatalog.RankingId, withMeaning = true });
            await LastAsync(f, "installed");
            Require(installedIds.SequenceEqual([RelaisModelCatalog.RankingId]),
                "Installing the ranker must not chain an unrequested BGE download or select a language model.");
        })
    ];

    private static async Task<JsonElement> LastAsync(SessionFixture fixture, string state)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var report = fixture.Events.Where(e => e.Name == "relais.agent.install.progress")
                .Select(e => JsonSerializer.SerializeToElement(e.Data, PilotApplication.Json)).LastOrDefault();
            if (report.ValueKind == JsonValueKind.Object && report.GetProperty("state").GetString() == state) return report;
            await Task.Delay(10, limit.Token);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
