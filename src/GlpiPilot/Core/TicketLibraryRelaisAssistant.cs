using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed record RelaisSolutionSource(string Key, TicketReference Ticket, string Title, string Section, DateTimeOffset? ReadAt,
    string ChunkKey, string ContentHash, string Excerpt)
{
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
}
public sealed record RelaisSheetSource(string Title, string Text);
/// <summary>A ticket that is listed, never cited: it speaks of the question without documenting how it was solved, or the model did not
/// keep it.</summary>
public sealed record RelaisTicketMention(string Key, TicketReference Ticket, string Title, DateTimeOffset? Date);
/// <summary>A follow-up offered under an answer. <paramref name="Broad"/> asks for every solution, without clarification;
/// <paramref name="Advice"/> asks the local model for general advice on the question, never presented as a solution.</summary>
public sealed record RelaisSuggestion(string Label, string Question, bool Broad = false, bool Advice = false);
public sealed record RelaisLocalStep(string Label);
public sealed record RelaisLocalAnswer(string Mode, string Message, IReadOnlyList<RelaisSolutionSource> Sources,
    string Answer = "", string Quote = "", string SourceKey = "")
{
    public IReadOnlyList<RelaisLocalPoint> Points { get; init; } = [];
    public IReadOnlyList<RelaisTicketMention> Similar { get; init; } = [];
    public int SimilarCount { get; init; }
    public IReadOnlyList<RelaisSuggestion> Suggestions { get; init; } = [];
    public IReadOnlyList<RelaisLocalStep> Steps { get; init; } = [];
    public string StopReason { get; init; } = "";
    public int Examined { get; init; }
    /// <summary>For a reply without tickets: salutation, suite, conseil, or describe when the problem must be described.</summary>
    public string Talk { get; init; } = "";
    /// <summary>The mark shown with a reply the local model wrote on its own, without any ticket to back it.</summary>
    public string Mark { get; init; } = "";
    /// <summary>What a written answer names and no ticket read for it holds: exact slices of its message.</summary>
    public IReadOnlyList<string> Unverified { get; init; } = [];
    /// <summary>The exchange the next message may continue; null leaves the previous one as it was.</summary>
    public RelaisThread? Thread { get; init; }
    /// <summary>Without the local model: the sheet of the application closest to the question, shown below the tickets.</summary>
    public RelaisSheetSource? Sheet { get; init; }
}

/// <summary>The conversation around a question: the previous exchange, given to the local model only and never stored; the
/// model that may answer courtesy and questions about the previous answer; an explicit request for general advice.</summary>
internal sealed record RelaisTalk(RelaisThread? Thread = null, bool Advice = false)
{
    internal Func<string, CancellationToken, Task<string>>? Converse { get; init; }
    /// <summary>The local model that reads the message and writes the answer, and the text given as it grows.</summary>
    internal RelaisWriter? Write { get; init; }
    internal Action<string>? Written { get; init; }
    /// <summary>The vectors of texts, for the search by meaning; null where it is not possible.</summary>
    internal Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>>? Vectors { get; init; }
    /// <summary>The sheets of the application, unless they are not wanted.</summary>
    internal IReadOnlyList<RelaisSheet> Sheets { get; init; } = [];
    /// <summary>Where the assistant answers, cache, live or user: it words the replies prepared by the application.</summary>
    internal string Where { get; init; } = "cache";
    /// <summary>How this message is answered, in figures.</summary>
    internal RelaisFigures Figures { get; } = new();
}

