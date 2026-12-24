using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

/// <summary>One row per solved ticket, for the search by words: its title counts more than its problem, its problem more than its solution, and
/// a long thread of follow-ups no longer buries a short ticket. The index by fragments stays: it is the one that quotes.</summary>
public sealed partial class TicketLibraryStore
{
    // Raised when the columns or what goes in them change: every solved ticket is then read again in the background.
    private const int WordsVersion = 1;
    private static readonly TimeSpan WordsBatch = TimeSpan.FromMilliseconds(200);
    // Made from the tickets, and outside the « ticket_library_ » names: it says nothing they do not, so the fingerprint of the library
    // ignores it. A ticket is in relais_words_ticket only while it is solved, complete, current and confirmed: leaving is immediate, entering
    // waits for its document to be read. This narrow table also spares the search by meaning the long rows of the tickets.
    // The triggers also serve a version from before this index: a person who goes back to it for a while adds tickets that are found later.
    private const string WordsSchemaSql = """
        CREATE TABLE IF NOT EXISTS relais_words_state(singleton INTEGER PRIMARY KEY CHECK(singleton=1),version INTEGER NOT NULL,ready INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS relais_words_dirty(ticket_key TEXT PRIMARY KEY);
        CREATE TABLE IF NOT EXISTS relais_words_ticket(
          row_id INTEGER PRIMARY KEY,ticket_key TEXT NOT NULL UNIQUE,installation TEXT NOT NULL,status_code INTEGER NOT NULL,content_hash TEXT NOT NULL);
        CREATE VIRTUAL TABLE IF NOT EXISTS relais_words USING fts5(title,problem,solution,other,
          content='',contentless_delete=1,tokenize='unicode61 remove_diacritics 2');
        CREATE VIRTUAL TABLE IF NOT EXISTS relais_words_vocabulary USING fts5vocab(relais_words,row);
        CREATE TRIGGER IF NOT EXISTS relais_words_ticket_ad AFTER DELETE ON relais_words_ticket BEGIN
          DELETE FROM relais_words WHERE rowid=old.row_id; END;
        CREATE TRIGGER IF NOT EXISTS relais_words_input_au
          AFTER UPDATE OF content_hash,status_code,details_current,detail_complete,document_json ON ticket_library_tickets
          WHEN old.content_hash<>new.content_hash OR old.status_code IS NOT new.status_code
            OR old.details_current<>new.details_current OR old.detail_complete<>new.detail_complete
            OR new.status_code IN (5,6) AND CASE WHEN json_valid(old.document_json) AND json_valid(new.document_json)
              THEN json_extract(old.document_json,'$.confirmedContentHash','$.confirmationId','$.confirmationPending')
                IS NOT json_extract(new.document_json,'$.confirmedContentHash','$.confirmationId','$.confirmationPending') ELSE 1 END BEGIN
          DELETE FROM relais_words_ticket WHERE ticket_key=new.ticket_key;
          INSERT INTO relais_words_dirty SELECT new.ticket_key WHERE new.status_code IN (5,6) ON CONFLICT DO NOTHING; END;
        CREATE TRIGGER IF NOT EXISTS relais_words_input_ai AFTER INSERT ON ticket_library_tickets BEGIN
          INSERT INTO relais_words_dirty SELECT new.ticket_key WHERE new.status_code IN (5,6) ON CONFLICT DO NOTHING; END;
        CREATE TRIGGER IF NOT EXISTS relais_words_input_ad AFTER DELETE ON ticket_library_tickets BEGIN
          DELETE FROM relais_words_ticket WHERE ticket_key=old.ticket_key;
          DELETE FROM relais_words_dirty WHERE ticket_key=old.ticket_key; END;
        """;

    private static void InitializeWords(SqliteConnection c, SqliteTransaction tx)
    {
        Execute(c, tx, WordsSchemaSql);
        if (ScalarLong(c, tx, "SELECT COALESCE(MAX(version),0) FROM relais_words_state") == WordsVersion) return;
        // Only the keys at the opening. Reading the documents of an existing library is the work of FillWordsAsync.
        ClearWords(c, tx);
        Execute(c, tx, "INSERT INTO relais_words_dirty SELECT ticket_key FROM ticket_library_tickets WHERE status_code IN (5,6)");
        Execute(c, tx, "INSERT OR REPLACE INTO relais_words_state VALUES(1,$version,NOT EXISTS(SELECT 1 FROM relais_words_dirty))", ("$version", WordsVersion));
    }

