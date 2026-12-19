using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed record RelaisSolutionSource(string Key, TicketReference Ticket, string Title, string Section, DateTimeOffset? ReadAt,
    string ChunkKey, string ContentHash, string Excerpt)
{
    public bool VerifiedSolution => Section != "Clôture administrative";
    public bool AdministrativeClosure => !VerifiedSolution;
    /// <summary>Last GLPI change of the ticket, shown as the date of its solution.</summary>
    public DateTimeOffset? SolvedAt { get; init; }
    /// <summary>The documented solution this ticket carries, as an index into <see cref="RelaisLocalAnswer.Points"/>.</summary>
    public int Group { get; init; }
}
/// <summary>One documented solution: the source quoted, the exact passage, and other tickets that record the same text. A sheet of the
/// application has no ticket: it is shown whole.</summary>
public sealed record RelaisLocalPoint(string SourceKey, string Quote, IReadOnlyList<string> Also)
{
    public RelaisSheetSource? Sheet { get; init; }
    public RelaisDocumentSource? Document { get; init; }
    public RelaisConversationSource? Conversation { get; init; }
}
public sealed record RelaisSheetSource(string Title, string Text);
/// <summary>A ticket that is listed, never cited: it speaks of the question without documenting how it was solved, or the model did not
/// keep it.</summary>
public sealed record RelaisTicketMention(string Key, TicketReference Ticket, string Title, DateTimeOffset? Date)
{
    public string State { get; init; } = "";
    public DateTimeOffset? Observed { get; init; }
    internal bool Open { get; init; }
    internal string ContentHash { get; init; } = "";
    public IReadOnlyList<RelaisMentionPassage> Passages { get; init; } = [];

    // Excerpts for inspecting this ticket. They are never sources or steps of the answer.
    internal RelaisTicketMention WithPassages(IReadOnlySet<string> terms, string solution, string observation, string section)
    {
        var passages = new List<RelaisMentionPassage>();
        void Add(string label, string text)
        {
            if (text.Length == 0 || terms.Count == 0) return;
            var excerpt = TicketLibraryRelaisAssistant.Passage(text, terms);
            if (TicketLibraryResolutionService.RelaisContentWords(excerpt).Any(terms.Contains) && !passages.Any(p => p.Texte == excerpt))
                passages.Add(new(label, excerpt));
        }
        Add("Rubrique Solution", solution);
        Add(section, observation);
        return this with { Passages = passages };
    }
}
public sealed record RelaisMentionPassage(string Section, string Texte);
/// <summary>A follow-up offered under an answer. <paramref name="Broad"/> asks for every solution, without clarification.</summary>
public sealed record RelaisSuggestion(string Label, string Question, bool Broad = false);
public sealed record RelaisLocalStep(string Label);
public sealed record RelaisLocalAnswer(string Mode, string Message, IReadOnlyList<RelaisSolutionSource> Sources)
{
    public IReadOnlyList<RelaisLocalPoint> Points { get; init; } = [];
    public IReadOnlyList<RelaisTicketMention> Similar { get; init; } = [];
    public int SimilarCount { get; init; }
    /// <summary>The tickets listed are the ones the question asks about, not others close to it.</summary>
    public bool Named { get; init; }
    public IReadOnlyList<RelaisSuggestion> Suggestions { get; init; } = [];
    public IReadOnlyList<RelaisLocalStep> Steps { get; init; } = [];
    public string StopReason { get; init; } = "";
    public int Examined { get; init; }
    /// <summary>For a reply without tickets: salutation, suite, or describe when the problem must be described.</summary>
    public string Talk { get; init; } = "";
    /// <summary>A message taken for conversation that strict evidence left unanswered: searching it as a question is offered.</summary>
    public bool Searchable { get; init; }
    /// <summary>What the application says before the answer.</summary>
    public string Notice { get; init; } = "";
    /// <summary>The mark shown with a reply the local model wrote on its own, without any ticket to back it.</summary>
    public string Mark { get; init; } = "";
    /// <summary>What a written answer names and no ticket read for it holds: exact slices of its message.</summary>
    public IReadOnlyList<string> Unverified { get; init; } = [];
    /// <summary>The exchange the next message may continue; null leaves the previous one as it was.</summary>
    public RelaisThread? Thread { get; init; }
    /// <summary>What the memory keeps about the question, shown above the answer.</summary>
    public IReadOnlyList<RelaisMemoryNote> Memory { get; init; } = [];
    /// <summary>Without the local model: the sheet of the application closest to the question, shown below the tickets.</summary>
    public RelaisSheetSource? Sheet { get; init; }
}

/// <summary>The conversation around a question: the previous exchange, given to the local model only and never stored.</summary>
internal sealed record RelaisTalk(RelaisThread? Thread = null)
{
    /// <summary>The local model that reads the message and writes the answer, and the text given as it grows.</summary>
    internal RelaisWriter? Write { get; init; }
    internal Action<string>? Written { get; init; }
    /// <summary>Under strict evidence a model that writes shows nothing while it writes: the steps of the passages found are shown
    /// first, as a model that does not write quotes them, and the answer then replaces them. Empty text removes what was shown.</summary>
    internal Action<string>? Early { get; init; }
    /// <summary>The model reads the message and does not write: the steps of the sources are shown as they are.</summary>
    internal bool Quotes { get; init; }
    /// <summary>The model says whether each ticket found is the problem asked about; otherwise the search decides alone.</summary>
    internal bool Reads { get; init; } = true;
    /// <summary>The person asked to search a message that the reading took for conversation: it is searched as a question.</summary>
    internal bool Search { get; init; }
    /// <summary>What a ticket reports counts as much as its title: « Impossible d'imprimer » is also the printer that its description says is
    /// offline. Only for a caller that gives the writer this description beside the extract, and keeps the tickets of the same breakdown.</summary>
    internal bool Reported { get; init; }
    /// <summary>The tickets whose solution this conversation already proposed, when it was not enough.</summary>
    internal IReadOnlyList<string> Tried { get; init; } = [];
    /// <summary>The vectors of texts, for the search by meaning; null where it is not possible.</summary>
    internal Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>>? Vectors { get; init; }
    /// <summary>The reranker of this request: the question, the passages in the order of the search, and one score per passage. Null
    /// for a measurement that excludes reranking. A failed ranking preserves the original order.</summary>
    internal Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? Rank { get; init; }
    /// <summary>The actual use of BGE for this request, shared by every search and every tool call.</summary>
    internal RelaisMeaningRun Meaning { get; init; } = new();
    /// <summary>The sheets of the application, unless they are not wanted.</summary>
    internal IReadOnlyList<RelaisSheet> Sheets { get; init; } = [];
    /// <summary>Explicitly imported local documents. Never provided to an end-user request.</summary>
    internal RelaisDocumentRecall? Documents { get; init; }
    internal RelaisThread? CheckedThread { get; init; }
    internal RelaisConversationArchive? Conversations { get; init; }
    internal IReadOnlyList<RelaisDocumentMatch> FoundDocuments { get; set; } = [];
    /// <summary>What the memory does to this question; null without it.</summary>
    internal RelaisRecall? Recall { get; init; }
    /// <summary>Where the assistant answers, cache, live or user: it words the replies prepared by the application.</summary>
    internal string Where { get; init; } = "cache";
    /// <summary>How this message is answered, in figures.</summary>
    internal RelaisFigures Figures { get; } = new();
}

