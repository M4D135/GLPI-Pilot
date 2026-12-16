using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GlpiPilot.Core;

public sealed class SnapshotMetadata
{
    public int Version { get; set; } = 1;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string RunId { get; set; } = "";
    public DateTimeOffset CapturedAt { get; set; }
    public string SourceLabel { get; set; } = "";
    public string SourceKey { get; set; } = "";
    public string RequestedUrl { get; set; } = "";
    public string RulesFingerprint { get; set; } = "";
    public string SchemaFingerprint { get; set; } = "";
    public string Method { get; set; } = "";
    public string ApplicationVersion { get; set; } = "";
    public int Rows { get; set; }
    public int Columns { get; set; }
    public int? ExpectedTotal { get; set; }
    public bool Complete { get; set; }
    public bool SearchVerified { get; set; }
    public bool ScopeVerified { get; set; }
    public bool IdentityReliable { get; set; }
    public int IdColumn { get; set; } = -1;
    public int StatusColumn { get; set; } = -1;
    public int AssigneeColumn { get; set; } = -1;
    public long CompressedBytes { get; set; }
    public string PayloadSha256 { get; set; } = "";
    public bool Protected { get; set; }
    public Dictionary<string, double?> Metrics { get; set; } = new();
    public string Label => $"{CapturedAt.ToLocalTime():dd/MM/yyyy HH:mm:ss} · {Rows:N0} tickets · {SourceLabel}";
    public string State => Complete && SearchVerified && ScopeVerified && IdentityReliable ? "Comparable" : "À vérifier";
}

public sealed class SnapshotDocument
{
    public SnapshotMetadata Metadata { get; set; } = new();
    public ExtractionResult Data { get; set; } = new();
    public DashboardSettings Dashboard { get; set; } = new();
    public CitySettings Cities { get; set; } = new();
    public QueryLibrarySettings Queries { get; set; } = new();
    public SnapshotLocationEvidence? LocationEvidence { get; set; }
    public List<SitePopulationEntry>? Populations { get; set; }
}

public sealed record SnapshotLocationMatch(int Row, string? CityId, string? SiteId, CityMatchState State,
    bool IsOverride, string Confidence, string SiteState);

/// <summary>Observed local location decisions, without duplicating the source cells or consulting today's overrides.</summary>
public sealed class SnapshotLocationEvidence
{
    public int Version { get; set; } = 1;
    public bool Applied { get; set; }
    public string CityColumn { get; set; } = "";
    public string SiteColumn { get; set; } = "";
    public string RegionColumn { get; set; } = "";
    public string DepartmentColumn { get; set; } = "";
    public string SectorColumn { get; set; } = "";
    public List<SnapshotLocationMatch> Matches { get; set; } = new();
    internal SnapshotLocationEvidence WithoutMatches()
    {
        var header = (SnapshotLocationEvidence)MemberwiseClone();
        header.Matches = [];
        return header;
    }
    public static SnapshotLocationEvidence? Capture(ExtractionResult data, CityEnrichmentResult? report)
    {
        if (report is null) return null;
        if (!ReferenceEquals(data, report.Data)) throw new InvalidDataException("Les décisions de localisation ne concernent pas ce relevé.");
        var result = new SnapshotLocationEvidence
        {
            Applied = report.Applied, CityColumn = report.CityColumnName, SiteColumn = report.SiteColumnName,
            RegionColumn = report.RegionColumnName, DepartmentColumn = report.DepartmentColumnName, SectorColumn = report.SectorColumnName,
            Matches = report.Matches.Select(m => new SnapshotLocationMatch(m.RowIndex, m.CityId, m.SiteId, m.State, m.IsOverride, m.Confidence, m.SiteState)).ToList()
        };
        result.Validate(data); return result;
    }
    public void Validate(ExtractionResult data)
    {
        if (Version != 1 || Matches is null || Matches.Count > data.Rows.Count || Applied && Matches.Count != data.Rows.Count
            || new[] { CityColumn, SiteColumn, RegionColumn, DepartmentColumn, SectorColumn }.Any(h => h is null || h.Length > 512)
            || Matches.Any(m => m is null || m.Row < 0 || m.Row >= data.Rows.Count || !Enum.IsDefined(m.State)
                || m.CityId is not null && !Guid.TryParse(m.CityId, out _) || m.SiteId is not null && !Guid.TryParse(m.SiteId, out _)
                || m.Confidence is null || m.Confidence.Length > 100 || m.SiteState is null || m.SiteState.Length > 100)
            || Matches.Select(m => m.Row).Distinct().Count() != Matches.Count)
            throw new InvalidDataException("Les décisions de localisation archivées sont invalides ou ne couvrent pas les lignes du relevé.");
    }
    public CityEnrichmentResult ToReport(ExtractionResult data)
    {
        Validate(data);
        string Cell(int row, string header)
        {
            var column = data.Headers.IndexOf(header);
            return header.Length > 0 && column >= 0 && column < data.Rows[row].Length ? data.Rows[row][column] : "";
        }
        return new()
        {
            Source = data, Data = data, Applied = Applied, CityColumnName = CityColumn, SiteColumnName = SiteColumn,
            RegionColumnName = RegionColumn, DepartmentColumnName = DepartmentColumn, SectorColumnName = SectorColumn,
            Matches = Matches.Select(m => new CityMatch(m.Row, m.CityId, Cell(m.Row, CityColumn), m.State, Array.Empty<string>())
            { SiteId = m.SiteId, SiteName = Cell(m.Row, SiteColumn), IsOverride = m.IsOverride, Confidence = m.Confidence, SiteState = m.SiteState }).ToArray(),
            MatchedCount = Matches.Count(m => m.State == CityMatchState.Matched), UnmatchedCount = Matches.Count(m => m.State == CityMatchState.Unmatched),
            AmbiguousCount = Matches.Count(m => m.State == CityMatchState.Ambiguous), TitleUnavailableCount = Matches.Count(m => m.State == CityMatchState.TitleUnavailable),
            SiteOnlyCount = Matches.Count(m => m.State == CityMatchState.SiteOnly), SiteMatchedCount = Matches.Count(m => m.SiteId is not null), ManualCount = Matches.Count(m => m.IsOverride),
            Message = "Décisions de localisation conservées avec le relevé, sans nouvelle inférence ni correction actuelle."
        };
    }
    public static void Append(DashboardSnapshot snapshot, SnapshotDocument document, CancellationToken ct = default)
    {
        if (document.LocationEvidence is null) return;
        var locations = document.LocationEvidence.ToReport(document.Data);
        CityDetectionService.AppendDashboardProbes(snapshot, locations, ct);
        DashboardGeography.Append(snapshot, locations, document.Cities);
        if (document.Populations is not null)
            AnalyticsPopulationStore.Append(snapshot, locations, document.Cities, document.Metadata.SourceKey, document.Populations);
    }
}