    /// <summary>Empties the index for good: the words of a deleted row would otherwise stay in the file until FTS5 merges its segments.</summary>
    internal static void ClearWords(SqliteConnection c, SqliteTransaction tx) => Execute(c, tx, """
        DELETE FROM relais_words_dirty;
        DELETE FROM relais_words_ticket;
        INSERT INTO relais_words(relais_words) VALUES('delete-all');
        """);

    /// <summary>Whether every solved ticket has had its row once. Until then the search reads the index by fragments.</summary>
    private static bool WordsReady(SqliteConnection c) => ScalarLong(c, null, "SELECT COALESCE(MAX(ready),0) FROM relais_words_state") == 1;

    private static void WriteWords(SqliteConnection c, SqliteTransaction tx, TicketLibraryDocument document)
    {
        Execute(c, tx, "DELETE FROM relais_words_ticket WHERE ticket_key=$key;DELETE FROM relais_words_dirty WHERE ticket_key=$key", ("$key", document.Key));
        if (!TicketLibraryResolutionService.Eligible(document)) return;
        var row = ScalarLong(c, tx, "INSERT INTO relais_words_ticket(ticket_key,installation,status_code,content_hash) VALUES($key,$site,$status,$hash) RETURNING row_id",
            ("$key", document.Key), ("$site", document.Installation), ("$status", document.Seed.StatusCode), ("$hash", document.ContentHash));
        var problem = RelaisTicketView.Description(document);
        List<string> solution = [], other = [document.Seed.Ticket.Id];
        foreach (var section in document.Detail!.Sections)
            foreach (var cells in section.Data.Rows)
            {
                // What GLPI keeps private is never repeated: it does not bring its ticket forward either.
                if (TicketLibrarySearch.IsWithheld(cells) || RelaisTicketView.Described(section.Kind, cells).Length > 0) continue;
                if (section.Kind != "timeline") other.AddRange(cells);
                else if (cells.Length > 3) (cells[0] == "Solution" ? solution : other).Add(cells[3]);
            }
        Execute(c, tx, "INSERT INTO relais_words(rowid,title,problem,solution,other) VALUES($row,$title,$problem,$solution,$other)", ("$row", row),
            ("$title", document.Seed.Title + "\n" + document.Seed.Category), ("$problem", problem), ("$solution", string.Join('\n', solution)), ("$other", string.Join('\n', other)));
    }

