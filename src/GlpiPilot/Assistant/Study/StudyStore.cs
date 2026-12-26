using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Assistant;

/// <summary>One subject to study, why it was chosen, and how far its study went. Every step is written down before the next one starts: a study
/// stopped at any moment goes on from there.</summary>
internal sealed record StudyTopic(string Id, string Installation, string Subject, string Reason, string Origin, string Stage)
{
    internal const string Person = "person", Unanswered = "unanswered", Changed = "changed", Library = "library";
    internal const string Waiting = "waiting", Reading = "read", Exam = "exam", Done = "done";
    /// <summary>Why a study ended without a card or without its examination: too few tickets, or a step that failed.</summary>
    internal const string Few = "few", Failed = "failed";
    internal string Outcome { get; init; } = "";
    internal bool Refused { get; init; }
    internal DateTimeOffset At { get; init; }
}

/// <summary>A card as it is kept, and what a person decided of it.</summary>
internal sealed record StudyCardRow(string Id, string TopicId, StudyCard Card, string Status, DateTimeOffset At)
{
    internal const string Proposed = "proposed", Kept = "kept", Wrong = "wrong", Withdrawn = "withdrawn";
    internal string Reason { get; init; } = "";
    internal DateTimeOffset? Reviewed { get; init; }
}

/// <summary>One question of the examination of a subject: the verdict without the card, then with it.</summary>
internal sealed record StudyMark(string TopicId, string Alone, string Carded, DateTimeOffset At);

