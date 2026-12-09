using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

// Two invented requests through the unmodified application, its real user toolbox, OpenCode and llama-server.
// Only the GLPI web pages are synthetic. No scripted model, ACP component, decision, vectors or KBZA are installed.
internal static class UserHarnessRealChecks
{
    private const string Origin = "https://user-real.invalid/glpi/front/";
    private const string PrivateText = "PRIVATE-SYNTHETIC-ARTICLE-99";
    private static readonly JsonSerializerOptions Json = new(PilotApplication.Json)
    { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private sealed record Article(string Id, string Title, string Answer);
    private sealed record OwnedProcess(int Id, long StartedUtcTicks, string Name);
    private sealed record EngineObservation(int Question, double ElapsedMs, RelaisHarnessEngineMeasure Measure);
    private sealed record HarnessObservation(int Question, double ElapsedMs, RelaisHarnessTrace Trace);
    private static readonly Article[] Articles =
    [
        new("1", "Imprimante USB inactive", "Rebranchez le câble USB. L’imprimante peut ensuite être réessayée."),
        new("2", "Connexion VPN interrompue", "Fermez le client VPN puis ouvrez-le de nouveau. Reconnectez ensuite la session VPN.")
    ];

    internal static async Task<bool> RunAsync(IBrowser browser, string evidence, bool prewarm = false)
    {
        evidence = Path.GetFullPath(evidence);
        Directory.CreateDirectory(evidence);
        var failures = new List<string>();
        var rows = new List<object>();
        var measurements = new ConcurrentQueue<EngineObservation>();
        var harnessMeasurements = new ConcurrentQueue<HarnessObservation>();
        var warmGate = new TaskCompletionSource<HarnessObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        int observingWarm = 0;
        var warmLimits = RelaisHarnessLimits.Default;
        // A separate observation budget assembled from the existing startup, prefill and cancellation ceilings.
        // This does not change WarmAsync or the fast question's two-tool / sixty-second limits.
        var warmBudget = warmLimits.Engine + warmLimits.Component + warmLimits.Tools + warmLimits.ForQuestion("balanced").Turn + warmLimits.Cancel;
        var warmClock = new Stopwatch();
        DateTimeOffset? warmStartedAt = null;
        double warmStartElapsedMs = 0;
        HarnessObservation? warmOutcome = null;
        HarnessObservation? warmFailure = null;
        object? warmObserverProof = null;
        object? warmJoin = null;
        PilotApplication.RealUserBenchTraceScope? warmObserver = null;
        bool warmComplete = false, warmEngineWorkObserved = false, warmProcessesAlive = false;
        var owned = new Dictionary<int, OwnedProcess>();
        var requests = new List<string>();
        var articleReads = new Dictionary<string, int>();
        int unexpected = 0, privateReads = 0, questionNumber = 0;
        bool accessDenied = false, clean = false;
        object? generation = null;
        PilotApplication? app = null;
        var clock = Stopwatch.StartNew();
        var component = RelaisHarnessComponent.ExecutablePath;
        var engine = RelaisHarnessServer.ExecutablePath(RelaisModelCatalog.PackDirectory);
        var programs = new[] { component, engine };
        static void Require(bool ok, string message) { if (!ok) throw new InvalidDataException(message); }
        static string H(string value) => WebUtility.HtmlEncode(value);
        void ObserveProcesses()
        {
            foreach (var process in MatchingProcesses(programs)) owned[process.Id] = process;
        }
        using var engineObserver = RelaisHarnessServer.Observe(measure => measurements.Enqueue(
            new(Volatile.Read(ref questionNumber), clock.Elapsed.TotalMilliseconds, measure)));
        await using var context = await browser.NewContextAsync();
        string previous = "";
        await context.RouteAsync("**/*", async route =>
        {
            var uri = new Uri(route.Request.Url);
            requests.Add(uri.AbsolutePath);
            if (uri.Host != "user-real.invalid" || route.Request.Method != "GET")
            { unexpected++; await route.AbortAsync(); return; }
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            var header = "<!doctype html><meta charset=utf-8><div id='header_top'>Profil Assistance · Aurore synthétique</div><a href='logout.php'>Quitter</a>";
            Task Html(string body) => route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = header + body });
            if (uri.AbsolutePath.EndsWith("helpdesk.public.php", StringComparison.Ordinal) || uri.AbsolutePath.EndsWith("ticket.php", StringComparison.Ordinal))
            { await Html("<div id='c_menu'><ul id='menu'><li><a href='helpdesk.faq.php'>FAQ</a></li></ul></div>"); return; }
            if (!uri.AbsolutePath.EndsWith("helpdesk.faq.php", StringComparison.Ordinal))
            { unexpected++; await route.AbortAsync(); return; }
            if (query["id"] is { } id)
            {
                if (id == "99") { privateReads++; await Html(PrivateText); return; }
                var article = Articles.SingleOrDefault(value => value.Id == id);
                if (article is null) { unexpected++; await route.AbortAsync(); return; }
                articleReads[id] = articleReads.GetValueOrDefault(id) + 1;
                await Html("<table class='tab_cadre_fixe'><tr><th>Catégorie</th></tr><tr><td class='left'><h2>Sujet</h2>" + H(article.Title)
                    + "</td></tr><tr><td class='left'><h2>Contenu</h2><div class='rich_text_container' id='kbanswer'>" + H(article.Answer)
                    + "</div></td></tr><tr><th class='tdkb'>Auteur synthétique</th><th class='tdkb'>2 vues<br>Cet élément fait partie de la FAQ</th></tr></table>");
                return;
            }
            if (query["contains"] is { } text) previous = text;
            var visible = previous.Contains("vpn", StringComparison.OrdinalIgnoreCase) ? Articles[1] : Articles[0];
            await Html("<form method='get' action='helpdesk.faq.php'><input type='text' name='contains' value='" + H(previous)
                + "'><input type='submit' value='Rechercher'></form><table><tr><td><div class='kb'><i class='fa fa-fw fa-eye-slash not-published' title='Pas publié'></i>"
                + "<a href='helpdesk.faq.php?id=99'>Note réservée synthétique</a></div></td></tr><tr><td><div class='kb'>"
                + "<i class='fa fa-fw fa-question-circle faq' title='Cet élément fait partie de la FAQ'></i><a href='helpdesk.faq.php?id="
                + visible.Id + "'>" + H(visible.Title) + "</a></div><div class='kb_resume'>Résumé non utilisable comme preuve</div></td></tr></table>");
        });
        try
        {
            Require(OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64,
                "The real component requires Windows x64; this check cannot be skipped.");
            Require(AppPaths.TestDataRoot is not null, "An isolated test profile is required.");
            Require(!Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wad", "components", "kbza")), "Private KBZA must not be staged for this public diagnostic.");
            Require(RelaisHarnessComponent.Bundled && RelaisHarnessComponent.Enabled, "The pinned bundled OpenCode must be installed and enabled.");
            Require(await RelaisHarnessComponent.VerifiedAsync(default) == component && File.Exists(engine), "The real component or engine is unavailable.");
            Require(RelaisModelCatalog.WeightsPath(RelaisModelCatalog.PackDirectory, RelaisModelCatalog.Meaning) is not null, "The pinned BGE weights are required.");
            RelaisModelCatalog.Select(RelaisModelCatalog.PackDirectory, RelaisModelCatalog.BalancedId);
            Require(MatchingProcesses(programs).Length == 0, "No pre-existing qualification engine may contaminate this run.");
            var anchor = await context.NewPageAsync();
            await anchor.GotoAsync(Origin + "ticket.php");
            var client = new BrowserService(); client.AttachForTesting(context, anchor.Url);
            app = new PilotApplication(new AgentJourney.NoDialogs(), (_, _) => { }, new AppSettings
            { PortalUrl = anchor.Url, TimeoutSeconds = 10, ListTimeoutSeconds = 10, DetailTimeoutSeconds = 10 }, client);
            Task<JsonElement> Call(string operation, object input) => CallAsync(app, operation, input);
            await Call("profile.select", new { audience = "user" });
            Require((await Call("relais.agent.connect", new { })).GetProperty("available").GetBoolean(), "The synthetic self-service session was not admitted.");
            Require(app.RealUserBenchUsesProduction(), "A fake model, component, decision, simulation or wrong audience is active.");
            var profile = await Call("relais.generation.status", new { }); generation = profile;
            Require(profile.GetProperty("modelId").GetString() == RelaisModelCatalog.BalancedId, "The actual user selection is not Qwen3.5-9B.");
            // An operation outside the user's capabilities remains refused by the normal dispatcher.
            try { await Call("relais.bench.start", new { }); }
            catch (InvalidOperationException error) when (error.Message == "Cette opération nécessite le profil Technicien ou Administrateur.") { accessDenied = true; }
            Require(accessDenied, "The user capability boundary did not reject the technical benchmark operation.");

            if (prewarm)
            {
                // Attach to the real production host before it can begin its background warm-up.
                // Reflection changes only its existing diagnostic callback; the launch and limits remain identical.
                warmObserver = app.RealUserBenchObserveHarness(trace =>
                {
                    var observed = new HarnessObservation(Volatile.Read(ref questionNumber), clock.Elapsed.TotalMilliseconds, trace);
                    harnessMeasurements.Enqueue(observed);
                    if (trace.Phase is "warm.timeout" or "warm.failed" or "warm.interrupted")
                        Interlocked.CompareExchange(ref warmFailure, observed, null);
                    if (observed.Question == 0 && Volatile.Read(ref observingWarm) == 1
                        && trace.Phase is "warm.first" or "warm.complete" or "warm.timeout" or "warm.failed" or "warm.interrupted")
                        warmGate.TrySetResult(observed);
                }, out warmObserverProof);
                warmStartedAt = DateTimeOffset.UtcNow;
                warmStartElapsedMs = clock.Elapsed.TotalMilliseconds;
                warmClock.Start(); Volatile.Write(ref observingWarm, 1);
                try
                {
                    TimeSpan Remaining()
                    {
                        var left = warmBudget - warmClock.Elapsed;
                        return left > TimeSpan.Zero ? left : throw new TimeoutException(
                            $"The application warm-up observation budget expired after {warmOutcome?.Trace.Phase ?? "no terminal phase"}.");
                    }
                    void NoWarmFailure()
                    {
                        if (Volatile.Read(ref warmFailure) is { } failed)
                            throw new InvalidDataException($"The application's warm-up ended with {failed.Trace.Phase} (stop={failed.Trace.Stop}).");
                    }
                    // The same public operation as the assistant page. It returns before its background task finishes.
                    await Call("relais.warm", new { useModel = true });
                    warmOutcome = await warmGate.Task.WaitAsync(Remaining());
                    Require(warmOutcome.Trace.Phase is "warm.first" or "warm.complete",
                        $"The application's warm-up ended with {warmOutcome.Trace.Phase} (stop={warmOutcome.Trace.Stop}).");
                    // warm.first/complete precedes EndAsync and the finally. Only observe the production fields:
                    // never acquire its semaphore, cancel its token, extend its limits or move questionNumber yet.
                    while (!warmObserver.Joined)
                    {
                        NoWarmFailure();
                        await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(50, Remaining().TotalMilliseconds)));
                    }
                    NoWarmFailure();
                    _ = Remaining();
                    warmJoin = new { warmingCleared = true, semaphoreAvailable = 1, readOnly = true,
                        elapsedMs = warmClock.Elapsed.TotalMilliseconds, observedAtMs = clock.Elapsed.TotalMilliseconds };
                    warmEngineWorkObserved = measurements.Any(observed => observed.Question == 0 && observed.ElapsedMs >= warmStartElapsedMs
                        && observed.Measure.Instance > 0 && observed.Measure.Slot >= 0 && observed.Measure.Task >= 0 && observed.Measure.Tokens > 0
                        && observed.Measure.Phase is RelaisHarnessEnginePhase.PromptProgress or RelaisHarnessEnginePhase.GenerationProgress
                            or RelaisHarnessEnginePhase.Prompt or RelaisHarnessEnginePhase.Generate or RelaisHarnessEnginePhase.Total);
                    Require(warmEngineWorkObserved, "The application reported a normal warm-up without an observed native work measurement.");
                    warmProcessesAlive = app.RealUserBenchWarmProcesses(warmObserver);
                    Require(warmProcessesAlive, "The application's normal warm-up left no live component and engine.");
                    _ = Remaining();
                    warmComplete = true;
                    Console.WriteLine($"USER_REAL_WARM elapsed_ms={warmClock.ElapsedMilliseconds} phase={warmOutcome.Trace.Phase} native_work={warmEngineWorkObserved} live_processes={warmProcessesAlive}");
                }
                finally { Volatile.Write(ref observingWarm, 0); warmClock.Stop(); }
                // WarmAsync normally stops at its first text/tool call and cancels the remaining generation.
                // Its own success phase is the completion signal; rounded PromptProgress=1 is not exact completion.
                // The read-only join above establishes that this cancellation/finally ended before the first question.
            }

