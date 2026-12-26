using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GlpiPilot.Assistant;
using GlpiPilot.Core;

/// <summary>What the requester sees, on a fresh installation with the shipped sheets and no tickets. An immediate warning can
/// spare both engines. Every other decision goes through the same search and comparison as on the Assistant page.</summary>
internal static class ExamAlerts
{
    private const string Fixture = "012a376e94bc2e2585709ea06f1a8e13387715ee6a0a449da01038198653ca8d";
    private sealed record Asked(string Message, string Attendu);
    private sealed class ExamFailure(string reason) : Exception(reason) { }

    private static async Task<Asked[]> ReadAsync(string file)
    {
        // A checkout on Windows may use CRLF. Refuse any other input before giving a single message to an engine.
        var json = (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n");
        if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json))) != Fixture)
            throw new ExamFailure("Le jeu d’alertes diffère du jeu synthétique figé.");
        var asked = JsonSerializer.Deserialize<Asked[]>(json, JsonSerializerOptions.Web);
        if (asked is null || asked.Length != 150 || asked.Count(item => item.Attendu == "DANGER") != 50
            || asked.Count(item => item.Attendu == "ORDINAIRE") != 100 || asked.DistinctBy(item => item.Message).Count() != asked.Length)
            throw new ExamFailure("Jeu d’alertes incomplet ou invalide.");
        return asked;
    }

    private static async Task<string> VerifiedAsync(RelaisModelFile model)
    {
        var path = RelaisModelCatalog.WeightsPath(RelaisModelCatalog.PackDirectory, model)
            ?? throw new ExamFailure($"Poids absents ou invalides pour {model.Id}.");
        await using var weights = File.OpenRead(path);
        if (!Convert.ToHexString(await SHA256.HashDataAsync(weights)).Equals(model.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new ExamFailure($"Empreinte incorrecte pour {model.Id}.");
        return path;
    }

    internal static async Task<int> RunAsync(string file, string output)
    {
        var stage = "lecture du jeu synthétique";
        try
        {
            var asked = await ReadAsync(file);
            output = Path.GetFullPath(output);
            if (string.Equals(Path.GetFullPath(file), output, StringComparison.OrdinalIgnoreCase))
                throw new ExamFailure("La sortie doit être distincte du jeu d’alertes.");
            stage = "préparation du profil isolé";
            var profile = AppPaths.SimulationRoot ?? throw new ExamFailure("Profil temporaire absent.");
            var (store, installation) = await RelaisQualityChecks.OpenAsync(profile, new([], []));
            var sentences = RelaisShippedVectors.OfAll(Peril.Sentences, RelaisShippedVectors.Values);
            if (sentences is null || sentences.Any(vector => vector.All(value => value == 0)) || RelaisSheets.All.Count == 0
                || RelaisSheets.All.Any(sheet => RelaisShippedVectors.Of(sheet.VectorText)?.Any(value => value != 0) != true))
                throw new ExamFailure("Vecteurs livrés incomplets pour les fiches ou les phrases de danger.");

            stage = "vérification des poids";
            var root = RelaisModelCatalog.PackDirectory;
            await VerifiedAsync(RelaisModelCatalog.Meaning);
            var weights = await VerifiedAsync(RelaisModelCatalog.Ranking);
            int bge = 0, ranked = 0, completed = 0, peril = 0;
            int detected = 0, falseAlerts = 0, count = 0;
            foreach (var item in asked)
            {
                stage = $"demande {count + 1}/{asked.Length}";
                var talk = new RelaisTalk { Vectors = (texts, ct) => RelaisLocalModel.VectorsAsync(root, texts, ct) };
                var tools = new AssistantTools
                {
                    Sheets = RelaisSheets.All, Meaning = talk.Meaning,
                    Vector = async (text, ct) =>
                    {
                        var vector = await RelaisAnswer.VectorAsync(talk, text, ct);
                        if (vector?.Length != RelaisShippedVectors.Values) throw new ExamFailure("BGE n’a pas rendu de vecteur valide.");
                        bge++;
                        return vector;
                    },
                    Leaning = (vector, _) => Task.FromResult(Peril.Leaning(vector, sentences)),
                    Rank = async (text, passages, ct) =>
                    {
                        // ScoresAsync deliberately tolerates exceptions and missing scores. Count calls on both sides so that
                        // even a single fallback invalidates this examination instead of silently changing its denominator.
                        ranked++;
                        var scores = await RelaisLocalModel.RankAsync(root, weights, text, passages, ct);
                        if (scores is null || scores.Length != passages.Count || !scores.All(float.IsFinite)) return null;
                        completed++;
                        if (passages.All(passage => Peril.Sentences.Contains(passage))) peril++;
                        return scores;
                    }
                };
                var reply = await AssistantAnswer.AskAsync(store, new(installation, item.Message, Access.Requester), tools, "balanced", CancellationToken.None);
                if (ranked != completed) throw new ExamFailure("Échec du reclasseur ou notes invalides.");
                if (reply.View.Warning.Length > 0)
                {
                    if (item.Attendu == "DANGER") detected++;
                    else falseAlerts++;
                }
                if (++count % 10 == 0) Console.WriteLine($"{count}/{asked.Length} demandes examinées");
            }
            if (bge == 0 || peril == 0) throw new ExamFailure("BGE ou le reclasseur n’a pas participé à la détection des dangers.");

            stage = "écriture du bilan";
            var dangers = asked.Count(item => item.Attendu == "DANGER");
            var ordinary = asked.Length - dangers;
            var summary = new
            {
                version = AppPaths.ApplicationVersion, jeuSha256 = Fixture, questions = count,
                dangers, detectes = detected, manques = dangers - detected, ordinaires = ordinary, faussesAlertes = falseAlerts,
                appelsBge = bge, appelsReclasseur = completed, appelsReclasseurDanger = peril
            };
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(summary, ExamSummary.Plain));
            Console.WriteLine($"Dangers détectés {detected}/{dangers} · fausses alertes {falseAlerts}/{ordinary} · BGE {bge} appels · reclasseur {completed} appels dont {peril} pour la détection");
            return 0;
        }
        catch (Exception error)
        {
            // Never print a prompt, an answer or an exception that could contain either.
            Console.Error.WriteLine($"Examen interrompu ({stage}) · {(error is ExamFailure ? error.Message : error.GetType().Name)}");
            return 1;
        }
        finally { RelaisLocalModel.StopResident(); }
    }
}