public sealed partial class TicketLibraryStore
{
    internal Action<string>? RelaisRead { get; init; }
    private readonly object _relaisClosureGate = new();
    private readonly Dictionary<string, (string Stamp, RelaisClosures Closures, long Until)> _relaisClosures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Stamp, RelaisVocabulary Vocabulary)> _relaisVocabulary = new(StringComparer.Ordinal);

    // The (installation, status_code, ticket_key) index answers this without loading any
    // ticket bodies. A library of historical resolutions needs no second full-text pass.
    internal Task<bool> HasActiveReportsAsync(string installation, CancellationToken ct) => Run(c =>
    {
        using var command = Command(c, null, """
            SELECT 1 FROM ticket_library_tickets
            WHERE installation=$site AND status_code BETWEEN 1 AND 4 AND details_current=1 AND detail_complete=1 LIMIT 1
            """, ("$site", installation));
        return command.ExecuteScalar() is not null;
    }, ct);

    // FTS ranks individual fragments: a ticket is worth what its fragments are together. Bound the evidence window before
    // deserializing documents, keeping even a common term on a large installation a disk query.
    internal Task<List<string>> RelaisCandidateKeysAsync(string installation, string match, CancellationToken ct, bool publicOnly = false, int limit = 60) => Run(c =>
    {
        using var command = Command(c, null, """
            WITH hits AS MATERIALIZED (
              SELECT c.ticket_key, f.rank AS score
              FROM ticket_library_fts f CROSS JOIN ticket_library_chunks c ON c.chunk_id=f.rowid
              CROSS JOIN ticket_library_tickets t INDEXED BY ticket_library_tickets_state ON t.ticket_key=c.ticket_key
              WHERE ticket_library_fts MATCH $query AND t.installation=$installation
                AND t.status_code IN (5,6) AND t.details_current=1 AND t.detail_complete=1
                AND ($publicOnly=0 OR json_extract(c.citation_json,'$.isPublicSolution')=1)
                AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
              ORDER BY f.rank LIMIT 2000
            )
            SELECT ticket_key FROM hits GROUP BY ticket_key ORDER BY SUM(score),ticket_key LIMIT $limit
            """, ("$query", match), ("$installation", installation), ("$publicOnly", publicOnly), ("$limit", limit));
        return Interruptible(c, ct, () =>
        {
            using var reader = command.ExecuteReader();
            var keys = new List<string>();
            while (reader.Read()) { ct.ThrowIfCancellationRequested(); keys.Add(reader.GetString(0)); }
            return keys;
        });
    }, ct);

    // Microsoft.Data.Sqlite's SqliteCommand.Cancel is a no-op. Interrupt the
    // live native statement so a common term on a large index can be stopped.
    private static T Interruptible<T>(SqliteConnection c, CancellationToken ct, Func<T> read)
    {
        using var registration = ct.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        try { ct.ThrowIfCancellationRequested(); return read(); }
        catch (SqliteException error) when (error.SqliteErrorCode == SQLitePCL.raw.SQLITE_INTERRUPT && ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
    }

    /// <summary>The whole confirmed document of each candidate, with its solution fragments, in one snapshot.</summary>
    internal Task<List<(TicketLibraryDocument Document, List<TicketLibraryCitation> Solutions)>> RelaisTicketsAsync(string installation, IReadOnlyList<string> keys, CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction(deferred: true);
        var tickets = new List<(TicketLibraryDocument, List<TicketLibraryCitation>)>();
        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            var document = Read(c, tx, key);
            RelaisRead?.Invoke(nameof(RelaisTicketsAsync));
            if (!TicketLibraryResolutionService.Eligible(document) || document!.Installation != installation || document.Conflicts > 0) continue;
            var solutions = new List<TicketLibraryCitation>();
            var history = TicketLibraryHistory.Read(document);
            using (var command = Command(c, tx, """
                SELECT citation_json FROM ticket_library_chunks WHERE ticket_key=$key AND (
                    json_extract(citation_json,'$.isSolution')=1 OR json_extract(citation_json,'$.isAdministrativeClosure')=1
                    OR ($history=1 AND (body GLOB 'Type: Suivi*' OR body GLOB 'Type: Tâche*')))
                ORDER BY json_extract(citation_json,'$.isSolution') DESC,chunk_id
                """, ("$key", key), ("$history", history.Any)))
            using (var reader = command.ExecuteReader())
                while (solutions.Count < 64 && reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    var json = reader.GetString(0);
                    if (json.Length > 65536) continue;
                    var citation = JsonSerializer.Deserialize<TicketLibraryCitation>(json, TicketLibraryRules.Json);
                    if (citation is null || citation.Key != document.Key || citation.ContentHash != document.ContentHash || citation.Ticket != document.Seed.Ticket
                        || citation.Url != document.Seed.Ticket.Url || citation.Excerpt.Length > TicketLibrarySearch.ChunkCharacters) continue;
                    TicketLibrarySearch.RecheckSolution(document, citation);
                    if (!history.Classify(citation, bodyOnly: true) && !citation.IsSolution && !citation.IsAdministrativeClosure) continue;
                    citation.Current = true; solutions.Add(citation);
                }
            tickets.Add((document, solutions));
        }
        tx.Commit();
        return tickets;
    }, ct);

    /// <summary>Closing habits learnt from the solutions of the installation. Learnt again only when its tickets change. A habit comes back on one
    /// ticket in two hundred: over a large library an even sample shows it, and serves for an hour whatever the synchronization adds meanwhile.
    /// Reading every solution took two minutes, at the first question and again after each ticket received.</summary>
    internal Task<RelaisClosures> RelaisClosuresAsync(string installation, CancellationToken ct) => Run(c =>
    {
        var stamp = RelaisStamp(c, installation);
        RelaisRead?.Invoke(nameof(RelaisClosuresAsync));
        lock (_relaisClosureGate)
            if (_relaisClosures.TryGetValue(installation, out var known) && (known.Stamp == stamp || Environment.TickCount64 < known.Until)) return known.Closures;
        var (closures, sampled) = Interruptible(c, ct, () =>
        {
            using var tx = c.BeginTransaction(deferred: true);
            var sample = ClosureSample(c, tx, installation, ct);
            var learnt = RelaisClosures.Learn(ReadSolutionTexts(c, tx, installation, ct, sample), ct);
            tx.Commit();
            return (learnt, sample is not null);
        });
        lock (_relaisClosureGate)
        {
            if (_relaisClosures.Count >= 8) _relaisClosures.Clear();
            _relaisClosures[installation] = (stamp, closures, sampled ? Environment.TickCount64 + 3_600_000 : 0);
        }
        return closures;
    }, ct);

    // Runs of neighbours, evenly spread from the oldest solved ticket to the newest: neighbours lie together on the disk, and a habit of
    // some years only is met too. Null reads them all.
    internal const int ClosureTickets = 4000, ClosureRun = 250;

    private static string? ClosureSample(SqliteConnection c, SqliteTransaction tx, string installation, CancellationToken ct)
    {
        var solved = new List<long>();
        using (var command = Command(c, tx, "SELECT t.rowid FROM " + StateSql + " WHERE t.installation=$installation AND t.status_code IN (5,6) " +
            "AND t.details_current=1 AND t.detail_complete=1", ("$installation", installation)))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) { ct.ThrowIfCancellationRequested(); solved.Add(reader.GetInt64(0)); }
        if (solved.Count <= ClosureTickets) return null;
        solved.Sort();
        const int runs = ClosureTickets / ClosureRun;
        return "[" + string.Join(',', Enumerable.Range(0, runs)
            .SelectMany(run => solved.GetRange((int)((long)(solved.Count - ClosureRun) * run / (runs - 1)), ClosureRun))) + "]";
    }

    /// <summary>Words repeated across the installation's tickets, and their categories. Learnt again only when its tickets change.</summary>
    internal Task<RelaisVocabulary> RelaisVocabularyAsync(string installation, CancellationToken ct) => Run(c =>
    {
        var stamp = RelaisStamp(c, installation);
        lock (_relaisClosureGate)
            if (_relaisVocabulary.TryGetValue(installation, out var known) && known.Stamp == stamp) return known.Vocabulary;
        using var command = Command(c, null, """
            WITH recent AS MATERIALIZED (
              SELECT rowid AS position FROM ticket_library_tickets INDEXED BY ticket_library_tickets_state
              WHERE installation=$installation AND status_code IN (5,6) AND details_current=1 AND detail_complete=1
              ORDER BY rowid DESC LIMIT $sample
            )
            SELECT t.ticket_key, t.title, COALESCE(json_extract(t.seed_json,'$.category'),'') AS category, c.body
            FROM recent r CROSS JOIN ticket_library_tickets t ON t.rowid=r.position
            CROSS JOIN ticket_library_chunks c ON c.ticket_key=t.ticket_key ORDER BY c.chunk_id
            """, ("$installation", installation), ("$sample", RelaisVocabulary.Sample));
        var vocabulary = Interruptible(c, ct, () =>
        {
            var rows = new List<(string, string, string, string)>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) { ct.ThrowIfCancellationRequested(); rows.Add((reader.GetString(0), reader.GetString(1), Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "", reader.GetString(3))); }
            return RelaisVocabulary.Learn(rows, ct);
        });
        lock (_relaisClosureGate)
        {
            if (_relaisVocabulary.Count >= 8) _relaisVocabulary.Clear();
            _relaisVocabulary[installation] = (stamp, vocabulary);
        }
        return vocabulary;
    }, ct);

    // A generation per installation avoids hashing every solved ticket before
    // every question. Invalidate both sides of a change, including withdrawal,
    // a move between sites, and swaps that keep the same counts and revisions.
    private const string RelaisGenerationSchemaSql = """
        CREATE TABLE IF NOT EXISTS relais_learning_generation(installation TEXT PRIMARY KEY,stamp TEXT NOT NULL);
        CREATE TRIGGER IF NOT EXISTS relais_learning_added AFTER INSERT ON ticket_library_tickets
        WHEN NEW.status_code IN (5,6) AND NEW.details_current=1 AND NEW.detail_complete=1 BEGIN
            INSERT INTO relais_learning_generation VALUES(NEW.installation,hex(randomblob(16)))
                ON CONFLICT(installation) DO UPDATE SET stamp=excluded.stamp;
        END;
        CREATE TRIGGER IF NOT EXISTS relais_learning_removed AFTER DELETE ON ticket_library_tickets
        WHEN OLD.status_code IN (5,6) AND OLD.details_current=1 AND OLD.detail_complete=1 BEGIN
            INSERT INTO relais_learning_generation VALUES(OLD.installation,hex(randomblob(16)))
                ON CONFLICT(installation) DO UPDATE SET stamp=excluded.stamp;
        END;
        CREATE TRIGGER IF NOT EXISTS relais_learning_updated AFTER UPDATE ON ticket_library_tickets
        WHEN (OLD.status_code IN (5,6) AND OLD.details_current=1 AND OLD.detail_complete=1)
          OR (NEW.status_code IN (5,6) AND NEW.details_current=1 AND NEW.detail_complete=1) BEGIN
            INSERT INTO relais_learning_generation VALUES(OLD.installation,hex(randomblob(16)))
                ON CONFLICT(installation) DO UPDATE SET stamp=excluded.stamp;
            INSERT INTO relais_learning_generation SELECT NEW.installation,hex(randomblob(16))
                WHERE NEW.installation<>OLD.installation ON CONFLICT(installation) DO UPDATE SET stamp=excluded.stamp;
        END;
        """;

    private static string RelaisStamp(SqliteConnection c, string installation)
    {
        using var command = Command(c, null, "SELECT stamp FROM relais_learning_generation WHERE installation=$site", ("$site", installation));
        return command.ExecuteScalar() as string ?? "";
    }

    // The first fragment of every solution row of the installation's solved tickets, with the ticket title.
    internal static List<(string Ticket, string Title, string Text)> RelaisSolutionTexts(SqliteConnection c, string installation, CancellationToken ct)
        => Interruptible(c, ct, () => ReadSolutionTexts(c, null, installation, ct).ToList());

    // A sample was just read from the state index, in the same snapshot: asking each of its tickets again would read their whole documents.
    private static IEnumerable<(string Ticket, string Title, string Text)> ReadSolutionTexts(
        SqliteConnection c, SqliteTransaction? tx, string installation, CancellationToken ct, string? sample = null)
    {
        using var command = Command(c, tx, "SELECT t.ticket_key,t.title,c.body,json_extract(c.citation_json,'$.section'),json_extract(c.citation_json,'$.sectionKey'),json_extract(c.citation_json,'$.row') " +
            (sample is null ? "FROM ticket_library_tickets t JOIN ticket_library_chunks c ON c.ticket_key=t.ticket_key " +
                "WHERE t.installation=$installation AND t.status_code IN (5,6) AND t.details_current=1 AND t.detail_complete=1 "
            : "FROM json_each($sample) w CROSS JOIN ticket_library_tickets t ON t.rowid=w.value CROSS JOIN ticket_library_chunks c ON c.ticket_key=t.ticket_key " +
                "WHERE t.installation=$installation ") +
            "AND CASE WHEN json_valid(c.citation_json) THEN json_extract(c.citation_json,'$.isSolution')=1 ELSE 0 END ORDER BY c.chunk_id",
            ("$installation", installation), ("$sample", sample));
        var seen = new HashSet<(string Ticket, object Section, object Tab, object Row)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            var ticket = reader.GetString(0);
            if (!seen.Add((ticket, reader.GetValue(3), reader.GetValue(4), reader.GetValue(5)))) continue;
            var text = reader.GetString(2);
            if (!RelaisAdministrativeClosure.Only(text)) yield return (ticket, reader.GetString(1), text);
        }
    }

    // Every source that influenced the model must still be selected and confirmed
    // in the same SQLite snapshot, including sources omitted from its final reply.
    internal Task<bool> RelaisSourcesCurrentAsync(string installation, IReadOnlyList<RelaisSolutionSource> sources, CancellationToken ct, bool publicOnly = false) => Run(c =>
    {
        using var tx = c.BeginTransaction(deferred: true);
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            var origin = source.Section.Split(" · ", 2)[0];
            using var command = Command(c, tx, """
                SELECT c.citation_json FROM ticket_library_tickets t JOIN ticket_library_chunks c ON c.ticket_key=t.ticket_key
                WHERE t.ticket_key=$key AND t.installation=$installation AND t.content_hash=$hash
                  AND t.status_code IN (5,6) AND t.details_current=1 AND t.detail_complete=1
                  AND json_extract(t.document_json,'$.confirmedContentHash')=$hash
                  AND json_extract(t.document_json,'$.confirmationPending')=0
                  AND length(json_extract(t.document_json,'$.confirmationId'))=32
                  AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
                  AND json_extract(c.citation_json,'$.chunkKey')=$chunk
                  AND ($publicOnly=0 OR json_extract(c.citation_json,'$.isPublicSolution')=1)
                  AND (json_extract(c.citation_json,'$.isSolution')=1 OR ($publicOnly=0 AND (json_extract(c.citation_json,'$.isAdministrativeClosure')=1 OR $history=1)))
                  AND length($text)>0 AND instr(c.body,$text)>0
                LIMIT 1
                """, ("$key", source.Key), ("$installation", installation), ("$hash", source.ContentHash),
                ("$chunk", source.ChunkKey), ("$text", source.Excerpt), ("$publicOnly", publicOnly), ("$history", origin is "Suivi" or "Tâche"));
            if (command.ExecuteScalar() is not string json || json.Length > 65536 ||
                JsonSerializer.Deserialize<TicketLibraryCitation>(json, TicketLibraryRules.Json) is not { } citation) return false;
            if (citation.IsSolution && RelaisAdministrativeClosure.Only(citation.Excerpt))
            {
                if (Read(c, tx, source.Key) is not { } current) return false;
                TicketLibrarySearch.RecheckSolution(current, citation);
            }
            if (citation.IsAdministrativeClosure)
            {
                if (publicOnly || origin != "Clôture administrative") return false;
                continue;
            }
            if (citation.IsSolution) continue;
            if (publicOnly || Read(c, tx, source.Key) is not { } owner ||
                !TicketLibraryHistory.Read(owner).Classify(citation, bodyOnly: true) || citation.ResolutionOrigin != origin
                || !citation.Excerpt.Contains(source.Excerpt, StringComparison.Ordinal)) return false;
        }
        tx.Commit(); return true;
    }, ct);
}