/// <summary>The work of the study, kept beside the tickets it comes from and erased with them.</summary>
internal sealed class StudyStore(TicketLibraryStore library, Func<DateTimeOffset>? clock = null)
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS study_topics(id TEXT PRIMARY KEY, installation TEXT NOT NULL, name TEXT NOT NULL, subject TEXT NOT NULL, reason TEXT NOT NULL, origin TEXT NOT NULL,
            stage TEXT NOT NULL, outcome TEXT NOT NULL DEFAULT '', refused INTEGER NOT NULL DEFAULT 0, at TEXT NOT NULL, UNIQUE(installation,name));
        CREATE TABLE IF NOT EXISTS study_notes(topic_id TEXT NOT NULL, ticket_key TEXT NOT NULL, place INTEGER NOT NULL, content_hash TEXT NOT NULL, note TEXT, PRIMARY KEY(topic_id,ticket_key));
        CREATE TABLE IF NOT EXISTS study_cards(id TEXT PRIMARY KEY, topic_id TEXT NOT NULL, installation TEXT NOT NULL, content TEXT NOT NULL, status TEXT NOT NULL, reason TEXT NOT NULL DEFAULT '',
            refuted INTEGER NOT NULL DEFAULT 0, refuted_by TEXT NOT NULL DEFAULT '', at TEXT NOT NULL, reviewed_at TEXT);
        CREATE TABLE IF NOT EXISTS study_feedback(card_id TEXT NOT NULL, conversation TEXT NOT NULL, receipt TEXT NOT NULL, PRIMARY KEY(card_id,conversation));
        CREATE TRIGGER IF NOT EXISTS study_feedback_erased AFTER DELETE ON study_cards BEGIN DELETE FROM study_feedback WHERE card_id=old.id; END;
        CREATE TRIGGER IF NOT EXISTS study_feedback_reviewed AFTER UPDATE OF refuted ON study_cards WHEN new.refuted=0 BEGIN DELETE FROM study_feedback WHERE card_id=new.id; END;
        CREATE TABLE IF NOT EXISTS study_sources(card_id TEXT NOT NULL, ticket_key TEXT NOT NULL, content_hash TEXT NOT NULL, PRIMARY KEY(card_id,ticket_key));
        CREATE TABLE IF NOT EXISTS study_exams(topic_id TEXT NOT NULL, ticket_key TEXT NOT NULL, place INTEGER NOT NULL, alone TEXT, carded TEXT, at TEXT NOT NULL, PRIMARY KEY(topic_id,ticket_key));
        CREATE TABLE IF NOT EXISTS study_questions(id INTEGER PRIMARY KEY, installation TEXT NOT NULL, text TEXT NOT NULL, at TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS study_settings(name TEXT PRIMARY KEY, value TEXT NOT NULL);
        """;
    private const int MostQuestions = 200, QuestionDays = 90, Contradictions = 2;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private volatile bool _ready;

    internal TicketLibraryStore Library => library;
    internal DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;
    private string Stamp => Now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Date(string stamp) => DateTimeOffset.Parse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    // A reading waits for no writing: the page and a question are not held by a collection that fills the library.
    private Task<T> Look<T>(Func<SqliteConnection, SqliteTransaction, T> work, CancellationToken ct) => Run(work, ct, deferred: _ready);
    private Task<T> Run<T>(Func<SqliteConnection, SqliteTransaction, T> work, CancellationToken ct, bool deferred = false) => library.Run(c =>
    {
        using var tx = c.BeginTransaction(deferred);
        if (!_ready) TicketLibraryStore.Execute(c, tx, Schema);
        var result = work(c, tx);
        ct.ThrowIfCancellationRequested();
        tx.Commit();
        _ready = true;
        return result;
    }, ct);
    private Task Do(string sql, CancellationToken ct, params (string, object?)[] values) => Run((c, tx) => TicketLibraryStore.Execute(c, tx, sql, values), ct);
    private static bool Exists(SqliteConnection c, SqliteTransaction tx, string table) => TicketLibraryStore.ScalarLong(c, tx, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$name", ("$name", table)) > 0;
    private static List<T> All<T>(SqliteConnection c, SqliteTransaction tx, Func<SqliteDataReader, T> read, string sql, params (string, object?)[] values)
    {
        using var command = TicketLibraryStore.Command(c, tx, sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }

    /// <summary>What changes each time a solved ticket of this installation does.</summary>
    internal Task<string> StampAsync(string installation, CancellationToken ct) => Look((c, tx) =>
        All(c, tx, row => row.GetString(0), "SELECT stamp FROM relais_learning_generation WHERE installation=$site", ("$site", installation)).FirstOrDefault() ?? "", ct);

    // ── The subjects ─────────────────────────────────────────────────────────

    private const string TopicColumns = "SELECT id,installation,subject,reason,origin,stage,outcome,refused,at FROM study_topics ";
    private static StudyTopic Topic(SqliteDataReader row) => new(row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetString(4), row.GetString(5))
        { Outcome = row.GetString(6), Refused = row.GetInt64(7) != 0, At = Date(row.GetString(8)) };

    /// <summary>The words that make a subject, whatever their order and their endings.</summary>
    internal static string Name(string subject) => string.Join(' ', WordRoots.In(subject).Order(StringComparer.Ordinal));

    /// <summary>Puts a subject on the list, or studies it again from the start. What was kept of an unchanged ticket serves again.</summary>
    internal Task<StudyTopic> OpenAsync(string installation, string subject, string reason, string origin, CancellationToken ct) => Run((c, tx) =>
    {
        TicketLibraryStore.Execute(c, tx, """
            INSERT INTO study_topics(id,installation,name,subject,reason,origin,stage,at) VALUES($id,$site,$name,$subject,$reason,$origin,'waiting',$at)
            ON CONFLICT(installation,name) DO UPDATE SET reason=excluded.reason, origin=excluded.origin, stage='waiting', outcome='', refused=0, at=excluded.at
            """, ("$id", Guid.NewGuid().ToString("N")), ("$site", installation), ("$name", Name(subject)), ("$subject", subject), ("$reason", reason), ("$origin", origin), ("$at", Stamp));
        return All(c, tx, Topic, TopicColumns + "WHERE installation=$site AND name=$name", ("$site", installation), ("$name", Name(subject)))[0];
    }, ct);

    /// <summary>The study in progress, or the one after it. What a person asked for goes first, then what was already begun.</summary>
    internal Task<StudyTopic?> CurrentAsync(string installation, bool asked, CancellationToken ct, string after = "") => Look((c, tx) => All(c, tx, Topic,
        TopicColumns + "WHERE installation=$site AND stage<>'done' AND refused=0 AND id<>$after" + (asked ? " AND origin='person'" : "") + " ORDER BY origin='person' DESC, stage='waiting', at LIMIT 1", ("$site", installation), ("$after", after)).FirstOrDefault(), ct);

    internal Task<List<StudyTopic>> TopicsAsync(string installation, CancellationToken ct) => Look((c, tx) => All(c, tx, Topic, TopicColumns + "WHERE installation=$site ORDER BY at DESC", ("$site", installation)), ct);

    internal Task ForAPersonAsync(StudyTopic topic, CancellationToken ct) => Do("UPDATE study_topics SET origin='person' WHERE id=$id", ct, ("$id", topic.Id));

    /// <summary>A person stopped the study: what they had asked for no longer goes before what they ask next. Nothing read is lost.</summary>
    internal Task SetAsideAsync(CancellationToken ct) => Do("UPDATE study_topics SET origin='library' WHERE origin='person' AND stage<>'done'", ct);

    internal Task FinishAsync(StudyTopic topic, string outcome, CancellationToken ct) =>
        Do("UPDATE study_topics SET stage='done', outcome=$outcome, at=$at WHERE id=$id AND refused=0", ct, ("$outcome", outcome), ("$at", Stamp), ("$id", topic.Id));

    // ── What each ticket gives ───────────────────────────────────────────────

    // The tickets may have been erased while a step was reading them, or the subject refused: nothing is written back.
    private static bool Erased(SqliteConnection c, SqliteTransaction tx, StudyTopic topic) => TicketLibraryStore.ScalarLong(c, tx, "SELECT COUNT(*) FROM study_topics WHERE id=$id AND refused=0", ("$id", topic.Id)) == 0;

    internal Task GatheredAsync(StudyTopic topic, IReadOnlyList<SolvedCase> tickets, CancellationToken ct) => Run((c, tx) =>
    {
        if (Erased(c, tx, topic)) return 0;
        var before = All(c, tx, row => (Key: row.GetString(0), Hash: row.GetString(1), Note: row.GetString(2)), "SELECT ticket_key,content_hash,note FROM study_notes WHERE topic_id=$id AND note IS NOT NULL", ("$id", topic.Id));
        TicketLibraryStore.Execute(c, tx, "DELETE FROM study_notes WHERE topic_id=$id", ("$id", topic.Id));
        foreach (var (ticket, place) in tickets.Select((ticket, place) => (ticket, place)))
            TicketLibraryStore.Execute(c, tx, "INSERT INTO study_notes VALUES($id,$key,$place,$hash,$note)", ("$id", topic.Id), ("$key", ticket.Key), ("$place", place), ("$hash", ticket.Document.ContentHash),
                ("$note", before.FirstOrDefault(note => note.Key == ticket.Key && note.Hash == ticket.Document.ContentHash).Note));
        return TicketLibraryStore.Execute(c, tx, "UPDATE study_topics SET stage='read' WHERE id=$id", ("$id", topic.Id));
    }, ct);

    internal Task<List<(string Key, string Hash, StudyNote? Note)>> NotesAsync(StudyTopic topic, CancellationToken ct) => Look((c, tx) => All(c, tx,
        row => (row.GetString(0), row.GetString(1), row.IsDBNull(2) ? null : JsonSerializer.Deserialize<StudyNote>(row.GetString(2), Json)), "SELECT ticket_key,content_hash,note FROM study_notes WHERE topic_id=$id ORDER BY place", ("$id", topic.Id)), ct);

    internal Task NotedAsync(StudyTopic topic, string key, string hash, StudyNote? note, CancellationToken ct) => note is null
        ? Do("DELETE FROM study_notes WHERE topic_id=$id AND ticket_key=$key", ct, ("$id", topic.Id), ("$key", key))
        : Do("UPDATE study_notes SET note=$note, content_hash=$hash WHERE topic_id=$id AND ticket_key=$key", ct, ("$note", JsonSerializer.Serialize(note, Json)), ("$hash", hash), ("$id", topic.Id), ("$key", key));

    // ── The cards ────────────────────────────────────────────────────────────

    /// <summary>Keeps the card with the exact state of every ticket it read, and the questions of its examination. A card not yet read by a person is replaced.</summary>
    internal Task ProposeAsync(StudyTopic topic, StudyCard card, IReadOnlyList<(string Key, string Hash)> sources, IReadOnlyList<string> questions, CancellationToken ct) => Run((c, tx) =>
    {
        if (Erased(c, tx, topic)) return 0;
        var id = Guid.NewGuid().ToString("N");
        TicketLibraryStore.Execute(c, tx, "DELETE FROM study_sources WHERE card_id IN (SELECT id FROM study_cards WHERE topic_id=$topic AND status='proposed'); DELETE FROM study_cards WHERE topic_id=$topic AND status='proposed'", ("$topic", topic.Id));
        TicketLibraryStore.Execute(c, tx, "INSERT INTO study_cards(id,topic_id,installation,content,status,at) VALUES($id,$topic,$site,$content,'proposed',$at)",
            ("$id", id), ("$topic", topic.Id), ("$site", topic.Installation), ("$content", card.Written()), ("$at", Stamp));
        foreach (var (key, hash) in sources) TicketLibraryStore.Execute(c, tx, "INSERT INTO study_sources VALUES($id,$key,$hash)", ("$id", id), ("$key", key), ("$hash", hash));
        TicketLibraryStore.Execute(c, tx, "DELETE FROM study_exams WHERE topic_id=$topic", ("$topic", topic.Id));
        foreach (var (key, place) in questions.Select((key, place) => (key, place)))
            TicketLibraryStore.Execute(c, tx, "INSERT INTO study_exams(topic_id,ticket_key,place,at) VALUES($topic,$key,$place,$at)", ("$topic", topic.Id), ("$key", key), ("$place", place), ("$at", Stamp));
        return TicketLibraryStore.Execute(c, tx, "UPDATE study_topics SET stage='exam' WHERE id=$topic", ("$topic", topic.Id));
    }, ct);

    private const string CardColumns = "SELECT id,topic_id,content,status,reason,at,reviewed_at FROM study_cards ";
    // Erased, written differently, reopened, or read in two ways that contradict each other: what the card copied from it no longer holds.
    private const string Stale = """
        EXISTS(SELECT 1 FROM study_sources s LEFT JOIN ticket_library_tickets t ON t.ticket_key=s.ticket_key WHERE s.card_id=study_cards.id AND (t.ticket_key IS NULL OR t.content_hash<>s.content_hash
            OR t.status_code NOT IN (5,6) OR EXISTS(SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)))
        """;

    /// <summary>The cards that the assistant may be given: read by a person, and whose tickets have not changed. A question waits for no write, and costs
    /// nothing where nobody ever studied.</summary>
    internal Task<List<StudyCardRow>> ServedAsync(string installation, CancellationToken ct) => library.Run(c =>
    {
        using var tx = c.BeginTransaction(deferred: true);
        return !Exists(c, tx, "study_sources") ? []
            : All(c, tx, Card, CardColumns + "WHERE installation=$site AND status='kept' AND NOT " + Stale, ("$site", installation));
    }, ct);

    private static StudyCardRow Card(SqliteDataReader row) => new(row.GetString(0), row.GetString(1), StudyCard.Read(row.GetString(2)), row.GetString(3), Date(row.GetString(5)))
        { Reason = row.GetString(4), Reviewed = row.IsDBNull(6) ? null : Date(row.GetString(6)) };

    /// <summary>The cards of an installation, the last one of each subject first. A card whose tickets have changed since it was written is withdrawn before it is read.</summary>
    internal async Task<List<StudyCardRow>> CardsAsync(string installation, CancellationToken ct)
    {
        const string Changed = "installation=$site AND status IN ('proposed','kept') AND " + Stale;
        // The page writes only when there is something to write: it would otherwise wait for a collection that fills the library.
        if (await Look((c, tx) => TicketLibraryStore.ScalarLong(c, tx, "SELECT COUNT(*) FROM study_cards WHERE " + Changed, ("$site", installation)), ct).ConfigureAwait(false) > 0)
            await Do("UPDATE study_cards SET status='withdrawn', reason='changed' WHERE " + Changed, ct, ("$site", installation)).ConfigureAwait(false);
        return await Look((c, tx) => All(c, tx, Card, CardColumns + "WHERE installation=$site ORDER BY at DESC, rowid DESC", ("$site", installation)), ct).ConfigureAwait(false);
    }

    /// <summary>What a person decided. Only a card that still waits for them can be decided on, or one that is served and that they take back.</summary>
    internal Task ReviewAsync(string id, string status, StudyCard? corrected, bool never, CancellationToken ct) => Run((c, tx) =>
    {
        var topic = All(c, tx, row => row.GetString(0), "SELECT topic_id FROM study_cards WHERE id=$id AND status IN ('proposed','kept')", ("$id", id)).FirstOrDefault()
            ?? throw new InvalidOperationException("Cette fiche a changé ou n’est plus à relire. Actualisez la page.");
        // One subject, one card served: the new one takes the place of the former.
        if (status == StudyCardRow.Kept) TicketLibraryStore.Execute(c, tx, "UPDATE study_cards SET status='withdrawn', reason='replaced' WHERE topic_id=$topic AND (status='kept' OR reason='refuted') AND id<>$id", ("$topic", topic), ("$id", id));
        TicketLibraryStore.Execute(c, tx, "UPDATE study_cards SET status=$status, reason='', refuted=0, refuted_by='', reviewed_at=$at, content=COALESCE($content,content) WHERE id=$id",
            ("$status", status), ("$at", Stamp), ("$content", corrected?.Written()), ("$id", id));
        if (never)
        {
            TicketLibraryStore.Execute(c, tx, "UPDATE study_cards SET status='withdrawn', reason='refused' WHERE topic_id=$topic AND status IN ('proposed','kept')", ("$topic", topic));
            TicketLibraryStore.Execute(c, tx, "UPDATE study_topics SET refused=1, stage='done', at=$at WHERE id=$topic", ("$at", Stamp), ("$topic", topic));
        }
        return 0;
    }, ct);

    internal Task<StudyCardRow?> CardAsync(string id, CancellationToken ct) => Look((c, tx) =>
        All(c, tx, Card, CardColumns + "WHERE id=$id", ("$id", id)).FirstOrDefault(), ct);

    /// <summary>A technician followed the card and said that it did not help. The second time, it is no longer served. The button and the message of one
    /// conversation tell the same failure: they count once.</summary>
    internal Task<string> RefutedAsync(string id, string conversation, CancellationToken ct) => Run((c, tx) =>
    {
        var by = conversation.Length > 0 ? conversation : Stamp[..10];
        // An older installation can have one failure on a card still in use. Keep it, without inventing an undo button.
        TicketLibraryStore.Execute(c, tx, """
            INSERT OR IGNORE INTO study_feedback(card_id,conversation,receipt)
            SELECT id,refuted_by,'' FROM study_cards WHERE id=$id AND status='kept' AND refuted=1
            """, ("$id", id));
        var receipt = Guid.NewGuid().ToString("N");
        if (TicketLibraryStore.Execute(c, tx, """
            INSERT OR IGNORE INTO study_feedback(card_id,conversation,receipt)
            SELECT id,$by,$receipt FROM study_cards WHERE id=$id AND status='kept'
            """, ("$id", id), ("$by", by), ("$receipt", receipt)) == 0) return "";
        TicketLibraryStore.Execute(c, tx, """
            UPDATE study_cards SET refuted=refuted+1, refuted_by=$by,
                status=CASE WHEN refuted+1>=$most THEN 'withdrawn' ELSE status END,
                reason=CASE WHEN refuted+1>=$most THEN 'refuted' ELSE reason END WHERE id=$id
            """, ("$most", Contradictions), ("$id", id), ("$by", by));
        return receipt;
    }, ct);

    // Only the click which counted can be undone. A later review, a changed source or a replacement wins.
    internal Task<bool> UndoRefutationAsync(string id, string conversation, string receipt, CancellationToken ct) => Run((c, tx) =>
    {
        if (conversation.Length == 0 || receipt.Length == 0) return false;
        if (TicketLibraryStore.Execute(c, tx, """
            UPDATE study_cards SET refuted=refuted-1,
                refuted_by=COALESCE((SELECT conversation FROM study_feedback WHERE card_id=$id AND conversation<>$by LIMIT 1),''),
                status='kept', reason='' WHERE id=$id AND refuted>0 AND (status='kept' OR (status='withdrawn' AND reason='refuted'))
                AND EXISTS(SELECT 1 FROM study_feedback WHERE card_id=$id AND conversation=$by AND receipt=$receipt)
                AND EXISTS(SELECT 1 FROM study_topics WHERE id=study_cards.topic_id AND refused=0)
                AND NOT
            """ + " " + Stale, ("$id", id), ("$by", conversation), ("$receipt", receipt)) != 1) return false;
        // A temporary source conflict must leave the receipt usable. At zero the review trigger already cleared it.
        TicketLibraryStore.Execute(c, tx, "DELETE FROM study_feedback WHERE card_id=$id AND conversation=$by", ("$id", id), ("$by", conversation));
        return true;
    }, ct);

    // ── The examination ──────────────────────────────────────────────────────

    internal Task<List<(string Key, string? Alone)>> QuestionsAsync(StudyTopic topic, CancellationToken ct) => Look((c, tx) => All(c, tx, row => (row.GetString(0), row.IsDBNull(1) ? null : row.GetString(1)),
        "SELECT ticket_key,alone FROM study_exams WHERE topic_id=$id ORDER BY place", ("$id", topic.Id)), ct);

    internal Task MarkedAsync(StudyTopic topic, string key, string alone, string carded, CancellationToken ct) => Do("UPDATE study_exams SET alone=$alone, carded=$carded, at=$at WHERE topic_id=$id AND ticket_key=$key",
        ct, ("$alone", alone), ("$carded", carded), ("$at", Stamp), ("$id", topic.Id), ("$key", key));

    internal Task<List<StudyMark>> MarksAsync(string installation, CancellationToken ct) => Look((c, tx) => All(c, tx, row => new StudyMark(row.GetString(0), row.GetString(1), row.GetString(2), Date(row.GetString(3))),
        "SELECT e.topic_id,e.alone,e.carded,e.at FROM study_exams e JOIN study_topics t ON t.id=e.topic_id WHERE t.installation=$site AND e.alone IS NOT NULL ORDER BY e.at", ("$site", installation)), ct);

    // ── What the assistant could not answer ──────────────────────────────────

    /// <summary>Keeps a question without its addresses and its numbers. The same one asked again the same day counts once.</summary>
    internal Task AskedAsync(string installation, string text, CancellationToken ct) => Run((c, tx) =>
    {
        TicketLibraryStore.Execute(c, tx, "DELETE FROM study_questions WHERE at<$old OR id<=(SELECT COALESCE(MAX(id),0) FROM study_questions)-$most", ("$old", Now.AddDays(-QuestionDays).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)), ("$most", MostQuestions));
        return TicketLibraryStore.Execute(c, tx, "INSERT INTO study_questions(installation,text,at) SELECT $site,$text,$at WHERE NOT EXISTS(SELECT 1 FROM study_questions WHERE installation=$site AND text=$text AND substr(at,1,10)=substr($at,1,10))",
            ("$site", installation), ("$text", text), ("$at", Stamp));
    }, ct);

    internal Task<List<(long Id, string Text)>> UnansweredAsync(string installation, CancellationToken ct) => Look((c, tx) =>
        All(c, tx, row => (row.GetInt64(0), row.GetString(1)), "SELECT id,text FROM study_questions WHERE installation=$site ORDER BY id DESC", ("$site", installation)), ct);

    /// <summary>These questions gave their subject: they have done their work.</summary>
    internal Task ForgetAsync(IEnumerable<long> questions, CancellationToken ct) => Do("DELETE FROM study_questions WHERE id IN (SELECT value FROM json_each($ids))", ct, ("$ids", JsonSerializer.Serialize(questions)));

    // ── The choice of the person ─────────────────────────────────────────────

    /// <summary>Whether a person allowed the work at rest. It is off until somebody does.</summary>
    internal Task<bool> AtRestAsync(CancellationToken ct) => library.Run(c =>
    {
        using var tx = c.BeginTransaction(deferred: true);
        return Exists(c, tx, "study_settings") && TicketLibraryStore.ScalarLong(c, tx, "SELECT COUNT(*) FROM study_settings WHERE name='at_rest' AND value='1'") > 0;
    }, ct);
    internal Task AllowAtRestAsync(bool allowed, CancellationToken ct) => Do("INSERT INTO study_settings VALUES('at_rest',$value) ON CONFLICT(name) DO UPDATE SET value=excluded.value", ct, ("$value", allowed ? "1" : "0"));
}
