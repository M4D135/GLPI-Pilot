using System.Text.Json;
using System.Text.Json.Nodes;

namespace GlpiPilot.Core;

/// <summary>
/// Two versions of the application work on the same team documents. What a newer one wrote and this one does not know
/// stays in the document when this one rewrites it.
/// </summary>
public static class SharedDocumentForward
{
    // A list element is found again by its own identity, not by its place: the person may have moved, added or removed some.
    private static readonly string[] Identities = ["id", "key", "originalStartLocal", "ticketId", "atUtc", "date", "day"];

    public static void Keep(TeamWorkspaceItem previous, TeamWorkspaceItem next)
    {
        if (previous.Extra is { Count: > 0 } extra)
        {
            next.Extra ??= [];
            foreach (var (name, value) in extra) next.Extra.TryAdd(name, value);
        }
        if (previous.Unreadable || next.Unreadable || previous.Payload is not { ValueKind: JsonValueKind.Object } raw || next.Payload is not { ValueKind: JsonValueKind.Object } payload) return;
        if (Known(previous.Kind, raw) is { } known) next.Payload = Merge(raw, known, payload);
    }
    /// <summary>The same rule for a file of this computer, after a return to an older version.</summary>
    public static JsonElement Keep<T>(JsonElement previous, T next, JsonSerializerOptions options)
    {
        var known = JsonSerializer.SerializeToElement(previous.Deserialize<T>(options), options);
        return Merge(previous, known, JsonSerializer.SerializeToElement(next, options));
    }
    private static JsonElement Merge(JsonElement raw, JsonElement known, JsonElement next)
    {
        var target = JsonNode.Parse(next.GetRawText());
        return Merge(raw, known, target) ? JsonSerializer.SerializeToElement(target) : next;
    }
    /// <summary>The document as this version understands it: what is missing here is what this version does not know.</summary>
    private static JsonElement? Known(string kind, JsonElement raw)
    {
        static JsonElement Through<T>(JsonElement value, JsonSerializerOptions options) => JsonSerializer.SerializeToElement(value.Deserialize<T>(options), options);
        if (kind == CalendarWorkspaceDocuments.InterventionKind) return Through<CalendarIntervention>(raw, TeamWorkspaceCodec.Json);
        if (kind == CalendarWorkspaceDocuments.ResourceKind) return Through<CalendarResource>(raw, TeamWorkspaceCodec.Json);
        if (FieldPreparationDocuments.IsKind(kind)) return FieldPreparationDocuments.Known(kind, raw);
        return SharedBusinessDocuments.IsKind(kind) ? SharedBusinessDocuments.Known(kind, raw) : null;
    }
    private static bool Merge(JsonElement raw, JsonElement known, JsonNode? next) => (raw.ValueKind, known.ValueKind, next) switch
    {
        (JsonValueKind.Object, JsonValueKind.Object, JsonObject target) => MergeObject(raw, known, target),
        (JsonValueKind.Array, JsonValueKind.Array, JsonArray target) => MergeArray(raw, known, target),
        _ => false
    };
    private static bool MergeObject(JsonElement raw, JsonElement known, JsonObject target)
    {
        var changed = false;
        var understood = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in known.EnumerateObject()) understood[property.Name] = property.Value;
        foreach (var property in raw.EnumerateObject())
        {
            var place = target.FirstOrDefault(pair => pair.Key.Equals(property.Name, StringComparison.OrdinalIgnoreCase));
            if (understood.TryGetValue(property.Name, out var value)) { if (place.Value is not null) changed |= Merge(property.Value, value, place.Value); }
            else if (place.Key is null && property.Value.ValueKind != JsonValueKind.Null) { target[property.Name] = JsonNode.Parse(property.Value.GetRawText()); changed = true; }
        }
        return changed;
    }
    private static bool MergeArray(JsonElement raw, JsonElement known, JsonArray target)
    {
        // A version that drops or adds elements while reading gives no safe correspondence.
        if (raw.GetArrayLength() != known.GetArrayLength()) return false;
        var changed = false; var used = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < raw.GetArrayLength(); index++)
        {
            if (raw[index].ValueKind != JsonValueKind.Object || known[index].ValueKind != JsonValueKind.Object) continue;
            var identity = Identity(known[index]); var text = identity.Length == 0 ? JsonNode.Parse(known[index].GetRawText()) : null;
            var match = target.OfType<JsonObject>().FirstOrDefault(value => !used.Contains(value)
                && (identity.Length > 0 ? Identity(JsonSerializer.SerializeToElement(value)) == identity : JsonNode.DeepEquals(value, text)));
            if (match is null) continue;
            used.Add(match); changed |= MergeObject(raw[index], known[index], match);
        }
        return changed;
    }
    private static string Identity(JsonElement value)
    {
        foreach (var name in Identities)
            foreach (var property in value.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (property.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number) && property.Value.ToString() is { Length: > 0 } text)
                    return name + ":" + text;
        return "";
    }
}
