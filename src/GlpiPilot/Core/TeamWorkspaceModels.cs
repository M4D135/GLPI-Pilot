using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Public, versioned business document; local UI preferences and credentials are never shared here.</summary>
public sealed class TeamWorkspaceItem
{
    public int Format { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "note";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string TicketKey { get; set; } = "";
    public string Assignee { get; set; } = "";
    public string Status { get; set; } = "open";
    public string Author { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public bool Deleted { get; set; }
    public JsonElement? Payload { get; set; }
    public long Revision { get; set; }
    public long CentralRevision { get; set; }
    public bool Pending { get; set; }
    public int Conflicts { get; set; }
    /// <summary>Written by a newer version, in a form this one cannot check. It is kept and passed on as received, never shown nor modified.</summary>
    [JsonIgnore] public bool Unreadable { get; set; }
    /// <summary>Fields of a newer version. One added here later must be declared last: the receipts of the shared folder cover the written order.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public TeamWorkspaceItem Copy() => TeamWorkspaceCodec.Read(TeamWorkspaceCodec.Write(this));
}
public sealed record TeamWorkspaceList(IReadOnlyList<TeamWorkspaceItem> Items, long Total);
public sealed record TeamWorkspaceConflict(string Id, string ItemId, string Reason, DateTimeOffset RecordedAt, TeamWorkspaceItem Current, TeamWorkspaceItem Incoming);
public sealed record TeamWorkspaceMutation(string MutationId, long BaseRevision, TeamWorkspaceItem Item);
public sealed record TeamWorkspaceReceipt(string Outcome, TeamWorkspaceItem Current);
public sealed record TeamWorkspaceBatchMutation(string MutationId, IReadOnlyList<TeamWorkspaceMutation> Mutations)
{ public IReadOnlyList<string> ResolvesGroups { get; init; } = Array.Empty<string>(); }
public sealed record TeamWorkspaceBatchReceipt(string Outcome, IReadOnlyList<TeamWorkspaceReceipt> Receipts)
{ public IReadOnlyList<string> ResolvedGroups { get; init; } = Array.Empty<string>(); }
public sealed record TeamWorkspaceChange(long Sequence, TeamWorkspaceItem Item, TeamWorkspaceItem? Incoming = null, string Reason = "")
{ public string BatchId { get; init; } = ""; public int BatchSize { get; init; } public IReadOnlyList<string> ResolvedGroups { get; init; } = Array.Empty<string>(); }
public sealed record TeamWorkspaceSyncResult(int Pushed, int Pulled, int Conflicts, long Pending);
public sealed record TeamWorkspaceCounts(long Items, long Pending, long Conflicts);
public sealed record CalendarConflictGroupSummary(string Id, DateTimeOffset RecordedAt, int Items, bool Resolved);
public sealed record CalendarConflictGroup(string Id, DateTimeOffset RecordedAt, IReadOnlyList<TeamWorkspaceConflict> Members, IReadOnlyList<TeamWorkspaceItem> Latest, bool Resolved);

public static class TeamWorkspaceCodec
{
    public const int MaximumBytes = 18 * 1024 * 1024;
    public const int MaximumBatchBytes = 32 * 1024 * 1024;
    public static JsonSerializerOptions Json { get; } = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, MaxDepth = 32 };
    public const string NewerMessage = "Cet élément vient d’une version plus récente de GLPI Pilot. Il est gardé tel quel ; mettez ce poste à jour pour l’ouvrir ou le modifier.";
    public static string Write(TeamWorkspaceItem item) { if (item.Unreadable) ValidateEnvelope(item); else Validate(item); var text = JsonSerializer.Serialize(item, Json); if (System.Text.Encoding.UTF8.GetByteCount(text) > MaximumBytes) throw new InvalidDataException("La contribution d’équipe dépasse 18 Mio."); return text; }
    public static TeamWorkspaceItem Read(string json)
    {
        if (json.Length > MaximumBytes || System.Text.Encoding.UTF8.GetByteCount(json) > MaximumBytes) throw new InvalidDataException("Contribution d’équipe trop volumineuse.");
        TeamWorkspaceItem item;
        try { item = JsonSerializer.Deserialize<TeamWorkspaceItem>(json, Json) ?? throw new InvalidDataException("Contribution d’équipe vide."); }
        catch (JsonException) { throw new InvalidDataException("Contribution d’équipe illisible."); }
        Accept(item); return item;
    }
    /// <summary>What comes from the team is never refused for being unknown here: one refusal would stop the exchange for this computer.</summary>
    public static void Accept(TeamWorkspaceItem item)
    {
        ValidateEnvelope(item); item.Unreadable = false;
        // A check written for the known form may fail in other ways on an unknown one.
        try { Validate(item); }
        catch (Exception error) when (error is InvalidDataException or JsonException or ArgumentException or FormatException or InvalidOperationException or OverflowException or NullReferenceException) { item.Unreadable = true; }
    }
    private static void ValidateEnvelope(TeamWorkspaceItem item)
    {
        if (item.Format < 1 || !Regex.IsMatch(item.Id ?? "", "^[a-f0-9]{32}$", RegexOptions.CultureInvariant) || !Regex.IsMatch(item.Kind ?? "", "^[a-z][a-z0-9-]{0,59}$", RegexOptions.CultureInvariant)
            || item.Revision < 0 || item.CentralRevision < 0
            || new[] { item.Title, item.Body, item.TicketKey, item.Assignee, item.Status, item.Author }.Any(value => value is null || value.Contains('\0')))
            throw new InvalidDataException("Identité, type ou version de contribution invalide.");
    }
    public static void Validate(TeamWorkspaceItem item)
    {
        if (item.Format != 1 || !Regex.IsMatch(item.Id ?? "", "^[a-f0-9]{32}$", RegexOptions.CultureInvariant)
            || item.Kind is not ("comment" or "knowledge" or "assignment" or "note" or "configuration" or "statistics") && !TeamWorkspaceBusinessDocuments.IsBusinessKind(item.Kind) && !CalendarWorkspaceDocuments.IsKind(item.Kind) && !SharedBusinessDocuments.IsKind(item.Kind) && !FieldPreparationDocuments.IsKind(item.Kind)
            || item.Status is not ("open" or "done" or "draft" or "published") || item.Revision < 0 || item.CentralRevision < 0)
            throw new InvalidDataException("Identité, type ou version de contribution invalide.");
        foreach (var (value, maximum) in new[] { (item.Title, 300), (item.Body, 200000), (item.TicketKey, 200), (item.Assignee, 200), (item.Author, 120) })
            if (value is null || value.Length > maximum || value.Contains('\0')) throw new InvalidDataException("Texte de contribution invalide ou trop long.");
        if (string.IsNullOrWhiteSpace(item.Title)) throw new InvalidDataException("Le titre de la contribution est obligatoire.");
        if (FieldPreparationDocuments.IsKind(item.Kind)) FieldPreparationDocuments.Validate(item);
        else if (SharedBusinessDocuments.IsKind(item.Kind)) SharedBusinessDocuments.Validate(item);
        else if (CalendarWorkspaceDocuments.IsKind(item.Kind)) CalendarWorkspaceDocuments.Validate(item);
        else if (TeamWorkspaceBusinessDocuments.IsBusinessKind(item.Kind)) _ = TeamWorkspaceBusinessDocuments.Read(item);
        else if (item.Kind is not ("configuration" or "statistics") && item.Payload is not null) throw new InvalidDataException("Ce type de contribution n’accepte pas de données de configuration.");
    }
    // Editing time is descriptive. Concurrency uses server revisions, never clocks on different workstations.
    public static string ContentHash(TeamWorkspaceItem item)
    {
        var known = JsonSerializer.SerializeToUtf8Bytes(new
        { item.Format, item.Id, item.Kind, item.Title, item.Body, item.TicketKey, item.Assignee, item.Status, item.Author, item.Deleted, item.Payload }, Json);
        // Without unknown fields the digest is the one every earlier version computes.
        return Convert.ToHexString(SHA256.HashData(item.Extra is { Count: > 0 } extra
            ? [.. known, .. JsonSerializer.SerializeToUtf8Bytes(extra.OrderBy(pair => pair.Key, StringComparer.Ordinal), Json)] : known)).ToLowerInvariant();
    }
    public static string ConflictKey(TeamWorkspaceItem current, TeamWorkspaceItem incoming)
        => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(current.Id + ":" + ContentHash(current) + ":" + ContentHash(incoming)))).ToLowerInvariant();
}
