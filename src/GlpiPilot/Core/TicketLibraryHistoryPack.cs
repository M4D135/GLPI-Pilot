using Microsoft.Data.Sqlite;
using System.IO;
using System.Text.Json;

namespace GlpiPilot.Core;

// Deliberately different schema from the user's library. No database copy, old versions,
// conflicts, journals, pending changes, conversations, user identity or central credentials.
internal sealed record HistoryPackInfo(int Format, string Installation, string Scope, int Titles, int Bodies,
    int? Total, DateTimeOffset? Full, DateTimeOffset? Scan, DateTimeOffset? Watermark, string Model)
{
    // Absent from the original format. Those packs can still seed the title and
    // body cache, with the local worker indexing their content afterwards.
    public int PassageCount { get; init; }
    public string PassageModel { get; init; } = "";
}

public sealed partial class TicketLibraryStore
{
    private static SqliteConnection OpenHistoryPack(string path, bool write)
    {
        UpdateService.EnsureNoLinks(path);
        if (write && File.Exists(path)) throw new IOException("Le fichier de destination existe déjà.");
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, Mode = write ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private
        }.ToString());
        try
        {
            db.Open();
            Execute(db, null, "PRAGMA trusted_schema=OFF");
            if (!write)
            {
                Execute(db, null, "PRAGMA query_only=ON");
                if (ScalarLong(db, null, """
                    SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND name IN ('pack_info','pack_titles','pack_bodies')
                    AND sql NOT LIKE 'CREATE VIRTUAL%'
                    """) != 3) throw new InvalidDataException("Schéma de cache de diffusion incorrect.");
            }
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal Task<HistoryPackInfo> ExportPrivateHistoryAsync(string path, HistorySync state, CancellationToken ct) => Run(c =>
    {
        using var pack = OpenHistoryPack(path, true);
        using var snapshot = c.BeginTransaction(deferred: true);
        using var tx = pack.BeginTransaction();
        Execute(pack, tx, """
            CREATE TABLE pack_info(metadata TEXT NOT NULL);
            CREATE TABLE pack_titles(ticket_key TEXT PRIMARY KEY,seed_json TEXT NOT NULL, stamp TEXT NOT NULL, ready INTEGER NOT NULL, vector BLOB);
            CREATE TABLE pack_bodies(ticket_key TEXT PRIMARY KEY,document_json TEXT NOT NULL);
            CREATE TABLE pack_passages(ticket_key TEXT NOT NULL,hash TEXT NOT NULL,vector BLOB NOT NULL,
                PRIMARY KEY(ticket_key,hash));
            """);
        using var rows = Command(c, snapshot, """
            SELECT i.ticket_key,i.seed_json,q.stamp,q.pending,v.vector
            FROM ticket_search_index_rows i JOIN history_queue q ON q.run=i.run_id AND q.ticket_key=i.ticket_key
            LEFT JOIN ticket_search_index_vectors v ON v.scope=$p AND v.model=$m AND v.ticket_key=i.ticket_key AND v.text_hash=i.text_hash
            WHERE i.run_id=$r ORDER BY i.ordinal
            """, ("$p", state.Scope), ("$m", RelaisVectors.Model), ("$r", state.Run));
        // Old vectors can remain after a document changes. Only the active
        // receipt for a confirmed body in this run may contribute passages.
        // Never export the input column, the local work queue or partial rows.
        using var passages = Command(c, snapshot, """
            SELECT p.hash,p.vector FROM history_bge_parts p
            JOIN history_bge_tickets t ON t.run=p.run AND t.ticket_key=p.ticket_key
            WHERE p.run=$run AND p.ticket_key=$key AND p.vector IS NOT NULL
              AND typeof(p.vector)='blob' AND length(p.vector)=1024
              AND typeof(p.hash)='text' AND length(p.hash)=64
            """, ("$run", state.Run));
        var readKey = passages.Parameters.Add("$key", SqliteType.Text);
        using var write = Command(pack, tx, "INSERT INTO pack_passages(ticket_key,hash,vector) VALUES($key,$hash,$vector)");
        var writeKey = write.Parameters.Add("$key", SqliteType.Text);
        var writeHash = write.Parameters.Add("$hash", SqliteType.Text);
        var writeVector = write.Parameters.Add("$vector", SqliteType.Blob);
        var titles = 0; var bodies = 0; var passageCount = 0;
        using (var rd = rows.ExecuteReader())
        {
            while (rd.Read())
            {
                ct.ThrowIfCancellationRequested();
                var key = rd.GetString(0); var json = rd.GetString(1);
                var seed = JsonSerializer.Deserialize<TicketLibrarySeed>(json, TicketLibraryRules.Json)!;
                if (ObjectIdentity.Installation(seed.Ticket.Url) != state.Installation || TicketLibraryRules.Key(seed.Ticket) != key)
                    throw new InvalidDataException("L’origine d’un titre du cache est incohérente.");
                var ready = !rd.GetBoolean(3) && ExportHistoryBody(c, snapshot, pack, tx, key, seed, state.Scope, ct);
                if (ready)
                {
                    ++bodies;
                    readKey.Value = writeKey.Value = key;
                    using var parts = passages.ExecuteReader();
                    while (parts.Read())
                    {
                        ct.ThrowIfCancellationRequested();
                        var hash = parts.GetString(0);
                        if (!UpdateService.IsHash(hash) || parts.GetValue(1) is not byte[] vector || !ValidPassageVector(vector)) continue;
                        writeHash.Value = hash;
                        writeVector.Value = vector;
                        passageCount = checked(passageCount + write.ExecuteNonQuery());
                    }
                }
                Execute(pack, tx, "INSERT INTO pack_titles VALUES($k,$json,$stamp,$ready,$v)",
                    ("$k", key), ("$json", json), ("$stamp", rd.GetString(2)), ("$ready", ready), ("$v", rd.GetValue(4)));
                ++titles;
            }
        }
        if (titles == 0 || titles != state.Indexed)
            throw new InvalidDataException("Aucun index stable pour cette session GLPI. Attendez la première page vérifiée.");
        var info = new HistoryPackInfo(1, state.Installation, state.Scope, titles, bodies, state.Total,
            state.Cursor != null && state.Since == null ? null : state.LastFull, state.LastScanAt, state.Watermark, RelaisVectors.Model)
        {
            PassageCount = passageCount,
            PassageModel = TicketLibraryStore.PassageModel
        };
        Execute(pack, tx, "INSERT INTO pack_info VALUES($data)", ("$data", TicketLibraryRules.Serialize(info)));
        ct.ThrowIfCancellationRequested(); snapshot.Commit(); tx.Commit();
        return info;
    }, ct);

    internal static HistoryPackInfo ReadHistoryPackInfo(string path)
    {
        using var pack = OpenHistoryPack(path, false);
        using var cmd = Command(pack, null, "SELECT metadata FROM pack_info WHERE length(metadata)<16384");
        var info = JsonSerializer.Deserialize<HistoryPackInfo>(cmd.ExecuteScalar() as string ?? "null", TicketLibraryRules.Json);
        if (info == null || info.Format != 1 || !UpdateService.IsHash(info.Scope) || info.Titles is <= 0 or > CaptureTicketLimit ||
            ScalarLong(pack, null, "SELECT COUNT(*) FROM pack_info") != 1 ||
            info.Bodies < 0 || info.Bodies > info.Titles || info.Total is < 0 or > CaptureTicketLimit ||
            info.Watermark > DateTimeOffset.UtcNow || info.Scan > DateTimeOffset.UtcNow || info.Full > DateTimeOffset.UtcNow ||
            ScalarLong(pack, null, "SELECT COUNT(*) FROM pack_titles") != info.Titles ||
            ScalarLong(pack, null, "SELECT COUNT(*) FROM pack_bodies") != info.Bodies)
            throw new InvalidDataException("Le cache de diffusion est incohérent.");
        ValidatePackPassages(pack, info);
        return info;
    }

    // Validate once, before committing any import cursor. The composite primary
    // key also keeps each per-ticket lookup independent of the total pack size.
    private static void ValidatePackPassages(SqliteConnection pack, HistoryPackInfo info)
    {
        if (info.PassageModel is null or { Length: > 200 } || info.PassageModel.Any(char.IsControl) ||
            info.PassageCount < 0 || info.PassageCount > 0 && info.Bodies == 0)
            throw new InvalidDataException("Métadonnées des passages BGE invalides.");
        if (info.PassageModel.Length == 0)
        {
            if (info.PassageCount == 0 && ScalarLong(pack, null,
                "SELECT COUNT(*) FROM sqlite_schema WHERE name='pack_passages' COLLATE NOCASE") == 0) return;
            throw new InvalidDataException("Le modèle des passages BGE manque dans le cache.");
        }
        if (ScalarLong(pack, null, """
                SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND name='pack_passages' AND sql LIKE 'CREATE TABLE %'
                """) != 1 ||
            ScalarLong(pack, null, "SELECT COUNT(*) FROM pragma_table_xinfo('pack_passages')") != 3 ||
            ScalarLong(pack, null, """
                SELECT COUNT(*) FROM pragma_table_xinfo('pack_passages')
                WHERE hidden=0 AND ((name='ticket_key' AND type='TEXT' AND pk=1)
                    OR (name='hash' AND type='TEXT' AND pk=2)
                    OR (name='vector' AND type='BLOB' AND pk=0))
                """) != 3 || ScalarLong(pack, null, "SELECT COUNT(*) FROM pack_passages") != info.PassageCount)
            throw new InvalidDataException("Le schéma ou le nombre de passages BGE du cache est incohérent.");
    }

    internal Task RememberHistoryPackageAsync(HistorySync s, string digest, bool accepted, CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction();
        s.Package = digest; s.ImportComplete = !accepted; s.Imported = 0;
        SaveHistory(c, tx, s); tx.Commit(); return true;
    }, ct);

    // Every batch commits its own cursor. Reopening the pack after a power failure does
    // not require any GLPI request for already imported tickets.
    internal Task ImportPrivateHistoryBatchAsync(string path, HistoryPackInfo info, HistorySync state, CancellationToken ct) => Run(c =>
    {
        if (state.Installation != info.Installation || state.ImportComplete || state.Package.Length == 0)
            throw new InvalidOperationException("Import du cache impossible pour cette installation.");
        using var pack = OpenHistoryPack(path, false);
        using var tx = c.BeginTransaction();
        using var cmd = Command(pack, null, """
            SELECT t.rowid,t.ticket_key,t.seed_json,t.stamp,t.ready,t.vector,b.document_json
              FROM pack_titles t LEFT JOIN pack_bodies b ON b.ticket_key=t.ticket_key
             WHERE t.rowid>$start ORDER BY t.rowid LIMIT 100
            """, ("$start", state.Imported));
        // Keep a partial pack cheap to resume. Tickets without any exported
        // vectors stay in the normal bounded work queue instead of materialising
        // the entire unprocessed backlog in history_bge_parts during import.
        using var reusable = info.PassageCount > 0 && info.PassageModel == PassageModel
            ? Command(pack, null, "SELECT 1 FROM pack_passages WHERE ticket_key=$k LIMIT 1", ("$k", ""))
            : null;
        var initial = state.Imported;
        using (var rd = cmd.ExecuteReader())
        {
            while (rd.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (rd.GetInt64(0) != state.Imported + 1 || rd.GetString(2).Length > TicketLibraryRules.MaximumDocumentBytes)
                    throw new InvalidDataException("Ligne de cache invalide.");
                var key = rd.GetString(1);
                var seed = JsonSerializer.Deserialize<TicketLibrarySeed>(rd.GetString(2), TicketLibraryRules.Json)
                    ?? throw new InvalidDataException("Titre illisible.");
                if (ObjectIdentity.Installation(seed.Ticket.Url) != state.Installation ||
                    TicketLibraryRules.Key(seed.Ticket) != key || HistoryStamp(seed) != rd.GetString(3))
                    throw new InvalidDataException("Identifiant ou version de ticket incohérent.");
                if (!rd.IsDBNull(5) && info.Model == RelaisVectors.Model && rd.GetValue(5) is byte[] vector && vector.Length == 1024)
                    Execute(c, tx, "INSERT OR IGNORE INTO ticket_search_index_vectors VALUES($p,$k,$h,$m,$v)",
                        ("$p", state.Scope), ("$k", key), ("$h", SearchIndexTextHash(seed)), ("$m", info.Model), ("$v", vector));
                PutHistoryTitle(c, tx, state, seed, state.Run, false);
                if (rd.GetBoolean(4) && !rd.IsDBNull(6) && ImportHistoryBody(c, tx, key, seed, rd.GetString(6), state.Scope, ct))
                {
                    Execute(c, tx, "UPDATE history_queue SET pending=0,checked=unixepoch() WHERE run=$r AND ticket_key=$k", ("$r", state.Run), ("$k", key));
                    // The pending update enqueues local work. Leave it intact for
                    // older or incompatible models, or rebuild from approved text
                    // and reuse only matching vectors in this same transaction.
                    if (reusable != null)
                    {
                        reusable.Parameters["$k"].Value = key;
                        if (reusable.ExecuteScalar() is not null) PrepareHistoryTicket(c, tx, state, key, ct, pack);
                    }
                }
                ++state.Imported;
            }
        }
        if (state.Imported <= initial || state.Indexed != state.Imported) throw new InvalidDataException("Cache de diffusion incomplet.");
        if (state.Imported == info.Titles)
        {
            state.ImportComplete = true;
            // The issuer's observation is a useful offline snapshot, not evidence of
            // another account's visibility. Reconcile membership on that account.
            state.LastFull = info.Scope == state.Scope ? info.Full : null;
            state.Total = info.Total; state.LastScanAt = state.LastFull == null ? null : info.Scan;
            state.Watermark = state.LastFull == null ? null : info.Watermark;
            state.NextAt = null;
        }
        SaveHistoryTitles(c, tx, state);
        ct.ThrowIfCancellationRequested(); tx.Commit(); return true;
    }, ct);
}