    /// <summary>Reads some of the waiting tickets, briefly enough not to keep a capture or a question waiting. False when none is left.</summary>
    internal Task<bool> FillWordsAsync(CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction();
        var keys = new List<string>();
        using (var command = Command(c, tx, "SELECT ticket_key FROM relais_words_dirty LIMIT 64"))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) keys.Add(reader.GetString(0));
        var watch = Stopwatch.StartNew();
        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            if (watch.Elapsed > WordsBatch) break;
            try
            {
                if (Read(c, tx, key) is { } document)
                    // A follow-up that settled its ticket was not recognised by earlier versions: its fragments say so from now on.
                    if (TicketLibraryHistory.Read(document).Any) RebuildKnowledgeChunks(c, tx, document, ct);
                    else WriteWords(c, tx, document);
            }
            // The assistant could not open this ticket either.
            catch (Exception error) when (error is JsonException or InvalidDataException) { }
            Execute(c, tx, "DELETE FROM relais_words_dirty WHERE ticket_key=$key", ("$key", key));
        }
        var more = ScalarLong(c, tx, "SELECT EXISTS(SELECT 1 FROM relais_words_dirty)") == 1;
        if (!more) Execute(c, tx, "UPDATE relais_words_state SET ready=1");
        tx.Commit();
        return more;
    }, ct);

    // The weights were measured on the shipped quality library: a title names the subject, a follow-up often speaks of something else.
    private const string WordsSql = """
        SELECT w.ticket_key FROM relais_words JOIN relais_words_ticket w ON w.row_id=relais_words.rowid
        WHERE relais_words MATCH $query AND w.installation=$installation
          AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=w.ticket_key)
        """;
    // A word that a few tickets hold is a word of this library. Another one is a mistake only when its correction is far more usual.
    private const int KnownWord = 3, MoreUsual = 20, Misspelled = 8;

    /// <summary>The words of a question, followed by what its misspelled ones probably mean. The word as typed is still searched, for the name that no
    /// other ticket holds.</summary>
    internal async Task<string> RelaisSpelledAsync(string text, CancellationToken ct) => RelaisSpelled(text, await RelaisMeantAsync(text, ct).ConfigureAwait(false));

    // The separator keeps two neighbours from being read as one word cut in two.
    internal static string RelaisSpelled(string text, IReadOnlyDictionary<string, string> meant) => meant.Count == 0 ? text : text + " ; " + string.Join(" ; ", meant.Values.Distinct());

    private static readonly Regex Letters = new(@"[\p{L}\p{M}]+", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The same text with the words that were meant, for an engine that reads sentences: « limprimante nimprime plus » becomes « l'imprimante
    /// n'imprime plus ».</summary>
    internal static string RelaisCorrected(string text, IReadOnlyDictionary<string, string> meant) => meant.Count == 0 ? text : Letters.Replace(text, match =>
    {
        var typed = TicketLibraryResolutionService.RelaisNormalize(match.Value);
        if (!meant.TryGetValue(typed, out var word)) return match.Value;
        return typed.Length == word.Length + 1 && typed.EndsWith(word, StringComparison.Ordinal) && "cdjlmnst".Contains(typed[0]) && "aeiouyh".Contains(word[0]) ? typed[0] + "'" + word : word;
    });

    /// <summary>What each misspelled word of a text probably means: one letter missing, added, changed or exchanged with the next, else the same sound
    /// written in another way.</summary>
    internal Task<IReadOnlyDictionary<string, string>> RelaisMeantAsync(string text, CancellationToken ct) => Run<IReadOnlyDictionary<string, string>>(c =>
    {
        var meant = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!WordsReady(c)) return meant;
        using var held = Command(c, null, "SELECT doc FROM relais_words_vocabulary WHERE term>=$from AND term<$to", ("$from", ""), ("$to", ""));
        using var one = Command(c, null, "SELECT doc FROM relais_words_vocabulary WHERE term=$term", ("$term", ""));
        var unknown = 0;
        foreach (var (word, stem) in TicketLibraryResolutionService.RelaisSpellable(text))
        {
            ct.ThrowIfCancellationRequested();
            held.Parameters["$from"].Value = stem; held.Parameters["$to"].Value = stem + "\uffff";
            long tickets = 0;
            using (var reader = held.ExecuteReader()) while (tickets < KnownWord && reader.Read()) tickets += reader.GetInt64(0);
            if (tickets >= KnownWord) continue;
            if (++unknown > Misspelled) break;
            var (best, most) = ("", Math.Max(1, MoreUsual * tickets) - 1);
            foreach (var written in new[] { Neighbours(word), Sounding(word) })
            {
                foreach (var near in written)
                {
                    one.Parameters["$term"].Value = near;
                    if (one.ExecuteScalar() is long usual && usual > most) (best, most) = (near, usual);
                }
                if (best.Length > 0) break;
            }
            if (best.Length > 0) meant[word] = best;
        }
        return meant;
    }, ct);

    // What sounds the same in French, where one letter is not enough: « rezo », « telefone », « ekipement ».
    private static readonly (string Typed, string Written)[] Sounds =
        "o=eau o=au au=o eau=o z=s s=ss ss=s s=c c=ss k=c k=qu c=qu qu=c f=ph j=g g=j i=y an=en en=an in=ain ain=in e=ai ai=e ct=x".Split(' ').Select(pair => pair.Split('=')).Select(pair => (pair[0], pair[1])).ToArray();

    /// <summary>The word written with one or two other spellings of the same sounds.</summary>
    private static SortedSet<string> Sounding(string word)
    {
        static IEnumerable<string> Rewritten(string word)
        {
            foreach (var (typed, written) in Sounds)
                for (var at = word.IndexOf(typed, StringComparison.Ordinal); at >= 0; at = word.IndexOf(typed, at + 1, StringComparison.Ordinal))
                    yield return word[..at] + written + word[(at + typed.Length)..];
        }
        var near = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var once in Rewritten(word)) { near.Add(once); near.UnionWith(Rewritten(once)); }
        near.Remove(word);
        return near;
    }

    private static SortedSet<string> Neighbours(string word)
    {
        var near = new SortedSet<string>(StringComparer.Ordinal);
        for (var i = 0; i <= word.Length; i++)
        {
            for (var letter = 'a'; letter <= 'z'; letter++)
            {
                near.Add(word[..i] + letter + word[i..]);
                if (i < word.Length) near.Add(word[..i] + letter + word[(i + 1)..]);
            }
            if (i < word.Length) near.Add(word[..i] + word[(i + 1)..]);
            if (i + 1 < word.Length) near.Add(word[..i] + word[i + 1] + word[i] + word[(i + 2)..]);
        }
        near.Remove(word);
        return near;
    }

    private const string WordsOrder = " ORDER BY bm25(relais_words,3,1.5,1,.5),w.ticket_key LIMIT $limit";
}
