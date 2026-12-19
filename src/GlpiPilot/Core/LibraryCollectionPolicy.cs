using System.Diagnostics;
using System.IO;

namespace GlpiPilot.Core;

/// <summary>Workstation-local collection policy, separate from replica synchronization.</summary>
public sealed class LibraryCollectionOptions
{
    public int Version { get; set; } = 1;
    public bool AllTicketTabs { get; set; }
    public bool LargeInventory { get; set; }
    public bool Automatic { get; set; }
    public int IntervalMinutes { get; set; } = 120;
    public int DelayMilliseconds { get; set; } = 3000;
    public int BatchSize { get; set; } = 25;
    public int BatchPauseSeconds { get; set; } = 30;
    public int MaximumMinutes { get; set; } = 60;
    public int StartMinute { get; set; }
    public int EndMinute { get; set; } = 1440;
    public string TimeZone { get; set; } = TimeZoneInfo.Local.Id;
    public int ConsecutiveErrorLimit { get; set; } = 3;
    public LibraryCollectionOptions Copy() => (LibraryCollectionOptions)MemberwiseClone();
    public void Validate()
    {
        if (Version != 1 || IntervalMinutes is < 5 or > 10080 || DelayMilliseconds < (LargeInventory ? 100 : 1000) || DelayMilliseconds > 60000
            || BatchSize is < 1 or > 500 || BatchPauseSeconds is < 0 or > 3600 || MaximumMinutes is < 1 or > 1440
            || StartMinute is < 0 or > 1439 || EndMinute is < 1 or > 1440 || StartMinute == EndMinute
            || ConsecutiveErrorLimit is < 1 or > 10 || TimeZone is null || TimeZone.Length > 200)
            throw new InvalidDataException("Réglages de collecte invalides. Aucun rythme illimité ou parallèle n’est autorisé.");
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(TimeZone); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        { throw new InvalidDataException("Le fuseau de la plage de collecte n’est pas reconnu."); }
    }
    public bool Allows(DateTimeOffset utc)
    {
        Validate(); var local = TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.FindSystemTimeZoneById(TimeZone));
        var minute = local.Hour * 60 + local.Minute;
        return StartMinute < EndMinute ? minute >= StartMinute && minute < EndMinute : minute >= StartMinute || minute < EndMinute;
    }
}

public sealed record LibraryCollectionTiming(bool Targeted, bool AllTabs, int Tickets, int Reads, int Requests, double WorkSeconds);

public sealed class LibraryCollectionState
{
    public List<LibraryCollectionTiming> Timings { get; set; } = new();
    public long Revision { get; set; }
    public LibraryCollectionOptions Options { get; set; } = new();
    public LibraryCollectionScope Scope { get; set; } = new();
    public string State { get; set; } = "idle";
    public string RunId { get; set; } = "";
    public string ScopeRunId { get; set; } = "";
    public DateTimeOffset? NextAt { get; set; }
    public DateTimeOffset? LastSuccess { get; set; }
    public bool Held => State is "paused" or "stopped" or "interrupted" or "attention";
}

/// <summary>An explicit acquisition scope. Manual consultation is not delayed by collection policy.</summary>
public sealed class LibraryCollectionPacer : IDisposable
{
    private static readonly AsyncLocal<LibraryCollectionPacer?> Current = new();
    private readonly LibraryCollectionPacer? _previous;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LibraryCollectionOptions _options;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Action<int, TimeSpan>? _progress;
    private readonly Func<CancellationToken, Task>? _verify;
    private TimeSpan _lastStart;
    private int _slowReads;
    private int _extraPause;
    private int _requests;
    private bool _hasStarted;
    private bool _disposed;
    private TimeSpan _waited;
    public double WorkSeconds => Math.Max(0, (_clock.Elapsed - _waited).TotalSeconds);
    private LibraryCollectionPacer(LibraryCollectionOptions options, Action<int, TimeSpan>? progress, Func<CancellationToken, Task>? verify)
    { _options = options.Copy(); _options.Validate(); _progress = progress; _verify = verify; _previous = Current.Value; Current.Value = this; }
    public static LibraryCollectionPacer Enter(LibraryCollectionOptions options, Action<int, TimeSpan>? progress = null, Func<CancellationToken, Task>? verify = null) => new(options, progress, verify);
    public static Task BeforeNavigationAsync(CancellationToken ct) => Current.Value?.WaitAsync(ct) ?? Task.CompletedTask;
    // Measure the last navigation of a detail read. Its settling delay and
    // scheduled lot pauses have already elapsed at _lastStart.
    public static async Task<T> ReadDetailAsync<T>(Func<Task<T>> read)
    {
        var pacer = Current.Value;
        if (pacer is null) return await read().ConfigureAwait(false);
        var started = pacer._clock.Elapsed;
        bool Slow() => (pacer._clock.Elapsed - (pacer._lastStart > started ? pacer._lastStart : started)).TotalSeconds >= 5;
        try
        {
            var detail = await read().ConfigureAwait(false);
            pacer.Adjust(Slow(), false);
            return detail;
        }
        catch (OperationCanceledException) { throw; }
        // « Lecture refusée » is the answer of GLPI for this account and this ticket, not a portal that struggles. A private pack leaves
        // hundreds of them in a row: each one doubling the pause held the new tickets behind them for hours.
        catch (TicketReadDeniedException) { pacer.Adjust(Slow(), false); throw; }
        catch { pacer.Adjust(true, true); throw; }
    }

    private void Adjust(bool slow, bool failed)
    {
        _slowReads = slow ? _slowReads + 1 : 0;
        if (failed || _slowReads >= 2)
            _extraPause = Math.Min(30000, Math.Max(1000, _extraPause * 2));
        else if (!slow) _extraPause = _extraPause > 500 ? _extraPause / 2 : 0;
    }
    private async Task WaitAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this); ct.ThrowIfCancellationRequested();
            var gap = TimeSpan.FromMilliseconds(_options.DelayMilliseconds);
            if (_requests > 0 && _requests % _options.BatchSize == 0) gap += TimeSpan.FromSeconds(_options.BatchPauseSeconds);
            var remaining = _hasStarted ? gap - (_clock.Elapsed - _lastStart) : TimeSpan.Zero;
            var delay = (remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero) + TimeSpan.FromMilliseconds(_extraPause);
            if (delay > TimeSpan.Zero)
            {
                _progress?.Invoke(_requests, delay);
                var start = _clock.Elapsed;
                await Task.Delay(delay, ct).ConfigureAwait(false);
                _waited += _clock.Elapsed - start;
            }
            if (_verify is not null) await _verify(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested(); _lastStart = _clock.Elapsed; _hasStarted = true; _requests++;
            _progress?.Invoke(_requests, TimeSpan.Zero);
        }
        finally { _gate.Release(); }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; Current.Value = _previous;
        // Waiters are cancelled by their owning capture before the scope is disposed.
    }
}