public sealed record SnapshotChange(string Kind, string TicketId, string Field, string Before,
    string After, int? PreviousRow, int? CurrentRow);

public sealed record ObservedStock(int Before, int Entered, int Resolved, int Reopened, int LeftScope, int After, int Unknown)
{
    public int Unexplained => After - (Before + Entered - Resolved + Reopened - LeftScope);
}
public sealed class SnapshotComparison
{
    public ObservedStock? ActiveStock { get; set; }
    public bool Compatible { get; set; }
    public List<string> Warnings { get; } = new();
    public List<string> AddedColumns { get; } = new();
    public List<string> RemovedColumns { get; } = new();
    public List<SnapshotChange> Changes { get; } = new();
    public int Added { get; set; }
    public int Absent { get; set; }
    public int Changed { get; set; }
    public int Unchanged { get; set; }
    public int ResolutionsObserved { get; set; }
    public int ReopeningsObserved { get; set; }
    public int ReassignmentsObserved { get; set; }
    public bool Truncated { get; set; }
    public string Summary => Compatible
        ? $"{Added:N0} apparus · {Absent:N0} absents du relevé · {Changed:N0} modifiés · {Unchanged:N0} inchangés"
        : "Comparaison métier indisponible : les relevés ne sont pas comparables.";
}