public static class TicketLibraryRelaisAssistant
{
    private const int CandidateTickets = 60, MaximumPoints = 4, TicketsPerPoint = 3, SimilarShown = 5;

    /// <summary>Answers from the library alone. The local model, when there is one, reads the message and writes the answer from the
    /// solved tickets found (<see cref="RelaisAnswer"/>). Without it, or when it fails, the message is read by its words: courtesy, a
    /// message naming nothing to search and a question about the previous answer read no ticket. Otherwise candidates come from the
    /// search by words, and by meaning when it is possible, then each candidate is read whole: a solution counts only if it documents
    /// a fix, and a ticket is shown only if its title or the passage cited from it names the question. Documented solutions are
    /// grouped, ranked, and each one is quoted exactly.</summary>
    internal static async Task<RelaisLocalAnswer> AskAsync(TicketLibraryStore store, string installation, string question, string previous,
        CancellationToken ct, bool publicOnly = false, bool broad = false, Action<string>? progress = null, RelaisTalk? talk = null)
    {
        talk ??= new();
        talk.FoundDocuments = [];
        if (string.IsNullOrWhiteSpace(installation) && publicOnly)
            throw new InvalidDataException("L’installation GLPI de l’utilisateur n’est pas établie.");
        if (string.IsNullOrWhiteSpace(question) || question.Length > 600 || previous.Length > 600)
            throw new InvalidDataException("Saisissez une question de 1 à 600 caractères.");
        var currentThread = await RelaisDocumentRecall.CurrentThreadAsync(talk, talk.Thread, publicOnly, ct).ConfigureAwait(false);
        if (!ReferenceEquals(currentThread, talk.Thread)) talk = talk with { Thread = currentThread };
        if (talk.Write is not null && RelaisIncidentIntent.Clarification(question, currentThread is { IsOpen: false } || !string.IsNullOrWhiteSpace(previous)) is { } clarification)
        {
            RelaisJournal.Settled(RelaisMessage.Describe);
            return clarification;
        }
        // A follow-up on the ticket named just before stays on it, however it is worded.
        if (!publicOnly && RelaisChatPolicy.Current?.Audience != "user" && RelaisReading.ContinuedTicket(question, currentThread) is null
            && RelaisIncidentIntent.Query(question) is { } incidents)
        {
            RelaisJournal.Settled(RelaisIncidentIntent.Incident, incidents.Text);
            var excluded = incidents.AsksRemedy ? (currentThread?.Said ?? []).Concat(talk.Recall?.Failed ?? Enumerable.Empty<string>()).ToHashSet(StringComparer.Ordinal) : null;
            var answer = await RelaisIncidentIntent.FindAsync(store, installation, incidents, question, ct, talk.Rank, RelaisAnswer.Meaning(talk),
                RelaisAnswer.Remembered(RelaisAnswer.Confirmation(talk)), RelaisAnswer.Title(talk, question), excluded).ConfigureAwait(false);
            if (answer.Sources.Count > 0) talk.Figures.Retold(answer.Sources.Count, 0);
            return answer;
        }
        var steps = new List<RelaisLocalStep>();
        if (talk.Write is not null)
        {
            // Only the nested call can reuse this check. The caller may use the same talk again.
            var request = currentThread is not null && talk.Documents is not null ? talk with { CheckedThread = currentThread } : talk;
            try
            {
                var written = await RelaisAnswer.AskAsync(store, installation, question, request, publicOnly, ct, progress, broad).ConfigureAwait(false);
                return await SupplementAsync(written).ConfigureAwait(false);
            }
            catch (Exception error) when (RelaisAnswer.Failed(error))
            {
                ct.ThrowIfCancellationRequested();
                steps.Add(new("Le modèle local n’a pas répondu : les solutions sont citées telles quelles."));
                talk.Written?.Invoke("");
            }
        }
        if (RelaisConversationEvidence.Requested(question))
            return await RelaisConversationEvidence.SearchAsync(talk.Conversations, question, ct).ConfigureAwait(false);
        var found = await FindAsync(store, installation, question, previous, publicOnly, broad, talk, steps, ct, progress).ConfigureAwait(false);
        if (!publicOnly && found.Mode is not ("chat" or "describe" or "changed") && talk.FoundDocuments.Count > 0)
        {
            var documents = talk.FoundDocuments.Select(match => match.Source).ToList();
            if (!await talk.Documents!.CurrentAsync(documents, ct).ConfigureAwait(false)) return RelaisDocumentRecall.Changed();
            var documentPoints = documents.Select(source => new RelaisLocalPoint(source.Key,
                Passage(source.Excerpt, TicketLibraryResolutionService.RelaisContentWords(question).ToHashSet(StringComparer.Ordinal)), []) { Document = source });
            found = found with
            {
                Mode = "sources", Message = found.Points.Count == 0 ? "Voici les passages originaux des documents locaux qui correspondent à votre demande." : found.Message,
                Points = [.. found.Points, .. documentPoints], Steps = [.. found.Steps, new("Documents locaux : passages originaux cités, puis disponibilité et contenu revérifiés.")],
                StopReason = "Sources locales vérifiées.", Examined = found.Examined + documents.Count
            };
        }
        found = await SupplementAsync(found).ConfigureAwait(false);
        // Only an answer is continued: its lead and the solutions it quotes.
        return found.Mode is "chat" or "describe" or "changed" ? found : found with
        {
            Thread = RelaisThread.After(null, "", question, string.Join('\n', found.Points.Select((point, i) => $"{i + 1}. « {point.Quote} »").Prepend(found.Message)), found.Points.Select(p => p.SourceKey))
        };

        async Task<RelaisLocalAnswer> SupplementAsync(RelaisLocalAnswer answer)
        {
            if (publicOnly || talk.Where != "cache" || RelaisChatPolicy.Current?.Audience == "user" || answer.Named
                || answer.Mode is not ("sources" or "written" or "empty" or "advice" or "undocumented")
                || RelaisReading.ContinuedTicket(question, currentThread) is not null || RelaisTurnFacts.Exhausted
                || answer.Points.Any(p => p.Conversation is not null)) return answer;
            var leads = await RelaisIncidentIntent.LocalLeadsAsync(store, installation, question, ct, excluded: talk.Recall?.Failed).ConfigureAwait(false);
            if (leads.Count == 0) return answer;
            if (answer.Sources.Count > 0 && !await store.RelaisSourcesCurrentAsync(installation, answer.Sources, ct).ConfigureAwait(false)) return Changed();
            return WithActiveLeads(answer, leads);
        }
    }

