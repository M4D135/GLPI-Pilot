using System.Text.Json;
using GlpiPilot.Core;

// Evaluate the shipped policy only. No engine, installed model or private ticket is needed.
internal static class GenerationReference
{
    internal static readonly string[] AllIds = [.. RelaisModelCatalog.ChatIds,
        RelaisModelCatalog.FastId, RelaisModelCatalog.DefaultId, RelaisModelCatalog.PortableId,
        RelaisModelCatalog.BalancedId, RelaisModelCatalog.BonsaiId, RelaisModelCatalog.ExpertId];

    internal static IEnumerable<object> Cases()
    {
        foreach (var id in AllIds)
        foreach (var thinking in RelaisGenerationSettings.Modes)
        foreach (var reasoning in new[] { "fast", "balanced", "deep" })
        foreach (var temperature in new double?[] { null, 0, .65, 2 })
        {
            var model = RelaisModelCatalog.Language(id);
            var choice = RelaisGenerationSettings.Create(thinking, temperature);
            using var turn = RelaisGenerationSettings.Use(choice, reasoning);
            JsonElement Capture() => JsonSerializer.SerializeToElement(
                RelaisGenerationSettings.Capture(model) ?? throw new InvalidOperationException(id), JsonSerializerOptions.Web);
            JsonElement During(IDisposable scope) { using (scope) return Capture(); }
            yield return new
            {
                id, thinking, temperature, reasoning,
                tickets = RelaisGenerationSettings.Describe(id, choice, reasoning).Tickets,
                writing = Capture(),
                planning = During(RelaisGenerationSettings.Planning(model)),
                copying = During(RelaisGenerationSettings.Copying(model)),
                decision = During(RelaisGenerationSettings.Deciding(model)),
                review = During(RelaisGenerationSettings.Deciding(model, "high"))
            };
        }
    }
}
