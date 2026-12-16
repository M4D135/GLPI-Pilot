using System.Diagnostics;
using System.Text.Json;
using Microsoft.Playwright;

internal sealed partial class WindowsWebViewFixture
{
    private static readonly TimeSpan KbzaBudget = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan KbzaPreparationBudget = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan KbzaOperationBudget = TimeSpan.FromSeconds(20);
    private readonly Stopwatch _kbzaElapsed = new();
    private readonly string _kbzaConversation = Guid.NewGuid().ToString("N");
    private readonly List<KbzaMessage> _kbzaMessages = new();
    private readonly string _secondConversation = Guid.NewGuid().ToString("N");
    private readonly List<KbzaMessage> _secondMessages = new();
    private bool _kbzaRequired, _kbzaPhase, _kbzaDeadlineReached;
    private string _kbzaScope = "";

    private sealed record KbzaMessage(string Id, long Sequence, string Role, string Content, string At, string Revision, string Hash);

    private static bool RequiresNativeKbza(string version)
    {
        if (!Version.TryParse(version.Split('-', 2)[0], out var parsed))
            throw new InvalidDataException("The native fixture requires a valid pack version.");
        return parsed.Major > 5 || parsed.Major == 5 && parsed.Minor >= 8;
    }

    private void CheckNativeKbzaPack(JsonElement provenance, string folder)
    {
        _kbzaRequired = RequiresNativeKbza(provenance.GetProperty("version").GetString() ?? "");
        if (!_kbzaRequired)
        {
            Timing("kbza-pack", "not-applicable", "Pack predates the complete 5.8 knowledge component.");
            return;
        }
        // The canonical pack verifier owns the complete inventory and hashes.
        // Here a missing 5.8 component must fail, never turn this proof into a skip.
        var root = Path.Combine(folder, "wad", "components", "kbza");
        Check(KbzaText(provenance, "knowledge_pack") == "glpi-knowledge-pack/1"
            && new[] { "component.json", "runtime.json", "qualification-manifest.json", "glpi_bridge.py", "upstream/upstream.json" }
                .All(file => File.Exists(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)))),
            "A 5.8 or later native pack includes the complete KBZA component required for its normal-profile proof.");
    }

    private static TimeSpan NativeInteractionRemainder(TimeSpan elapsed, TimeSpan faultInjection)
    {
        var active = InteractionBudget - (elapsed - faultInjection);
        var wall = RunBudget - elapsed;
        return active < wall ? active : wall;
    }

    private async Task CheckNativeKbzaAsync(IPage page, bool restarted)
    {
        if (!_kbzaRequired) return;
        _deadline.Token.ThrowIfCancellationRequested();
        if (_kbzaPhase || NativeInteractionRemainder(_elapsed.Elapsed, _faultInjection) <= TimeSpan.Zero)
            throw new TimeoutException("The native interaction budget cannot be reset by a KBZA phase.");
        _elapsed.Stop();
        _deadline.CancelAfter(Timeout.InfiniteTimeSpan);
        _deadline.Token.ThrowIfCancellationRequested();
        var remaining = KbzaBudget - _kbzaElapsed.Elapsed;
        if (remaining <= TimeSpan.Zero) throw new TimeoutException("The shared native KBZA proof budget is exhausted.");
        _kbzaPhase = true; _kbzaElapsed.Start(); _deadline.CancelAfter(remaining);
        using var timing = TimePhase("kbza-native", restarted ? "persisted runtime and conversation" : "cold normal-profile runtime and conversation");
        var completed = false;
        try
        {
            var session = await NativeKbzaCallAsync(page, "session.get", new { });
            Check(KbzaFlag(session, "simulation", false) && KbzaFlag(session, "testMode", false)
                && KbzaText(session.GetProperty("profile"), "active") == "tech",
                "The KBZA proof runs in the normal isolated Technician profile, outside demonstration and file simulation.");
            var status = await NativeKbzaReadyAsync(page);
            Check(KbzaText(status, "schema") == "glpi-kbza/1" && KbzaText(status, "state") == "ready"
                && KbzaFlag(status, "installed", true) && KbzaFlag(status, "available", true)
                && KbzaFlag(status, "private", true) && KbzaText(status, "network") == "not_used"
                && KbzaFlag(status, "conversation_model_required", false)
                && KbzaText(status, "installation") == "poste-local"
                && KbzaFlag(status.GetProperty("capabilities"), "history", true),
                restarted
                    ? "After a real EXE restart, the persisted private KBZA runtime answers its journal status without a chat model."
                    : "The real packaged EXE prepares its private KBZA runtime and receives a ready journal status without a chat model.");
            var scope = KbzaText(status, "scope");
            Check(scope.Length == 64 && scope.All(Uri.IsHexDigit) && (!restarted || scope == _kbzaScope),
                restarted ? "The restarted EXE reopens the exact same private local conversation scope."
                    : "The normal profile establishes the private local conversation scope through the production host.");
            if (restarted)
            {
                var restored = await NativeKbzaReadAsync(page, _kbzaConversation);
                Check(restored.SequenceEqual(_kbzaMessages),
                    "After process restart, all four original conversation messages retain their exact content, identity, date, order and revision.");
                await CheckNativeKbzaSearchAsync(page);
                var resumedReply = await NativeKbzaAskAsync(page, _kbzaConversation, "Au revoir", resume: true);
                var resumed = await NativeKbzaReadAsync(page, _kbzaConversation);
                Check(resumed.Count == 6 && resumed.Take(4).SequenceEqual(restored)
                    && resumed[4].Role == "user" && resumed[4].Content == "Au revoir"
                    && resumed[5].Role == "assistant" && resumed[5].Content == resumedReply,
                    "After restarting the EXE, continuing an older conversation preserves every previous message and appends the new exchange.");
                var other = await NativeKbzaReadAsync(page, _secondConversation);
                Check(other.SequenceEqual(_secondMessages),
                    "Continuing the older conversation leaves the other conversation's content, identities and revisions intact.");
            }
            else
            {
                _kbzaScope = scope;
                var language = await NativeKbzaCallAsync(page, "library.relais.status", new { });
                Check(KbzaFlag(language, "installed", false), "The native conversation proof has no installed chat model.");
                var firstReply = await NativeKbzaAskAsync(page, _kbzaConversation, "Bonjour", resume: false);
                var first = await NativeKbzaReadAsync(page, _kbzaConversation);
                Check(first.Count == 2 && first[0].Role == "user" && first[0].Content == "Bonjour"
                    && first[1].Role == "assistant" && first[1].Content == firstReply,
                    "A real deterministic chat exchange is conserved as its exact user and assistant messages in KBZA.");
                _kbzaMessages.AddRange(first);
                await CheckNativeKbzaSearchAsync(page);
                var secondReply = await NativeKbzaAskAsync(page, _kbzaConversation, "Merci", resume: true);
                var continued = await NativeKbzaReadAsync(page, _kbzaConversation);
                Check(continued.Count == 4 && continued.Take(2).SequenceEqual(first)
                    && continued[2].Role == "user" && continued[2].Content == "Merci"
                    && continued[3].Role == "assistant" && continued[3].Content == secondReply,
                    "Continuing the same stable conversation appends two messages and preserves the original exchange without duplication.");
                _kbzaMessages.Clear(); _kbzaMessages.AddRange(continued);
                const string secondQuestion = "Que peux-tu faire ?";
                var secondAnswer = await NativeKbzaAskAsync(page, _secondConversation, secondQuestion, resume: false);
                var other = await NativeKbzaReadAsync(page, _secondConversation);
                Check(other.Count == 2 && other[0].Role == "user" && other[0].Content == secondQuestion
                    && other[1].Role == "assistant" && other[1].Content == secondAnswer
                    && !other.Select(message => message.Id).Intersect(continued.Select(message => message.Id)).Any(),
                    "A separate question about the assistant's capabilities opens a second conversation with its own messages.");
                _secondMessages.AddRange(other);
            }
            await ReadNativeOperationTimingsAsync(page, restarted ? "KBZA normal restart" : "KBZA normal first launch");
            _deadline.Token.ThrowIfCancellationRequested();
            completed = true;
        }
        finally
        {
            if (!completed) await CaptureNativeKbzaFailureAsync(page, restarted);
            _kbzaElapsed.Stop();
            _kbzaDeadlineReached |= _deadline.IsCancellationRequested;
            timing.Dispose();
            _kbzaPhase = false;
            // Resume precisely the prior UI remainder. Neither this phase nor
            // restarting the EXE grants another 420 seconds of interactions.
            if (!_deadline.IsCancellationRequested)
            {
                _elapsed.Start();
                remaining = NativeInteractionRemainder(_elapsed.Elapsed, _faultInjection);
                if (remaining <= TimeSpan.Zero) _deadline.Cancel(); else _deadline.CancelAfter(remaining);
            }
        }
    }

    private async Task CaptureNativeKbzaFailureAsync(IPage page, bool restarted)
    {
        // The verdict has already failed. This single read cannot prepare,
        // retry or open the journal, and a late ready snapshot is never a PASS.
        // Keep evidence collection bounded even after the proof was cancelled.
        var context = restarted ? "KBZA normal restart failure" : "KBZA normal first launch failure";
        try
        {
            if (page.IsClosed) return;
            var snapshot = await page.EvaluateAsync<JsonElement>("""
                async ({timeoutMs})=>{
                  const {api}=await import('/js/bridge.js');
                  const controller=new AbortController(),timer=setTimeout(()=>controller.abort(),timeoutMs);
                  try{return await api.call('relais.kbza.status',
                    {source:'cache',installation:'poste-local',diagnostic:true},{signal:controller.signal});}
                  finally{clearTimeout(timer);}
                }
                """, new { timeoutMs = (int)KbzaOperationBudget.TotalMilliseconds }).WaitAsync(KbzaOperationBudget);
            Diagnostic("KBZA_PREPARATION: " + JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow.ToString("O"), context, snapshot }));
        }
        catch (Exception error)
        { Timing("kbza-diagnostic", "snapshot-unavailable", context + ": " + error.GetType().Name); }
        try { await ReadNativeOperationTimingsAsync(page, context); }
        catch (Exception error)
        { Timing("bridge-operations", "snapshot-unavailable", context + ": " + error.GetType().Name); }
    }

    private async Task<JsonElement> NativeKbzaReadyAsync(IPage page)
    {
        using var timing = TimePhase("kbza-runtime-ready", "production preparation <=180 seconds; journal calls <=20 seconds");
        // Subscribe before the first status call, so a fast prepared runtime
        // cannot race the observer. No repeated Python status process is started
        // while the production preparation is still copying its private runtime.
        return await page.EvaluateAsync<JsonElement>("""
            async ({preparationMs,operationMs})=>{
              const {api}=await import('/js/bridge.js');
              let finish,controller,callTimer;
              const prepared=new Promise(resolve=>finish=resolve);
              const off=api.on('relais.kbza.ready',result=>finish({ready:result?.ready===true,message:result?.message||''}));
              const preparationTimer=setTimeout(()=>finish({ready:false,message:'The production 180-second preparation limit was reached.'}),preparationMs);
              const status=async()=>{
                controller=new AbortController();callTimer=setTimeout(()=>controller.abort(),operationMs);
                try{return await api.call('relais.kbza.status',{source:'cache',installation:'poste-local'},{signal:controller.signal});}
                finally{clearTimeout(callTimer);controller=null;}
              };
              try{
                let result=await status();
                if(result?.available===true)return result;
                if(result?.installed!==true||result?.state!=='preparing')
                  throw new Error('Native KBZA could not prepare: '+String(result?.state||'missing status')+' '+String(result?.message||'').slice(0,500));
                const ready=await prepared;
                if(!ready.ready)throw new Error('Native KBZA preparation failed: '+String(ready.message).slice(0,500));
                clearTimeout(preparationTimer);
                result=await status();
                if(result?.available!==true)throw new Error('Native KBZA did not confirm a ready journal: '+String(result?.state||'missing status')+' '+String(result?.message||'').slice(0,500));
                return result;
              }finally{off();clearTimeout(preparationTimer);clearTimeout(callTimer);controller?.abort();}
            }
            """, new { preparationMs = (int)KbzaPreparationBudget.TotalMilliseconds, operationMs = (int)KbzaOperationBudget.TotalMilliseconds })
            .WaitAsync(KbzaPreparationBudget + KbzaOperationBudget + TimeSpan.FromSeconds(2), _deadline.Token);
    }

    private async Task<JsonElement> NativeKbzaCallAsync(IPage page, string operation, object arguments)
    {
        using var timing = TimePhase("kbza-operation", operation);
        return await page.EvaluateAsync<JsonElement>("""
            async ({operation,args,timeoutMs})=>{
              const {api}=await import('/js/bridge.js');
              const controller=new AbortController(),timer=setTimeout(()=>controller.abort(),timeoutMs);
              try{return await api.call(operation,args,{signal:controller.signal});}
              finally{clearTimeout(timer);}
            }
            """, new { operation, args = arguments, timeoutMs = (int)KbzaOperationBudget.TotalMilliseconds })
            .WaitAsync(KbzaOperationBudget + TimeSpan.FromSeconds(2), _deadline.Token);
    }

    private Task<JsonElement> NativeKbzaOperationAsync(IPage page, string action, object arguments) =>
        NativeKbzaCallAsync(page, "relais.kbza.operation", new { source = "cache", installation = "poste-local", action, arguments });

    private async Task<string> NativeKbzaAskAsync(IPage page, string conversation, string question, bool resume)
    {
        // An empty cache installation is the ordinary chat's local-only path;
        // its production KBZA wrapper establishes the poste-local scope.
        var answer = await NativeKbzaCallAsync(page, "library.relais.ask", new
        {
            installation = "", question, conversationId = conversation, historyConversationId = resume ? conversation : "",
            requestId = Guid.NewGuid().ToString("N"), useModel = false, history = true, memory = false, learn = false,
            sheets = false, documents = false, plain = true
        });
        var learning = answer.GetProperty("learning");
        var components = answer.GetProperty("components");
        var message = KbzaText(answer, "message");
        Check(KbzaText(answer, "mode") == "chat" && message.Length > 0
            && KbzaText(answer, "historyConversationId") == conversation
            && KbzaText(answer, "historyNotice").Length == 0
            && KbzaText(learning, "state") == "stored" && KbzaText(learning, "conversation") == conversation
            && learning.GetProperty("events").GetInt32() == 2 && learning.GetProperty("proposals").GetInt32() == 0
            && KbzaText(components.GetProperty("kbza"), "state") == "used"
            && KbzaText(components.GetProperty("opencode"), "state") == "skipped"
            && answer.GetProperty("sources").GetArrayLength() == 0,
            "The production chat confirms exactly two stored events, no learning proposals, no ticket sources and no LLM orchestration.");
        return message;
    }

    private async Task<List<KbzaMessage>> NativeKbzaReadAsync(IPage page, string conversation)
    {
        var result = await NativeKbzaOperationAsync(page, "glpi-conversation-read", new { conversation, limit = 40 });
        Check(KbzaText(result, "id") == conversation && KbzaText(result, "state") == "found"
            && KbzaFlag(result, "restorable", true) && KbzaFlag(result, "hasMore", false) && KbzaFlag(result, "hasBefore", false),
            "The native journal returns the requested conversation as a complete, restorable window.");
        var messages = new List<KbzaMessage>();
        foreach (var item in result.GetProperty("messages").EnumerateArray())
        {
            var reference = item.GetProperty("reference");
            var message = new KbzaMessage(KbzaText(item, "id"), item.GetProperty("sequence").GetInt64(),
                KbzaText(item, "role"), KbzaText(item, "content"), KbzaText(item, "at"), KbzaText(reference, "revision"), KbzaText(reference, "sha256"));
            if (!KbzaFlag(item, "complete", true) || !KbzaFlag(item, "withheld", false) || message.Id.Length == 0
                || message.Content.Length == 0 || !DateTimeOffset.TryParse(message.At, out _)
                || message.Revision.Length == 0 || message.Hash.Length != 64 || !message.Hash.All(Uri.IsHexDigit)
                || KbzaText(reference, "id") != message.Id || message.Sequence != messages.Count + 1)
                throw new InvalidDataException("The native KBZA history returned an incomplete, withheld or unverifiable synthetic message.");
            messages.Add(message);
        }
        if (messages.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != messages.Count)
            throw new InvalidDataException("The native KBZA history duplicated a message identity.");
        return messages;
    }

    private async Task CheckNativeKbzaSearchAsync(IPage page)
    {
        var result = await NativeKbzaOperationAsync(page, "glpi-conversation-search", new { query = "Bonjour", limit = 12 });
        Check(result.GetProperty("matches").EnumerateArray().Any(match => KbzaText(match, "conversation") == _kbzaConversation
            && KbzaText(match, "message") == _kbzaMessages[0].Id && KbzaText(match, "role") == "user"
            && KbzaText(match, "excerpt") == "Bonjour" && KbzaFlag(match, "complete", true)),
            "The real KBZA search finds the exact retained user message and its stable conversation identity.");
    }

    private static string KbzaText(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    private static bool KbzaFlag(JsonElement item, string name, bool expected) => item.TryGetProperty(name, out var value)
        && value.ValueKind == (expected ? JsonValueKind.True : JsonValueKind.False);
}