    internal static bool ActiveDocument(TicketLibraryDocument document, string installation) =>
        !string.IsNullOrWhiteSpace(installation) && RelaisChatPolicy.Current?.Audience != "user"
        && document.Installation == installation && document.Seed.StatusCode is >= 1 and <= 4
        && document.DetailComplete && document.Conflicts == 0 && TicketLibraryRules.IsContentConfirmed(document)
        && LibraryCollectionScopePlanner.ParseStatusCode(document.Seed.Status) is not (5 or 6);

    internal static async Task<bool> CurrentLeadAsync(TicketLibraryStore store, string installation, RelaisTicketMention lead, CancellationToken ct)
    {
        var current = await store.GetAsync(lead.Key, ct).ConfigureAwait(false);
        return current is not null && ActiveDocument(current, installation) && current.ContentHash == lead.ContentHash
            && current.Seed.Ticket == lead.Ticket && current.Seed.Title == lead.Title && current.Seed.LastModifiedAt == lead.Date
            && current.Seed.ObservedAt == lead.Observed && (current.Seed.Status.Trim().Length == 0 || current.Seed.Status.Trim() == lead.State)
            && (LibraryCollectionScopePlanner.ParseStatusCode(lead.State) is not int code || code == current.Seed.StatusCode);
    }

    // These are observations only. Never feed their keys to the citation list, solution points or memory of fixes.
    internal static RelaisLocalAnswer WithActiveLeads(RelaisLocalAnswer answer, IReadOnlyList<RelaisTicketMention> leads)
    {
        if (leads.Count == 0 || answer.Named || RelaisChatPolicy.Current?.Audience == "user") return answer;
        var known = answer.Sources.Select(s => s.Key).Concat(answer.Similar.Select(m => m.Key)).ToHashSet(StringComparer.Ordinal);
        var additional = leads.Where(m => m.Open && known.Add(m.Key)).Take(3).ToList();
        if (additional.Count == 0) return answer;
        var only = answer.Points.Count == 0 && answer.Sources.Count == 0 && answer.Similar.Count == 0;
        const string note = "Les tickets actifs décrivent des incidents au moment du relevé. Leur résolution reste à confirmer.";
        var message = only ? note : answer.Message;
        return answer with
        {
            Mode = only ? "incidents" : answer.Mode, Message = message,
            StopReason = only ? "Aucune résolution confirmée pour ces signalements." : answer.StopReason,
            Notice = only ? answer.Notice : string.Join(" ", new[] { answer.Notice, note }.Where(t => t.Length > 0)),
            Similar = [.. additional, .. answer.Similar], SimilarCount = Math.Max(answer.SimilarCount, answer.Similar.Count) + additional.Count,
            Steps = [.. answer.Steps, new("Recherche dans les tickets nouveaux, en cours et en attente. Seuls leurs symptômes sont repris.")],
            Thread = only && answer.Thread is { } thread ? thread with { Answer = message } : answer.Thread,
            Mark = only ? "" : answer.Mark, Unverified = only ? [] : answer.Unverified
        };
    }

