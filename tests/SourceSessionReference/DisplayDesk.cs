using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class DisplayDesk
{
    // Seules projections autorisées : theme, interfaceZoomPercent, interface entier.
    // interface est fictif et local au test : il est projeté tel quel, sans secret ni chemin.
    static readonly string[] Fields = ["theme", "interfaceZoomPercent", "interface"];

    static JsonObject Pick(JsonNode? n, params string[] fields)
    {
        var r = new JsonObject();
        if (n is JsonObject obj)
            foreach (var k in fields)
                if (obj.ContainsKey(k)) r[k] = obj[k]?.DeepClone();
        return r;
    }

    static string SanitizeError(Exception e, string root)
    {
        var message = e.Message;
        if (message.Contains(root, StringComparison.OrdinalIgnoreCase) || message.Length > 250)
            throw new IOException("Unexpected error details");
        return message;
    }

    public static async Task Run(string path)
    {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

        await using var f = new SessionFixture(loadResult: false);

        // Plafond admin comme LaunchDesk : le rôle effectif dépend aussi du profil de lancement.
        typeof(PilotApplication)
            .GetField("_assignment", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(f.App, new AdministrationCapabilities.Assignment("admin", "tech", false));

        var root = Path.GetFullPath(f.Root);
        if (AppPaths.TestDataRoot != root
            || !string.Equals(root, Path.GetFullPath(AppPaths.DataRoot), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Private profile required");

        // Données anonymes de test, sans URL personnelle.
        f.App.Settings.PortalUrl = "https://display.invalid/glpi/front/ticket.php";
        f.App.Settings.ActiveSourceId = "";
        f.App.Settings.Sources.Clear();

        var json = PilotApplication.Json;
        var calls = new List<object>();

        var initial = Pick(JsonSerializer.SerializeToNode(f.App.Settings, json), Fields);
        async Task Step(string role, string name, object? raw = null)
        {
            f.App.UseOperatorFixture(role);
            var input = JsonSerializer.SerializeToNode(raw ?? new { }, json)!.AsObject();
            var sent = input.DeepClone().AsObject();

            var before = Pick(JsonSerializer.SerializeToNode(f.App.Settings, json), Fields);
            JsonNode? result = null;
            string error = "";
            try
            {
                result = Pick(JsonSerializer.SerializeToNode(await f.Call(name, sent), json), Fields);
            }
            catch (JsonException)
            {
                error = "json";
            }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {
                error = SanitizeError(e, root);
            }
            finally
            {
                f.App.UseOperatorFixture("tech");
            }

            calls.Add(new
            {
                role,
                name,
                input,
                before,
                result,
                error,
                after = Pick(JsonSerializer.SerializeToNode(f.App.Settings, json), Fields)
            });
        }

        // Scénarios zoom, arrondi par pas de 5, bornes 75 / 150, valeurs invalides.
        foreach (var value in new object[] { new { zoom = 74 }, new { zoom = 75 }, new { zoom = 77 }, new { zoom = 82 }, new { zoom = 100 }, new { zoom = 148 }, new { zoom = 150 }, new { zoom = 151 }, new { zoom = "90" }, new { zoom = 90.5 } })
        {
            await Step("user", "app.appearance", value);
            await Step("tech", "app.appearance", value);
        }

        await Step("admin", "app.appearance", new { preferences = new { accent = "green", density = "compact", followWindowsTheme = true } });
        await Step("admin", "app.appearance", new { preferences = new { navigationDefaultsVersion = 4, hiddenNavigation = new[] { "home", "settings" } } });
        // Scénarios thème : light / dark / invalide, puis sans preferences (FollowWindowsTheme=false, ContrastTheme=false).
        foreach (var value in new object[] { new { theme = "light" }, new { theme = "dark" }, new { theme = "pink" }, new { theme = "light", zoom = 120 } })
            await Step("tech", "app.appearance", value);

        // Paramètres contradictoires, theme + preferences, zoom invalide + preferences valides (aucune mutation attendue).
        await Step("admin", "app.appearance", new { theme = "light", zoom = 130, preferences = new { ContrastTheme = true, NavigationCollapsed = true } });
        await Step("admin", "app.appearance", new { zoom = "bad", preferences = new { Density = "compact" } });
        await Step("user", "app.appearance", new { preferences = new { Density = "compact", Accent = "violet", FollowWindowsTheme = true } });
        await Step("user", "app.appearance", new { preferences = new { Density = "bad" } });

        // Migration de navigation : versions < 1, < 2, < 4, puis version courante.
        // La comparaison porte aussi sur les groupes et les pages masquées.
        await Step("tech", "app.appearance", new
        {
            preferences = new
            {
                NavigationDefaultsVersion = 0,
                NavigationOrder = new[] { "assistant", "home", "records", "unknown-route" },
                HiddenNavigation = new[] { "home", "settings", "language", "enrichment" },
                PinnedNavigation = new[] { "relais", "home" },
                NavigationGroupOrder = new[] { "workspace", "admin", "bad-group" },
                NavigationGroups = new Dictionary<string, string> { ["assistant"] = "workspace", ["home"] = "pinned", ["records"] = "bad-group" }
            }
        });
        await Step("tech", "app.appearance", new
        {
            preferences = new
            {
                NavigationDefaultsVersion = 1,
                NavigationOrder = new[] { "terrain-map", "pilot-weather", "tickets" },
                HiddenNavigation = new[] { "terrain-map" },
                PinnedNavigation = new[] { "pilot" },
                NavigationGroupOrder = new[] { "terrain" },
                NavigationGroups = new Dictionary<string, string> { ["terrain-map"] = "terrain" }
            }
        });
        await Step("tech", "app.appearance", new
        {
            preferences = new
            {
                NavigationDefaultsVersion = 3,
                NavigationOrder = new[] { "relais", "assistant" },
                HiddenNavigation = new[] { "relais" },
                PinnedNavigation = new[] { "relais" },
                NavigationGroups = new Dictionary<string, string> { ["relais"] = "work" }
            }
        });
        await Step("tech", "app.appearance", new
        {
            preferences = new
            {
                NavigationDefaultsVersion = 4,
                NavigationOrder = new[] { "home", "data", "assistant", "relais", "settings" },
                HiddenNavigation = new[] { "language", "populations" },
                PinnedNavigation = new[] { "home" }
            }
        });

        foreach (var preferences in new object[] {
            new { navigationDefaultsVersion = 2, navigationOrder = new[] { "relais", "home", "home", "assistant", "records" }, frozenColumns = -1 },
            new { navigationDefaultsVersion = 8, hiddenNavigation = new[] { "settings", "home", "data", "records", "assistant" }, frozenColumns = 100 },
            new { accent = "Red", density = "other", colorVision = "other", followWindowsMotion = false, windowWidth = 3, windowHeight = -2 },
            new { contrastTheme = true, followWindowsTheme = true, windowLeft = -30, windowTop = 90, windowPixelBounds = new[]{-10,15,1440,900}},
            new { windowWidth = 1280, windowHeight = 760, windowPixelBounds = new[]{0,0,0,30}, colorVision = "deuteranopia", preferredMonitor = "écran fictif" },
            new { navigationGroups = new { assistant = "admin" }, highContrast = true, hiddenNavigation = new[] { "settings" } },
            new { density = "comfortable", reduceMotion = true, navigationOrder = new[] { "day", "tours", "tickets" }, pinnedNavigation = new[] { "dashboard" }},
            new { portalUrl = "IGNORER" }, new { windowPixelBounds = "bad" }, new { navigationCollapsed = 9 }
        }) await Step("tech", "app.appearance", new { preferences });
        await Step("tech", "app.appearance", new { theme = "not-a-valid-theme" });

        // Utilisateur et administrateur : mêmes appels, rôles explicites, erreurs anonymisées.
        await Step("user", "app.appearance", new { theme = "dark", zoom = 100 });
        await Step("admin", "app.appearance", new { theme = "dark", zoom = 100 });


        await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(new { initial, calls }, json));
    }
}
