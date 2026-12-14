using System.Text.Json;
using GlpiPilot.Core;

/// <summary>What a scripted model read of a message, written as an object in the checks and given as the one line a model that reads tickets writes.</summary>
internal static class RelaisReadingFakes
{
    internal static Func<string, string, CancellationToken, Task<string>>? Lines(Func<string, string, CancellationToken, Task<string>>? model) =>
        model is null ? null : async (kind, text, ct) => await model(kind, text, ct) is var said && kind == "understand" ? Line(said) : said;

    private static string Line(string reading)
    {
        if (!reading.StartsWith('{')) return reading;
        using var json = JsonDocument.Parse(reading);
        string Field(string name) => json.RootElement.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
        var kind = Field("genre");
        return kind is "conversation" or "vague" ? kind
            : (Field("echec") == "oui" ? "échec" : kind) + " | " + RelaisVectors.Cut(Field("objet"), 40) + " | " + RelaisVectors.Cut(Field("recherche"), 80);
    }
}