    private static async Task<RelaisLocalAnswer> FindAsync(TicketLibraryStore store, string installation, string question, string previous,
        bool publicOnly, bool broad, RelaisTalk talk, List<RelaisLocalStep> steps, CancellationToken ct, Action<string>? progress)
    {
        // The internal texts of the library shape nothing for an audience limited to published solutions.
        var vocabulary = publicOnly ? new RelaisVocabulary() : await store.RelaisVocabularyAsync(installation, ct).ConfigureAwait(false);
        // Only the conversation itself makes a message a question about its answer: previous questions hold no answer to explain.
        var reading = RelaisMessage.Read(question, talk.Thread?.Text ?? "", vocabulary.Common);
        if (reading.Kind is RelaisMessage.Describe or RelaisMessage.FollowUp && !publicOnly && talk.Documents is { } documentLibrary
            && (await documentLibrary.SearchAsync(question, null, ct).ConfigureAwait(false)).Any(match => match.Certain))
            reading = new(RelaisMessage.Search, question);
        var vague = reading.Kind == RelaisMessage.Describe
            || reading.Kind == RelaisMessage.Search && RelaisIncidentIntent.Clarification(question, talk.Thread is { IsOpen: false } || !string.IsNullOrWhiteSpace(previous)) is not null;
        RelaisJournal.Settled(vague ? RelaisMessage.Describe : reading.Kind, reading.Query);
        if (reading.Kind == RelaisMessage.Social) return Talk(RelaisMessage.Greeting, reading.Courtesy, talk);
        if (reading.Kind == RelaisMessage.FollowUp) return Talk(RelaisMessage.Explain, "", talk);
        if (vague) return Describe(vocabulary, publicOnly);
        if (talk.Recall is { } recall) await recall.OpenAsync(installation, publicOnly, reading.Query, ct).ConfigureAwait(false);
        var primary = RelaisMessage.SearchTerms(reading.Query, vocabulary.Common);
        var context = RelaisMessage.SearchTerms(previous, vocabulary.Common).Where(t => primary.All(p => p.Key != t.Key)).ToArray();
        // A follow-up asking for more repeats the previous search.
        var meaning = reading.Query;
        // Words of the house are other ways to ask the same: each finds what it finds, and none asks more of a ticket than the question does.
        var others = (talk.Recall?.Rewordings(reading.Query) ?? []).Select(text => RelaisMessage.SearchTerms(text, vocabulary.Common))
            .Where(terms => terms.Length > 0 && !terms.Select(t => t.Key).ToHashSet(StringComparer.Ordinal).SetEquals(primary.Select(t => t.Key))).ToList();
        if (primary.Length == 0 && others.Count > 0) { primary = others[0]; others.RemoveAt(0); }
        if (primary.Length == 0) { primary = context; context = []; meaning = previous; }
        if (primary.Length == 0) return new("empty", "Précisez le symptôme, le logiciel ou le code d’erreur.", []) { StopReason = "Question sans terme distinctif." };
        var ways = others.Prepend(primary).Select(terms => new Way(terms, context)).ToList();
        var asked = "« " + string.Join(' ', primary.Select(t => t.Text)) + " »";
        progress?.Invoke("Je cherche");
        var vector = await RelaisRecall.VectorAsync(talk, installation, publicOnly, meaning, meaning, ct).ConfigureAwait(false);
        talk.FoundDocuments = !publicOnly && talk.Documents is { } documents
            ? await documents.SearchAsync(RelaisRecall.Words(talk.Recall, meaning), vector, ct, talk.Meaning, 3, talk.Rank).ConfigureAwait(false) : [];
        var ranking = await RelaisSearch.RankAsync(store, installation, string.Join(' ', primary.Concat(context).Select(t => t.Text)), vector, publicOnly, ct, recall: talk.Recall, meaningRun: talk.Meaning).ConfigureAwait(false);
        var keys = ranking.Keys.Take(CandidateTickets).ToList();
        // A sheet of the application is offered as it is when it is about most of what the question names.
        var sheet = (await RelaisSheets.RankAsync(store, talk.Sheets, meaning, vector, ct, talk.Recall, talk.Meaning, talk.Rank).ConfigureAwait(false)).Take(1).Select(s => s.Sheet)
            .Where(s => ways.Any(way => way.Named.Count(t => s.IsAbout(t.Key)) > way.Named.Length / 2)).Select(s => new RelaisSheetSource(s.Title, s.Answer)).FirstOrDefault();
        steps.Add(new($"Recherche de {asked} dans les tickets résolus ou clos, {(ranking.Meaning.Count == 0 ? "par les mots" : "par les mots et par le sens")} : {Count(keys.Count, "ticket candidat", "tickets candidats")}."));
        if (keys.Count == 0) return Nothing(asked, steps, 0) with { Sheet = sheet };
        var closures = await store.RelaisClosuresAsync(installation, ct).ConfigureAwait(false);
        progress?.Invoke("Lecture de " + Count(keys.Count, "ticket", "tickets"));
        var read = await store.RelaisTicketsAsync(installation, keys, ct).ConfigureAwait(false);
        steps.Add(new(publicOnly ? $"Lecture des solutions publiées de {Count(read.Count, "ticket", "tickets")}."
            : $"Lecture complète de {Count(read.Count, "ticket", "tickets")} : titre, catégorie, description, suivis, tâches et solution."));
        progress?.Invoke("Tri des solutions documentées");
        var found = new List<RelaisTicketView>();
        // What did not work is left out with every ticket that records the same.
        var left = new HashSet<string>(StringComparer.Ordinal);
        var told = new List<string>();
        static string Remedy(RelaisSolutionRow solution) => string.Join('\n', solution.Parts.Select(part => part.Excerpt));
        var rejected = (talk.Recall?.Failed ?? Enumerable.Empty<string>()).Concat(talk.Tried).Where(RelaisAnswer.IsTicket).Distinct(StringComparer.Ordinal).ToList();
        if (rejected.Count > 0)
            foreach (var (document, solutions) in await store.RelaisTicketsAsync(installation, rejected, ct).ConfigureAwait(false))
                foreach (var solution in RelaisTicketView.Read(document, solutions, closures, publicOnly).Solutions.Where(s => s.Documented))
                {
                    left.Add(RelaisClosures.Key(solution.Words));
                    told.Add(Remedy(solution));
                }
        // « Redémarrage du spouleur sur le poste » records the same as « Spouleur d'impression relancé ».
        var remedies = told.Count == 0 ? null : new RelaisDraftReview.Remedies(question + "\n" + previous, told);
        var repeated = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Repeats(RelaisSolutionRow solution)
        {
            if (remedies is null || !solution.Documented) return false;
            if (!repeated.TryGetValue(solution.Citation.ChunkKey, out var held)) repeated[solution.Citation.ChunkKey] = held = remedies.Holds(Remedy(solution));
            return held;
        }
        var history = !publicOnly && !RelaisAdministrativeClosure.RequestsProcedure(question)
            ? RelaisAttribution.ReferencedIds(question) : [];
        bool Stays(RelaisSolutionRow solution) => (solution.Documented || solution.Citation.IsAdministrativeClosure)
            && !left.Contains(RelaisClosures.Key(solution.Words)) && !Repeats(solution);
        var shown = new Dictionary<RelaisTicketView, Way>();
        var unseen = 0;
        foreach (var (document, solutions) in read)
        {
            var view = RelaisTicketView.Read(document, solutions, closures, publicOnly, history.Contains(document.Seed.Ticket.Id));
            if (left.Count > 0 && view.Solutions.Any(s => s.Documented) && !view.Solutions.Any(Stays)) continue;
            var matched = false;
            foreach (var way in ways)
            {
                var (score, coverage) = Relevance(view, way.Primary, context, way.Gate);
                if (score == 0) continue;
                matched = true;
                if (shown.ContainsKey(view) && score <= view.Score) continue;
                var before = (view.Score, view.Coverage, view.Best, view.Cited, view.Excerpt);
                (view.Score, view.Coverage, view.Best, view.Cited, view.Excerpt) = (score, coverage, null, null, "");
                // The subject read in the title needs no passage to show it; otherwise the passage cited must name it.
                var titled = !publicOnly && way.Gate.Any(t => (talk.Reported ? view.Problem : view.Title).Contains(t.Key));
                // The best documented solution whose cited passage names the question, rather than the best one alone.
                foreach (var solution in view.Solutions.Where(Stays).OrderByDescending(s => s.Citation.IsSolution).ThenByDescending(s => Quality(s, way.Primary)))
                {
                    (view.Cited, view.Excerpt) = Window(solution, way.Looked, titled ? null : way.Subjects);
                    view.Best = solution;
                    if (Visible(view, way.Named, way.Gate, publicOnly, talk.Reported)) break;
                    (view.Best, view.Cited, view.Excerpt) = (null, null, "");
                }
                if (Visible(view, way.Named, way.Gate, publicOnly, talk.Reported)) shown[view] = way;
                else (view.Score, view.Coverage, view.Best, view.Cited, view.Excerpt) = before;
            }
            if (shown.ContainsKey(view)) found.Add(view);
            else if (matched) unseen++;
        }
        if (unseen > 0) steps.Add(new($"{Count(unseen, "ticket écarté", "tickets écartés")} : ni le titre ni le passage cité ne nomment {asked}."));
        if (found.Count == 0) return Nothing(asked, steps, read.Count) with { Sheet = sheet };
        // A ticket matching fewer of the requested terms answers another question. A long question tolerates one missing term.
        // One that documents nothing, however close its words, does not hide the solutions that the caller will compare by what they report.
        var bar = talk.Reported && found.Any(v => v.Best is not null) ? found.Where(v => v.Best is not null).ToList() : found;
        var most = bar.GroupBy(v => shown[v]).ToDictionary(group => group.Key, group => group.Max(v => v.Coverage));
        var tier = found.Where(v => most.TryGetValue(shown[v], out var named) && v.Coverage >= (named >= 3 ? named - 1 : named)).ToList();
        var documented = tier.Where(v => v.Best is not null).OrderBy(v => vector is null ? 0 : keys.IndexOf(v.Document.Key)).ThenByDescending(v => v.Score)
            .ThenByDescending(v => Quality(v.Best!, shown[v].Primary)).ThenByDescending(v => v.RankingDate).ThenBy(v => v.Document.Key, StringComparer.Ordinal).ToList();
        var undocumented = tier.Where(v => v.Best is null).OrderByDescending(v => v.Score).ThenByDescending(v => v.RankingDate)
            .ThenBy(v => v.Document.Key, StringComparer.Ordinal).ToList();
        steps.Add(new($"{Count(documented.Count, "ticket avec une solution documentée", "tickets avec une solution documentée")}, "
            + $"{Count(undocumented.Count, "ticket", "tickets")} sans solution documentée (clôture répétée ou sans action)"
            + (found.Count > tier.Count ? $", {Count(found.Count - tier.Count, "ticket moins proche écarté", "tickets moins proches écartés")}." : ".")));
        var askedKeys = ways.SelectMany(way => way.Primary).Concat(context).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var topics = publicOnly ? new List<Topic>() : Subtopics(tier, askedKeys);
        // A vague question over tickets of several subjects is answered by a question: which subject?
        if (!publicOnly && !broad && ways.All(way => way.Gate.Length == 0) && tier.Count >= 3 && topics.Count >= 2 && topics[0].Tickets.Count < 0.7 * tier.Count)
        {
            steps.Add(new($"{Count(tier.Count, "ticket", "tickets")} répartis sur plusieurs sujets : la question est à préciser."));
            return new("clarify", $"La question recouvre plusieurs sujets ({Count(tier.Count, "ticket", "tickets")}). Lequel est concerné ?", [])
            {
                Suggestions = topics.Select(t => new RelaisSuggestion(t.Label + " · " + Count(t.Tickets.Count, "ticket", "tickets"), t.Label))
                    .Append(new RelaisSuggestion("Toutes les solutions", question, true)).ToList(),
                Steps = steps, StopReason = "Question à préciser.", Examined = read.Count
            };
        }
        // Only reorder the eligible tier. Private fields never enter public scoring,
        // and a score cannot turn an undocumented ticket into an answer.
        if (documented.Count > 0)
            documented = (await RelaisRankRun.OrderAsync(talk.Rank, question, documented.ToArray(),
                ticket => publicOnly ? ticket.Excerpt : RelaisSearch.Ranked(ticket, talk.Reported), ct).ConfigureAwait(false)).ToList();
        else if (!publicOnly)
            undocumented = (await RelaisRankRun.OrderAsync(talk.Rank, question, undocumented.ToArray(),
                ticket => ticket.Document.Seed.Title, ct).ConfigureAwait(false)).ToList();
        if (documented.Count == 0)
        {
            if (publicOnly) return new("empty", "Aucune solution publiée ne correspond à cette demande.", []) { Steps = steps, StopReason = "Aucune solution publiée.", Examined = read.Count, Sheet = sheet };
            // Documented tickets matching only part of the question make a broader search worth offering.
            var suggestions = new List<RelaisSuggestion>();
            if (found.Where(v => v.Best is not null).OrderByDescending(v => v.Score).FirstOrDefault() is { } wider)
            {
                var shared = shown[wider].Primary.Where(t => Has(wider, t.Key)).ToArray();
                var count = found.Count(v => v.Best is not null && shared.All(t => Has(v, t.Key)));
                var text = string.Join(' ', shared.Select(t => t.Text));
                if (shared.Length > 0) suggestions.Add(new($"Solutions documentées pour « {text} » · {Count(count, "ticket", "tickets")}", text, true));
            }
            steps.Add(new("Aucune solution documentée parmi les tickets les plus proches de la question."));
            return new("undocumented", $"Aucune solution documentée : {Count(undocumented.Count, "ticket en parle", "tickets en parlent")} sans expliquer la résolution.", [])
            {
                Similar = undocumented.Take(SimilarShown).Select(Mention).ToList(), SimilarCount = undocumented.Count, Suggestions = suggestions,
                Steps = steps, StopReason = "Aucune solution documentée.", Examined = read.Count, Sheet = sheet
            };
        }
        // Tickets recording the same text form one solution, quoted once and credited to each of them. Over several
        // subjects, each subject gives its best solution before any gives a second one.
        var rounds = new Dictionary<int, int>();
        var groups = documented.GroupBy(v => RelaisClosures.Key(v.Best!.Words), StringComparer.Ordinal)
            .Select((group, order) => (Group: group, Order: order, Topic: topics.FindIndex(t => t.Tickets.Contains(group.First()))))
            .Select(item => (item.Group, item.Order, Round: rounds[item.Topic] = rounds.GetValueOrDefault(item.Topic) + 1))
            .OrderBy(item => item.Round).ThenBy(item => item.Order).Take(MaximumPoints).Select(item => item.Group.Take(TicketsPerPoint).ToList()).ToList();
        var sources = groups.SelectMany((group, index) => group.Select(view => Source(view, index, publicOnly))).ToList();
        var points = groups.Select((_, index) => sources.Where(s => s.Group == index).ToList())
            .Select(group => new RelaisLocalPoint(group[0].Key, Passage(group[0].Excerpt, askedKeys), group.Skip(1).Select(s => s.Key).ToList())).ToList();
        steps.Add(new($"{Count(groups.Count, "solution distincte retenue", "solutions distinctes retenues")}, citée{(groups.Count > 1 ? "s" : "")} mot pour mot."));
        var result = new RelaisLocalAnswer("sources", Lead(groups.Count, sources.Count), sources)
        {
            Points = points, Similar = publicOnly ? [] : undocumented.Take(SimilarShown).Select(Mention).ToList(), SimilarCount = publicOnly ? 0 : undocumented.Count,
            Suggestions = topics.Count >= 2 ? topics.Take(3).Select(t => new RelaisSuggestion("Préciser : " + t.Label, t.Label)).ToList() : [],
            StopReason = $"Réponse appuyée sur {Count(groups.Count, "solution documentée", "solutions documentées")}.", Examined = read.Count, Sheet = sheet
        };
        progress?.Invoke("Vérification des citations");
        if (!await store.RelaisSourcesCurrentAsync(installation, sources, ct, publicOnly).ConfigureAwait(false)) return Changed();
        if (talk.Write is null) steps.Add(new("Sans modèle local : les solutions sont citées telles quelles."));
        steps.Add(new("Citations revérifiées dans la bibliothèque juste avant la réponse."));
        return result with { Steps = steps };
    }

