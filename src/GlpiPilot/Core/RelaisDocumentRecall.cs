using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>An exact passage of an imported document. Identifiers address the local store; no filesystem path is exposed.</summary>
public sealed record RelaisDocumentSource(string DocumentId, string PassageId, string Name, string Location,
    string DocumentHash, string ContentHash, string Excerpt)
{
    public string Provenance { get; init; } = "";
    public string Key => Prefix + PassageId;
    internal const string Prefix = "document:";
    internal string Label => Name + (Location.Length > 0 ? " · " + Location : "");
}

internal sealed record RelaisDocumentMatch(RelaisDocumentSource Source, double? Closeness = null, bool Lexical = false)
{
    internal bool Certain => Closeness >= RelaisThresholds.SheetTells || Lexical;
}

/// <summary>Documents explicitly imported on this workstation, searched by original words and ready BGE vectors.
/// Permission and enabled/hash checks apply again after every asynchronous read and before a response is accepted.</summary>
internal sealed class RelaisDocumentRecall(RelaisDocumentStore store, Func<bool>? allowed = null)
{
    private const int Page = 512, MaximumVectors = RelaisDocumentLimits.TotalPassages, MaximumPassage = 1200;
    private bool Allowed => allowed?.Invoke() ?? true;
    internal Action<string>? PassageRead { get; init; }

    internal async Task<bool> AnyAsync(CancellationToken ct) => Allowed
        && (await store.ListAsync(ct).ConfigureAwait(false)).Any(document => document.Enabled && document.PassageCount > 0) && Allowed;

    /// <summary>The passages found for a search. The reranker, when there is one, orders a wider pool of the same passages; whatever it
    /// answers, the search gives back what it always gave. It proves nothing: permission, hash and enabled checks apply again after it.</summary>
    internal async Task<IReadOnlyList<RelaisDocumentMatch>> SearchAsync(string words, byte[]? vector, CancellationToken ct,
        RelaisMeaningRun? meaning = null, int limit = 3, Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank = null)
    {
        var result = await SearchCoreAsync(words, vector, ct, meaning, limit, rank).ConfigureAwait(false);
        RelaisTurnFacts.Current?.Instrument("documents", result.Count);
        return result;
    }

