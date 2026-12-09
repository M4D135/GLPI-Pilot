using System.Text.Json;
using Microsoft.Playwright;

internal sealed partial class WindowsWebViewFixture
{
    private readonly Dictionary<int, IPage> _timedPages = new();

    // Keep PASS/FAIL and the successful summary unchanged for the receipt gate.
    // Timings are separate structured lines: the CI runner can buffer stdout,
    // but each observation retains its actual UTC time and monotonic durations.
    private void Diagnostic(string message)
    {
        try { Log(message); }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    private void Timing(string phase, string state, string detail = "", TimeSpan? duration = null)
    {
        Diagnostic("TIMING: " + JsonSerializer.Serialize(new
        {
            utc = DateTimeOffset.UtcNow.ToString("O"), phase, state, detail,
            wallMs = (long)_wallElapsed.Elapsed.TotalMilliseconds,
            interactionMs = _interactionsStarted ? (long?)_elapsed.Elapsed.TotalMilliseconds : null,
            kbzaMs = (long)_kbzaElapsed.Elapsed.TotalMilliseconds,
            faultInjectionMs = (long)_faultInjection.TotalMilliseconds,
            durationMs = duration is { } elapsed ? (long?)elapsed.TotalMilliseconds : null,
            interactionDeadlineReached = !_kbzaPhase && !_kbzaDeadlineReached && _deadline.IsCancellationRequested,
            kbzaDeadlineReached = _kbzaDeadlineReached || _kbzaPhase && _deadline.IsCancellationRequested,
            budgets = new { preparationSeconds = (int)PreparationBudget.TotalSeconds,
                kbzaSeconds = (int)KbzaBudget.TotalSeconds,
                kbzaPreparationSeconds = (int)KbzaPreparationBudget.TotalSeconds,
                kbzaOperationSeconds = (int)KbzaOperationBudget.TotalSeconds,
                interactionSeconds = (int)InteractionBudget.TotalSeconds,
                interactionAndFaultSeconds = (int)RunBudget.TotalSeconds,
                cleanupSeconds = (int)CleanupBudget.TotalSeconds }
        }));
    }

    private PhaseTiming TimePhase(string phase, string detail = "") => new(this, phase, detail);

    private async Task ObserveNativeOperationsAsync(IPage page, int processId)
    {
        _timedPages[processId] = page;
        try
        {
            await page.EvaluateAsync("""
                async processId=>{
                  const {api}=await import('/js/bridge.js');
                  window.__nativeOperationTiming?.stop?.();
                  const active=new Map(),events=[];
                  const trace={processId,events,dropped:0,active};
                  const add=row=>{if(events.length<512)events.push(row);else trace.dropped++;};
                  const operation=api.on('operation.state',state=>{
                    if(typeof state?.operation!=='string')return;
                    const at=performance.now(),name=state.operation.slice(0,100);
                    const starts=active.get(name)||[];
                    if(state.busy){starts.push(at);active.set(name,starts);}
                    const began=starts.at(-1);
                    add({utc:new Date().toISOString(),kind:'operation',name,busy:state.busy===true,
                      depth:starts.length,durationMs:!state.busy&&began!==undefined?Math.round(at-began):null});
                    if(!state.busy){starts.pop();if(!starts.length)active.delete(name);}
                  });
                  const kbza=api.on('relais.kbza.ready',state=>add({utc:new Date().toISOString(),kind:'kbza-ready',ready:state?.ready===true}));
                  trace.stop=()=>{operation();kbza();};
                  window.__nativeOperationTiming=trace;
                }
                """, processId).WaitAsync(TimeSpan.FromSeconds(2), _deadline.Token);
        }
        catch (Exception error) when (error is PlaywrightException or TimeoutException or OperationCanceledException)
        { Timing("bridge-operations", "observer-unavailable", error.GetType().Name); }
    }

    private async Task ReadNativeOperationTimingsAsync(IPage page, string route)
    {
        // operation.state begins after semaphore admission. These are handler
        // durations; route timings also include queueing and rendering. A stack
        // per operation keeps the parent/simulation nested pairs distinguishable.
        if (page.IsClosed) return;
        try
        {
            var snapshot = await page.EvaluateAsync<JsonElement>("""
                ()=>{
                  const trace=window.__nativeOperationTiming;
                  if(!trace)return {available:false};
                  const result={available:true,processId:trace.processId,events:trace.events.splice(0),dropped:trace.dropped,
                    active:[...trace.active].map(([name,starts])=>({name,depth:starts.length,elapsedMs:Math.round(performance.now()-starts[0])}))};
                  trace.dropped=0;return result;
                }
                """).WaitAsync(TimeSpan.FromSeconds(2), _deadline.Token);
            Diagnostic("OPERATIONS: " + JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow.ToString("O"), route, snapshot }));
        }
        catch (Exception error) when (error is PlaywrightException or TimeoutException or OperationCanceledException)
        { Timing("bridge-operations", "snapshot-unavailable", route + ": " + error.GetType().Name); }
    }

    private sealed class PhaseTiming : IDisposable
    {
        private readonly WindowsWebViewFixture _fixture;
        private readonly string _phase, _detail;
        private readonly TimeSpan _started;
        private bool _finished;
        internal PhaseTiming(WindowsWebViewFixture fixture, string phase, string detail)
        {
            _fixture = fixture; _phase = phase; _detail = detail; _started = fixture._wallElapsed.Elapsed;
            fixture.Timing(phase, "begin", detail);
        }
        public void Dispose()
        {
            if (_finished) return;
            _finished = true;
            // An end marker records elapsed time, not a successful assertion.
            _fixture.Timing(_phase, "end", _detail, _fixture._wallElapsed.Elapsed - _started);
        }
    }
}
