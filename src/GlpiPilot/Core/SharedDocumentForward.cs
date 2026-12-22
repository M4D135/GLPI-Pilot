using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>
/// Two versions of the application work on the same team documents. What a newer one wrote and this one does not know
/// stays in the document when this one rewrites it.
/// </summary>
public static class SharedDocumentForward
{
    public static void Keep(TeamWorkspaceItem previous, TeamWorkspaceItem next)
    {
        if (previous.Extra is { Count: > 0 } extra)
        {
            next.Extra ??= [];
            foreach (var (name, value) in extra) next.Extra.TryAdd(name, value);
        }
        if (previous.Unreadable || next.Unreadable || previous.Payload is not { ValueKind: JsonValueKind.Object } raw || next.Payload is not { ValueKind: JsonValueKind.Object } payload) return;
        if (Known(previous.Kind, raw) is { } known) next.Payload = JsonForward.Merge(raw, known, payload);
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
}
