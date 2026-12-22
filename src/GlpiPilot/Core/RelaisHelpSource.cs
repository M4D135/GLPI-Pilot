using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlpiPilot.Core;

/// <summary>A published help passage. Its opaque key contains no ticket number, private title or local document path.
/// The host retains the original provenance and verifies it again before the answer is shown.</summary>
public sealed record RelaisHelpSource(string Key, string Kind, string Label, string Text)
{
    public string EvidenceText => Label + " :\n" + Text;
}

internal sealed record RelaisToolHelp(string Id, RelaisHelpSource Source, bool Read = false);

/// <summary>Private host receipt. It is stored with history dependencies, never on a help card or in a model prompt. Reading the
/// original publication again, not this receipt alone, admits an archived passage.</summary>
internal sealed record RelaisHelpReceipt(string Schema, string Kind, string Installation, string Owner, string Source,
    string Title, string Query, string Passage, string Sha256)
{
    internal const string Version = "glpi-help-receipt/1", Prefix = "help:";
    internal const int Maximum = 3000, PassageMaximum = 1000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    internal string Encode() => JsonSerializer.Serialize(this, Json);
    internal static string Excerpt(string text)
    {
        var length = Math.Min(text.Length, PassageMaximum);
        if (length < text.Length && char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length].TrimEnd();
    }
    internal static RelaisHelpReceipt? Read(string? encoded)
    {
        if (encoded is null || encoded.Length is 0 or > Maximum || encoded.Contains('\0')) return null;
        try
        {
            using var document = JsonDocument.Parse(encoded);
            if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().Count() != 9
                || document.RootElement.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != 9) return null;
            var receipt = JsonSerializer.Deserialize<RelaisHelpReceipt>(encoded, Json);
            // Version 5 also kept the solution of a ticket: such a receipt opens nothing any more.
            if (receipt is null || receipt.Schema != Version || receipt.Kind is not ("faq" or "sheet")
                || !Text(receipt.Installation, 1000, required: true) || !Text(receipt.Source, 1000, required: true)
                || !Text(receipt.Title, 320) || !Text(receipt.Query, 200) || !Text(receipt.Passage, PassageMaximum, required: true)
                || !Hash(receipt.Owner) || !Hash(receipt.Sha256) || receipt.Sha256 != RelaisMemoryRules.Fingerprint(receipt.Passage)) return null;
            if (receipt.Kind == "faq" ? receipt.Query.Length == 0 || receipt.Title.Length == 0
                : receipt.Query.Length > 0) return null;
            return receipt;
        }
        catch (JsonException) { return null; }
    }
    private static bool Hash(string? text) => text is { Length: 64 } && text.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool Text(string? text, int maximum, bool required = false) => text is not null && text.Length <= maximum
        && (!required || text.Length > 0) && text.All(character => !char.IsControl(character) || character is '\n' or '\t');
}
