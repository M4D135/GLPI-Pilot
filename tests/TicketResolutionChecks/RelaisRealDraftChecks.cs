using System.Text.Encodings.Web;
using System.Text.Json;
using GlpiPilot.Core;

internal static class RelaisRealDraftChecks
{
    // One interactive final draft with the release's actual OpenCode, llama-server and 4B model.
    // The only fixture is the evidence already collected. No GLPI session or search tools.
    internal static async Task RealDraftAsync(string root)
    {
        if (!OperatingSystem.IsWindows() || AppPaths.TestDataRoot is not { } assets)
            throw new InvalidOperationException("Profil de test Windows isolé requis.");
        var component = Path.Combine(assets, "wad", "components", "opencode-" + RelaisHarnessComponent.Version, "opencode.exe");
        var engine = RelaisHarnessServer.ExecutablePath(Path.Combine(assets, "wad", "relais"));
        var model = RelaisModelCatalog.Language(RelaisModelCatalog.DistilledId);
        var weights = Path.Combine(assets, "models", model.FileName);
        foreach (var path in new[] { component, engine, weights })
            if (!File.Exists(path)) throw new FileNotFoundException(Path.GetFileName(path));

        using var generation = RelaisGenerationSettings.Use(RelaisGenerationSettings.Create(), "balanced");
        using var policy = RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default, "technical"));
        using var turn = new RelaisTurnFacts("balanced") { Interactive = true, LiveQuestion = true };
        using var harness = new RelaisHarness(() => new(component, ["acp"], engine, [], weights, Path.Combine(root, "marche"))
        {
            Relay = [RelaisHarnessFakes.Dotnet, RelaisHarnessFakes.Assembly, RelaisMcpRelay.Switch]
        });

        const string audience = "Tu assistes un technicien du service informatique. Décris le diagnostic, la procédure documentée et le contrôle de résolution. Distingue les faits corroborés des étapes à vérifier.";
        const string question = "L’application LUMEN affiche l’erreur E742 à l’ouverture. Quelle correction a fonctionné dans le cas documenté ?";
        const string extrait = "Résolution dans l’historique · LUMEN affichait l’erreur E742 à l’ouverture. Le technicien a renommé le profil local. L’application s’ouvre de nouveau après le renommage du profil.";
        int[] positions = [1];
        var facts = JsonSerializer.Serialize(new
        {
            question, autreSolutionDemandee = false, resultat = (string?)null,
            modeDeRecherche = "Session en direct, seuls les extraits ci-joints font preuve",
            examenExhaustif = false, partiel = true,
            sources = new[] { new { repere = "(A)", extrait, symptomeNonProbant = "LUMEN affiche l’erreur E742 au démarrage." } },
            pistesNonConfirmees = Array.Empty<string>()
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var prompt = audience + "\n" + RelaisHarnessText.FinalInstructions(positions, false) + "\n" + RelaisLocalModel.Sealed(facts);
        var tools = new RelaisHarnessFakes.Tools { DraftPositions = positions, RequireEvidence = true };
        var result = await harness.AskAsync(prompt, question + "\n\n" + extrait, tools, _ => { }, null, default, "balanced");
        await harness.StopAsync();

        var rejected = RelaisHarnessText.DraftStop(result.Text, result.Unverified.Count);
        var numbered = RelaisHarnessText.NumberDraft(result.Text, positions, true);
        var cited = numbered?.Contains("[1]", StringComparison.Ordinal) == true;
        var matched = numbered is not null && numbered.Contains("profil", StringComparison.OrdinalIgnoreCase)
            && (numbered.Contains("renomm", StringComparison.OrdinalIgnoreCase) || numbered.Contains(" nom ", StringComparison.OrdinalIgnoreCase));
        var passed = result.Answered && !result.Claimed && result.Refused == 0 && result.Unverified.Count == 0
            && result.Calls == 0 && tools.Calls == 0 && !result.SearchContinued && rejected.Length == 0 && cited && matched;
        // Never print the model stream, even if it fails validation.
        Console.WriteLine("REAL_DRAFT " + JsonSerializer.Serialize(new
        {
            model = model.Id, opencode = RelaisHarnessComponent.Version, result.Stop, result.TotalMs, result.FirstWordMs,
            result.Retries, result.Calls, result.Refused, result.Claimed, unverified = result.Unverified.Count,
            rejected, cited, matched, passed
        }));
        if (!passed) throw new InvalidOperationException("La rédaction réelle n’a pas restitué la correction vérifiée avec son repère.");
    }
}
