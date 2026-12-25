namespace GlpiPilot.Core;

/// <summary>Gives each solved ticket, and each sheet that did not ship with its own, the vector the search by meaning compares. It works in the
/// background a few texts at a time, stops at once when a question arrives and goes on after the answer. The search uses what is ready.</summary>
internal sealed class RelaisVectorIndex(Func<TicketLibraryStore> store, Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>> vectors)
{
    internal const int Batch = 8;
    private readonly object _gate = new();
    private CancellationTokenSource? _work;
    private int _pauses, _packPauses;
    private bool _wanted, _closed;
    private bool _observed;
    private string _problem = "";

    /// <summary>The solved tickets that have their vector, out of those that should. Both are zero before the first reading.</summary>
    internal int Ready { get; private set; }
    internal int Total { get; private set; }
    internal bool Working { get { lock (_gate) return _work is not null; } }
    internal bool Paused { get { lock (_gate) return _pauses > 0; } }
    internal bool PausedForPack { get { lock (_gate) return _packPauses > 0; } }
    internal bool Observed { get { lock (_gate) return _observed; } }
    /// <summary>A bounded, non-sensitive reason why indexing stopped. The next wake retries it.</summary>
    internal string Problem { get { lock (_gate) return _problem; } }
    /// <summary>Told each time the progress changes.</summary>
    internal event Action? Changed;
    internal Func<IReadOnlyList<RelaisSheet>> Sheets { private get; init; } = () => RelaisSheets.All;

    /// <summary>Starts, or goes over the tickets once more when they have changed meanwhile.</summary>
    internal void Wake()
    {
        CancellationTokenSource work;
        lock (_gate)
        {
            _wanted = true;
            if (_closed || _pauses > 0 || _work is not null) return;
            work = _work = new();
            _problem = "";
        }
        Tell();
        _ = Task.Run(() => RunAsync(work.Token));
    }

    /// <summary>Stops until the returned object is disposed.</summary>
    internal IDisposable Pause(bool forPack = false)
    {
        var held = new Held(this, forPack);
        CancellationTokenSource? work;
        lock (_gate)
        {
            _pauses++;
            if (forPack) _packPauses++;
            work = _work;
        }
        try
        {
            work?.Cancel();
            Tell();
            return held;
        }
        catch { held.Dispose(); throw; }
    }

    /// <summary>Stops for good.</summary>
    internal void Close()
    {
        CancellationTokenSource? work;
        lock (_gate) { _closed = true; work = _work; }
        work?.Cancel();
    }

