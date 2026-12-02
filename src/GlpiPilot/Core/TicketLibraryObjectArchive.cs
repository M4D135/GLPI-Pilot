using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed record ObjectArchiveState(string RunId, int Offset, int LastStart, string LastIdentity, bool Done, string? ReplaceRun = null);
public sealed record ObjectArchiveSummary(string Module, int Records, int Expected, bool Complete, string ObservedAt);
public sealed record ObjectArchiveHit(string Module, string Id, string Title, string[] Headers, string[] Cells, Dictionary<string, string> Fields, bool Truncated);
public sealed record ObjectDocumentRef(TicketReference Ticket, TicketObservedItem Document, string SourceHash);
public sealed record ObjectDocumentBatch(string Cursor, List<ObjectDocumentRef> Items);

public sealed partial class TicketLibraryStore
{
    private static void EnsureObjectArchive(SqliteConnection c) => Execute(c, null, """
        CREATE TABLE IF NOT EXISTS glpi_object_archives (
          installation TEXT NOT NULL, module TEXT NOT NULL, run_id TEXT NOT NULL, scope TEXT NOT NULL,
          first_hash TEXT NOT NULL, total INTEGER NOT NULL, next_start INTEGER NOT NULL, last_start INTEGER NOT NULL,
          last_hash TEXT NOT NULL, done INTEGER NOT NULL, observed_at TEXT NOT NULL, headers TEXT NOT NULL,
          PRIMARY KEY(installation,module));
        CREATE TABLE IF NOT EXISTS glpi_object_rows (
          installation TEXT NOT NULL,module TEXT NOT NULL,run_id TEXT NOT NULL,object_id TEXT NOT NULL,title TEXT NOT NULL,cells TEXT NOT NULL,fields TEXT NOT NULL,
          PRIMARY KEY(installation,module,run_id,object_id));
        """);

    internal Task<ObjectArchiveState> StartObjectArchiveAsync(string installation, string key, GlpiObjectListPage first, bool restart, CancellationToken ct)
        => Run(c =>
        {
            EnsureObjectArchive(c);
            using var read = Command(c, null, "SELECT run_id,next_start,last_start,last_hash,done,total,scope,first_hash FROM glpi_object_archives WHERE installation=$i AND module=$m", ("$i", installation), ("$m", key));
            using var reader = read.ExecuteReader();
            var previous = "";
            if (reader.Read())
            {
                previous = reader.GetString(0);
                if (!restart)
                {
                    if (reader.GetInt32(5) != first.Total || reader.GetString(6) != first.Scope || reader.GetString(7) != first.Identity)
                        throw new InvalidOperationException("La liste GLPI ou sa première page a changé. Choisissez « Recommencer le module » pour enregistrer son nouvel état.");
                    return new ObjectArchiveState(previous, reader.GetInt32(1), reader.GetInt32(2), reader.GetString(3), reader.GetBoolean(4));
                }
            }
            // Only the first successful page transaction can switch the active generation.
            return new ObjectArchiveState(Guid.NewGuid().ToString("N"), 0, 0, "", false, previous);
        }, ct);