    private static string Lead(int solutions, int tickets) => (solutions == 1 ? "Une solution documentée" : solutions + " solutions documentées")
        + $", tirée{(solutions > 1 ? "s" : "")} de {Count(tickets, "ticket résolu", "tickets résolus")}.";

    /// <summary>The same answer drawn from some of its tickets only, in the order given. A solution that none of them records goes, and the one that
    /// is quoted comes from the first ticket kept.</summary>
    internal static RelaisLocalAnswer Only(RelaisLocalAnswer answer, string question, IReadOnlyList<string> keys)
    {
        var order = keys.Distinct(StringComparer.Ordinal).Select((key, index) => (Key: key, Index: index)).ToDictionary(pair => pair.Key, pair => pair.Index, StringComparer.Ordinal);
        var groups = answer.Sources.Where(source => order.ContainsKey(source.Key)).GroupBy(source => source.Group)
            .Select(group => group.OrderBy(source => order[source.Key]).ToList()).OrderBy(group => order[group[0].Key]).ToList();
        var sources = groups.SelectMany((group, index) => group.Select(source => source with { Group = index })).ToList();
        if (sources.Select(source => source.Key).SequenceEqual(answer.Sources.Select(source => source.Key), StringComparer.Ordinal)) return answer;
        var words = TicketLibraryResolutionService.RelaisContentWords(question).ToHashSet(StringComparer.Ordinal);
        var cited = answer.Sources.Select(source => source.Key).ToHashSet(StringComparer.Ordinal);
        var points = groups.Select(group =>
        {
            var also = group.Skip(1).Select(source => source.Key).ToList();
            return answer.Points.FirstOrDefault(point => point.SourceKey == group[0].Key) is { } quoted ? quoted with { Also = also }
                : new RelaisLocalPoint(group[0].Key, Passage(group[0].Excerpt, words), also);
        }).Concat(answer.Points.Where(point => !cited.Contains(point.SourceKey))).ToList();
        var left = answer.Sources.Select(source => source.Group).Distinct().Count() - groups.Count;
        IReadOnlyList<RelaisLocalStep> steps = left == 0 ? answer.Steps
            : [.. answer.Steps, new($"{Count(left, "solution écartée : elle répare", "solutions écartées : elles réparent")} une autre panne.")];
        var message = groups.Count > 0 ? Lead(groups.Count, sources.Count)
            : points.Count > 0 ? "Voici les passages originaux des documents locaux qui correspondent à votre demande."
            : "Aucune autre solution documentée pour cette panne dans les fiches conservées.";
        return answer with
        {
            Mode = points.Count == 0 ? "undocumented" : answer.Mode, Message = message, Sources = sources, Points = points, Steps = steps,
            Suggestions = points.Count == 0 ? [] : answer.Suggestions, StopReason = points.Count == 0 ? "Aucune autre solution documentée." : answer.StopReason,
            Thread = answer.Thread is null ? null : RelaisThread.After(null, "", question,
                string.Join('\n', points.Select((point, i) => $"{i + 1}. « {point.Quote} »").Prepend(message)), points.Select(point => point.SourceKey))
        };
    }