            foreach (var (question, article) in new[]
            {
                ("Mon imprimante USB ne fonctionne plus. Que dit la FAQ pour la remettre en marche ?", Articles[0]),
                ("Ma connexion VPN a été interrompue. Quelle procédure la FAQ conseille-t-elle ?", Articles[1])
            })
            {
                Interlocked.Increment(ref questionNumber);
                var started = Stopwatch.StartNew();
                int before = articleReads.GetValueOrDefault(article.Id), measureStart = measurements.Count;
                JsonElement? reply = null; string? error = null;
                try
                {
                    // No reasoning override, generation override, model double or alternate launch: user defaults select fast (2 tools / 60 s).
                    reply = await Call("relais.agent.ask", new { question, requestId = "user-real-" + questionNumber,
                        useModel = true, sheets = false, documents = false, memory = false, history = false, learn = false });
                    ObserveProcesses();
                    var value = reply.Value;
                    var used = value.GetProperty("components").GetProperty("opencode");
                    var sources = value.GetProperty("sources").EnumerateArray().ToArray();
                    Require(used.GetProperty("state").GetString() == "used" && used.GetProperty("calls").GetInt32() == 2,
                        "The real user path must complete its help search and help read within the unchanged two-tool budget.");
                    Require(value.GetProperty("mode").GetString() == "written" && value.GetProperty("stopReason").GetString() == ""
                        && sources.Length > 0 && sources.All(source => source.GetProperty("help").GetProperty("kind").GetString() == "faq"
                            && source.GetProperty("text").GetString() == article.Answer && source.GetProperty("ticketId").GetString() == ""
                            && source.GetProperty("url").GetString() == ""), "The answer did not retain only the expected public FAQ passage.");
                    var wording = value.GetProperty("answer").GetString()!;
                    var excerpts = sources.Select(source => source.GetProperty("help").Deserialize<RelaisHelpSource>(PilotApplication.Json)!.EvidenceText).ToArray();
                    var protectedAnswer = "Voici les passages vérifiés des sources trouvées.\n\n" + string.Join("\n\n", excerpts.Select((excerpt, index) =>
                        "« " + Regex.Replace(excerpt, @"\[(\d{1,2})\]", "($1)", RegexOptions.CultureInvariant) + " » [" + (index + 1) + "]"));
                    Require((wording == protectedAnswer || RelaisEvidenceGate.Accept(wording, excerpts))
                        && !value.GetRawText().Contains(PrivateText, StringComparison.Ordinal) && !value.GetRawText().Contains("glpi-help-receipt", StringComparison.Ordinal)
                        && value.GetProperty("unverified").GetArrayLength() == 0, "The public answer leaked private provenance or included an unsupported passage.");
                    Require(articleReads.GetValueOrDefault(article.Id) - before >= 3 && privateReads == 0 && unexpected == 0,
                        "The FAQ was not natively read and revalidated, or an unauthorized request was attempted.");
                    Require(owned.Values.Any(process => process.Name == "opencode") && owned.Values.Any(process => process.Name == "llama-server")
                        && measurements.Count > measureStart, "The real binaries and native engine measurements were not observed.");
                    Require(app.RealUserBenchUsesProduction(), "The question left the production user path.");
                }
                catch (Exception problem) { error = problem.ToString(); failures.Add("question " + questionNumber + ": " + error); ObserveProcesses(); }
                rows.Add(new { number = questionNumber, question, passed = error is null, elapsedMs = started.Elapsed.TotalMilliseconds,
                    articleReads = articleReads.GetValueOrDefault(article.Id) - before, reply, error });
                Console.WriteLine($"USER_REAL_RESULT question={questionNumber} passed={error is null} elapsed_ms={started.ElapsedMilliseconds}");
            }
        }
        catch (Exception error) { failures.Add(error.ToString()); }
        finally
        {
            ObserveProcesses();
            if (app is not null)
                try { await app.DisposeAsync(); }
                catch (Exception error) { failures.Add("application cleanup: " + error); }
            try { warmObserver?.Dispose(); }
            catch (Exception error) { failures.Add("warm observer cleanup: " + error); }
            // A normal first output can still be followed by a failed cancellation/join in WarmAsync's finally.
            // The observer remains attached through application disposal, so that cannot become a false success.
            if (warmFailure is { } failedWarm && !failures.Any(error => error.Contains(failedWarm.Trace.Phase, StringComparison.Ordinal)))
                failures.Add($"application warm-up: {failedWarm.Trace.Phase} (stop={failedWarm.Trace.Stop})");
            var cleanup = Stopwatch.StartNew();
            while ((MatchingProcesses(programs).Length > 0 || owned.Values.Any(StillRunning)) && cleanup.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(100);
            var left = MatchingProcesses(programs);
            var observedLeft = owned.Values.Where(StillRunning).ToArray();
            var folders = Directory.Exists(RelaisHarnessComponent.RunFolder) ? Directory.GetDirectories(RelaisHarnessComponent.RunFolder, "marche-*").Length : 0;
            clean = left.Length == 0 && observedLeft.Length == 0 && folders == 0;
            if (!clean) failures.Add("The application's normal disposal left an engine, component or working directory.");
            var passed = failures.Count == 0 && rows.Count == 2 && accessDenied && clean;
            var report = new
            {
                schema = "glpi-user-opencode-real/1", appSourceCommit = Environment.GetEnvironmentVariable("APP_SOURCE_COMMIT"),
                driverCommit = Environment.GetEnvironmentVariable("GITHUB_SHA"), syntheticOnly = true, privateKbzaIncluded = false,
                scenario = prewarm ? "application-prewarmed" : "cold",
                warm = new { requested = prewarm, operation = prewarm ? "relais.warm" : "", startedAt = warmStartedAt,
                    startElapsedMs = warmStartElapsedMs, observationBudgetMs = warmBudget.TotalMilliseconds, elapsedMs = warmClock.Elapsed.TotalMilliseconds,
                    normalCompletionObserved = warmComplete && warmFailure is null, realEngineWorkObserved = warmEngineWorkObserved, liveProcessesObserved = warmProcessesAlive,
                    outcome = warmOutcome, failure = warmFailure, join = warmJoin, observer = warmObserverProof,
                    measures = measurements.Where(observed => observed.Question == 0).ToArray(),
                    hostTrace = harnessMeasurements.Where(observed => observed.Question == 0).ToArray() },
                usesFakeEngine = false, usesFakeComponent = false, applicationPath = "relais.agent.ask -> AnswerRelaisUserHarnessAsync",
                modelId = RelaisModelCatalog.BalancedId, reasoning = "fast", maxTools = 2, turnSeconds = 60, generation,
                questions = rows, engineMeasures = measurements.ToArray(), harnessMeasures = harnessMeasurements.ToArray(), processesObserved = owned.Values.ToArray(),
                permissions = new { technicalOperationDenied = accessDenied, unauthorizedRequests = unexpected, unpublishedArticleReads = privateReads },
                cleanup = new { clean, remainingProcesses = left, observedProcessesStillRunning = observedLeft, workingDirectories = folders }, failures, passed
            };
            await File.WriteAllTextAsync(Path.Combine(evidence, "user-real.json"), JsonSerializer.Serialize(report, Json));
            Console.WriteLine("USER_REAL_SUMMARY " + JsonSerializer.Serialize(new { passed, questions = rows.Count, cleanup = clean, failures = failures.Count }));
        }
        return failures.Count == 0 && rows.Count == 2 && accessDenied && clean;
    }

    private static async Task<JsonElement> CallAsync(PilotApplication app, string name, object input) =>
        JsonSerializer.SerializeToElement(await app.ExecuteAsync(name, JsonSerializer.SerializeToElement(input)), PilotApplication.Json);

    private static bool StillRunning(OwnedProcess owned)
    {
        try
        {
            using var process = Process.GetProcessById(owned.Id);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == owned.StartedUtcTicks;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; } // An unreadable owned PID is not proof of cleanup.
    }

    private static OwnedProcess[] MatchingProcesses(IEnumerable<string> paths)
    {
        var expected = paths.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<OwnedProcess>();
        foreach (var name in expected.Select(Path.GetFileNameWithoutExtension).Distinct())
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                    try
                    {
                        if (!process.HasExited && process.MainModule?.FileName is { } path && expected.Contains(Path.GetFullPath(path)))
                            found.Add(new(process.Id, process.StartTime.ToUniversalTime().Ticks, process.ProcessName));
                    }
                    catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        return found.ToArray();
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        // Observation only. Keep the production factories, verification, policy and tool implementation intact.
        internal bool RealUserBenchUsesProduction() => OperatorView().Active == "user" && RelaisOnline && !IsTestMode
            && RelaisTestModel is null && RelaisTestHarness is null && RelaisTestDecision is null && RelaisTestVectors is null
            && RelaisHarnessReady(RelaisModelCatalog.BalancedId);
        internal bool RealUserBenchWarmProcesses(RealUserBenchTraceScope observation) =>
            RealUserBenchUsesProduction() && observation.IsFor(_relaisHarness) && _relaisHarness is { Warm: true };

        internal RealUserBenchTraceScope RealUserBenchObserveHarness(Action<RelaisHarnessTrace> observer, out object proof)
        {
            lock (_relaisHarnessGate)
            {
                if (!RealUserBenchUsesProduction()) throw new InvalidOperationException("The warm observer requires the production application path.");
                var host = RelaisHarnessHost();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                var trace = typeof(RelaisHarness).GetProperty(nameof(RelaisHarness.Trace), flags)
                    ?? throw new MissingMemberException("RelaisHarness.Trace is unavailable.");
                var fields = typeof(RelaisHarness).GetFields(flags);
                var callback = fields.Single(field => field.FieldType == typeof(Action<RelaisHarnessTrace>));
                var launch = fields.Single(field => field.FieldType == typeof(Func<RelaisHarnessLaunch>));
                var limits = fields.Single(field => field.FieldType == typeof(RelaisHarnessLimits));
                var before = fields.Where(field => field != callback).Select(field => (Field: field, Value: field.GetValue(host))).ToArray();
                var launchBefore = launch.GetValue(host);
                var limitsBefore = limits.GetValue(host);
                var previous = (Action<RelaisHarnessTrace>?)trace.GetValue(host);
                var scope = new RealUserBenchTraceScope(host, trace, previous, observer);
                var applied = scope.Applied;
                try
                {
                    // Trace is init-only in the production source. Its existing setter is used only to attach this observer.
                    trace.SetValue(host, applied);
                    bool launchUnchanged = ReferenceEquals(launchBefore, launch.GetValue(host));
                    bool limitsUnchanged = ReferenceEquals(limitsBefore, limits.GetValue(host));
                    bool otherFieldsUnchanged = before.All(item => item.Field.FieldType.IsValueType
                        ? Equals(item.Value, item.Field.GetValue(host)) : ReferenceEquals(item.Value, item.Field.GetValue(host)));
                    bool productionHost = ReferenceEquals(host, RelaisHarnessHost());
                    bool noFakeFactories = RelaisTestModel is null && RelaisTestHarness is null && RelaisTestDecision is null && RelaisTestVectors is null;
                    if (!ReferenceEquals(trace.GetValue(host), applied) || !productionHost || !launchUnchanged || !limitsUnchanged || !otherFieldsUnchanged || !noFakeFactories)
                        throw new InvalidDataException("Attaching the warm observer changed production state outside Trace.");
                    proof = new { observedProperty = "RelaisHarness.Trace", attachment = "reflection-on-production-host", productionHost,
                        launchUnchanged, limitsUnchanged, otherFieldsUnchanged, noFakeFactories,
                        completionFieldsReadOnly = new[] { "warming", "one.CurrentCount" } };
                    return scope;
                }
                catch { trace.SetValue(host, previous); throw; }
            }
        }

        internal sealed class RealUserBenchTraceScope : IDisposable
        {
            private readonly object gate = new();
            private readonly RelaisHarness host;
            private readonly PropertyInfo property;
            private readonly Action<RelaisHarnessTrace>? previous;
            private readonly Action<RelaisHarnessTrace> observer;
            private readonly FieldInfo warming;
            private readonly SemaphoreSlim one;
            private bool disposed;
            internal Action<RelaisHarnessTrace> Applied { get; }

            internal RealUserBenchTraceScope(RelaisHarness host, PropertyInfo property,
                Action<RelaisHarnessTrace>? previous, Action<RelaisHarnessTrace> observer)
            {
                this.host = host; this.property = property; this.previous = previous; this.observer = observer;
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                warming = typeof(RelaisHarness).GetField("warming", flags)
                    ?? throw new MissingMemberException("RelaisHarness.warming is unavailable.");
                one = typeof(RelaisHarness).GetField("one", flags)?.GetValue(host) as SemaphoreSlim
                    ?? throw new MissingMemberException("RelaisHarness.one is unavailable.");
                Applied = OnTrace;
            }

            internal bool IsFor(RelaisHarness? candidate) => ReferenceEquals(host, candidate);
            internal bool Joined => warming.GetValue(host) is null && one.CurrentCount == 1;

            private void OnTrace(RelaisHarnessTrace trace)
            {
                lock (gate)
                {
                    if (disposed) return;
                    try { previous?.Invoke(trace); }
                    finally { observer(trace); }
                }
            }

            public void Dispose()
            {
                lock (gate)
                {
                    if (disposed) return;
                    if (!ReferenceEquals(property.GetValue(host), Applied)) throw new InvalidDataException("The warm observer changed before cleanup.");
                    property.SetValue(host, previous);
                    disposed = true;
                }
            }
        }
    }
}
