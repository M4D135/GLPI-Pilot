using System.Diagnostics;

namespace GlpiPilot.Core;

/// <summary>Only fixed phase names, counts and an exception type leave the bootstrap.
/// No runtime path, Windows identity, manifest content or conversation is retained.</summary>
internal sealed record RelaisKbzaPreparationSnapshot(string State, string Phase, long ElapsedMs,
    int CompletedFiles, int TotalFiles, long CopiedBytes, string ErrorType);

internal sealed class RelaisKbzaPreparation
{
    private readonly object _gate = new();
    private readonly Stopwatch _elapsed = new();
    private RelaisKbzaPreparationSnapshot _snapshot = new("idle", "not-started", 0, 0, 0, 0, "");

    internal RelaisKbzaPreparationSnapshot Snapshot
    {
        get { lock (_gate) return _snapshot with { ElapsedMs = _elapsed.ElapsedMilliseconds }; }
    }

    // Called only by the owner of the runtime preparation semaphore. A second
    // caller waiting for that owner cannot reset its progress or its deadline.
    internal void Start()
    {
        lock (_gate)
        {
            _elapsed.Restart();
            _snapshot = new("running", "inventory", 0, 0, 0, 0, "");
        }
    }

    internal void Inventory(int count)
    {
        lock (_gate) _snapshot = _snapshot with { TotalFiles = count };
    }

    internal void Phase(string phase, bool resetFiles = false)
    {
        lock (_gate) _snapshot = _snapshot with { Phase = phase,
            CompletedFiles = resetFiles ? 0 : _snapshot.CompletedFiles };
    }

    internal void FileCompleted(long copiedBytes = 0)
    {
        lock (_gate) _snapshot = _snapshot with { CompletedFiles = _snapshot.CompletedFiles + 1,
            CopiedBytes = _snapshot.CopiedBytes + copiedBytes };
    }

    internal void Ready()
    {
        lock (_gate)
        {
            _elapsed.Stop();
            _snapshot = _snapshot with { State = "ready", Phase = "ready", ElapsedMs = _elapsed.ElapsedMilliseconds };
        }
    }

    internal void Failed(Exception error, bool callerCancelled)
    {
        lock (_gate)
        {
            _elapsed.Stop();
            var state = error is OperationCanceledException ? callerCancelled ? "cancelled" : "timeout"
                : error is TimeoutException ? "timeout" : "failed";
            _snapshot = _snapshot with { State = state, ElapsedMs = _elapsed.ElapsedMilliseconds,
                ErrorType = error.GetType().Name };
        }
    }
}