    internal Task<ObjectArchiveState> SaveObjectPageAsync(string installation, string key, ObjectArchiveState prior, GlpiObjectListPage page, CancellationToken ct)
        => Run(c =>
        {
            if (page.Start != prior.Offset || page.Total < page.Start || page.Rows.Length != Math.Min(page.PageSize, page.Total - page.Start))
                throw new InvalidDataException("La page ne correspond pas au point de reprise.");
            using var tx = c.BeginTransaction();
            if (prior.ReplaceRun is { } previous)
            {
                if (previous.Length > 0 && Execute(c, tx, "DELETE FROM glpi_object_archives WHERE installation=$i AND module=$m AND run_id=$r",
                    ("$i", installation), ("$m", key), ("$r", previous)) != 1)
                    throw new InvalidOperationException("Une autre collecte a déjà remplacé cette archive.");
                if (Execute(c, tx, """
                    INSERT OR IGNORE INTO glpi_object_archives VALUES($i,$m,$run,$scope,$hash,$total,0,0,'',0,$now,$headers)
                    """, ("$i", installation), ("$m", key), ("$run", prior.RunId), ("$scope", page.Scope), ("$hash", page.Identity),
                    ("$total", page.Total), ("$now", DateTimeOffset.UtcNow.ToString("O")), ("$headers", JsonSerializer.Serialize(page.Headers))) != 1)
                    throw new InvalidOperationException("Une autre collecte a déjà commencé pour ce module.");
            }
            var next = checked(page.Start + page.Rows.Length);
            var done = next == page.Total;
            if (Execute(c, tx, """
                UPDATE glpi_object_archives SET next_start=$next,last_start=$start,last_hash=$hash,done=$done,observed_at=$now
                WHERE installation=$i AND module=$m AND run_id=$r AND next_start=$start AND done=0 AND scope=$scope AND total=$total
                """, ("$next", next), ("$start", page.Start), ("$hash", page.Identity), ("$done", done), ("$now", DateTimeOffset.UtcNow.ToString("O")),
                ("$i", installation), ("$m", key), ("$r", prior.RunId), ("$scope", page.Scope), ("$total", page.Total)) != 1)
                throw new InvalidOperationException("Un autre passage a modifié cette archive.");
            using var insert = Command(c, tx, """
                INSERT OR IGNORE INTO glpi_object_rows VALUES($i,$m,$r,$id,$title,$cells,$fields)
                """, ("$i", installation), ("$m", key), ("$r", prior.RunId), ("$id", ""), ("$title", ""), ("$cells", ""), ("$fields", ""));
            foreach (var row in page.Rows)
            {
                ct.ThrowIfCancellationRequested();
                insert.Parameters["$id"].Value = row.Id; insert.Parameters["$title"].Value = row.Title;
                insert.Parameters["$cells"].Value = JsonSerializer.Serialize(row.Cells);
                insert.Parameters["$fields"].Value = JsonSerializer.Serialize(row.Fields);
                if (insert.ExecuteNonQuery() != 1) throw new InvalidDataException("Identifiant répété entre deux pages. Le lot n’a pas été enregistré.");
            }
            if (done) Execute(c, tx, "DELETE FROM glpi_object_rows WHERE installation=$i AND module=$m AND run_id<>$r", ("$i", installation), ("$m", key), ("$r", prior.RunId));
            ct.ThrowIfCancellationRequested(); tx.Commit();
            return new ObjectArchiveState(prior.RunId, next, page.Start, page.Identity, done);
        }, ct);

    internal Task<List<ObjectArchiveSummary>> ObjectArchiveListAsync(string installation, CancellationToken ct) => Run(c =>
    {
        EnsureObjectArchive(c);
        using var q = Command(c, null, "SELECT module,next_start,total,done,observed_at FROM glpi_object_archives WHERE installation=$i ORDER BY module", ("$i", installation));
        using var r = q.ExecuteReader(); var items = new List<ObjectArchiveSummary>();
        while (r.Read()) items.Add(new(r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.GetBoolean(3), r.GetString(4)));
        return items;
    }, ct);

