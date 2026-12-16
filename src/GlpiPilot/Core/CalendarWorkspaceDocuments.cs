using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>Canonical calendar documents use the existing revisioned team outbox, without copying appointments on reception.</summary>
public static class CalendarWorkspaceDocuments
{
    public const string InterventionKind = "calendar-intervention";
    public const string ResourceKind = "calendar-resource";
    public static bool IsKind(string kind) => kind is InterventionKind or ResourceKind;
    public static string ResourceId(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ResourceKind + ":" + key))).ToLowerInvariant()[..32];
    public static void Validate(TeamWorkspaceItem item)
    {
        if (item.Payload is not { ValueKind: JsonValueKind.Object }) throw new InvalidDataException("Document de calendrier absent ou illisible.");
        if (item.Kind == InterventionKind)
        {
            var value = ReadIntervention(item); InterventionCalendarService.Validate(value);
            if (value.Id != item.Id) throw new InvalidDataException("L’identité du rendez-vous ne correspond pas à celle de son document partagé.");
        }
        else if (item.Kind == ResourceKind)
        {
            var value = ReadResource(item); InterventionCalendarService.ValidateResource(value);
            if (ResourceId(value.Key) != item.Id) throw new InvalidDataException("L’identité du participant a changé ; créez une nouvelle ressource pour une autre personne.");
        }
        else throw new InvalidDataException("Type de document de calendrier inconnu.");
    }
    public static CalendarIntervention ReadIntervention(TeamWorkspaceItem item)
    {
        if (item.Kind != InterventionKind || item.Payload is null) throw new InvalidDataException("Intervention introuvable.");
        var value = item.Payload.Value.Deserialize<CalendarIntervention>(TeamWorkspaceCodec.Json) ?? throw new InvalidDataException("Intervention illisible.");
        value.Revision = item.Revision; return value;
    }
    public static CalendarResource ReadResource(TeamWorkspaceItem item)
    {
        if (item.Kind != ResourceKind || item.Payload is null) throw new InvalidDataException("Ressource de calendrier introuvable.");
        return item.Payload.Value.Deserialize<CalendarResource>(TeamWorkspaceCodec.Json) ?? throw new InvalidDataException("Ressource illisible.");
    }
    private static Dictionary<string, string> FieldDigests(CalendarIntervention item)
    {
        static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, TeamWorkspaceCodec.Json)));
        return new(StringComparer.Ordinal)
        {
            ["schedule"] = Hash(new { item.StartLocal, item.EndLocal, item.TimeZoneId, item.StartOffsetMinutes, item.EndOffsetMinutes, item.AllDay }),
            ["place"] = Hash(new { item.SiteId, item.Location, item.Address, item.Remote }),
            ["participants"] = Hash(item.ParticipantKeys.Order(StringComparer.Ordinal).ToArray()),
            ["notes"] = Hash(item.Notes),
            ["details"] = Hash(new { item.Title, item.Kind, item.State, item.Tickets, item.Contact, item.Equipment,
                item.RequiredSkills, item.TravelBeforeMinutes, item.TravelAfterMinutes, item.ReminderMinutes })
        };
    }

    // Only the durable previous item can establish the base, never a submitted editor payload.
    internal static void RecordBase(TeamWorkspaceItem next, TeamWorkspaceItem? previous)
    {
        if (next.Kind != InterventionKind || next.Deleted) return;
        var value = ReadIntervention(next);
        value.MergeBase = null;
        if (previous is { Deleted: false, CentralRevision: > 0 } && value.Recurrence is null)
        {
            var old = ReadIntervention(previous);
            if (old.Recurrence is null && old.SeriesId == value.SeriesId)
                value.MergeBase = previous.Pending
                    ? old.MergeBase?.Revision == previous.CentralRevision ? old.MergeBase : null
                    : new(previous.CentralRevision, FieldDigests(old));
        }
        next.Payload = JsonSerializer.SerializeToElement(value, TeamWorkspaceCodec.Json);
    }

    internal static Dictionary<string, string>? SuggestFields(TeamWorkspaceItem current, TeamWorkspaceItem incoming)
    {
        if (current.Deleted || incoming.Deleted || current.Id != incoming.Id || current.Kind != InterventionKind || incoming.Kind != InterventionKind) return null;
        var left = ReadIntervention(current); var right = ReadIntervention(incoming);
        if (left.Recurrence is not null || right.Recurrence is not null || left.SeriesId != right.SeriesId
            || left.MergeBase is not { Revision: > 0, Fields: { Count: 5 } } x || right.MergeBase is not { Fields: { Count: 5 } } y
            || x.Revision != y.Revision) return null;
        var a = FieldDigests(left); var b = FieldDigests(right);
        var choices = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, digest) in a)
        {
            if (!x.Fields.TryGetValue(key, out var baseline) || baseline is not { Length: 64 } || y.Fields.GetValueOrDefault(key) != baseline) return null;
            if (digest == b[key] || b[key] == baseline) choices[key] = "current";
            else if (digest == baseline) choices[key] = "incoming";
            // Both changed independently to different values: leave the field undecided.
        }
        return choices;
    }

    public static TeamWorkspaceItem ForIntervention(CalendarIntervention value, string author) => new()
    {
        Id = value.Id, Kind = InterventionKind, Title = value.Title, Author = author,
        Status = value.State is "done" or "cancelled" ? "done" : "open", Body = value.Notes,
        Payload = JsonSerializer.SerializeToElement(value, TeamWorkspaceCodec.Json)
    };
    public static TeamWorkspaceItem ForResource(CalendarResource value, string author) => new()
    {
        Id = ResourceId(value.Key), Kind = ResourceKind, Title = value.Label, Author = author,
        Status = value.Active ? "open" : "done", Payload = JsonSerializer.SerializeToElement(value, TeamWorkspaceCodec.Json)
    };
}
