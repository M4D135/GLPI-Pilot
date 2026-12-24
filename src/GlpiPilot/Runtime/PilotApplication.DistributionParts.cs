using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

/// <summary>What one person typed once for the whole service travels with the copy given to colleagues, each part by choice.</summary>
public sealed partial class PilotApplication
{
    private static readonly string[] DistributionKeys = ["places", "boards", "queries", "folder", "updates", "instructions"];
    private object[] DistributionParts()
    {
        var cities = Settings.Cities; var usual = QueryLibrarySettings.CreateDefault().Queries.Select(query => query.Id).ToHashSet(StringComparer.Ordinal);
        var queries = Settings.Queries.Queries.Count(query => !usual.Contains(query.Id)); var library = LibrarySettings; var updates = SharedUpdateFolder(); var chats = RelaisChatPolicy.Load(RelaisChatFile);
        object Part(string key, string label, int count, string detail, bool selected = true) => new { key, label, count, detail, selected = selected && count > 0 };
        return
        [
            Part("places", "Lieux et communes", cities.Sites.Count + cities.Cities.Count, "Avec leurs adresses, contacts et coordonnées."),
            Part("boards", "Tableaux et règles du service", Settings.Dashboard.Layout.Boards.Count + Settings.Dashboard.Business.WeatherRules.Count + Settings.Dashboard.PriorityRules.Count, "Sans votre tableau personnel ni vos favoris."),
            Part("queries", "Requêtes ajoutées", queries, "Celles fournies avec l’application y sont déjà."),
            Part("folder", "Dossier commun", library.SyncMode == "folder" && library.SharedFolder.Length > 0 ? 1 : 0, library.PostgresEnabled ? "Votre partage passe par PostgreSQL : chaque poste doit saisir son accès." : "Les postes échangent dès leur premier lancement."),
            Part("updates", "Dossier des mises à jour", updates.Length > 0 ? 1 : 0, "L’emplacement où chercher les prochaines versions."),
            Part("instructions", "Consignes des chats", chats with { Revision = 1 } == RelaisChatPolicy.Default ? 0 : 1, "Elles partent telles quelles : relisez-les avant de les joindre.", selected: false)
        ];
    }
    private static string[] DistributionChoice(JsonElement args)
    {
        if (!args.TryGetProperty("parts", out var values)) return [];
        if (values.ValueKind != JsonValueKind.Array || values.EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String || !DistributionKeys.Contains(value.GetString(), StringComparer.Ordinal)))
            throw new InvalidDataException("Un élément à joindre au MasterPack n’est pas reconnu. Rouvrez les réglages.");
        return values.EnumerateArray().Select(value => value.GetString()!).Distinct(StringComparer.Ordinal).ToArray();
    }
    private void IncludeSettings(AppSettings portable, string[] parts)
    {
        // The same public form as the shared folder: no personal board, technician or recent list.
        var common = SharedBusinessDocuments.Configuration(Settings);
        if (parts.Contains("places")) portable.Cities = common.Cities;
        if (parts.Contains("boards")) portable.Dashboard = common.Dashboard;
        if (parts.Contains("queries")) portable.Queries = common.Queries;
    }
    private void IncludeFolders(DeploymentConfiguration configuration, LibraryPreferences library, string[] parts)
    {
        var current = LibrarySettings;
        if (parts.Contains("folder"))
        {
            if (current.SyncMode != "folder" || current.SharedFolder.Length == 0) throw new InvalidOperationException("Aucun dossier commun n’est réglé sur ce poste. Rouvrez les réglages du MasterPack.");
            library.SyncMode = "folder"; library.SharedFolder = current.SharedFolder; library.AutoSync = current.AutoSync; library.IntervalMinutes = current.IntervalMinutes;
        }
        if (parts.Contains("updates")) configuration.SharedUpdateFolder = SharedUpdateFolder();
        if (parts.Contains("instructions")) configuration.Options[DeploymentConfigurationService.ChatContexts] = JsonSerializer.SerializeToElement(RelaisChatPolicy.Load(RelaisChatFile), DeploymentConfigurationService.Json);
    }
    private string DistributionContents(string[] parts)
    {
        var joined = new List<string>();
        void Say(string key, string text) { if (parts.Contains(key)) joined.Add(text); }
        string Number(int value, string one, string many) => value.ToString("N0", CultureInfo.GetCultureInfo("fr-FR")) + " " + (value == 1 ? one : many);
        Say("places", Number(Settings.Cities.Sites.Count + Settings.Cities.Cities.Count, "lieu ou commune", "lieux et communes")); Say("boards", "tableaux et règles du service"); Say("queries", "requêtes");
        Say("folder", "dossier commun"); Say("updates", "dossier des mises à jour"); Say("instructions", "consignes des chats");
        return joined.Count == 0 ? "Aucun réglage du service n’est joint." : "Réglages du service joints · " + string.Join(", ", joined) + ".";
    }
}