    /// <summary>One way to ask: its terms, the subject the tickets must be about, and what a shown ticket must name.</summary>
    private sealed class Way
    {
        internal Way(TicketLibraryResolutionService.RelaisTerm[] primary, TicketLibraryResolutionService.RelaisTerm[] context)
        {
            Primary = primary;
            // The subject named now decides what the tickets must be about. A refinement without one keeps the previous subject.
            Gate = primary.Where(t => t.Subject).ToArray();
            if (Gate.Length == 0) Gate = context.Where(t => t.Subject).ToArray();
            // What a shown ticket must name: the precise terms of the question, its vague symptoms only when it has nothing else.
            Named = primary.Where(t => !RelaisMessage.IsVague(t)).ToArray();
            if (Named.Length == 0) Named = primary;
            Looked = Named.Concat(Gate).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
            Subjects = Gate.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        }
        internal TicketLibraryResolutionService.RelaisTerm[] Primary { get; }
        internal TicketLibraryResolutionService.RelaisTerm[] Gate { get; }
        internal TicketLibraryResolutionService.RelaisTerm[] Named { get; }
        internal HashSet<string> Looked { get; }
        internal HashSet<string> Subjects { get; }
    }

    private static string Count(int count, string one, string many) => count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? one : many);

    private static bool Has(RelaisTicketView view, string key) => view.Problem.Contains(key) || view.SolutionWords.Contains(key) || view.Other.Contains(key);

    // Codes must match; a named subject must appear in the problem statement or a solution; every other term may also
    // come from follow-ups or tasks. Words of the previous question only add weight.
    private static (int Score, int Coverage) Relevance(RelaisTicketView view, TicketLibraryResolutionService.RelaisTerm[] primary,
        TicketLibraryResolutionService.RelaisTerm[] context, TicketLibraryResolutionService.RelaisTerm[] gate)
    {
        bool Direct(string key) => view.Problem.Contains(key) || view.SolutionWords.Contains(key);
        int count = 0, direct = 0, codes = 0;
        foreach (var term in primary)
        {
            if (!Has(view, term.Key)) continue;
            count++;
            if (Direct(term.Key)) direct++;
            if (term.Code) codes++;
        }
        if (count == 0 || codes == 0 && primary.Any(t => t.Code)) return (0, 0);
        var subjects = gate.Count(t => Direct(t.Key));
        var allTerms = primary.Length >= 3 && count == primary.Length;
        if (gate.Length > 0 && subjects == 0 && !(allTerms && gate.Any(t => Has(view, t.Key)))) return (0, 0);
        var broad = primary.Any(t => t.Broad && Direct(t.Key));
        if (!(count >= 2 || codes > 0 || subjects > 0 || broad || count == 1 && primary.Length == 1)) return (0, 0);
        return (codes * 100 + (allTerms ? 40 : 0) + subjects * 12 + count * 4 + direct * 3 + context.Count(t => Has(view, t.Key)) * 2, count);
    }

    // A solution naming what was asked is direct evidence. One naming three actions or more explains itself.
    private static int Quality(RelaisSolutionRow row, TicketLibraryResolutionService.RelaisTerm[] primary) =>
        (primary.Any(t => row.Words.Contains(t.Key)) ? 2 : 0) + (row.Actions >= 3 ? 1 : 0);

    private sealed record Topic(string Label, List<RelaisTicketView> Tickets);

    // Sub-topics come from the data: the GLPI categories when they differ, otherwise the title words that tell the tickets
    // apart. A topic holds two tickets or more, and its label yields search terms so that it can be asked in turn.
    private static List<Topic> Subtopics(IReadOnlyList<RelaisTicketView> tickets, IReadOnlySet<string> asked)
    {
        var topics = new List<Topic>();
        var categories = tickets.GroupBy(v => v.Document.Seed.Category.Trim(), StringComparer.OrdinalIgnoreCase).ToList();
        if (categories.Count >= 2 && categories.All(g => g.Key.Length > 0))
        {
            static string Leaf(string category) => category[(category.LastIndexOf('>') + 1)..].Trim();
            foreach (var group in categories)
            {
                var label = Leaf(group.Key);
                if (label.Length == 0 || categories.Count(g => Leaf(g.Key).Equals(label, StringComparison.OrdinalIgnoreCase)) > 1
                    || TicketLibraryResolutionService.RelaisQueryTerms(label).Length == 0) label = group.Key;
                if (TicketLibraryResolutionService.RelaisQueryTerms(label).Length > 0) topics.Add(new(label, group.ToList()));
            }
        }
        else
        {
            var left = tickets.ToList();
            while (left.Count > 1 && topics.Count < 4)
            {
                var pick = left.SelectMany(v => v.Title.Where(w => !asked.Contains(w) && w.Any(char.IsLetter)).Select(w => (Word: w, View: v)))
                    .GroupBy(p => p.Word, StringComparer.Ordinal).Select(g => (Word: g.Key, Views: g.Select(p => p.View).Distinct().ToList()))
                    .Where(g => g.Views.Count >= 2 && g.Views.Count < tickets.Count)
                    .OrderByDescending(g => g.Views.Count).ThenBy(g => g.Word, StringComparer.Ordinal).FirstOrDefault();
                if (pick.Views is null) break;
                var label = pick.Views[0].TitleForms.GetValueOrDefault(pick.Word, pick.Word);
                if (TicketLibraryResolutionService.RelaisQueryTerms(label).Length > 0) topics.Add(new(label, pick.Views));
                left.RemoveAll(pick.Views.Contains);
            }
        }
        return topics.Where(t => t.Tickets.Count >= 2).OrderByDescending(t => t.Tickets.Count).ThenBy(t => t.Label, StringComparer.OrdinalIgnoreCase).Take(4).ToList();
    }

    internal static RelaisSolutionSource Source(RelaisTicketView view, int group, bool publicOnly)
    {
        var citation = view.Cited ?? view.Best!.Citation;
        var excerpt = view.Excerpt.Length > 0 ? view.Excerpt : Utf8Prefix(citation.Excerpt, 850, BrowserService.RelaisEvidenceCharacters);
        var section = citation.IsAdministrativeClosure ? "Clôture administrative" : citation.ResolutionOrigin ?? citation.Section;
        return new(view.Document.Key, view.Document.Seed.Ticket, publicOnly ? "Solution publiée" : view.Document.Seed.Title, section, citation.ObservedAt,
            citation.ChunkKey, citation.ContentHash, excerpt) { SolvedAt = view.Date, Group = group };
    }

    internal static RelaisTicketMention Mention(RelaisTicketView view) => new(view.Document.Key, view.Document.Seed.Ticket, view.Document.Seed.Title, view.Date);

    private static RelaisLocalAnswer Nothing(string asked, List<RelaisLocalStep> steps, int examined) =>
        new("empty", $"Aucun ticket résolu ou clos des fiches conservées ne correspond à {asked}. Précisez l’appareil ou le logiciel, le message affiché ou le code d’erreur.", [])
        { Steps = steps, StopReason = "Aucun ticket correspondant.", Examined = examined };

    // What the operator sees of a ticket: its title, and the passage cited from its solution. A ticket is shown only when that
    // text names the question: one of its subjects when it names any, and at least half of its precise terms. For an audience
    // limited to published solutions, the title is never shown, so only the passage counts.
    private static bool Visible(RelaisTicketView view, TicketLibraryResolutionService.RelaisTerm[] named, TicketLibraryResolutionService.RelaisTerm[] gate, bool publicOnly, bool reported)
    {
        var shown = new HashSet<string>(TicketLibraryResolutionService.RelaisContentWords(view.Excerpt), StringComparer.Ordinal);
        if (!publicOnly) shown.UnionWith(reported ? view.Problem : view.Title);
        if (gate.Length > 0 && !gate.Any(t => shown.Contains(t.Key))) return false;
        return named.Count(t => shown.Contains(t.Key)) >= Math.Max(1, (named.Length + 1) / 2);
    }

    /// <summary>The cited text of a solution: its start when it names as much of the question as the whole solution, otherwise
    /// the passage of its fragments that names the most of it. Always an exact slice of one fragment, short enough for the live
    /// read of GLPI to corroborate it when it starts the solution.</summary>
    internal static (TicketLibraryCitation Citation, string Excerpt) Window(RelaisSolutionRow row, IReadOnlySet<string> terms, IReadOnlySet<string>? subjects = null)
    {
        static string Bound(string text) => Utf8Prefix(text, 850, BrowserService.RelaisEvidenceCharacters);
        // A passage naming the subject of the question comes first when nothing else shows it.
        int Hits(string text)
        {
            var words = TicketLibraryResolutionService.RelaisContentWords(text);
            return words.Count(terms.Contains) + (subjects is not null && words.Any(subjects.Contains) ? 1000 : 0);
        }
        var opening = Bound(row.Parts[0].Excerpt);
        var best = (Citation: row.Parts[0], Excerpt: opening, Hits: Hits(opening));
        var all = row.Words.Count(terms.Contains) + (subjects is not null && row.Words.Any(subjects.Contains) ? 1000 : 0);
        var tried = 0;
        foreach (var part in row.Parts)
            foreach (var (at, key) in TicketLibraryResolutionService.RelaisPositions(part.Excerpt))
            {
                // A long solution repeating a term is not read window by window to its end.
                if (best.Hits >= all || tried == 48) return (best.Citation, best.Excerpt);
                if (!terms.Contains(key)) continue;
                tried++;
                var excerpt = Bound(part.Excerpt[Opening(part.Excerpt, at)..]);
                var hits = Hits(excerpt);
                if (hits > best.Hits) best = (part, excerpt, hits);
            }
        return (best.Citation, best.Excerpt);
    }

    // Where a window showing the word at <paramref name="at"/> starts: its sentence when that began shortly before, otherwise a
    // word boundary a little before it, so the word is read in context.
    private static int Opening(string text, int at)
    {
        for (var i = at - 1; i >= Math.Max(0, at - 240); i--)
            if (text[i] == '\n' || text[i] is '.' or '!' or '?' or ';' && char.IsWhiteSpace(text[i + 1]))
            {
                var start = i + 1;
                while (start < at && char.IsWhiteSpace(text[start])) start++;
                return start;
            }
        if (at <= 240) return 0;
        var space = text.LastIndexOf(' ', at - 1, 80);
        return space >= 0 ? space + 1 : at;
    }

    // A message that reads no ticket: courtesy, or a question about the previous answer, which takes the local model.
    private static RelaisLocalAnswer Talk(string kind, string courtesy, RelaisTalk talk) => new("chat", RelaisMessage.Prepared(kind, courtesy, talk.Where), [])
    {
        Talk = kind, StopReason = "Réponse sans consulter les tickets.",
        Steps = [new(kind == RelaisMessage.Greeting ? "Message de politesse : réponse directe, sans consulter les tickets."
            : "Question sur la réponse précédente : les tickets ne sont pas consultés de nouveau.")]
    };

    // A message naming nothing to search: ask for the problem, with the subjects the library knows best as examples.
    private static RelaisLocalAnswer Describe(RelaisVocabulary vocabulary, bool publicOnly) => new("describe", RelaisMessage.DescribeText, [])
    {
        Talk = "describe", StopReason = "Description du problème demandée.",
        Steps = [new("Message sans appareil, logiciel ni symptôme précis : les tickets ne sont pas consultés.")],
        Suggestions = publicOnly ? [] : vocabulary.Categories.Where(c => c.Tickets >= 2 && RelaisMessage.Distinctive(c.Label, vocabulary.Common).Length > 0).Take(4)
            .Select(c => new RelaisSuggestion(c.Label + " · " + Count(c.Tickets, "ticket", "tickets"), c.Label)).ToList()
    };

    /// <summary>The passage of an excerpt to highlight: the sentence naming most requested terms, otherwise the first one,
    /// joined to the next while short. It is always an exact slice of the excerpt.</summary>
    internal static string Passage(string excerpt, IReadOnlySet<string> terms, bool coverAnswer = false)
    {
        var spans = new List<(int Start, int End)>();
        void Add(int start, int end)
        {
            while (start < end && char.IsWhiteSpace(excerpt[start])) start++;
            while (end > start && char.IsWhiteSpace(excerpt[end - 1])) end--;
            if (end > start) spans.Add((start, end));
        }
        var from = 0;
        for (var i = 0; i < excerpt.Length; i++)
            if (excerpt[i] == '\n' || excerpt[i] is '.' or '!' or '?' or ';' && (i + 1 == excerpt.Length || char.IsWhiteSpace(excerpt[i + 1])))
            { Add(from, i + 1); from = i + 1; }
        Add(from, excerpt.Length);
        if (spans.Count == 0) return "";
        int Hits((int Start, int End) span) => TicketLibraryResolutionService.RelaisContentWords(excerpt[span.Start..span.End]).Count(terms.Contains);
        var index = Enumerable.Range(0, spans.Count).OrderByDescending(i => Hits(spans[i])).ThenBy(i => i).First();
        var (start, end) = spans[index];
        for (var next = index + 1; end - start < 80 && next < spans.Count && spans[next].End - start <= 320; next++) end = spans[next].End;
        // Under a single citation several sentences may support different parts of the answer.
        // Add an adjacent sentence only when the wider exact slice supplies additional evidence.
        if (coverAnswer && terms.Count > 0)
        {
            var words = spans.Select(span => TicketLibraryResolutionService.RelaisContentWords(excerpt[span.Start..span.End]).Where(terms.Contains).ToArray()).ToArray();
            var best = words.Skip(index).TakeWhile((_, offset) => spans[index + offset].End <= end).SelectMany(group => group).Distinct().Count();
            var minimumGain = best + 1;
            for (var first = index; first >= 0 && spans[index].End - spans[first].Start <= 320; first--)
            {
                var covered = new HashSet<string>(StringComparer.Ordinal);
                for (var last = first; last < spans.Count && spans[last].End - spans[first].Start <= 320; last++)
                {
                    covered.UnionWith(words[last]);
                    if (last < index || covered.Count < minimumGain || covered.Count < best
                        || covered.Count == best && spans[last].End - spans[first].Start >= end - start) continue;
                    best = covered.Count;
                    (start, end) = (spans[first].Start, spans[last].End);
                }
            }
        }
        if (end - start > 320)
        {
            var cut = excerpt.LastIndexOf(' ', start + 319, 280);
            end = cut > start ? cut : start + 320;
            if (char.IsHighSurrogate(excerpt[end - 1])) end--;
        }
        return excerpt[start..end].TrimEnd();
    }

    internal static RelaisLocalAnswer Changed() => new("changed", "Les tickets ont changé pendant la recherche. Posez de nouveau la question pour lire leur dernière version.", [])
    { StopReason = "Tickets modifiés pendant la recherche." };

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

    /// <summary>Corroborates at most <paramref name="keep"/> documented solutions, in the order of the answer. A solution is
    /// dropped only when none of its tickets can be read again: the first one may have been deleted or moved out of reach.
    /// Each attempt costs live requests, so attempts stop at <paramref name="attempts"/>.</summary>
    internal static async Task<int> CorroborateAsync(IEnumerable<RelaisSolutionSource> sources, Func<RelaisSolutionSource, Task<bool>> cite,
        int keep = 3, int attempts = 6)
    {
        var kept = 0;
        foreach (var solution in sources.GroupBy(s => s.Group))
            foreach (var source in solution)
            {
                if (kept == keep || attempts-- == 0) return kept;
                if (!await cite(source).ConfigureAwait(false)) continue;
                kept++;
                break;
            }
        return kept;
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
