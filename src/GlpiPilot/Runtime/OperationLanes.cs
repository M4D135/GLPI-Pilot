namespace GlpiPilot.Runtime;

internal enum OperationLane
{
    /// <summary>Runs alone. Everything that is not named elsewhere.</summary>
    Exclusive,
    /// <summary>Runs one at a time, and also beside a question.</summary>
    Beside,
    /// <summary>A question to the assistant: one at a time, for as long as it takes.</summary>
    Question
}

/// <summary>
/// Admits the operations of a session. Without a question the order is the order of arrival, one operation at a time.
/// During a question the operations of <see cref="OperationLane.Beside"/> go on, still one at a time, and may pass those that wait for its end.
/// </summary>
internal sealed class OperationLanes
{
    private sealed class Waiter(OperationLane lane, bool barrier)
    {
        internal OperationLane Lane => lane;
        internal bool Barrier => barrier;
        internal TaskCompletionSource Admitted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly object _gate = new();
    private readonly LinkedList<Waiter> _waiting = new();
    private OperationLane? _running;
    private bool _question;

    /// <param name="barrier">Nothing passes this operation while it waits: it is about to replace the session the others would read.</param>
    internal Task EnterAsync(OperationLane lane, bool barrier, CancellationToken ct)
    {
        var waiter = new Waiter(lane, barrier);
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            _waiting.AddLast(waiter);
            Admit();
        }
        return waiter.Admitted.Task.IsCompletedSuccessfully ? Task.CompletedTask : WaitAsync(waiter, ct);
    }

    internal void Leave(OperationLane lane)
    {
        lock (_gate)
        {
            if (lane == OperationLane.Question) _question = false; else _running = null;
            Admit();
        }
    }

    /// <summary>
    /// Gives a question the turn of the short operations while it changes a document they also change. An exclusive operation
    /// already has that turn. The question goes first: what waits in front of it may be waiting for its end.
    /// </summary>
    internal async Task<IDisposable?> JoinAsync(CancellationToken ct)
    {
        var waiter = new Waiter(OperationLane.Beside, false);
        lock (_gate)
        {
            if (_running == OperationLane.Exclusive) return null;
            ct.ThrowIfCancellationRequested();
            _waiting.AddFirst(waiter);
            Admit();
        }
        await WaitAsync(waiter, ct).ConfigureAwait(false);
        return new Turn(this);
    }

    private sealed class Turn(OperationLanes lanes) : IDisposable
    {
        public void Dispose() => lanes.Leave(OperationLane.Beside);
    }

    private async Task WaitAsync(Waiter waiter, CancellationToken ct)
    {
        using var abandon = ct.UnsafeRegister(_ =>
        {
            lock (_gate)
            {
                if (!_waiting.Remove(waiter)) return;
                waiter.Admitted.TrySetCanceled(ct);
                Admit();
            }
        }, null);
        await waiter.Admitted.Task.ConfigureAwait(false);
    }

    private void Admit()
    {
        for (var node = _waiting.First; node is not null;)
        {
            var next = node.Next; var waiter = node.Value;
            if (CanStart(waiter.Lane))
            {
                if (waiter.Lane == OperationLane.Question) _question = true; else _running = waiter.Lane;
                _waiting.Remove(node); waiter.Admitted.TrySetResult();
            }
            // Only a question lets others pass, and only those that do not wait for its end.
            else if (!_question || waiter.Barrier || waiter.Lane == OperationLane.Beside) return;
            node = next;
        }
    }

    private bool CanStart(OperationLane lane) => lane switch
    {
        OperationLane.Question => !_question && _running != OperationLane.Exclusive,
        OperationLane.Beside => _running is null,
        _ => _running is null && !_question
    };
}
