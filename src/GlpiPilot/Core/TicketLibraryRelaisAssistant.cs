using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed record RelaisSolutionSource(string Key, TicketReference Ticket, string Title, string Section, DateTimeOffset? ReadAt,
    string ChunkKey, string ContentHash, string Excerpt);
public sealed record RelaisLocalAnswer(string Mode, string Message, IReadOnlyList<RelaisSolutionSource> Sources,
    string Answer = "", string Quote = "", string SourceKey = "");

public sealed partial class TicketLibraryStore
{
    // FTS ranks individual matches. Bound the evidence window before deserializing
    // documents, keeping even a common term on a large installation a disk query.
    internal Task<List<string>> RelaisCandidateKeysAsync(string installation, string query, CancellationToken ct, bool publicOnly = false) => Run(c =>
    {
        using var command = Command(c, null, """
            WITH hits AS MATERIALIZED (
              SELECT c.ticket_key, f.rank AS score
              FROM ticket_library_fts f JOIN ticket_library_chunks c ON c.chunk_id=f.rowid
              JOIN ticket_library_tickets t ON t.ticket_key=c.ticket_key
              WHERE ticket_library_fts MATCH $query AND t.installation=$installation
                AND t.status_code IN (5,6) AND t.details_current=1 AND t.detail_complete=1
                AND ($publicOnly=0 OR json_extract(c.citation_json,'$.isPublicSolution')=1)
                AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
              ORDER BY f.rank LIMIT 512
            )
            SELECT ticket_key FROM hits GROUP BY ticket_key ORDER BY MIN(score),ticket_key LIMIT 24
            """, ("$query", TicketLibraryResolutionService.RelaisFts(query)), ("$installation", installation), ("$publicOnly", publicOnly));
        // Microsoft.Data.Sqlite's SqliteCommand.Cancel is a no-op. Interrupt the
        // live native statement so a common term on a large index can be stopped.
        using var registration = ct.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        try
        {
            ct.ThrowIfCancellationRequested();
            using var reader = command.ExecuteReader();
            var keys = new List<string>();
            while (reader.Read()) { ct.ThrowIfCancellationRequested(); keys.Add(reader.GetString(0)); }
            return keys;
        }
        catch (SqliteException error) when (error.SqliteErrorCode == SQLitePCL.raw.SQLITE_INTERRUPT && ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
    }, ct);

    // Every source that influenced the model must still be selected and confirmed
    // in the same SQLite snapshot, including sources omitted from its final reply.
    internal Task<bool> RelaisSourcesCurrentAsync(string installation, IReadOnlyList<RelaisSolutionSource> sources, CancellationToken ct, bool publicOnly = false) => Run(c =>
    {
        using var tx = c.BeginTransaction(deferred: true);
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            using var command = Command(c, tx, """
                SELECT 1 FROM ticket_library_tickets t JOIN ticket_library_chunks c ON c.ticket_key=t.ticket_key
                WHERE t.ticket_key=$key AND t.installation=$installation AND t.content_hash=$hash
                  AND t.status_code IN (5,6) AND t.details_current=1 AND t.detail_complete=1
                  AND json_extract(t.document_json,'$.confirmedContentHash')=$hash
                  AND json_extract(t.document_json,'$.confirmationPending')=0
                  AND length(json_extract(t.document_json,'$.confirmationId'))=32
                  AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
                  AND json_extract(c.citation_json,'$.chunkKey')=$chunk
                  AND ($publicOnly=0 OR json_extract(c.citation_json,'$.isPublicSolution')=1)
                  AND json_extract(c.citation_json,'$.isSolution')=1 AND substr(c.body,1,length($text))=$text
                LIMIT 1
                """, ("$key", source.Key), ("$installation", installation), ("$hash", source.ContentHash),
                ("$chunk", source.ChunkKey), ("$text", source.Excerpt), ("$publicOnly", publicOnly));
            if (command.ExecuteScalar() is null) return false;
        }
        tx.Commit(); return true;
    }, ct);
}