    private async Task<IReadOnlyList<RelaisDocumentMatch>> SearchCoreAsync(string words, byte[]? vector, CancellationToken ct,
        RelaisMeaningRun? meaning = null, int limit = 3, Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank = null)
    {
        if (!Allowed || string.IsNullOrWhiteSpace(words)) return [];
        limit = Math.Clamp(limit, 1, 6);
        var lexical = await store.SearchAsync(words, 36, ct).ConfigureAwait(false);
        var sources = lexical.ToDictionary(hit => hit.Passage.Id, Source, StringComparer.Ordinal);
        var byMeaning = new Dictionary<string, double>(StringComparer.Ordinal);
        var compared = new HashSet<string>(StringComparer.Ordinal);
        if (vector is { Length: > 0 })
        {
            for (int offset = 0; offset < MaximumVectors; offset += Page)
            {
                ct.ThrowIfCancellationRequested();
                if (!Allowed) return [];
                var rows = await store.VectorsAsync(RelaisVectors.Model, ct, offset, Page).ConfigureAwait(false);
                foreach (var row in rows)
                {
                    if (row.Vector.Length != vector.Length || !row.Vector.Any(value => value != 0)) continue;
                    compared.Add(row.DocumentId);
                    var near = RelaisVectors.Cosine(vector, row.Vector);
                    if (near < RelaisThresholds.Sheet) continue;
                    byMeaning[row.Passage.Id] = near;
                    sources[row.Passage.Id] = new(row.DocumentId, row.Passage.Id, row.DocumentName, row.Passage.Location,
                        row.DocumentHash, row.Passage.ContentHash, RelaisVectors.Cut(row.Passage.Text, MaximumPassage));
                }
                if (rows.Count < Page) break;
            }
            if (compared.Count > 0) meaning?.Documents(compared);
            else if (lexical.Count > 0) meaning?.Unavailable("Les passages documentaires trouvés ne disposent pas encore de vecteurs BGE utilisables.");
        }
        if (!Allowed) return [];
        var lexicalIds = lexical.Select(hit => hit.Passage.Id).ToHashSet(StringComparer.Ordinal);
        var wordsKnown = TicketLibraryResolutionService.RelaisContentWords(words).ToHashSet(StringComparer.Ordinal);
        bool StrongWords(RelaisDocumentSource source) => TicketLibraryResolutionService.RelaisContentWords(source.Name + " " + source.Excerpt)
            .Intersect(wordsKnown).Take(2).Count() >= Math.Min(2, wordsKnown.Count) && wordsKnown.Count > 0;
        async Task<List<RelaisDocumentMatch>> Pick(int keep)
        {
            var picked = new List<RelaisDocumentMatch>();
            foreach (var key in RelaisSearch.Fuse(lexical.Select(hit => hit.Passage.Id).ToList(),
                byMeaning.OrderByDescending(pair => pair.Value).Select(pair => pair.Key).ToList()))
            {
                ct.ThrowIfCancellationRequested();
                var source = sources[key];
                if (picked.Count(item => item.Source.DocumentId == source.DocumentId) >= 2 || !await CurrentAsync([source], ct).ConfigureAwait(false)) continue;
                var item = await store.GetAsync(source.DocumentId, ct).ConfigureAwait(false);
                if (item is null || !item.Enabled) continue;
                source = source with { Provenance = item.Provenance };
                picked.Add(new(source, byMeaning.TryGetValue(key, out var close) ? close : null, lexicalIds.Contains(key) && StrongWords(source)));
                if (picked.Count == keep) break;
            }
            return picked;
        }
        var pool = await Pick(rank is null ? limit : Math.Max(limit, RelaisThresholds.RerankPassages)).ConfigureAwait(false);
        // The reranker orders a wider pool of the same passages, the same number kept. Whatever it answers, the search gives back what it
        // always gave; a stopping of the caller is not a failure of the reranker.
        async Task<IReadOnlyList<RelaisDocumentMatch>?> Ordered(int keep, Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>> rank)
        {
            if (pool.Count == 0) return pool;
            float[]? scores;
            try
            {
                RelaisTurnFacts.DocumentRanking.Value = true;
                scores = await rank(RelaisVectors.Cut(words, RelaisSearch.RankedQuestion),
                    pool.Select(match => RelaisVectors.Cut(match.Source.Name + "\n" + match.Source.Excerpt, MaximumPassage)).ToList(), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { return null; }
            finally { RelaisTurnFacts.DocumentRanking.Value = false; }
            if (scores is null || scores.Length != pool.Count || scores.Any(score => !float.IsFinite(score))) return null;
            var ordered = pool.Select((match, index) => (Match: match, Score: scores[index], Rank: index))
                .OrderByDescending(item => item.Score).ThenBy(item => item.Rank).ToList();
            return ordered.Select(item => item.Match).Take(keep).ToList();
        }
        var picked = rank is null ? pool : await Ordered(limit, rank).ConfigureAwait(false) ?? pool.Take(limit).ToList();
        return Allowed ? picked : [];
    }

    internal async Task<RelaisDocumentSource?> ReadAsync(string key, CancellationToken ct)
    {
        if (!Allowed) return null;
        var id = key.StartsWith(RelaisDocumentSource.Prefix, StringComparison.Ordinal) ? key[RelaisDocumentSource.Prefix.Length..] : key;
        if (!Regex.IsMatch(id, @"\A[0-9a-f]{32}:[0-9]{5}\z", RegexOptions.CultureInvariant)) return null;
        var hit = await store.ReadPassageAsync(id, ct).ConfigureAwait(false);
        PassageRead?.Invoke(id);
        return hit is not null && Allowed ? Source(hit) : null;
    }

    internal async Task<bool> CurrentAsync(IEnumerable<RelaisDocumentSource> sources, CancellationToken ct)
    {
        foreach (var source in sources.DistinctBy(source => source.Key))
        {
            if (!Allowed) return false;
            var current = await store.CurrentAsync(source.DocumentId, source.DocumentHash, source.PassageId, source.ContentHash, ct).ConfigureAwait(false);
            PassageRead?.Invoke(source.PassageId);
            if (!current) return false;
        }
        return Allowed;
    }

    private static RelaisDocumentSource Source(RelaisDocumentHit hit) => new(hit.Document.Id, hit.Passage.Id, hit.Document.Name,
        hit.Passage.Location, hit.Document.ContentHash, hit.Passage.ContentHash, RelaisVectors.Cut(hit.Passage.Text, MaximumPassage)) { Provenance = hit.Document.Provenance };

    internal static string Piece(RelaisDocumentSource source) => "Document local · " + source.Label + "\nPassage original :\n" + source.Excerpt;
    internal static string Told(RelaisDocumentSource source) => "Le document « " + source.Name + " »" + (source.Location.Length > 0 ? " (" + source.Location + ")" : "");
    internal static RelaisLocalAnswer Changed() => new("changed", "Un document lu a été désactivé, retiré ou remplacé pendant la réponse. Posez de nouveau la question pour utiliser les sources actuelles.", []);

    internal static async Task<RelaisThread?> CurrentThreadAsync(RelaisTalk talk, RelaisThread? thread, bool publicOnly, CancellationToken ct)
    {
        foreach (var key in thread?.Cited.Where(key => key.StartsWith(RelaisDocumentSource.Prefix, StringComparison.Ordinal)) ?? [])
        {
            if (publicOnly || talk.Documents is null) return null;
            if (ReferenceEquals(thread, talk.CheckedThread)) return talk.Documents.Allowed ? thread : null;
            if (await talk.Documents.ReadAsync(key, ct).ConfigureAwait(false) is null) return null;
        }
        return thread;
    }
}
