using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

/// <summary>How the memory is sealed on disk: for the current Windows account. The checks of other systems bring their own.</summary>
internal sealed record RelaisMemoryCipher(Func<byte[], byte[]> Protect, Func<byte[], byte[]> Open)
{
    private const string Description = "GLPI Pilot assistant memory";
    internal static RelaisMemoryCipher? Account { get; } = !OperatingSystem.IsWindows() ? null
        : new(plain => LanguageAssistantStore.Protect(plain, false, Description), closed => LanguageAssistantStore.Protect(closed, true, Description));
}

/// <summary>What will go for good, as the person is shown it before: each memory with the versions it replaced.</summary>
internal sealed record RelaisMemoryPreview(string Token, IReadOnlyList<RelaisMemoryItem> Items, DateTimeOffset ExpiresAt);

/// <summary>The memory of the assistant on this workstation: a file of its own, nothing in clear, and no index on disk. Its few hundred
/// sentences are opened in memory and searched there. Short transactions only; a forgotten memory leaves no byte in the file.</summary>
internal sealed class RelaisMemoryStore
{
    internal const string FileName = "memoire.sqlite";
    private const string Version = "1";
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS memory_meta (key TEXT PRIMARY KEY, value BLOB NOT NULL);
        CREATE TABLE IF NOT EXISTS memory_items (
          id TEXT PRIMARY KEY, state TEXT NOT NULL CHECK(state IN ('actif','remplace')), created_at TEXT NOT NULL, replaces TEXT NOT NULL,
          payload BLOB NOT NULL, vector BLOB, uses INTEGER NOT NULL DEFAULT 0, used_at TEXT);
        CREATE TABLE IF NOT EXISTS memory_forgotten (mark BLOB PRIMARY KEY, forgotten_at TEXT NOT NULL);
        """;

    private readonly RelaisMemoryCipher? _cipher;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, (HashSet<string> Ids, long Revision, bool All, DateTimeOffset Expires)> _previews = new(StringComparer.Ordinal);
    private (long Revision, List<RelaisMemoryItem> Items, int Unreadable)? _open;
    private int _generation;
    private bool _ready;

    internal RelaisMemoryStore(string path, RelaisMemoryCipher? cipher = null)
    {
        DatabasePath = TicketLibraryStore.ValidateDatabasePath(path);
        _cipher = cipher ?? RelaisMemoryCipher.Account;
    }

    internal string DatabasePath { get; }
    /// <summary>Nothing is kept where nothing can be sealed.</summary>
    internal bool Available => _cipher is not null;
    /// <summary>What was opened in memory is let go: the session is locked.</summary>
    internal void Close() { Interlocked.Increment(ref _generation); _open = null; lock (_previews) _previews.Clear(); }

    /// <summary>Every memory that can be read, the oldest first, and how many cannot.</summary>
    internal Task<(IReadOnlyList<RelaisMemoryItem> Items, int Unreadable)> ReadAsync(CancellationToken ct) => Run<(IReadOnlyList<RelaisMemoryItem>, int)>(c =>
    {
        var (items, unreadable) = Open(c);
        using var command = TicketLibraryStore.Command(c, null, "SELECT id,uses,used_at FROM memory_items");
        using var reader = command.ExecuteReader();
        var uses = new Dictionary<string, (long Uses, DateTimeOffset? At)>(StringComparer.Ordinal);
        while (reader.Read()) uses[reader.GetString(0)] = (reader.GetInt64(1), reader.IsDBNull(2) ? null : Date(reader.GetString(2)));
        return (items.Select(item => uses.TryGetValue(item.Id, out var use) ? item with { Uses = use.Uses, UsedAt = use.At } : item).ToList(), unreadable);
    }, ct, () => ([], 0));

    /// <summary>The memories served in one space of one installation, each in its current version.</summary>
    internal Task<IReadOnlyList<RelaisMemoryItem>> ServedAsync(string installation, bool published, CancellationToken ct) => Run<IReadOnlyList<RelaisMemoryItem>>(c =>
        Open(c).Items.Where(item => item.IsActive && item.Public == published && item.Installation == installation).ToList(), ct, () => []);

    /// <summary>Keeps a memory. One that says the same is returned instead; one that was forgotten is refused.</summary>
    internal Task<(RelaisMemoryItem Item, bool Known)> AddAsync(RelaisMemoryItem item, byte[]? vector, CancellationToken ct) => Run(c =>
    {
        var kept = RelaisMemoryRules.Checked(item);
        using var tx = c.BeginTransaction();
        var items = Open(c, tx).Items;
        if (Same(items, kept) is { } known) return (known, true);
        Refuse(c, tx, kept);
        if (items.Count >= RelaisMemoryThresholds.Items) throw new RelaisMemoryRefusedException(RelaisMemoryRules.Full);
        return (Insert(c, tx, kept, "", vector), false);
    }, ct);

    /// <summary>Keeps the current version of a memory in place of another, which is no longer served.</summary>
    internal Task<RelaisMemoryItem> CorrectAsync(string id, Func<RelaisMemoryItem, RelaisMemoryItem> correct, byte[]? vector, CancellationToken ct) => Run(c =>
    {
        using var tx = c.BeginTransaction();
        var items = Open(c, tx).Items;
        var current = items.FirstOrDefault(item => item.Id == id) ?? throw new RelaisMemoryRefusedException(RelaisMemoryRules.Gone);
        if (!current.IsActive) throw new RelaisMemoryRefusedException("Ce souvenir a déjà été corrigé : corrigez sa version courante.");
        var kept = RelaisMemoryRules.Checked(correct(current));
        // The space of a memory never changes with its text.
        kept = kept with { Installation = current.Installation, Public = current.Public };
        if (kept.Kind == current.Kind && RelaisMemoryRules.Identity(kept) == RelaisMemoryRules.Identity(current) && kept.Text == current.Text) throw new RelaisMemoryRefusedException("Rien n’a changé.");
        if (Same(items, kept) is { } known && known.Id != id) throw new RelaisMemoryRefusedException("Un autre souvenir dit déjà la même chose.");
        Refuse(c, tx, kept);
        if (items.Count >= RelaisMemoryThresholds.Items) throw new RelaisMemoryRefusedException(RelaisMemoryRules.Full);
        TicketLibraryStore.Execute(c, tx, "UPDATE memory_items SET state=$state WHERE id=$id", ("$state", RelaisMemoryItem.Replaced), ("$id", id));
        return Insert(c, tx, kept, id, vector);
    }, ct);

    /// <summary>What forgetting some memories takes away: a current one goes with every version it replaced, an older one alone.</summary>
    internal Task<RelaisMemoryPreview> ForgetPreviewAsync(IReadOnlyCollection<string> ids, CancellationToken ct) => Run(c =>
    {
        var items = Open(c).Items;
        var gone = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var item = items.FirstOrDefault(i => i.Id == id) ?? throw new RelaisMemoryRefusedException(RelaisMemoryRules.Gone);
            gone.Add(item.Id);
            if (item.IsActive) gone.UnionWith(Versions(items, item).Select(version => version.Id));
        }
        if (gone.Count == 0) throw new RelaisMemoryRefusedException("Choisissez ce qu’il faut oublier.");
        return Preview(Revision(c, null), gone, items.Where(item => gone.Contains(item.Id)).OrderByDescending(item => item.CreatedAt).ToList(), all: false);
    }, ct, () => throw new RelaisMemoryRefusedException(RelaisMemoryRules.Gone));

    /// <summary>What emptying the memory takes away, unreadable memories and the marks of forgotten ones included.</summary>
    internal async Task<RelaisMemoryPreview> ClearPreviewAsync(CancellationToken ct)
    {
        try { return await Run(c => Preview(Revision(c, null), [], Open(c).Items.OrderByDescending(item => item.CreatedAt).ToList(), all: true), ct,
            () => new("", [], DateTimeOffset.UtcNow)).ConfigureAwait(false); }
        // A file that is no memory any more can still be taken away.
        catch (Exception error) when (error is SqliteException { SqliteErrorCode: SQLitePCL.raw.SQLITE_NOTADB or SQLitePCL.raw.SQLITE_CORRUPT }) { return Preview(Damaged, [], [], all: true); }
    }
    private const long Damaged = -1;

    /// <summary>Forgets what a preview showed: rows, vectors and every byte of them in the file. Only a mark that says nothing is left, so
    /// that what was forgotten does not come back.</summary>
    internal async Task<int> ForgetAsync(string token, CancellationToken ct)
    {
        var (ids, revision, all, expires) = Take(token);
        if (revision == Damaged) { await EraseAsync(ct).ConfigureAwait(false); return 0; }
        var forgotten = await Run(c =>
        {
            List<byte[]> bytes;
            int count;
            using (var tx = c.BeginTransaction())
            {
                var items = Open(c, tx).Items;
                if (expires < DateTimeOffset.UtcNow || revision != Revision(c, tx)) throw new RelaisMemoryRefusedException("La mémoire a changé depuis cet aperçu. Relancez la demande.");
                bytes = Sealed(c, tx, all ? null : ids);
                if (all)
                {
                    count = (int)TicketLibraryStore.ScalarLong(c, tx, "SELECT COUNT(*) FROM memory_items");
                    foreach (var table in new[] { "memory_items", "memory_forgotten", "memory_meta" }) TicketLibraryStore.Execute(c, tx, "DELETE FROM " + table);
                }
                else
                {
                    var salt = Salt(c, tx);
                    foreach (var item in items.Where(item => ids.Contains(item.Id)))
                    {
                        TicketLibraryStore.Execute(c, tx, "INSERT OR IGNORE INTO memory_forgotten VALUES($mark,$date)", ("$mark", RelaisMemoryRules.Mark(salt, item)), ("$date", Date(DateTimeOffset.UtcNow)));
                        // An older version that goes alone hands over the place it had taken.
                        TicketLibraryStore.Execute(c, tx, "UPDATE memory_items SET replaces=(SELECT replaces FROM memory_items WHERE id=$id) WHERE replaces=$id", ("$id", item.Id));
                        TicketLibraryStore.Execute(c, tx, "DELETE FROM memory_items WHERE id=$id", ("$id", item.Id));
                    }
                    count = ids.Count;
                    Touch(c, tx);
                }
                tx.Commit();
            }
            _open = null;
            // The pages freed are dropped with whatever they still held, then the file itself is read to prove it.
            foreach (var attempt in new[] { 1, 2 })
            {
                TicketLibraryStore.Execute(c, null, "VACUUM;");
                TicketLibraryStore.Execute(c, null, "PRAGMA wal_checkpoint(TRUNCATE);");
                if (!Holds(bytes)) return count;
            }
            throw new IOException("L’effacement n’a pas pu être vérifié dans le fichier de la mémoire. Fermez les autres fenêtres de GLPI-AIPilot, puis utilisez « Tout effacer ».");
        }, ct).ConfigureAwait(false);
        if (all) await EraseAsync(ct).ConfigureAwait(false);
        return forgotten;
    }

    /// <summary>Notes that memories were served.</summary>
    internal Task UsedAsync(IReadOnlyCollection<string> ids, CancellationToken ct) => ids.Count == 0 ? Task.CompletedTask : Run(c =>
    {
        using var tx = c.BeginTransaction();
        foreach (var id in ids) TicketLibraryStore.Execute(c, tx, "UPDATE memory_items SET uses=uses+1,used_at=$date WHERE id=$id", ("$date", Date(DateTimeOffset.UtcNow)), ("$id", id));
        tx.Commit();
        return true;
    }, ct, () => false);

    /// <summary>Keeps the vectors of memories that had none.</summary>
    internal Task VectorsAsync(IReadOnlyDictionary<string, byte[]> vectors, CancellationToken ct) => vectors.Count == 0 ? Task.CompletedTask : Run(c =>
    {
        using (var tx = c.BeginTransaction())
        {
            foreach (var (id, vector) in vectors) TicketLibraryStore.Execute(c, tx, "UPDATE memory_items SET vector=$vector WHERE id=$id", ("$vector", Seal(vector)), ("$id", id));
            tx.Commit();
        }
        if (_open is { } open) _open = open with { Items = open.Items.Select(item => vectors.TryGetValue(item.Id, out var vector) ? item with { Vector = vector } : item).ToList() };
        return true;
    }, ct, () => false);

    /// <summary>The versions a memory replaced, the latest first.</summary>
    internal static IReadOnlyList<RelaisMemoryItem> Versions(IReadOnlyList<RelaisMemoryItem> items, RelaisMemoryItem current)
    {
        var versions = new List<RelaisMemoryItem>();
        for (var before = current.Replaces; before.Length > 0 && versions.Count <= items.Count; before = versions[^1].Replaces)
        {
            if (items.FirstOrDefault(item => item.Id == before) is not { } version) break;
            versions.Add(version);
        }
        return versions;
    }

    // ----- Storage -----
    private async Task<T> Run<T>(Func<SqliteConnection, T> operation, CancellationToken ct, Func<T>? absent = null)
    {
        if (!Available) return absent is not null ? absent() : throw new PlatformNotSupportedException("La mémoire de l’assistant est chiffrée par le compte Windows : elle n’existe que sous Windows.");
        var generation = _generation;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                TicketLibraryStore.ValidateDatabasePath(DatabasePath);
                // Asking makes no file: only what is kept does.
                var existed = File.Exists(DatabasePath);
                if (absent is not null && !existed) return absent();
                Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
                var settings = new SqliteConnectionStringBuilder { DataSource = DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 10 };
                using var c = new SqliteConnection(settings.ToString());
                c.Open();
                TicketLibraryStore.Execute(c, null, "PRAGMA secure_delete=ON; PRAGMA temp_store=MEMORY; PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL;");
                if (!_ready || !existed) using (var tx = c.BeginTransaction())
                {
                    TicketLibraryStore.Execute(c, tx, Schema);
                    TicketLibraryStore.Execute(c, tx, "INSERT OR IGNORE INTO memory_meta VALUES('version',$version),('revision','0')", ("$version", Version));
                    if (Meta(c, tx, "version") is string version && version != Version) throw new InvalidDataException("Version de la mémoire non prise en charge. Le fichier est conservé.");
                    tx.Commit();
                    _ready = true;
                }
                try { return operation(c); }
                // The session was locked meanwhile: nothing that was opened stays.
                finally { if (generation != _generation) _open = null; }
            }, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private static object? Meta(SqliteConnection c, SqliteTransaction? tx, string key)
    {
        using var command = TicketLibraryStore.Command(c, tx, "SELECT value FROM memory_meta WHERE key=$key", ("$key", key));
        return command.ExecuteScalar();
    }
    private static long Revision(SqliteConnection c, SqliteTransaction? tx) => Convert.ToInt64(Meta(c, tx, "revision"), CultureInfo.InvariantCulture);
    private static void Touch(SqliteConnection c, SqliteTransaction tx) =>
        TicketLibraryStore.Execute(c, tx, "UPDATE memory_meta SET value=CAST(value AS INTEGER)+1 WHERE key='revision'");

    // The memories in clear, kept in memory until one changes. One that this account cannot open is counted, never lost.
    private (List<RelaisMemoryItem> Items, int Unreadable) Open(SqliteConnection c, SqliteTransaction? tx = null)
    {
        var revision = Revision(c, tx);
        if (_open is { } open && open.Revision == revision) return (open.Items, open.Unreadable);
        var items = new List<RelaisMemoryItem>();
        var unreadable = 0;
        using var command = TicketLibraryStore.Command(c, tx, "SELECT id,state,created_at,replaces,payload,vector,uses,used_at FROM memory_items ORDER BY created_at,id");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            try
            {
                var item = JsonSerializer.Deserialize<RelaisMemoryItem>(_cipher!.Open((byte[])reader.GetValue(4))) ?? throw new InvalidDataException();
                items.Add(item with
                {
                    Id = reader.GetString(0), State = reader.GetString(1), CreatedAt = Date(reader.GetString(2)), Replaces = reader.GetString(3),
                    Vector = reader.IsDBNull(5) ? null : Vector(_cipher.Open((byte[])reader.GetValue(5))), Uses = reader.GetInt64(6), UsedAt = reader.IsDBNull(7) ? null : Date(reader.GetString(7))
                });
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or CryptographicException or InvalidDataException or JsonException or FormatException) { unreadable++; }
        }
        _open = (revision, items, unreadable);
        return (items, unreadable);
    }

    private RelaisMemoryItem Insert(SqliteConnection c, SqliteTransaction tx, RelaisMemoryItem item, string replaces, byte[]? vector)
    {
        var kept = item with { Id = Guid.NewGuid().ToString("N"), CreatedAt = DateTimeOffset.UtcNow, Replaces = replaces, State = RelaisMemoryItem.Active, Vector = vector };
        TicketLibraryStore.Execute(c, tx, "INSERT INTO memory_items(id,state,created_at,replaces,payload,vector) VALUES($id,$state,$date,$replaces,$payload,$vector)",
            ("$id", kept.Id), ("$state", kept.State), ("$date", Date(kept.CreatedAt)), ("$replaces", replaces), ("$payload", _cipher!.Protect(JsonSerializer.SerializeToUtf8Bytes(kept))),
            ("$vector", vector is null ? null : Seal(vector)));
        Touch(c, tx); tx.Commit();
        _open = null;
        return kept;
    }

    private static RelaisMemoryItem? Same(IReadOnlyList<RelaisMemoryItem> items, RelaisMemoryItem item)
    {
        var identity = RelaisMemoryRules.Identity(item);
        return items.FirstOrDefault(other => other.IsActive && RelaisMemoryRules.Identity(other) == identity);
    }
    private void Refuse(SqliteConnection c, SqliteTransaction tx, RelaisMemoryItem item)
    {
        if (TicketLibraryStore.ScalarLong(c, tx, "SELECT COUNT(*) FROM memory_forgotten WHERE mark=$mark", ("$mark", RelaisMemoryRules.Mark(Salt(c, tx), item))) > 0)
            throw new RelaisMemoryRefusedException(item.Kind == RelaisMemoryItem.Solution ? RelaisMemoryRules.ForgottenSolution : RelaisMemoryRules.Forgotten);
    }

    // The marks of one workstation tell nothing without its salt, which its account alone opens.
    private byte[] Salt(SqliteConnection c, SqliteTransaction tx)
    {
        if (Meta(c, tx, "salt") is byte[] known) return _cipher!.Open(known);
        var salt = RandomNumberGenerator.GetBytes(32);
        TicketLibraryStore.Execute(c, tx, "INSERT INTO memory_meta VALUES('salt',$salt)", ("$salt", _cipher!.Protect(salt)));
        return salt;
    }

    // A vector goes with the weights that made it: those of others are made again.
    private byte[] Seal(byte[] vector) => _cipher!.Protect([.. Encoding.UTF8.GetBytes(RelaisVectors.Model + "\n"), .. vector]);
    private static byte[]? Vector(byte[] kept)
    {
        var head = Encoding.UTF8.GetBytes(RelaisVectors.Model + "\n");
        return kept.AsSpan().StartsWith(head) ? kept[head.Length..] : null;
    }

    private RelaisMemoryPreview Preview(long revision, HashSet<string> ids, IReadOnlyList<RelaisMemoryItem> items, bool all)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var expires = DateTimeOffset.UtcNow + RelaisMemoryThresholds.PreviewLife;
        lock (_previews)
        {
            foreach (var old in _previews.Where(p => p.Value.Expires < DateTimeOffset.UtcNow).Select(p => p.Key).ToList()) _previews.Remove(old);
            if (_previews.Count >= RelaisMemoryThresholds.Pending) _previews.Clear();
            _previews[token] = (ids, revision, all, expires);
        }
        return new(token, items, expires);
    }
    private (HashSet<string> Ids, long Revision, bool All, DateTimeOffset Expires) Take(string token)
    {
        lock (_previews)
            return _previews.Remove(token, out var preview) ? preview : throw new RelaisMemoryRefusedException("L’aperçu n’est plus valable. Relancez la demande.");
    }

    private static List<byte[]> Sealed(SqliteConnection c, SqliteTransaction tx, IReadOnlySet<string>? ids)
    {
        var bytes = new List<byte[]>();
        using var command = TicketLibraryStore.Command(c, tx, "SELECT id,payload,vector FROM memory_items");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (ids is not null && !ids.Contains(reader.GetString(0))) continue;
            bytes.Add((byte[])reader.GetValue(1));
            if (!reader.IsDBNull(2)) bytes.Add((byte[])reader.GetValue(2));
        }
        return bytes;
    }

    // Short slices all along the sealed bytes: a page of the file may cut one, never all of them. The head of a sealed text is the same for
    // every memory of the account: only what follows tells one.
    private const int SliceBytes = 20, SliceStep = 32, SealedHead = 160;
    private bool Holds(IReadOnlyList<byte[]> closed)
    {
        foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
        {
            byte[] file;
            try
            {
                using var stream = new FileStream(DatabasePath + suffix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                file = new byte[stream.Length];
                stream.ReadExactly(file);
            }
            catch (FileNotFoundException) { continue; }
            foreach (var bytes in closed)
                for (var at = bytes.Length > SealedHead + SliceBytes ? SealedHead : 0; at + SliceBytes <= bytes.Length; at += SliceStep)
                    if (file.AsSpan().IndexOf(bytes.AsSpan(at, SliceBytes)) >= 0) return true;
        }
        return false;
    }

    // An emptied memory leaves no file.
    private async Task EraseAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            (_open, _ready) = (null, false);
            lock (_previews) _previews.Clear();
            foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" }) File.Delete(DatabasePath + suffix);
        }
        finally { _gate.Release(); }
    }

    private static string Date(DateTimeOffset date) => date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Date(string date) => DateTimeOffset.Parse(date, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