public sealed partial class TicketLibraryStore
{
    private readonly object _relaisClosureGate = new();
    private readonly Dictionary<string, (string Stamp, RelaisClosures Closures)> _relaisClosures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Stamp, RelaisVocabulary Vocabulary)> _relaisVocabulary = new(StringComparer.Ordinal);

    // FTS ranks individual fragments: a ticket is worth what its fragments are together. Bound the evidence window before
    // deserializing documents, keeping even a common term on a large installation a disk query.
    internal Task<List<string>> RelaisCandidateKeysAsync(string installation, string match, CancellationToken ct, bool publicOnly = false, int limit = 60) => Run(c =>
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
            if (!TicketLibraryResolutionService.Eligible(document) || document!.Installation != installation || document.Conflicts > 0) continue;
            var solutions = new List<TicketLibraryCitation>();
            using (var command = Command(c, tx, "SELECT citation_json FROM ticket_library_chunks WHERE ticket_key=$key AND json_extract(citation_json,'$.isSolution')=1 ORDER BY chunk_id LIMIT 64", ("$key", key)))
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                {
                    var json = reader.GetString(0);
                    if (json.Length > 65536) continue;
                    var citation = JsonSerializer.Deserialize<TicketLibraryCitation>(json, TicketLibraryRules.Json);
                    if (citation is null || citation.Key != document.Key || citation.ContentHash != document.ContentHash || citation.Ticket != document.Seed.Ticket
                        || citation.Url != document.Seed.Ticket.Url || citation.Excerpt.Length > TicketLibrarySearch.ChunkCharacters) continue;
                    citation.Current = true; solutions.Add(citation);
                }
            tickets.Add((document, solutions));
        }
        tx.Commit();
        return tickets;
    }, ct);

    /// <summary>Closing habits learnt from every solution of the installation. Learnt again only when its tickets change.</summary>
    internal Task<RelaisClosures> RelaisClosuresAsync(string installation, CancellationToken ct) => Run(c =>
    {
        var stamp = RelaisStamp(c, installation);
        lock (_relaisClosureGate)
            if (_relaisClosures.TryGetValue(installation, out var known) && known.Stamp == stamp) return known.Closures;
        var closures = RelaisClosures.Learn(RelaisSolutionTexts(c, installation, ct), ct);
        lock (_relaisClosureGate)
        {
            if (_relaisClosures.Count >= 8) _relaisClosures.Clear();
            _relaisClosures[installation] = (stamp, closures);
        }
        return closures;
    }, ct);

    /// <summary>Words repeated across the installation's tickets, and their categories. Learnt again only when its tickets change.</summary>
    internal Task<RelaisVocabulary> RelaisVocabularyAsync(string installation, CancellationToken ct) => Run(c =>
    {
        var stamp = RelaisStamp(c, installation);
        lock (_relaisClosureGate)
            if (_relaisVocabulary.TryGetValue(installation, out var known) && known.Stamp == stamp) return known.Vocabulary;
        using var command = Command(c, null, """
            WITH recent AS (
              SELECT ticket_key, title, COALESCE(json_extract(seed_json,'$.category'),'') AS category FROM ticket_library_tickets
              WHERE installation=$installation AND status_code IN (5,6) AND details_current=1 AND detail_complete=1
              ORDER BY rowid DESC LIMIT $sample
            )
            SELECT r.ticket_key, r.title, r.category, c.body FROM recent r JOIN ticket_library_chunks c ON c.ticket_key=r.ticket_key ORDER BY c.chunk_id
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

    // Changes with any ticket of the installation saved, replaced, solved again or deleted.
    private static string RelaisStamp(SqliteConnection c, string installation)
    {
        using var command = Command(c, null, "SELECT COUNT(*),TOTAL(local_revision),TOTAL(details_current),TOTAL(COALESCE(status_code,0)),COALESCE(MAX(rowid),0) FROM ticket_library_tickets WHERE installation=$installation", ("$installation", installation));
        using var reader = command.ExecuteReader();
        reader.Read();
        return string.Join('|', Enumerable.Range(0, 5).Select(i => Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)));
    }

    // The first fragment of every solution row of the installation's solved tickets, with the ticket title.
    internal static List<(string Ticket, string Title, string Text)> RelaisSolutionTexts(SqliteConnection c, string installation, CancellationToken ct)
    {
        using var command = Command(c, null, """
            SELECT t.ticket_key,t.title,c.body,json_extract(c.citation_json,'$.section'),json_extract(c.citation_json,'$.sectionKey'),json_extract(c.citation_json,'$.row')
            FROM ticket_library_tickets t JOIN ticket_library_chunks c ON c.ticket_key=t.ticket_key
            WHERE t.installation=$installation AND t.status_code IN (5,6) AND t.details_current=1 AND t.detail_complete=1
              AND json_extract(c.citation_json,'$.isSolution')=1
            ORDER BY c.chunk_id
            """, ("$installation", installation));
        return Interruptible(c, ct, () =>
        {
            var rows = new List<(string, string, string)>(); var seen = new HashSet<string>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var ticket = reader.GetString(0);
                if (seen.Add(ticket + "\n" + reader.GetValue(3) + "\n" + reader.GetValue(4) + "\n" + reader.GetValue(5))) rows.Add((ticket, reader.GetString(1), reader.GetString(2)));
            }
            return rows;
        });
    }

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
                  AND json_extract(c.citation_json,'$.isSolution')=1 AND length($text)>0 AND instr(c.body,$text)>0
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
    private const int CandidateTickets = 60, MaximumPoints = 4, TicketsPerPoint = 3, SimilarShown = 5;

    /// <summary>Answers from the library alone. The local model, when there is one, reads the message and writes the answer from the
    /// solved tickets found (<see cref="RelaisAnswer"/>). Without it, or when it fails, the message is read by its words: courtesy, a
    /// message naming nothing to search and a question about the previous answer read no ticket. Otherwise candidates come from the
    /// search by words, and by meaning when it is possible, then each candidate is read whole: a solution counts only if it documents
    /// a fix, and a ticket is shown only if its title or the passage cited from it names the question. Documented solutions are
    /// grouped, ranked, and each one is quoted exactly.</summary>
    internal static async Task<RelaisLocalAnswer> AskAsync(TicketLibraryStore store, string installation, string question, string previous,
        Func<string, CancellationToken, Task<string>>? generate, CancellationToken ct, bool publicOnly = false, bool broad = false, Action<string>? progress = null,
        RelaisTalk? talk = null)
    {
        if (string.IsNullOrWhiteSpace(installation)) throw new InvalidDataException("Choisissez une installation GLPI.");
        if (string.IsNullOrWhiteSpace(question) || question.Length > 600 || previous.Length > 600)
            throw new InvalidDataException("Saisissez une question de 1 à 600 caractères.");
        talk ??= new();
        var steps = new List<RelaisLocalStep>();
        if (talk.Write is not null)
        {
            try { return await RelaisAnswer.AskAsync(store, installation, question, talk, publicOnly, ct, progress).ConfigureAwait(false); }
            catch (Exception error) when (RelaisAnswer.Failed(error))
            {
                ct.ThrowIfCancellationRequested();
                steps.Add(new("Le modèle local n’a pas répondu : les solutions sont citées telles quelles."));
                talk.Written?.Invoke("");
            }
        }
        var found = await FindAsync(store, installation, question, previous, generate, publicOnly, broad, talk, steps, ct, progress).ConfigureAwait(false);
        // Only an answer is continued: its lead and the solutions it quotes.
        return found.Mode is "chat" or "describe" or "changed" ? found : found with
        {
            Thread = RelaisThread.After(null, "", question, string.Join('\n', found.Points.Select((point, i) => $"{i + 1}. « {point.Quote} »").Prepend(found.Message)), found.Points.Select(p => p.SourceKey))
        };
    }

    private static async Task<RelaisLocalAnswer> FindAsync(TicketLibraryStore store, string installation, string question, string previous,
        Func<string, CancellationToken, Task<string>>? generate, bool publicOnly, bool broad, RelaisTalk talk, List<RelaisLocalStep> steps, CancellationToken ct, Action<string>? progress)
    {
        // The internal texts of the library shape nothing for an audience limited to published solutions.
        var vocabulary = publicOnly ? new RelaisVocabulary() : await store.RelaisVocabularyAsync(installation, ct).ConfigureAwait(false);
        var canAdvise = talk.Converse is not null && !publicOnly;
        // General advice is given only when asked for, on the question that found no documented solution.
        if (talk.Advice && !publicOnly) return await TalkAsync(RelaisMessage.Advice, question, "", talk, ct, progress).ConfigureAwait(false);
        // Only the conversation itself makes a message a question about its answer: previous questions hold no answer to explain.
        var reading = RelaisMessage.Read(question, talk.Thread?.Text ?? "", vocabulary.Common);
        if (reading.Kind == RelaisMessage.Social) return await TalkAsync(RelaisMessage.Greeting, question, reading.Courtesy, talk, ct, progress).ConfigureAwait(false);
        if (reading.Kind == RelaisMessage.FollowUp) return await TalkAsync(RelaisMessage.Explain, reading.Query, "", talk, ct, progress).ConfigureAwait(false);
        if (reading.Kind == RelaisMessage.Describe) return Describe(vocabulary, publicOnly);
        var primary = RelaisMessage.SearchTerms(reading.Query, vocabulary.Common);
        var context = RelaisMessage.SearchTerms(previous, vocabulary.Common).Where(t => primary.All(p => p.Key != t.Key)).ToArray();
        // A follow-up asking for more repeats the previous search.
        var meaning = reading.Query;
        if (primary.Length == 0) { primary = context; context = []; meaning = previous; }
        if (primary.Length == 0) return new("empty", "Précisez le symptôme, le logiciel ou le code d’erreur.", []) { StopReason = "Question sans terme distinctif." };
        // The subject named now decides what the tickets must be about. A refinement without one keeps the previous subject.
        var gate = primary.Where(t => t.Subject).ToArray();
        if (gate.Length == 0) gate = context.Where(t => t.Subject).ToArray();
        // What a shown ticket must name: the precise terms of the question, its vague symptoms only when it has nothing else.
        var named = primary.Where(t => !RelaisMessage.IsVague(t)).ToArray();
        if (named.Length == 0) named = primary;
        var asked = "« " + string.Join(' ', primary.Select(t => t.Text)) + " »";
        RelaisSuggestion[] nothing = canAdvise ? [AdviceSuggestion(question)] : [];
        progress?.Invoke("Je cherche");
        var vector = await RelaisAnswer.VectorAsync(talk, meaning, ct).ConfigureAwait(false);
        var keys = (await RelaisSearch.RankAsync(store, installation, string.Join(' ', primary.Concat(context).Select(t => t.Text)), vector, publicOnly, ct).ConfigureAwait(false))
            .Keys.Take(CandidateTickets).ToList();
        // A sheet of the application is offered as it is when it is about most of what the question names.
        var sheet = (await RelaisSheets.RankAsync(store, talk.Sheets, meaning, vector, ct).ConfigureAwait(false)).Take(1).Select(s => s.Sheet)
            .Where(s => named.Count(t => s.IsAbout(t.Key)) > named.Length / 2).Select(s => new RelaisSheetSource(s.Title, s.Answer)).FirstOrDefault();
        steps.Add(new($"Recherche de {asked} dans les tickets résolus ou clos, {(vector is null ? "par les mots" : "par les mots et par le sens")} : {Count(keys.Count, "ticket candidat", "tickets candidats")}."));
        if (keys.Count == 0) return Nothing(asked, steps, 0, nothing) with { Sheet = sheet };
        var closures = await store.RelaisClosuresAsync(installation, ct).ConfigureAwait(false);
        progress?.Invoke("Lecture de " + Count(keys.Count, "ticket", "tickets"));
        var read = await store.RelaisTicketsAsync(installation, keys, ct).ConfigureAwait(false);
        steps.Add(new(publicOnly ? $"Lecture des solutions publiées de {Count(read.Count, "ticket", "tickets")}."
            : $"Lecture complète de {Count(read.Count, "ticket", "tickets")} : titre, catégorie, description, suivis, tâches et solution."));
        progress?.Invoke("Tri des solutions documentées");
        var found = new List<RelaisTicketView>();
        var looked = named.Concat(gate).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var subjects = gate.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var unseen = 0;
        foreach (var (document, solutions) in read)
        {
            var view = RelaisTicketView.Read(document, solutions, closures, publicOnly);
            (view.Score, view.Coverage) = Relevance(view, primary, context, gate);
            if (view.Score == 0) continue;
            // The subject read in the title needs no passage to show it; otherwise the passage cited must name it.
            var titled = !publicOnly && gate.Any(t => view.Title.Contains(t.Key));
            // The best documented solution whose cited passage names the question, rather than the best one alone.
            foreach (var solution in view.Solutions.Where(s => s.Documented).OrderByDescending(s => Quality(s, primary)))
            {
                (view.Cited, view.Excerpt) = Window(solution, looked, titled ? null : subjects);
                view.Best = solution;
                if (Visible(view, named, gate, publicOnly)) break;
                (view.Best, view.Cited, view.Excerpt) = (null, null, "");
            }
            if (!Visible(view, named, gate, publicOnly)) { unseen++; continue; }
            found.Add(view);
        }
        if (unseen > 0) steps.Add(new($"{Count(unseen, "ticket écarté", "tickets écartés")} : ni le titre ni le passage cité ne nomment {asked}."));
        if (found.Count == 0) return Nothing(asked, steps, read.Count, nothing) with { Sheet = sheet };
        // A ticket matching fewer of the requested terms answers another question. A long question tolerates one missing term.
        var most = found.Max(v => v.Coverage);
        var tier = found.Where(v => v.Coverage >= (most >= 3 ? most - 1 : most)).ToList();
        var documented = tier.Where(v => v.Best is not null).OrderBy(v => vector is null ? 0 : keys.IndexOf(v.Document.Key)).ThenByDescending(v => v.Score)
            .ThenByDescending(v => Quality(v.Best!, primary)).ThenByDescending(v => v.Date).ThenBy(v => v.Document.Key, StringComparer.Ordinal).ToList();
        var undocumented = tier.Where(v => v.Best is null).OrderByDescending(v => v.Score).ThenByDescending(v => v.Date)
            .ThenBy(v => v.Document.Key, StringComparer.Ordinal).ToList();
        steps.Add(new($"{Count(documented.Count, "ticket avec une solution documentée", "tickets avec une solution documentée")}, "
            + $"{Count(undocumented.Count, "ticket", "tickets")} sans solution documentée (clôture répétée ou sans action)"
            + (found.Count > tier.Count ? $", {Count(found.Count - tier.Count, "ticket moins proche écarté", "tickets moins proches écartés")}." : ".")));
        var askedKeys = primary.Concat(context).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var topics = publicOnly ? new List<Topic>() : Subtopics(tier, askedKeys);
        // A vague question over tickets of several subjects is answered by a question: which subject?
        if (!publicOnly && !broad && gate.Length == 0 && tier.Count >= 3 && topics.Count >= 2 && topics[0].Tickets.Count < 0.7 * tier.Count)
        {
            steps.Add(new($"{Count(tier.Count, "ticket", "tickets")} répartis sur plusieurs sujets : la question est à préciser."));
            return new("clarify", $"La question recouvre plusieurs sujets ({Count(tier.Count, "ticket", "tickets")}). Lequel est concerné ?", [])
            {
                Suggestions = topics.Select(t => new RelaisSuggestion(t.Label + " · " + Count(t.Tickets.Count, "ticket", "tickets"), t.Label))
                    .Append(new RelaisSuggestion("Toutes les solutions", question, true)).ToList(),
                Steps = steps, StopReason = "Question à préciser.", Examined = read.Count
            };
        }
        if (documented.Count == 0)
        {
            if (publicOnly) return new("empty", "Aucune solution publiée ne correspond à cette demande.", []) { Steps = steps, StopReason = "Aucune solution publiée.", Examined = read.Count, Sheet = sheet };
            // Documented tickets matching only part of the question make a broader search worth offering.
            var suggestions = new List<RelaisSuggestion>();
            if (found.Where(v => v.Best is not null).OrderByDescending(v => v.Score).FirstOrDefault() is { } wider)
            {
                var shared = primary.Where(t => Has(wider, t.Key)).ToArray();
                var count = found.Count(v => v.Best is not null && shared.All(t => Has(v, t.Key)));
                var text = string.Join(' ', shared.Select(t => t.Text));
                if (shared.Length > 0) suggestions.Add(new($"Solutions documentées pour « {text} » · {Count(count, "ticket", "tickets")}", text, true));
            }
            suggestions.AddRange(nothing);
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
        var result = new RelaisLocalAnswer("sources", (groups.Count == 1 ? "Une solution documentée" : groups.Count + " solutions documentées")
            + $", tirée{(groups.Count > 1 ? "s" : "")} de {Count(sources.Count, "ticket résolu", "tickets résolus")}.", sources)
        {
            Points = points, Similar = publicOnly ? [] : undocumented.Take(SimilarShown).Select(Mention).ToList(), SimilarCount = publicOnly ? 0 : undocumented.Count,
            Suggestions = topics.Count >= 2 ? topics.Take(3).Select(t => new RelaisSuggestion("Préciser : " + t.Label, t.Label)).ToList() : [],
            StopReason = $"Réponse appuyée sur {Count(groups.Count, "solution documentée", "solutions documentées")}.", Examined = read.Count, Sheet = sheet
        };
        progress?.Invoke("Vérification des citations");
        if (!await store.RelaisSourcesCurrentAsync(installation, sources, ct, publicOnly).ConfigureAwait(false)) return Changed();
        if (generate is not null)
        {
            progress?.Invoke("Rédaction par le modèle local");
            var leads = points.Take(3).Select(p => sources.First(s => s.Key == p.SourceKey)).ToList();
            var input = JsonSerializer.Serialize(new { question, question_precedente = previous,
                sources = leads.Select((s, i) => new { id = "S" + (i + 1), titre = Utf8Prefix(s.Title, 160), solution = s.Excerpt }) },
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All) });
            string note;
            try
            {
                var response = await generate(input, ct).ConfigureAwait(false);
                if (VerifiedAnswer(response, leads) is { } verified)
                {
                    result = result with { Mode = "model", Answer = verified.Answer, Quote = verified.Quote, SourceKey = verified.SourceKey,
                        Points = points.Select(p => p.SourceKey == verified.SourceKey ? p with { Quote = verified.Quote } : p).ToList() };
                    note = "Synthèse du modèle local vérifiée : sa citation figure mot pour mot dans la solution.";
                }
                else note = "Synthèse du modèle local écartée : sa citation ne figure pas dans les solutions. Elles sont citées telles quelles.";
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
            { note = "Le modèle local n’a pas terminé : les solutions sont citées telles quelles."; }
            ct.ThrowIfCancellationRequested();
            progress?.Invoke("Vérification des citations");
            if (!await store.RelaisSourcesCurrentAsync(installation, sources, ct, publicOnly).ConfigureAwait(false)) return Changed();
            steps.Add(new(note));
        }
        else steps.Add(new("Sans modèle local : les solutions sont citées telles quelles."));
        steps.Add(new("Citations revérifiées dans la bibliothèque juste avant la réponse."));
        return result with { Steps = steps };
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
        return new(view.Document.Key, view.Document.Seed.Ticket, publicOnly ? "Solution publiée" : view.Document.Seed.Title, citation.Section, citation.ObservedAt,
            citation.ChunkKey, citation.ContentHash, excerpt) { SolvedAt = view.Date, Group = group };
    }

    internal static RelaisTicketMention Mention(RelaisTicketView view) => new(view.Document.Key, view.Document.Seed.Ticket, view.Document.Seed.Title, view.Date);

    private static RelaisLocalAnswer Nothing(string asked, List<RelaisLocalStep> steps, int examined, IReadOnlyList<RelaisSuggestion> suggestions) =>
        new("empty", $"Aucun ticket résolu ou clos des fiches conservées ne correspond à {asked}. Précisez l’appareil ou le logiciel, le message affiché ou le code d’erreur.", [])
        { Steps = steps, StopReason = "Aucun ticket correspondant.", Examined = examined, Suggestions = suggestions };

    private static RelaisSuggestion AdviceSuggestion(string question) => new("Demander un conseil général", question, Advice: true);

    // What the operator sees of a ticket: its title, and the passage cited from its solution. A ticket is shown only when that
    // text names the question: one of its subjects when it names any, and at least half of its precise terms. For an audience
    // limited to published solutions, the title is never shown, so only the passage counts.
    private static bool Visible(RelaisTicketView view, TicketLibraryResolutionService.RelaisTerm[] named, TicketLibraryResolutionService.RelaisTerm[] gate, bool publicOnly)
    {
        var shown = new HashSet<string>(TicketLibraryResolutionService.RelaisContentWords(view.Excerpt), StringComparer.Ordinal);
        if (!publicOnly) shown.UnionWith(view.Title);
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

    // A message that reads no ticket: courtesy, a question about the previous answer, or general advice asked for. The local
    // model answers from the message and the thread only; without it, or when its reply is unusable, the application does.
    private static async Task<RelaisLocalAnswer> TalkAsync(string kind, string message, string courtesy, RelaisTalk talk, CancellationToken ct, Action<string>? progress)
    {
        var steps = new List<RelaisLocalStep> { new(kind switch
        {
            RelaisMessage.Greeting => "Message de politesse : réponse directe, sans consulter les tickets.",
            RelaisMessage.Explain => "Question sur la réponse précédente : réponse tirée de la conversation, sans consulter de nouveau les tickets.",
            _ => "Conseil général demandé : réponse du modèle local, sans consulter les tickets."
        }) };
        var (reply, elapsed) = await RelaisMessage.ConverseAsync(talk.Converse, kind, message, talk.Thread?.Text ?? "", ct, progress).ConfigureAwait(false);
        if (talk.Converse is not null)
            steps.Add(new(reply is null ? "Le modèle local n’a pas donné de réponse exploitable : réponse prévue par l’application."
                : "Réponse rédigée par le modèle local en " + RelaisMessage.Seconds(elapsed) + "."));
        return new("chat", reply ?? RelaisMessage.Prepared(kind, courtesy, talk.Where, talk.Converse is not null), [])
        {
            Talk = kind, Mark = reply is null ? "" : RelaisMessage.MarkFor(kind), Steps = steps, StopReason = "Réponse sans consulter les tickets."
        };
    }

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
    internal static string Passage(string excerpt, IReadOnlySet<string> terms)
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
