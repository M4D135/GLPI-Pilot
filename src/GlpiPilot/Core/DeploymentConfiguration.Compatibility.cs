using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace GlpiPilot.Core;

/// <summary>An update keeps the configuration file of the previous pack. One option added or removed since must not make it unusable.</summary>
public static partial class DeploymentConfigurationService
{
    // Built at first use: the order of static fields between the files of one class is not guaranteed.
    private static JsonSerializerOptions? _shapes;
    private static JsonSerializerOptions Shapes => _shapes ??= new(Json) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    /// <summary>Drops what this version does not know, so the strict reading that follows never applies it, and says it.</summary>
    private static JsonElement KeepKnown<T>(JsonElement raw, string path, List<string> notes)
    {
        RequireObject(raw); var node = JsonObject.Create(raw)!;
        Trim(node, Shapes.GetTypeInfo(typeof(T)), path, notes);
        return JsonSerializer.SerializeToElement(node, Json);
    }
    private static void RequireObject(JsonElement raw) { if (raw.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Une section du fichier complet est absente."); }
    private static void Trim(JsonNode? value, JsonTypeInfo shape, string path, List<string> notes)
    {
        if (value is JsonObject unit && shape.Kind == JsonTypeInfoKind.Object)
        {
            foreach (var name in unit.Select(pair => pair.Key).ToArray())
            {
                var known = shape.Properties.FirstOrDefault(property => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (known is null) { notes.Add(Named(path, name) + " : option inconnue de cette version, ignorée"); unit.Remove(name); }
                else Trim(unit[name], Shapes.GetTypeInfo(known.PropertyType), Named(path, name), notes);
            }
        }
        else if (value is JsonObject map && shape is { Kind: JsonTypeInfoKind.Dictionary, ElementType: { } content })
            foreach (var pair in map) Trim(pair.Value, Shapes.GetTypeInfo(content), path, notes);
        else if (value is JsonArray list && shape is { Kind: JsonTypeInfoKind.Enumerable, ElementType: { } element })
            foreach (var item in list) Trim(item, Shapes.GetTypeInfo(element), path, notes);
    }
    private static void NoteMissing<T>(JsonElement raw, string path, List<string> notes, params string[] excluded)
    {
        RequireObject(raw); var present = raw.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var property in typeof(T).GetProperties().Where(property => property.CanWrite && !present.Contains(property.Name) && !excluded.Contains(property.Name, StringComparer.OrdinalIgnoreCase)))
            notes.Add(Named(path, property.Name) + " : option absente, valeur habituelle");
    }
    // A name from the file is shown on screen and written in the journal: only a plain name is repeated.
    private static string Named(string path, string name) => (path.Length == 0 ? "" : path + ".")
        + (name.Length <= 60 && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-') ? name : "nom illisible");

    internal static string NotesMessage(IReadOnlyList<string> notes) => notes.Count == 0 ? ""
        : " Le fichier vient d’une autre version : " + string.Join(" ; ", notes.Take(5)) + (notes.Count > 5 ? " ; et " + (notes.Count - 5) + " autres." : ".");
}