    private sealed class Held(RelaisVectorIndex index, bool forPack) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 1) return;
            bool wake;
            lock (index._gate)
            {
                if (forPack) index._packPauses--;
                wake = --index._pauses == 0 && index._wanted;
            }
            index.Tell();
            if (wake) index.Wake();
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                lock (_gate) { if (!_wanted) break; _wanted = false; }
                if (!await PassAsync(ct).ConfigureAwait(false)) break;
            }
        }
        catch (OperationCanceledException) { lock (_gate) _wanted = true; }
        // A locked database or a stopped engine: the search goes on with what is ready, and the next wake tries again.
        catch (Exception) { lock (_gate) _problem = "failed"; }
        finally
        {
            bool again;
            lock (_gate) { _work = null; again = _wanted && !_closed && _pauses == 0; }
            Tell();
            if (again) Wake();
        }
    }

    // One reading of everything that has no current vector. False without anything to make vectors with.
    private async Task<bool> PassAsync(CancellationToken ct)
    {
        var library = store();
        var counts = await library.RefreshVectorQueueAsync(ct).ConfigureAwait(false);
        lock (_gate) _observed = true;
        Report(counts.Ready, counts.Total);
        var known = await library.RelaisSheetVectorsAsync(RelaisVectors.Model, ct).ConfigureAwait(false);
        foreach (var batch in Sheets().Where(s => known.GetValueOrDefault(s.Key)?.ContentHash != s.ContentHash).Chunk(Batch))
            if (!await KeepAsync(library, batch.Select(s => (s.Key, false, s.ContentHash, s.VectorText)).ToList(), ct).ConfigureAwait(false)) return false;
        // A page is bounded independently of corpus size. A source may have
        // changed since selection, so check the hash again before inference.
        for (int audience = 0; audience <= 2; audience++)
        {
            long before = long.MaxValue;
            while (true)
            {
                var page = await library.NextVectorJobsAsync(audience, before, ct).ConfigureAwait(false);
                if (page.Count == 0) break;
                before = page[^1].Position;
                foreach (var batch in page.Chunk(Batch))
                {
                    if (audience == 2)
                    {
                        if (!await DescribeAsync(library, batch, ct).ConfigureAwait(false)) return false;
                        continue;
                    }
                    var published = audience == 1;
                    var texts = new List<(string Source, bool Published, string Hash, string Text)>();
                    foreach (var group in batch.GroupBy(w => w.Installation))
                    {
                        var hashes = group.ToDictionary(w => w.Key, w => w.Hash, StringComparer.Ordinal);
                        var tickets = await library.RelaisTicketsAsync(group.Key, hashes.Keys.ToList(), ct).ConfigureAwait(false);
                        foreach (var (document, solutions) in tickets)
                        {
                            if (hashes.GetValueOrDefault(document.Key) != document.ContentHash ||
                                published && !solutions.Any(s => s.IsPublicSolution && s.IsSolution)) continue;
                            texts.Add((document.Key, published, document.ContentHash, RelaisVectors.Text(document, solutions, published)));
                        }
                    }
                    if (texts.Count > 0 && !await KeepAsync(library, texts, ct).ConfigureAwait(false)) return false;
                    if (!published) Report(Ready + texts.Count, Total - (batch.Length - texts.Count));
                }
            }
        }
        return true;
    }

    private async Task<bool> DescribeAsync(TicketLibraryStore library, RelaisVectorJob[] batch, CancellationToken ct)
    {
        var rows = new List<(string Source, string Hash, string Text)>();
        foreach (var job in batch)
            if (await library.GetAsync(job.Key, ct).ConfigureAwait(false) is { Conflicts: 0, DetailComplete: true } document
                && document.ContentHash == job.Hash && TicketLibraryRules.IsContentConfirmed(document))
                rows.Add((job.Key, job.Hash, RelaisVectors.Text(document.Seed.Title, "", RelaisTicketView.Description(document), "")));
        if (rows.Count == 0) return true;
        if (await MakeAsync(rows.Select(r => r.Text).ToList(), ct).ConfigureAwait(false) is not { } made) return false;
        await library.RelaisSaveDescriptionsAsync(RelaisVectors.Model, rows.Select((r, i) =>
            new RelaisVectorRow(r.Source, false, r.Hash, made[i])).ToList(), CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    private async Task<byte[][]?> MakeAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (await vectors(texts, ct).ConfigureAwait(false) is { } made && made.Length == texts.Count
            && made.All(vector => vector is { Length: > 0 } && vector.Length == made[0].Length)) return made;
        // The engine can return no vectors when interrupted. RunAsync must queue the interrupted pass again.
        ct.ThrowIfCancellationRequested();
        lock (_gate) _problem = "unavailable";
        return null;
    }

    private async Task<bool> KeepAsync(TicketLibraryStore library, List<(string Source, bool Published, string Hash, string Text)> texts, CancellationToken ct)
    {
        if (await MakeAsync(texts.Select(t => t.Text).ToList(), ct).ConfigureAwait(false) is not { } made) return false;
        // What is made is kept, even when a question arrives now.
        await library.RelaisSaveVectorsAsync(RelaisVectors.Model, texts.Select((t, i) => new RelaisVectorRow(t.Source, t.Published, t.Hash, made[i])).ToList(), CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    private void Report(int ready, int total)
    {
        (Ready, Total) = (ready, total);
        Tell();
    }

    // Whoever shows the progress never stops the reading.
    private void Tell()
    {
        try { Changed?.Invoke(); }
        catch (Exception) { }
    }
}
