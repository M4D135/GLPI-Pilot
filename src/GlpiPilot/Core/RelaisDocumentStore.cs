using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

/// <summary>Local RAG documents, their source bytes and derived indexes. Never exported or synchronized with the GLPI library.</summary>
internal sealed class RelaisDocumentStore
{
    internal const string FileName = "documents.sqlite";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _connectionString;
    private bool _ready;
    internal string DatabasePath { get; }
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS documents_meta (singleton INTEGER PRIMARY KEY CHECK(singleton=1),version INTEGER NOT NULL);
        INSERT OR IGNORE INTO documents_meta VALUES(1,1);
        CREATE TABLE IF NOT EXISTS documents (
          id TEXT PRIMARY KEY,content_hash TEXT NOT NULL,format TEXT NOT NULL,enabled INTEGER NOT NULL,
          item_json TEXT NOT NULL,original BLOB NOT NULL,UNIQUE(content_hash,format));
        CREATE TABLE IF NOT EXISTS document_usage (
          theme TEXT NOT NULL,document_id TEXT NOT NULL,citations INTEGER NOT NULL,PRIMARY KEY(theme,document_id));
        CREATE TRIGGER IF NOT EXISTS document_usage_ad AFTER DELETE ON documents BEGIN
          DELETE FROM document_usage WHERE document_id=old.id; END;
        CREATE TABLE IF NOT EXISTS document_passages (
          rowid INTEGER PRIMARY KEY,id TEXT NOT NULL UNIQUE,document_id TEXT NOT NULL REFERENCES documents(id) ON DELETE CASCADE,
          ordinal INTEGER NOT NULL,location TEXT NOT NULL,body TEXT NOT NULL,content_hash TEXT NOT NULL,name TEXT NOT NULL,
          UNIQUE(document_id,ordinal));
        CREATE INDEX IF NOT EXISTS document_passages_document ON document_passages(document_id,ordinal);
        CREATE VIRTUAL TABLE IF NOT EXISTS document_fts USING fts5(body,name,content='document_passages',content_rowid='rowid',tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER IF NOT EXISTS document_passages_ai AFTER INSERT ON document_passages BEGIN
          INSERT INTO document_fts(rowid,body,name) VALUES(new.rowid,new.body,new.name); END;
        CREATE TRIGGER IF NOT EXISTS document_passages_ad AFTER DELETE ON document_passages BEGIN
          INSERT INTO document_fts(document_fts,rowid,body,name) VALUES('delete',old.rowid,old.body,old.name); END;
        CREATE TABLE IF NOT EXISTS document_vectors (
          passage_id TEXT NOT NULL REFERENCES document_passages(id) ON DELETE CASCADE,
          model TEXT NOT NULL,content_hash TEXT NOT NULL,vector BLOB NOT NULL,PRIMARY KEY(passage_id,model));
        CREATE INDEX IF NOT EXISTS document_vectors_model ON document_vectors(model,passage_id);
        """;
    private const string CountVectors = "(SELECT COUNT(*) FROM document_vectors v JOIN document_passages p ON p.id=v.passage_id WHERE p.document_id=d.id AND v.model=$model AND v.content_hash=p.content_hash)";

    internal RelaisDocumentStore(string path)
    {
        DatabasePath = TicketLibraryStore.ValidateDatabasePath(path);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 10 }.ToString();
    }

    internal static async Task<(string Name, string Format, byte[] Bytes, string Hash)> ReadSourceAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var name = Path.GetFileName(path);
        var format = Path.GetExtension(name).TrimStart('.').ToLowerInvariant(); if (format == "markdown") format = "md";
        if (format is not ("pdf" or "docx" or "xlsx" or "md" or "txt")) throw new InvalidDataException("Formats pris en charge : DOCX, PDF, MD, TXT et XLSX.");
        byte[] bytes;
        await using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            if (file.Length is 0 or > RelaisDocumentLimits.FileBytes) throw new InvalidDataException("Le document est vide ou dépasse 50 Mio.");
            using var buffer = new MemoryStream((int)file.Length); var block = new byte[81920];
            int read;
            while ((read = await file.ReadAsync(block, ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > RelaisDocumentLimits.FileBytes) throw new InvalidDataException("Le document dépasse 50 Mio.");
                await buffer.WriteAsync(block.AsMemory(0, read), ct).ConfigureAwait(false);
            }
            bytes = buffer.ToArray();
        }
        return (name, format, bytes, Hash(bytes));
    }

    internal async Task<RelaisDocumentImportResult> ImportAsync(string path, CancellationToken ct, string? expectedHash = null)
    {
        var (name, format, bytes, hash) = await ReadSourceAsync(path, ct).ConfigureAwait(false);
        if (expectedHash is not null && hash != expectedHash)
            throw new InvalidDataException("Le fichier a changé depuis l’aperçu. Vérifiez le nouveau document avant import.");
        return await StoreAsync(name, format, bytes, hash, ct).ConfigureAwait(false);
    }

    internal Task<RelaisDocumentImportResult> ImportOcrAsync(string name, string reviewed, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(reviewed);
        return StoreAsync(name, "txt", bytes, Hash(bytes), ct);
    }

    private async Task<RelaisDocumentImportResult> StoreAsync(string name, string format, byte[] bytes, string hash, CancellationToken ct)
    {
        var previous = await Run(c => Known(c, null, hash, format), ct).ConfigureAwait(false);
        if (previous is not null) return new(previous, true);
        var extracted = await Task.Run(() => RelaisDocumentTextReader.Extract(bytes, name, ct), ct).ConfigureAwait(false);
        var item = new RelaisDocumentItem
        {
            Id = Guid.NewGuid().ToString("N"), Name = extracted.Name, Format = extracted.Format, ContentHash = hash,
            ImportedAt = DateTimeOffset.UtcNow, PassageCount = extracted.Passages.Count, Pages = extracted.Pages,
            Bytes = bytes.LongLength, Warnings = extracted.Warnings, Detail = "Texte original importé ; préparation de l’assistant à lancer."
        };
        return await Run(c =>
        {
            using var tx = c.BeginTransaction();
            if (Known(c, tx, hash, format) is { } known) return new RelaisDocumentImportResult(known, true);
            if (Scalar(c, tx, "SELECT COUNT(*) FROM documents") >= RelaisDocumentLimits.Documents
                || Scalar(c, tx, "SELECT COALESCE(SUM(length(original)),0) FROM documents") + bytes.LongLength > RelaisDocumentLimits.StoredBytes)
                throw new InvalidOperationException("La bibliothèque de documents atteint sa limite (400 documents ou 1 Gio de sources). Retirez les documents devenus inutiles.");
            if (Scalar(c, tx, "SELECT COUNT(*) FROM document_passages") + extracted.Passages.Count > RelaisDocumentLimits.TotalPassages)
                throw new InvalidOperationException("La bibliothèque dépasserait 32 768 passages avec ce document. Retirez les documents devenus inutiles avant de l’importer ; les documents déjà présents sont conservés.");
            Execute(c, tx, "INSERT INTO documents(id,content_hash,format,enabled,item_json,original) VALUES($id,$hash,$format,1,$json,$bytes)",
                ("$id", item.Id), ("$hash", hash), ("$format", format), ("$json", Serialize(item)), ("$bytes", bytes));
            int ordinal = 0;
            foreach (var passage in extracted.Passages)
            {
                ct.ThrowIfCancellationRequested(); ordinal++;
                var id = item.Id + ":" + ordinal.ToString("D5", CultureInfo.InvariantCulture);
                Execute(c, tx, "INSERT INTO document_passages(id,document_id,ordinal,location,body,content_hash,name) VALUES($id,$document,$ordinal,$location,$body,$hash,$name)",
                    ("$id", id), ("$document", item.Id), ("$ordinal", ordinal), ("$location", passage.Location), ("$body", passage.Text), ("$hash", Hash(Encoding.UTF8.GetBytes(passage.Text))), ("$name", item.Name));
            }
            ct.ThrowIfCancellationRequested(); tx.Commit(); return new RelaisDocumentImportResult(item, false);
        }, ct).ConfigureAwait(false);
    }

    // Fixed categories and internal document ids only. No question, ticket, path, identity or time series.
    internal Task<bool> CountUsageAsync(string question, IReadOnlyList<string> documents, bool missing, CancellationToken ct)
    {
        var terms = TicketLibraryResolutionService.RelaisContentWords(question);
        var theme = terms.Select(key => key switch
        {
            "imprimer" or "photocopieur" or "scanner" or "toner" => "Impression et numérisation",
            "mail" or "outlook" or "exchange" or "messagerie" or "smtp" or "imap" => "Messagerie",
            "vpn" or "wi-fi" or "réseau" or "internet" or "wifi" or "ethernet" => "Réseau et accès distant",
            "compte" or "mot-de-passe" or "authentification" or "connexion" or "sso" or "mfa" => "Comptes et accès",
            "téléphone" or "teams" or "voip" or "casque" => "Téléphonie et réunion",
            "ordinateur" or "écran" or "clavier" or "disque" or "windows" or "macos" or "linux" => "Poste de travail",
            "excel" or "word" or "licence" or "sap" or "citrix" => "Applications",
            _ => ""
        }).FirstOrDefault(name => name.Length > 0) ?? "Autres demandes";
        var ids = documents.Distinct(StringComparer.Ordinal).ToList();
        if (missing) ids.Add("");
        return Run(c =>
        {
            using var tx = c.BeginTransaction();
            foreach (var id in ids)
                Execute(c, tx, """
                    INSERT INTO document_usage(theme,document_id,citations)
                    SELECT $theme,$id,1 WHERE $id='' OR EXISTS(SELECT 1 FROM documents WHERE id=$id AND enabled=1)
                    ON CONFLICT(theme,document_id) DO UPDATE SET citations=citations+1
                    """, ("$theme", theme), ("$id", id.Length == 0 ? "" : DocumentId(id)));
            ct.ThrowIfCancellationRequested(); tx.Commit(); return true;
        }, ct);
    }

    internal Task<IReadOnlyList<object>> UsageAsync(CancellationToken ct) => Run<IReadOnlyList<object>>(c =>
    {
        using var command = Command(c, null, "SELECT theme,document_id,citations FROM document_usage ORDER BY citations DESC,theme");
        using var rows = command.ExecuteReader();
        var summary = new List<object>();
        while (rows.Read()) summary.Add(new { theme = rows.GetString(0), documentId = rows.GetString(1), count = rows.GetInt64(2) });
        return summary;
    }, ct);

    internal Task<IReadOnlyList<RelaisDocumentItem>> ListAsync(CancellationToken ct) => Run<IReadOnlyList<RelaisDocumentItem>>(c =>
    {
        // The list needs a preview, not hundreds of complete generated analyses. GetAsync keeps the full analysis for its detail.
        using var command = Command(c, null, "SELECT json_set(d.item_json,'$.analysis',substr(json_extract(d.item_json,'$.analysis'),1,1000))," + CountVectors + " FROM documents d ORDER BY json_extract(d.item_json,'$.importedAt') DESC,d.id", ("$model", RelaisVectors.Model));
        using var rows = command.ExecuteReader(); var items = new List<RelaisDocumentItem>();
        while (rows.Read()) { ct.ThrowIfCancellationRequested(); items.Add(Item(rows.GetString(0), rows.GetInt32(1))); }
        return items;
    }, ct);

    internal Task<RelaisDocumentItem?> GetAsync(string id, CancellationToken ct) => Run(c => Read(c, null, DocumentId(id)), ct);

    internal Task<IReadOnlyList<RelaisDocumentPassage>> PassagesAsync(string id, CancellationToken ct) => Run<IReadOnlyList<RelaisDocumentPassage>>(c =>
    {
        using var command = Command(c, null, "SELECT id,document_id,ordinal,location,body,content_hash FROM document_passages WHERE document_id=$id ORDER BY ordinal", ("$id", DocumentId(id)));
        using var rows = command.ExecuteReader(); var passages = new List<RelaisDocumentPassage>();
        while (rows.Read()) { ct.ThrowIfCancellationRequested(); passages.Add(Passage(rows, 0)); }
        return passages;
    }, ct);

    internal Task<IReadOnlyList<RelaisDocumentPassage>> MissingVectorsAsync(string id, string model, CancellationToken ct, int limit = 8) => Run<IReadOnlyList<RelaisDocumentPassage>>(c =>
    {
        if (limit is < 1 or > 512) throw new ArgumentOutOfRangeException(nameof(limit));
        using var command = Command(c, null, """
            SELECT p.id,p.document_id,p.ordinal,p.location,p.body,p.content_hash FROM document_passages p
            WHERE p.document_id=$id AND NOT EXISTS (SELECT 1 FROM document_vectors v WHERE v.passage_id=p.id AND v.model=$model AND v.content_hash=p.content_hash)
            ORDER BY p.ordinal LIMIT $limit
            """, ("$id", DocumentId(id)), ("$model", Model(model)), ("$limit", limit));
        using var rows = command.ExecuteReader(); var passages = new List<RelaisDocumentPassage>();
        while (rows.Read()) { ct.ThrowIfCancellationRequested(); passages.Add(Passage(rows, 0)); }
        return passages;
    }, ct);

    internal Task<RelaisDocumentItem> DescribeAsync(string id, string authority, string owner, string edition, string reviewed, CancellationToken ct)
        => Change(id, null, item => item with { Authority = authority, Owner = owner, Edition = edition, Reviewed = reviewed }, ct);

    internal Task<bool> ReplaceAsync(string previous, string current, CancellationToken ct) => Run(c =>
    {
        if (previous == current) throw new InvalidDataException("Choisissez deux éditions différentes.");
        using var tx = c.BeginTransaction();
        var old = Require(c, tx, DocumentId(previous), null);
        var next = Require(c, tx, DocumentId(current), null);
        if (!old.Enabled || next.PassageCount == 0) throw new InvalidDataException("Le guide précédent a changé ou la nouvelle édition est vide.");
        foreach (var item in new[] { old with { Enabled = false, SupersededBy = next.Id }, next with { Enabled = true, SupersededBy = "" } })
            Execute(c, tx, "UPDATE documents SET item_json=$json,enabled=$enabled WHERE id=$id", ("$json", Serialize(item)), ("$enabled", item.Enabled ? 1 : 0), ("$id", item.Id));
        ct.ThrowIfCancellationRequested(); tx.Commit(); return true;
    }, ct);

    internal Task<RelaisDocumentItem> EnabledAsync(string id, bool enabled, CancellationToken ct) => Change(id, null, item => item with { Enabled = enabled, SupersededBy = enabled ? "" : item.SupersededBy }, ct);

    internal Task<bool> RemoveAsync(string id, CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction();
        var removed = Execute(c, tx, "DELETE FROM documents WHERE id=$id", ("$id", DocumentId(id))) > 0;
        // FTS5 retains old text in its segments until they are merged. Purge those obsolete segments with the source.
        if (removed) Execute(c, tx, "INSERT INTO document_fts(document_fts) VALUES('optimize')");
        ct.ThrowIfCancellationRequested(); tx.Commit();
        return removed;
    }, ct);

    internal Task<RelaisDocumentItem> StateAsync(string id, string expectedHash, string state, string detail, CancellationToken ct) =>
        Change(id, expectedHash, item => item with { State = State(state), Detail = Detail(detail) }, ct);

    internal Task<RelaisDocumentItem> AnalysisStateAsync(string id, string expectedHash, string state, string detail, int analyzedPassages, CancellationToken ct) =>
        Change(id, expectedHash, item =>
        {
            int count = Progress(analyzedPassages, item.PassageCount);
            if (state == "ready" && count < item.PassageCount) throw new InvalidDataException("Une analyse incomplète ne peut pas être déclarée terminée.");
            return item with { AnalysisState = State(state), AnalysisDetail = Detail(detail), AnalyzedPassages = count };
        }, ct);

    internal Task<RelaisDocumentItem> AnalysisAsync(string id, string expectedHash, string model, string text, CancellationToken ct,
        int analyzedPassages = -1, string state = "ready", string detail = "") => Change(id, expectedHash, item =>
    {
        if (text.Length > RelaisDocumentLimits.AnalysisCharacters) throw new InvalidDataException("L’analyse dépasse la limite de texte conservé.");
        int count = analyzedPassages < 0 ? item.PassageCount : Progress(analyzedPassages, item.PassageCount);
        if (state == "ready" && count < item.PassageCount) throw new InvalidDataException("Une analyse incomplète ne peut pas être déclarée terminée.");
        return item with { Analysis = text, AnalysisModel = Model(model), AnalysisState = State(state), AnalysisDetail = Detail(detail), AnalyzedPassages = count };
    }, ct);

    internal Task<RelaisDocumentItem> IndexStateAsync(string id, string expectedHash, string state, string detail, CancellationToken ct) =>
        Change(id, expectedHash, item =>
        {
            if (state == "ready" && item.EmbeddedPassages < item.PassageCount) throw new InvalidDataException("Un index incomplet ne peut pas être déclaré terminé.");
            return item with { IndexState = State(state), IndexDetail = Detail(detail) };
        }, ct);

    internal Task<int> SaveVectorsAsync(string id, string expectedHash, string model, IReadOnlyList<RelaisDocumentVector> vectors, CancellationToken ct) => Run(c =>
    {
        if (vectors.Count > 512) throw new InvalidDataException("L’indexation doit enregistrer des lots de 512 passages au maximum.");
        model = Model(model); id = DocumentId(id); HashValue(expectedHash);
        if (vectors.Select(v => v.PassageId).Distinct(StringComparer.Ordinal).Count() != vectors.Count) throw new InvalidDataException("Un lot de vecteurs contient plusieurs fois le même passage.");
        int dimensions = vectors.Count == 0 ? 0 : vectors[0].Vector.Length;
        if (vectors.Any(v => v.Vector.Length is 0 or > 8192 || v.Vector.Length != dimensions || v.Vector.All(b => b == 0))) throw new InvalidDataException("Un vecteur de document est vide ou incohérent.");
        using var tx = c.BeginTransaction(); Require(c, tx, id, expectedHash);
        using (var dimension = Command(c, tx, "SELECT length(vector) FROM document_vectors WHERE model=$model LIMIT 1", ("$model", model)))
            if (dimension.ExecuteScalar() is long known && vectors.Count > 0 && known != dimensions) throw new InvalidDataException("La dimension du modèle d’indexation a changé.");
        foreach (var vector in vectors)
        {
            ct.ThrowIfCancellationRequested(); PassageId(vector.PassageId); HashValue(vector.ContentHash);
            using var check = Command(c, tx, "SELECT COUNT(*) FROM document_passages WHERE id=$passage AND document_id=$id AND content_hash=$hash",
                ("$passage", vector.PassageId), ("$id", id), ("$hash", vector.ContentHash));
            if (Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) != 1) throw Changed();
            Execute(c, tx, "INSERT INTO document_vectors(passage_id,model,content_hash,vector) VALUES($passage,$model,$hash,$vector) ON CONFLICT(passage_id,model) DO UPDATE SET content_hash=excluded.content_hash,vector=excluded.vector",
                ("$passage", vector.PassageId), ("$model", model), ("$hash", vector.ContentHash), ("$vector", vector.Vector));
        }
        ct.ThrowIfCancellationRequested(); tx.Commit(); return vectors.Count;
    }, ct);

    internal Task<IReadOnlyList<RelaisDocumentVectorHit>> VectorsAsync(string model, CancellationToken ct, int offset = 0, int limit = 4096) => Run<IReadOnlyList<RelaisDocumentVectorHit>>(c =>
    {
        if (offset < 0 || limit is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(limit));
        using var command = Command(c, null, """
            SELECT d.id,json_extract(d.item_json,'$.name'),d.content_hash,p.id,p.document_id,p.ordinal,p.location,p.body,p.content_hash,v.vector
            FROM document_vectors v JOIN document_passages p ON p.id=v.passage_id JOIN documents d ON d.id=p.document_id
            WHERE d.enabled=1 AND v.model=$model AND v.content_hash=p.content_hash
            ORDER BY p.id LIMIT $limit OFFSET $offset
            """, ("$model", Model(model)), ("$limit", limit), ("$offset", offset));
        using var rows = command.ExecuteReader(); var result = new List<RelaisDocumentVectorHit>();
        while (rows.Read()) { ct.ThrowIfCancellationRequested(); result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), Passage(rows, 3), rows.GetFieldValue<byte[]>(9))); }
        return result;
    }, ct);

    internal Task<IReadOnlyList<RelaisDocumentHit>> SearchAsync(string question, int limit, CancellationToken ct) => Run<IReadOnlyList<RelaisDocumentHit>>(c =>
    {
        if (question.Length > 12000 || limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        var match = TicketLibraryResolutionService.RelaisFts(question);
        if (match.Length == 0) return [];
        using var command = Command(c, null, "SELECT json_set(d.item_json,'$.analysis',substr(json_extract(d.item_json,'$.analysis'),1,1000))," + CountVectors + ",p.id,p.document_id,p.ordinal,p.location,p.body,p.content_hash,bm25(document_fts,1.0,0.5) " +
            "FROM document_fts JOIN document_passages p ON p.rowid=document_fts.rowid JOIN documents d ON d.id=p.document_id " +
            "WHERE document_fts MATCH $match AND d.enabled=1 ORDER BY bm25(document_fts,1.0,0.5),p.id LIMIT $limit",
            ("$model", RelaisVectors.Model), ("$match", match), ("$limit", limit));
        using var rows = command.ExecuteReader(); var result = new List<RelaisDocumentHit>();
        while (rows.Read()) { ct.ThrowIfCancellationRequested(); result.Add(new(Item(rows.GetString(0), rows.GetInt32(1)), Passage(rows, 2), -rows.GetDouble(8))); }
        return result;
    }, ct);

    internal Task<RelaisDocumentHit?> ReadPassageAsync(string id, CancellationToken ct, bool enabledOnly = true) => Run(c =>
    {
        using var command = Command(c, null, "SELECT d.item_json," + CountVectors + ",p.id,p.document_id,p.ordinal,p.location,p.body,p.content_hash " +
            "FROM document_passages p JOIN documents d ON d.id=p.document_id WHERE p.id=$id AND ($all=1 OR d.enabled=1)",
            ("$model", RelaisVectors.Model), ("$id", PassageId(id)), ("$all", enabledOnly ? 0 : 1));
        using var row = command.ExecuteReader(); return row.Read() ? new RelaisDocumentHit(Item(row.GetString(0), row.GetInt32(1)), Passage(row, 2)) : null;
    }, ct);

    internal Task<bool> CurrentAsync(string documentId, string documentHash, string passageId, string passageHash, CancellationToken ct) => Run(c =>
    {
        using var command = Command(c, null, "SELECT COUNT(*) FROM documents d JOIN document_passages p ON p.document_id=d.id WHERE d.id=$document AND d.content_hash=$documentHash AND d.enabled=1 AND p.id=$passage AND p.content_hash=$passageHash",
            ("$document", DocumentId(documentId)), ("$documentHash", HashValue(documentHash)), ("$passage", PassageId(passageId)), ("$passageHash", HashValue(passageHash)));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }, ct);

    internal Task<RelaisDocumentOriginal?> OriginalAsync(string id, CancellationToken ct) => Run(c =>
    {
        using var command = Command(c, null, "SELECT json_extract(item_json,'$.name'),original FROM documents WHERE id=$id", ("$id", DocumentId(id)));
        using var row = command.ExecuteReader(); return row.Read() ? new RelaisDocumentOriginal(row.GetString(0), row.GetFieldValue<byte[]>(1)) : null;
    }, ct);

    private Task<RelaisDocumentItem> Change(string id, string? expectedHash, Func<RelaisDocumentItem, RelaisDocumentItem> change, CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction();
        var before = Require(c, tx, DocumentId(id), expectedHash);
        var after = change(before);
        Execute(c, tx, "UPDATE documents SET item_json=$json,enabled=$enabled WHERE id=$id", ("$json", Serialize(after)), ("$enabled", after.Enabled ? 1 : 0), ("$id", id));
        ct.ThrowIfCancellationRequested(); tx.Commit(); return after;
    }, ct);

    private async Task<T> Run<T>(Func<SqliteConnection, T> operation, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested(); TicketLibraryStore.ValidateDatabasePath(DatabasePath);
                Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
                using var c = new SqliteConnection(_connectionString); c.Open();
                Execute(c, null, "PRAGMA foreign_keys=ON; PRAGMA secure_delete=ON; PRAGMA journal_mode=DELETE;");
                if (!_ready)
                {
                    using var tx = c.BeginTransaction(); Execute(c, tx, Schema);
                    if (Scalar(c, tx, "SELECT version FROM documents_meta WHERE singleton=1") != 1) throw new InvalidDataException("Cette version de la bibliothèque documentaire n’est pas prise en charge. Elle est conservée.");
                    ct.ThrowIfCancellationRequested(); tx.Commit(); _ready = true;
                }
                using var interrupt = ct.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
                ct.ThrowIfCancellationRequested();
                try { return operation(c); }
                catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
            }, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private static RelaisDocumentItem? Read(SqliteConnection c, SqliteTransaction? tx, string id)
    {
        using var command = Command(c, tx, "SELECT d.item_json," + CountVectors + " FROM documents d WHERE d.id=$id", ("$id", id), ("$model", RelaisVectors.Model));
        using var reader = command.ExecuteReader(); return reader.Read() ? Item(reader.GetString(0), reader.GetInt32(1)) : null;
    }
    private static RelaisDocumentItem? Known(SqliteConnection c, SqliteTransaction? tx, string hash, string format)
    {
        using var command = Command(c, tx, "SELECT d.item_json," + CountVectors + " FROM documents d WHERE d.content_hash=$hash AND d.format=$format", ("$hash", hash), ("$format", format), ("$model", RelaisVectors.Model));
        using var reader = command.ExecuteReader(); return reader.Read() ? Item(reader.GetString(0), reader.GetInt32(1)) : null;
    }
    private static RelaisDocumentItem Require(SqliteConnection c, SqliteTransaction? tx, string id, string? hash)
    {
        var item = Read(c, tx, id) ?? throw Changed();
        if (hash is not null && item.ContentHash != HashValue(hash)) throw Changed(); return item;
    }
    private static RelaisDocumentItem Item(string json, int embedded)
    {
        var item = JsonSerializer.Deserialize<RelaisDocumentItem>(json, Json) ?? throw new InvalidDataException("Un document de la bibliothèque est illisible.");
        return item with { EmbeddedPassages = embedded, IndexState = item.IndexState == "ready" && embedded < item.PassageCount ? (embedded == 0 ? "pending" : "partial") : item.IndexState };
    }
    private static RelaisDocumentPassage Passage(SqliteDataReader row, int i) => new(row.GetString(i), row.GetString(i + 1), row.GetInt32(i + 2), row.GetString(i + 3), row.GetString(i + 4), row.GetString(i + 5));
    private static string Serialize(RelaisDocumentItem item) => JsonSerializer.Serialize(item, Json);
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static string HashValue(string hash) => Regex.IsMatch(hash, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant) ? hash : throw new InvalidDataException("Empreinte de document invalide.");
    private static string DocumentId(string id) => Regex.IsMatch(id, "^[a-f0-9]{32}$", RegexOptions.CultureInvariant) ? id : throw new InvalidDataException("Identifiant de document invalide.");
    private static string PassageId(string id) => Regex.IsMatch(id, "^[a-f0-9]{32}:[0-9]{5}$", RegexOptions.CultureInvariant) ? id : throw new InvalidDataException("Identifiant de passage invalide.");
    private static string Model(string model) => model.Length is > 0 and <= 120 && !model.Any(char.IsControl) ? model : throw new InvalidDataException("Modèle de document invalide.");
    private static string State(string state) => Regex.IsMatch(state, "^[a-z][a-z-]{0,39}$", RegexOptions.CultureInvariant) ? state : throw new InvalidDataException("État de document invalide.");
    private static string Detail(string detail) => detail.Length <= 2000 && !detail.Contains('\0') ? detail : throw new InvalidDataException("Le détail de préparation du document est trop long.");
    private static int Progress(int value, int total) => value >= 0 && value <= total ? value : throw new InvalidDataException("Progression documentaire invalide.");
    private static InvalidOperationException Changed() => new("Le document a été retiré ou a changé pendant sa préparation. Relisez la bibliothèque.");
    private static SqliteCommand Command(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] parameters) => TicketLibraryStore.Command(c, tx, sql, parameters);
    private static int Execute(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] parameters) => TicketLibraryStore.Execute(c, tx, sql, parameters);
    private static long Scalar(SqliteConnection c, SqliteTransaction? tx, string sql) => TicketLibraryStore.ScalarLong(c, tx, sql);
}