    internal Task<List<ObjectArchiveHit>> FindObjectsAsync(string installation, string module, string text, int offset, CancellationToken ct) => Run(c =>
    {
        EnsureObjectArchive(c);
        using var q = Command(c, null, """
            SELECT a.module,r.object_id,r.title,a.headers,r.cells,r.fields FROM glpi_object_archives a
            JOIN glpi_object_rows r USING(installation,module,run_id)
            WHERE a.installation=$i AND ($module='' OR a.module=$module)
              AND ($text='' OR r.object_id=$text OR instr(lower(r.title),lower($text))>0 OR EXISTS
                (SELECT 1 FROM json_each(r.cells) v WHERE instr(lower(v.value),lower($text))>0) OR EXISTS
                (SELECT 1 FROM json_each(r.fields) f WHERE instr(lower(f.value),lower($text))>0))
            ORDER BY a.module,length(r.object_id),r.object_id LIMIT 51 OFFSET $offset
            """, ("$i", installation), ("$module", module), ("$text", text), ("$offset", offset));
        using var registration = ct.Register(q.Cancel);
        using var r = q.ExecuteReader(); var result = new List<ObjectArchiveHit>();
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            var headers = JsonSerializer.Deserialize<string[]>(r.GetString(3)) ?? [];
            var cells = JsonSerializer.Deserialize<string[]>(r.GetString(4)) ?? [];
            var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(5)) ?? [];
            var previewHeaders = new List<string>();
            var previewCells = new List<string>();
            var previewFields = new Dictionary<string, string>();
            var budget = 24000;
            var truncated = false;
            string Preview(string value)
            {
                if (value.Length <= budget) { budget -= value.Length; return value; }
                truncated = true;
                var text = value[..budget]; budget = 0;
                return text + "…";
            }
            for (int i = 0; i < headers.Length && i < cells.Length; i++)
            {
                if (budget <= 0) { truncated = true; break; }
                previewHeaders.Add(Preview(headers[i])); previewCells.Add(Preview(cells[i]));
            }
            foreach (var (name, value) in fields)
            {
                if (budget < name.Length) { truncated = true; break; }
                budget -= name.Length;
                previewFields[name] = Preview(value);
            }
            result.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), previewHeaders.ToArray(), previewCells.ToArray(), previewFields, truncated));
        }
        return result;
    }, ct);

    internal Task<long> ExportObjectArchiveAsync(string installation, string module, string path, CancellationToken ct) => Run(c =>
    {
        EnsureObjectArchive(c);
        var target = Path.GetFullPath(path);
        if (!Path.GetExtension(target).Equals(".jsonl", StringComparison.OrdinalIgnoreCase)
            || target.Equals(DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choisissez une destination .jsonl pour les objets archivés.");
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            using var tx = c.BeginTransaction(deferred: true);
            long count = 0;
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                void Record(object value)
                {
                    ct.ThrowIfCancellationRequested();
                    JsonSerializer.Serialize(stream, value);
                    stream.WriteByte(10);
                }
                Record(new { kind = "glpi-object-archive", version = 1, installation });
                using (var q = Command(c, tx, "SELECT module,next_start,total,done,observed_at,headers FROM glpi_object_archives WHERE installation=$i AND ($m='' OR module=$m) ORDER BY module",
                    ("$i", installation), ("$m", module)))
                using (var reader = q.ExecuteReader())
                    while (reader.Read()) Record(new
                    {
                        kind = "module",
                        module = reader.GetString(0),
                        archived = reader.GetInt32(1),
                        expected = reader.GetInt32(2),
                        complete = reader.GetBoolean(3),
                        observedAt = reader.GetString(4),
                        headers = JsonSerializer.Deserialize<string[]>(reader.GetString(5))
                    });
                using var rows = Command(c, tx, """
                    SELECT r.module,r.object_id,r.title,r.cells,r.fields FROM glpi_object_rows r
                    JOIN glpi_object_archives a USING (installation,module,run_id)
                    WHERE r.installation=$i AND ($m='' OR r.module=$m) ORDER BY r.module,r.object_id
                    """, ("$i", installation), ("$m", module));
                using var r = rows.ExecuteReader();
                while (r.Read())
                {
                    Record(new
                    {
                        kind = "object",
                        module = r.GetString(0),
                        id = r.GetString(1),
                        title = r.GetString(2),
                        cells = JsonSerializer.Deserialize<string[]>(r.GetString(3)),
                        fields = JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(4))
                    });
                    count++;
                }
                stream.Flush(true);
            }
            ct.ThrowIfCancellationRequested(); tx.Commit();
            File.Move(temp, target, true);
            return count;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }, ct);

    internal Task<ObjectDocumentBatch> DocumentRefsAsync(string installation, string after, CancellationToken ct) => Run(c =>
    {
        // Scan only a bounded window. SQLite projects document references instead of
        // materializing all the large ticket bodies, or keeping a transaction open during download.
        using var q = Command(c, null, """
            WITH batch AS MATERIALIZED (
              SELECT ticket_key,content_hash,document_json FROM ticket_library_tickets
              WHERE installation=$i AND ticket_key>$after ORDER BY ticket_key LIMIT 32)
            SELECT b.ticket_key,b.content_hash,json_extract(b.document_json,'$.seed.ticket.id'),json_extract(b.document_json,'$.seed.ticket.url'),
                   j.value FROM batch b LEFT JOIN json_each(b.document_json,'$.detail.observedItems') j
              ON json_extract(j.value,'$.kind')='document' ORDER BY b.ticket_key
            """, ("$i", installation), ("$after", after));
        using var r = q.ExecuteReader(); var cursor = after; var items = new List<ObjectDocumentRef>();
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested(); cursor = r.GetString(0); if (r.IsDBNull(4)) continue;
            items.Add(new(new(r.GetString(2), r.GetString(3)), JsonSerializer.Deserialize<TicketObservedItem>(r.GetString(4), TicketLibraryRules.Json)!, r.GetString(1)));
        }
        return new ObjectDocumentBatch(cursor, items);
    }, ct);
}