public static class TicketLibraryRelaisAssistant
{
    internal static async Task<RelaisLocalAnswer> AskAsync(TicketLibraryStore store, string installation, string question, string previous,
        Func<string, CancellationToken, Task<string>>? generate, CancellationToken ct, bool publicOnly = false)
    {
        if (string.IsNullOrWhiteSpace(installation)) throw new InvalidDataException("Choisissez une installation GLPI.");
        if (string.IsNullOrWhiteSpace(question) || question.Length > 600 || previous.Length > 600)
            throw new InvalidDataException("Saisissez une question de 1 à 600 caractères.");
        var terms = TicketLibraryResolutionService.RelaisTerms(question + " " + previous);
        if (terms.Length == 0) return new("empty", "Précisez le symptôme, le logiciel ou le code d’erreur.", []);
        var keys = await store.RelaisCandidateKeysAsync(installation, terms, ct, publicOnly).ConfigureAwait(false);
        var match = TicketLibraryResolutionService.RelaisFts(terms);
        var candidates = new List<(int Score, RelaisSolutionSource Source)>();
        // bm25 favours a short chunk repeating one term. Score every key the SQL
        // window returned (at most 24) so relevance, not FTS rank, picks the three.
        foreach (var key in keys)
        {
            var evidence = await store.ReadResolutionEvidenceAsync(key, terms, ct, publicOnly, match).ConfigureAwait(false);
            if (evidence is null || evidence.Ticket.Installation != installation || evidence.Ticket.Conflicts > 0) continue;
            var score = TicketLibraryResolutionService.RelaisRelevance(evidence, terms);
            if (score == 0) continue;
            var citation = evidence.Citations.FirstOrDefault(c => c.Current && c.IsSolution && (!publicOnly || c.IsPublicSolution) && !string.IsNullOrWhiteSpace(c.Excerpt));
            if (citation is null) continue;
            candidates.Add((score, new(key, evidence.Ticket.Ticket, publicOnly ? "Solution publiée" : evidence.Ticket.Title, citation.Section, citation.ObservedAt,
                citation.ChunkKey, citation.ContentHash, Utf8Prefix(citation.Excerpt, 850, BrowserService.RelaisEvidenceCharacters))));
        }
        var sources = candidates.OrderByDescending(c => c.Score).Take(3).Select(c => c.Source).ToList();
        if (sources.Count == 0) return new("empty", "Aucune solution confirmée ne correspond aux termes recherchés dans cette bibliothèque. Précisez le symptôme ou collectez les fiches détaillées.", []);
        var result = new RelaisLocalAnswer("sources", "Solutions consignées dans les tickets résolus ou clos.", sources);
        if (!await store.RelaisSourcesCurrentAsync(installation, sources, ct, publicOnly).ConfigureAwait(false)) return Changed();
        if (generate is not null)
        {
            var input = JsonSerializer.Serialize(new { question, question_precedente = previous,
                sources = sources.Select((s, i) => new { id = "S" + (i + 1), titre = Utf8Prefix(s.Title, 160), solution = s.Excerpt }) },
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All) });
            try
            {
                var response = await generate(input, ct).ConfigureAwait(false);
                result = VerifiedAnswer(response, sources) ?? result with { Message = "La réponse du modèle n’a pas de citation vérifiable. Voici les solutions consignées." };
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
            { result = result with { Message = "Le moteur local n’a pas terminé la réponse. Les solutions consignées restent disponibles." }; }
            ct.ThrowIfCancellationRequested();
            if (!await store.RelaisSourcesCurrentAsync(installation, sources, ct, publicOnly).ConfigureAwait(false)) return Changed();
        }
        return result;
    }

    private static RelaisLocalAnswer Changed() => new("changed", "Les tickets ont changé pendant la recherche. Posez de nouveau la question pour lire leur dernière version.", []);

    // The optional UTF-16 bound keeps a cached excerpt inside the live read window,
    // so the whole excerpt, not one sentence of it, can be corroborated in GLPI.
    internal static string Utf8Prefix(string text, int limit, int characters = int.MaxValue)
    {
        var length = 0; var bytes = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > limit || length + rune.Utf16SequenceLength > characters) break;
            length += rune.Utf16SequenceLength;
        }
        return text[..length];
    }

    internal static RelaisLocalAnswer? VerifiedAnswer(string output, IReadOnlyList<RelaisSolutionSource> sources)
    {
        var first = output.IndexOf('{'); var last = output.LastIndexOf('}');
        if (first < 0 || last < first || last - first > 8192) return null;
        try
        {
            using var json = JsonDocument.Parse(output[first..(last + 1)], new() { MaxDepth = 4 });
            var value = json.RootElement;
            string Field(string name) => value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString()!.Trim() : "";
            var id = Field("source"); var answer = Field("answer"); var quote = Field("quote");
            if (id.Length != 2 || id[0] != 'S' || id[1] < '1' || id[1] >= '1' + sources.Count
                || answer.Length is < 2 or > 1000 || quote.Length is < 8 or > 1000) return null;
            var source = sources[id[1] - '1'];
            var verified = ResolveQuote(source.Excerpt, quote);
            return verified is null ? null : new("model", "Proposition du modèle local à partir d’une solution consignée.",
                sources, answer, verified, source.Key);
        }
        catch (JsonException) { return null; }
    }

    // Text cited from the cache must still be visible in the live GLPI evidence.
    // A whitespace reflow returns the exact slice displayed by GLPI, never the cache.
    internal static string CorroboratedExcerpt(string cached, IReadOnlyList<string> visible)
    {
        var excerpt = cached.Trim();
        if (visible.Any(text => text.Contains(excerpt, StringComparison.Ordinal))) return excerpt;
        if (visible.Select(text => ResolveQuote(text, excerpt)).FirstOrDefault(slice => slice is not null) is { } shown) return shown;
        return excerpt.Split(new[] { ". ", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(sentence => sentence.Length >= 20 && visible.Any(text => text.Contains(sentence, StringComparison.Ordinal))) ?? "";
    }

    // Same quotation contract as Relais server/quote-match.mjs. First require a
    // unique exact occurrence, then allow whitespace reflow and return the original slice.
    internal static string? ResolveQuote(string source, string quote)
    {
        var first = source.IndexOf(quote, StringComparison.Ordinal);
        if (first >= 0) return source.IndexOf(quote, first + 1, StringComparison.Ordinal) < 0 ? quote : null;
        // A boundary table converts positions in the whitespace-collapsed text
        // back into original UTF-16 offsets, including overlapping matches.
        static string Fold(string text, List<int>? boundaries)
        {
            var folded = new StringBuilder(text.Length);
            for (var index = 0; index < text.Length;)
            {
                boundaries?.Add(index);
                if (char.IsWhiteSpace(text[index]))
                {
                    folded.Append(' ');
                    do { index++; } while (index < text.Length && char.IsWhiteSpace(text[index]));
                }
                else folded.Append(text[index++]);
            }
            boundaries?.Add(text.Length);
            return folded.ToString();
        }
        var offsets = new List<int>(source.Length + 1);
        var foldedSource = Fold(source, offsets);
        var foldedQuote = Fold(quote.Trim(), null);
        if (foldedQuote.Length == 0) return null;
        first = foldedSource.IndexOf(foldedQuote, StringComparison.Ordinal);
        return first >= 0 && foldedSource.IndexOf(foldedQuote, first + 1, StringComparison.Ordinal) < 0
            ? source[offsets[first]..offsets[first + foldedQuote.Length]] : null;
    }
}