/// <summary>Immutable compressed receipts with an independently readable, bounded metadata catalogue.</summary>
public sealed partial class SnapshotStore
{
    public const int MaximumUncompressedBytes = 512 * 1024 * 1024;
    private const int MaximumChanges = 100000;
    private readonly string _root;
    private readonly int _legacyByteLimit;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 32, WriteIndented = false };
    public SnapshotStore(string? root = null) : this(root, MaximumUncompressedBytes) { }
    internal SnapshotStore(string? root, int legacyByteLimit)
    {
        _root = Path.GetFullPath(root ?? Path.Combine(AppPaths.DataRoot, "History"));
        _legacyByteLimit = Math.Clamp(legacyByteLimit, 1, MaximumUncompressedBytes);
    }

    public IReadOnlyList<SnapshotMetadata> List(int limit = 5000)
    {
        if (!Directory.Exists(_root)) return Array.Empty<SnapshotMetadata>();
        lock (Gate)
        {
            var files = Directory.EnumerateFiles(_root, "*.meta.json").Take(10000).Select(path => new FileInfo(path)).OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
            var stamp = Hash(string.Join("\n", files.Select(f => f.Name + "|" + f.Length + "|" + f.LastWriteTimeUtc.Ticks)));
            var indexPath = Path.Combine(_root, "catalogue-index.json");
            try
            {
                if (File.Exists(indexPath) && new FileInfo(indexPath).Length <= 32 * 1024 * 1024)
                {
                    var cached = JsonSerializer.Deserialize<CatalogueIndex>(File.ReadAllText(indexPath), Json);
                    if (cached is { Version: 1 } && cached.Stamp == stamp && cached.Entries is { Count: <= 10000 }
                        && cached.Checksum == Hash(JsonSerializer.Serialize(cached.Entries, Json))
                        && cached.Entries.All(e => e != null && ValidId(e.Id) && ValidMetadata(e) && File.Exists(PayloadPath(e))))
                        return cached.Entries.OrderByDescending(e => e.CapturedAt).Take(Math.Clamp(limit, 1, 5000)).ToArray();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            var entries = new List<SnapshotMetadata>();
            foreach (var file in files)
            {
                try
                {
                    if (file.Length > 512 * 1024) continue;
                    var metadata = ReadMetadata(Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(file.Name)));
                    if (metadata != null) entries.Add(metadata);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            }
            var index = new CatalogueIndex { Stamp = stamp, Entries = entries, Checksum = Hash(JsonSerializer.Serialize(entries, Json)) };
            try { AtomicIndex(indexPath, JsonSerializer.SerializeToUtf8Bytes(index, Json)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return entries.OrderByDescending(e => e.CapturedAt).Take(Math.Clamp(limit, 1, 5000)).ToArray();
        }
    }

    private SnapshotMetadata? ReadMetadata(string id)
    {
        if (!ValidId(id)) return null;
        var path = MetadataPath(id);
        if (!File.Exists(path) || new FileInfo(path).Length > 512 * 1024) return null;
        var metadata = JsonSerializer.Deserialize<SnapshotMetadata>(File.ReadAllText(path), Json);
        return metadata is not null && metadata.Id == id && ValidMetadata(metadata) && File.Exists(PayloadPath(metadata)) ? metadata : null;
    }

    private sealed class CatalogueIndex
    {
        public int Version { get; set; } = 1;
        public string Stamp { get; set; } = "";
        public string Checksum { get; set; } = "";
        public List<SnapshotMetadata> Entries { get; set; } = new();
    }

    public sealed record TicketObservation(string SnapshotId, DateTimeOffset CapturedAt, string TicketId, string Status, string Assignee, bool Comparable);
    private sealed class TicketIndex
    {
        public int Version { get; set; } = 2;
        public long PayloadBytes { get; set; }
        public long PayloadModifiedTicks { get; set; }
        public string PayloadSha256 { get; set; } = "";
        public string Checksum { get; set; } = "";
        public Dictionary<string, string[]> Tickets { get; set; } = new(StringComparer.Ordinal);
    }
    private static void AtomicIndex(string path, byte[] bytes)
    {
        if (bytes.Length > 64 * 1024 * 1024) return;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temporary, bytes); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private TicketIndex BuildTicketIndex(SnapshotDocument document)
    {
        var payload = new FileInfo(PayloadPath(document.Metadata));
        var index = new TicketIndex { PayloadSha256 = document.Metadata.PayloadSha256, PayloadBytes = payload.Length, PayloadModifiedTicks = payload.LastWriteTimeUtc.Ticks };
        if (TryIdentityIndex(document.Data, document.Metadata.IdColumn, out var rows))
            foreach (var pair in rows)
                index.Tickets[pair.Key] = new[] { Cell(document.Data, pair.Value, document.Metadata.StatusColumn), Cell(document.Data, pair.Value, document.Metadata.AssigneeColumn) };
        index.Checksum = Hash(JsonSerializer.Serialize(index.Tickets, Json));
        AtomicIndex(Path.Combine(_root, document.Metadata.Id + ".tickets.json"), JsonSerializer.SerializeToUtf8Bytes(index, Json));
        return index;
    }
    public IReadOnlyList<TicketObservation> FindTicketHistory(string sourceKey, string ticketId, int limit = 500, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceKey)) throw new InvalidOperationException("Choisissez une source GLPI dont le contexte a été confirmé.");
        ticketId = TicketReferenceResolver.NormalizeId(ticketId);
        var result = new List<TicketObservation>();
        foreach (var metadata in List().Where(m => m.SourceKey == sourceKey).Take(Math.Clamp(limit, 1, 500)))
        {
            ct.ThrowIfCancellationRequested(); TicketIndex? index = null;
            var path = Path.Combine(_root, metadata.Id + ".tickets.json");
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length <= 64 * 1024 * 1024)
                {
                    index = JsonSerializer.Deserialize<TicketIndex>(File.ReadAllText(path), Json);
                    var payload = new FileInfo(PayloadPath(metadata));
                    if (index is not { Version: 2 } || !payload.Exists || index.PayloadBytes != payload.Length || index.PayloadModifiedTicks != payload.LastWriteTimeUtc.Ticks || index.PayloadSha256 != metadata.PayloadSha256
                        || index.Tickets == null || index.Tickets.Count > 1000000 || index.Tickets.Any(p => p.Value is not { Length: 2 } || p.Value.Any(v => v == null || v.Length > 16000))
                        || index.Checksum != Hash(JsonSerializer.Serialize(index.Tickets, Json))) index = null;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            index ??= BuildTicketIndex(Load(metadata.Id, ct));
            if (index.Tickets.TryGetValue(ticketId, out var fields) && fields.Length == 2)
                result.Add(new(metadata.Id, metadata.CapturedAt, ticketId, fields[0], fields[1], metadata.State == "Comparable"));
        }
        return result.OrderBy(o => o.CapturedAt).ToArray();
    }

    public SnapshotMetadata Save(ExtractionResult data, AppSettings settings, CancellationToken ct = default,
        CityEnrichmentResult? locations = null, IReadOnlyList<SitePopulationEntry>? populations = null, string? sourceKeyOverride = null)
        => SaveCore(data, settings, ct, locations, populations, sourceKeyOverride, null, indexTickets: true);

    internal SnapshotMetadata SaveSourceCache(ExtractionResult data, AppSettings settings, CancellationToken ct,
        SnapshotLocationEvidence? evidence, IReadOnlyList<SitePopulationEntry>? populations, string sourceKey)
        => SaveCore(data, settings, ct, null, populations, sourceKey, evidence, indexTickets: false);

    private SnapshotMetadata SaveCore(ExtractionResult data, AppSettings settings, CancellationToken ct, CityEnrichmentResult? locations,
        IReadOnlyList<SitePopulationEntry>? populations, string? sourceKeyOverride, SnapshotLocationEvidence? evidence, bool indexTickets)
    {
        ArgumentNullException.ThrowIfNull(data); ArgumentNullException.ThrowIfNull(settings);
        ct.ThrowIfCancellationRequested();
        if (sourceKeyOverride is { Length: > 0 } && (sourceKeyOverride.Length != 64 || sourceKeyOverride.Any(value => !Uri.IsHexDigit(value))))
            throw new InvalidDataException("L’empreinte du contexte source est invalide.");
        var sourceKey = sourceKeyOverride ?? SourceKey(data);
        if (data.Headers.Count > 16384 || data.Rows.Count > 1000000 || data.Rows.Any(row => row == null || row.Length > data.Headers.Count))
            throw new InvalidDataException("Le relevé dépasse les limites de l’historique ou possède une structure invalide.");
        var provenance = data.Provenance ?? new();
        lock (Gate)
        {
            var existing = List().FirstOrDefault(item => item.RunId.Length > 0 && item.RunId == provenance.RunId);
            if (existing != null) return existing;
            Directory.CreateDirectory(_root);
            var locationEvidence = evidence ?? SnapshotLocationEvidence.Capture(data, locations);
            if (populations is not null) AnalyticsPopulationStore.Validate(populations);
            var datedPopulations = populations?.Where(e => e.SourceKey == sourceKey).Select(e => e.Copy()).ToList();
            var document = new SnapshotDocument { Data = data, Dashboard = settings.Dashboard.Copy(), Cities = settings.Cities.Copy(), Queries = settings.Queries.Copy(),
                LocationEvidence = locationEvidence, Populations = datedPopulations };
            document.Metadata.SourceKey = sourceKey;
            var dashboard = DashboardService.Calculate(data, settings.Dashboard, data.ExtractedAt, ct);
            SnapshotLocationEvidence.Append(dashboard, document, ct);
            QueryService.AppendDashboardQueries(dashboard, data, settings.Dashboard, settings.Queries, ct);
            int Column(string role) => dashboard.Columns.FirstOrDefault(column => column.Role == role)?.Index ?? -1;
            var metadata = new SnapshotMetadata
            {
                Version = IsVerifiedInventory(data) && data.ExpectedTotal == data.Rows.Count ? 2 : 1, RunId = provenance.RunId, CapturedAt = data.ExtractedAt, SourceLabel = AppPaths.SafeUrl(data.SourceUrl),
                RequestedUrl = provenance.SearchVerified ? TargetUrlPolicy.PersistedTarget(provenance.RequestedUrl) : "",
                SourceKey = sourceKey,
                RulesFingerprint = RulesFingerprint(settings), SchemaFingerprint = SchemaFingerprint(data.Headers),
                Method = provenance.Method, ApplicationVersion = AppPaths.ApplicationVersion,
                Rows = data.Rows.Count, Columns = data.Headers.Count, ExpectedTotal = data.ExpectedTotal,
                Complete = data.Complete && (!data.ExpectedTotal.HasValue || data.ExpectedTotal == data.Rows.Count), SearchVerified = provenance.SearchVerified, ScopeVerified = provenance.ScopeVerified,
                IdColumn = Column("id"), StatusColumn = Column("status"), AssigneeColumn = Column("assignee"),
                Metrics = dashboard.Metrics.ToDictionary(metric => metric.Key, metric => metric.Value, StringComparer.Ordinal)
            };
            if (metadata.SourceLabel.Length == 0) metadata.SourceLabel = "Import local · provenance non confirmée";
            metadata.IdentityReliable = TryIdentityIndex(data, metadata.IdColumn, out _);
            document.Metadata = metadata;
            var temporary = Path.Combine(_root, "." + metadata.Id + ".tmp");
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (metadata.Version == 2) WriteInventory(file, document, ct);
                    else
                    {
                        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
                        using var bounded = new BoundedStream(gzip, _legacyByteLimit, reading: false);
                        JsonSerializer.SerializeAsync(bounded, document, Json, ct).GetAwaiter().GetResult();
                    }
                }
                ct.ThrowIfCancellationRequested();
                using (var input = File.OpenRead(temporary))
                {
                    metadata.CompressedBytes = input.Length;
                    if (input.Length > (metadata.Version == 2 ? MaximumInventoryBytes : _legacyByteLimit))
                        throw new InvalidDataException("Le fichier du relevé dépasse la taille autorisée.");
                    metadata.PayloadSha256 = Convert.ToHexString(SHA256.HashDataAsync(input, ct).AsTask().GetAwaiter().GetResult());
                }
                File.Move(temporary, PayloadPath(metadata));
                WriteMetadata(metadata);
                try { if (indexTickets) BuildTicketIndex(document); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            Prune(settings.History);
            return metadata;
        }
    }

    public SnapshotDocument Load(string id, CancellationToken ct = default) => Read(id, ct, verifyOnly: false);

    internal SnapshotDocument VerifyCacheReceipt(string id, CancellationToken ct) => Read(id, ct, verifyOnly: true);

    private SnapshotDocument Read(string id, CancellationToken ct, bool verifyOnly)
    {
        RequireId(id); ct.ThrowIfCancellationRequested();
        var metadata = ReadMetadata(id) ?? throw new FileNotFoundException("Le relevé historique n’est plus disponible.");
        var path = PayloadPath(metadata);
        using var file = File.OpenRead(path);
        if (file.Length != metadata.CompressedBytes || file.Length > (metadata.Version == 2 ? MaximumInventoryBytes : _legacyByteLimit))
            throw new InvalidDataException("La taille du relevé historique ne correspond pas à son catalogue ou dépasse la limite autorisée.");
        var digest = Convert.ToHexString(SHA256.HashDataAsync(file, ct).AsTask().GetAwaiter().GetResult());
        if (!string.Equals(digest, metadata.PayloadSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("L’empreinte du relevé historique ne correspond plus au fichier enregistré.");
        file.Position = 0;
        SnapshotDocument document;
        if (metadata.Version == 2) document = ReadInventory(file, metadata, ct, verifyOnly);
        else
        {
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var bounded = new BoundedStream(gzip, _legacyByteLimit, reading: true);
            document = JsonSerializer.DeserializeAsync<SnapshotDocument>(bounded, Json, ct).GetAwaiter().GetResult()
                ?? throw new InvalidDataException("Le relevé historique est vide.");
        }
        var stored = document.Metadata;
        bool hasRows = metadata.Version != 2 || !verifyOnly;
        if (stored is null || stored.Id != id || stored.Version != metadata.Version || stored.Rows != metadata.Rows || document.Data.Headers.Count != metadata.Columns
            || hasRows && document.Data.Rows.Count != metadata.Rows
            || stored.SourceKey != metadata.SourceKey || stored.RulesFingerprint != metadata.RulesFingerprint || stored.SchemaFingerprint != metadata.SchemaFingerprint
            || stored.Complete != metadata.Complete || stored.SearchVerified != metadata.SearchVerified || stored.ScopeVerified != metadata.ScopeVerified
            || stored.IdentityReliable != metadata.IdentityReliable || stored.IdColumn != metadata.IdColumn || stored.StatusColumn != metadata.StatusColumn
            || stored.AssigneeColumn != metadata.AssigneeColumn || stored.CapturedAt != metadata.CapturedAt || stored.RunId != metadata.RunId
            || SchemaFingerprint(document.Data.Headers) != metadata.SchemaFingerprint)
            throw new InvalidDataException("Le contenu du relevé historique ne correspond pas à son catalogue.");
        document.Metadata = metadata;
        if (hasRows) document.LocationEvidence?.Validate(document.Data);
        if (document.Populations is not null) AnalyticsPopulationStore.Validate(document.Populations);
        return document;
    }

    public void Protect(string id, bool protect)
    {
        RequireId(id);
        lock (Gate)
        {
            var metadata = List().FirstOrDefault(item => item.Id == id) ?? throw new FileNotFoundException("Relevé introuvable.");
            metadata.Protected = protect; WriteMetadata(metadata);
        }
    }

    public void Prune(HistorySettings settings)
    {
        settings = settings.Copy(); settings.Normalize();
        lock (Gate)
        {
            var entries = List();
            long bytes = 0; int retained = 0;
            var keepLatestPerSource = entries.GroupBy(item => item.SourceKey).Select(group => group.First().Id).ToHashSet(StringComparer.Ordinal);
            // A failed or partial refresh must not evict the last usable receipt for that source.
            keepLatestPerSource.UnionWith(entries.Where(item => item.Complete && item.SearchVerified && item.ScopeVerified && item.IdentityReliable)
                .GroupBy(item => item.SourceKey).Select(group => group.First().Id));
            foreach (var entry in entries)
            {
                var keep = entry.Protected || keepLatestPerSource.Contains(entry.Id)
                    || (entry.CapturedAt >= DateTimeOffset.Now.AddDays(-settings.RetentionDays)
                        && retained < settings.MaximumSnapshots && bytes + entry.CompressedBytes <= settings.StorageBudgetMb * 1024L * 1024L);
                if (keep) { bytes += entry.CompressedBytes; retained++; continue; }
                try { File.Delete(MetadataPath(entry.Id)); File.Delete(PayloadPath(entry)); File.Delete(Path.Combine(_root, entry.Id + ".tickets.json")); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public static SnapshotComparison Compare(SnapshotDocument before, SnapshotDocument after, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(before); ArgumentNullException.ThrowIfNull(after);
        var result = new SnapshotComparison();
        result.AddedColumns.AddRange(after.Data.Headers.Except(before.Data.Headers, StringComparer.Ordinal));
        result.RemovedColumns.AddRange(before.Data.Headers.Except(after.Data.Headers, StringComparer.Ordinal));
        if (before.Metadata.SourceKey.Length == 0 || before.Metadata.SourceKey != after.Metadata.SourceKey)
            result.Warnings.Add("Les sources ou leurs critères diffèrent, ou leur provenance n’est pas confirmée.");
        if (!before.Metadata.Complete || !after.Metadata.Complete)
            result.Warnings.Add("Les deux relevés doivent avoir une extraction complète confirmée.");
        if (!before.Metadata.SearchVerified || !after.Metadata.SearchVerified || !before.Metadata.ScopeVerified || !after.Metadata.ScopeVerified)
            result.Warnings.Add("Les critères de recherche n’ont pas été observés : mémorisez une URL contenant les filtres ou affichez les contrôles de recherche GLPI.");
        if (before.Metadata.RulesFingerprint != after.Metadata.RulesFingerprint)
            result.Warnings.Add("Les règles de correspondance, de date ou de localisation ont changé.");
        if (before.Metadata.SchemaFingerprint != after.Metadata.SchemaFingerprint)
            result.Warnings.Add("La structure des colonnes a changé. Les différences de schéma sont affichées séparément.");
        if (before.Metadata.CapturedAt >= after.Metadata.CapturedAt)
            result.Warnings.Add("Choisissez deux relevés différents dans l’ordre chronologique.");
        var validBefore = TryIdentityIndex(before.Data, before.Metadata.IdColumn, out var oldRows);
        var validAfter = TryIdentityIndex(after.Data, after.Metadata.IdColumn, out var newRows);
        if (!validBefore || !validAfter) result.Warnings.Add("Les identifiants doivent être présents, reconnus et uniques dans chaque relevé.");
        result.Compatible = result.Warnings.Count == 0;
        if (!result.Compatible) return result;
        void Add(SnapshotChange change)
        {
            if (result.Changes.Count < MaximumChanges) result.Changes.Add(change);
            else result.Truncated = true;
        }
        var iteration = 0;
        var statuses = before.Metadata.StatusColumn >= 0 && after.Metadata.StatusColumn >= 0;
        var initial = 0; var final = 0; var entered = 0; var left = 0; var unknown = 0;
        static int StatusAt(SnapshotDocument document, int row)
        {
            var column = document.Metadata.StatusColumn;
            return DashboardService.Status(DashboardService.NormalizeValue(Cell(document.Data, row, column), "status", document.Data.Headers[column], document.Dashboard));
        }
        foreach (var (id, current) in newRows)
        {
            if ((iteration++ & 255) == 0) ct.ThrowIfCancellationRequested();
            var newStatus = statuses ? StatusAt(after, current) : 0;
            if (newStatus is >= 1 and <= 4) final++;
            else if (newStatus is not (5 or 6)) unknown++;
            if (!oldRows.TryGetValue(id, out var previous))
            {
                if (newStatus is >= 1 and <= 4) entered++;
                result.Added++; Add(new("Apparu", id, "Présence", "Absent du relevé précédent", "Présent", null, current)); continue;
            }
            var changed = false;
            for (var column = 0; column < after.Data.Headers.Count; column++)
            {
                var oldValue = Cell(before.Data, previous, column); var newValue = Cell(after.Data, current, column);
                if (oldValue == newValue) continue;
                changed = true; Add(new("Modifié", id, after.Data.Headers[column], oldValue, newValue, previous, current));
            }
            if (changed) result.Changed++; else result.Unchanged++;
            if (statuses)
            {
                var oldStatus = StatusAt(before, previous);
                if (oldStatus is >= 1 and <= 4) initial++;
                else if (oldStatus is not (5 or 6)) unknown++;
                if (oldStatus is >= 1 and <= 4 && newStatus is 5 or 6) result.ResolutionsObserved++;
                if (oldStatus is 5 or 6 && newStatus is >= 1 and <= 4) result.ReopeningsObserved++;
            }
            if (before.Metadata.AssigneeColumn >= 0 && after.Metadata.AssigneeColumn >= 0
                && Cell(before.Data, previous, before.Metadata.AssigneeColumn) != Cell(after.Data, current, after.Metadata.AssigneeColumn))
                result.ReassignmentsObserved++;
        }
        foreach (var (id, previous) in oldRows)
            if (!newRows.ContainsKey(id))
            {
                if (statuses)
                {
                    var status = StatusAt(before, previous);
                    if (status is >= 1 and <= 4) { initial++; left++; }
                    else if (status is not (5 or 6)) unknown++;
                }
                result.Absent++; Add(new("Absent du relevé", id, "Présence", "Présent", "Statut inconnu hors du relevé", previous, null));
            }
        if (statuses && (before.Data.Rows.Count == 0 || after.Data.Rows.Count == 0 || unknown < before.Data.Rows.Count + after.Data.Rows.Count))
            result.ActiveStock = new(initial, entered, result.ResolutionsObserved, result.ReopeningsObserved, left, final, unknown);
        if (result.Truncated) result.Warnings.Add($"L’affichage des différences est limité à {MaximumChanges:N0} cellules ; les compteurs portent sur toutes les lignes.");
        result.Warnings.Add("Une absence ne prouve pas une clôture. Les transitions sont constatées entre les deux relevés, leur heure exacte est inconnue.");
        return result;
    }

    public static string SourceKey(string requestedUrl)
    {
        if (string.IsNullOrWhiteSpace(requestedUrl)) return "";
        var uri = new Uri(TargetUrlPolicy.PersistedTarget(requestedUrl));
        var parameters = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !Uri.UnescapeDataString(part.Split('=', 2)[0]).Equals("start", StringComparison.OrdinalIgnoreCase))
            .OrderBy(part => part, StringComparer.Ordinal);
        return Hash(uri.GetLeftPart(UriPartial.Path) + "?" + string.Join('&', parameters));
    }

    public static string SourceKey(ExtractionResult data)
    {
        if (data.Provenance is not { SearchVerified: true } provenance) return "";
        var key = SourceKey(provenance.RequestedUrl);
        return key.Length == 0 ? "" : Hash(key + "|" + provenance.ScopeFingerprint);
    }
    public static string SchemaFingerprint(IReadOnlyList<string> headers) => Hash(JsonSerializer.Serialize(headers));

    public static string RulesFingerprint(AppSettings settings) => Hash(JsonSerializer.Serialize(new
    {
        Version = 3, settings.Dashboard.NumberCulture, settings.Dashboard.SourceTimeZone, settings.Dashboard.MultiValueSeparators,
        Dictionaries = settings.Dashboard.ValueDictionaries.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new { p.Key, Values = p.Value.OrderBy(v => v.Key, StringComparer.Ordinal).ToArray() }).ToArray(),
        settings.Dashboard.DueHorizonHours, settings.Dashboard.SatisfactionScale, Queries = settings.Queries, settings.Dashboard.DateCulture, settings.Dashboard.StaleDays, settings.Dashboard.OldDays, settings.Dashboard.DueSoonHours,
        settings.Dashboard.Weather, settings.Dashboard.AssignmentCountingMode,
        PriorityRules = settings.Dashboard.PriorityRules.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
        Mappings = settings.Dashboard.ColumnMappings.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
        settings.Cities
    }, Json));

    private static bool TryIdentityIndex(ExtractionResult data, int column, out Dictionary<string, int> rows)
    {
        rows = new(StringComparer.Ordinal);
        if (column < 0 || column >= data.Headers.Count) return false;
        for (int index = 0; index < data.Rows.Count; index++)
        {
            try
            {
                var id = TicketReferenceResolver.NormalizeId(Cell(data, index, column));
                if (!rows.TryAdd(id, index)) return false;
            }
            catch (InvalidOperationException) { return false; }
        }
        return true;
    }
    private static string Cell(ExtractionResult data, int row, int column) => column >= 0 && row >= 0 && row < data.Rows.Count && column < data.Rows[row].Length ? data.Rows[row][column] ?? "" : "";
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static bool ValidId(string id) => Guid.TryParseExact(id, "N", out var guid) && guid != Guid.Empty;
    private static bool ValidMetadata(SnapshotMetadata metadata) =>
        metadata.Version is 1 or 2 && metadata.RunId != null && metadata.SourceLabel != null && metadata.SourceKey != null && metadata.RequestedUrl != null
        && metadata.RulesFingerprint != null && metadata.SchemaFingerprint != null && metadata.Method != null && metadata.ApplicationVersion != null
        && metadata.Rows is >= 0 and <= 1000000 && metadata.Columns is >= 0 and <= 16384
        && metadata.ExpectedTotal is null or >= 0 && metadata.CompressedBytes > 0 && metadata.CompressedBytes <= (metadata.Version == 2 ? MaximumInventoryBytes : MaximumUncompressedBytes)
        && metadata.PayloadSha256 is { Length: 64 } && metadata.PayloadSha256.All(Uri.IsHexDigit)
        && metadata.Metrics != null && metadata.Metrics.Values.All(value => value is null || double.IsFinite(value.Value));
    private static void RequireId(string id) { if (!ValidId(id)) throw new InvalidDataException("Identifiant de relevé invalide."); }
    private string PayloadPath(SnapshotMetadata metadata) { RequireId(metadata.Id); return Path.Combine(_root, metadata.Id + (metadata.Version == 2 ? ".history.zip" : ".json.gz")); }
    private string MetadataPath(string id) { RequireId(id); return Path.Combine(_root, id + ".meta.json"); }
    private void WriteMetadata(SnapshotMetadata metadata)
    {
        var path = MetadataPath(metadata.Id); var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, JsonSerializer.Serialize(metadata, Json)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private sealed class BoundedStream(Stream inner, long maximum, bool reading) : Stream
    {
        private long _count;
        private void Count(int length) { _count += length; if (_count > maximum) throw new InvalidDataException("Le relevé décompressé dépasse la limite autorisée."); }
        public override int Read(byte[] buffer, int offset, int count) { var read = inner.Read(buffer, offset, count); Count(read); return read; }
        public override int Read(Span<byte> buffer) { var read = inner.Read(buffer); Count(read); return read; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { var read = await inner.ReadAsync(buffer, ct); Count(read); return read; }
        public override void Write(byte[] buffer, int offset, int count) { Count(count); inner.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Count(buffer.Length); inner.Write(buffer); }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) { Count(buffer.Length); await inner.WriteAsync(buffer, ct); }
        public override bool CanRead => reading; public override bool CanSeek => false; public override bool CanWrite => !reading;
        public override long Length => _count; public override long Position { get => _count; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
