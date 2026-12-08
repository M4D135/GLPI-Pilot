using System.Text.Json;
using GlpiPilot.Core;

internal static class RelaisRagPreparationChecks
{
    internal static Task Run()
    {
        var passages = Enumerable.Range(1, 17).Select(i => new RelaisDocumentPassage("document:" + i, "document", i,
            "Page " + i, "Le serveur Atlas utilise le port 8443.\nLa maintenance commence à 22 heures.", "hash" + i)).ToArray();
        var seen = new List<string>();
        while (seen.Count < passages.Length)
        {
            var batch = RelaisRagPreparation.Next(passages, seen.Count);
            Require(batch.Count is > 0 and <= RelaisRagPreparation.BatchPassages, "bounded batch");
            seen.AddRange(batch.Select(p => p.Id));
        }
        Require(seen.SequenceEqual(passages.Select(p => p.Id)), "every passage is analyzed once");
        var accented = Enumerable.Range(1, 6).Select(i => new RelaisDocumentPassage("document:" + i, "document", i,
            "Page " + i, new string('é', 900), "accent" + i)).ToArray();
        var accentedBatch = RelaisRagPreparation.Next(accented, 0);
        var accentedPrompt = RelaisRagPreparation.Prompt("Procédure d’été.pdf", accentedBatch);
        Require(accentedBatch.Sum(p => p.Text.Length) <= RelaisRagPreparation.BatchCharacters
            && accentedPrompt.Contains(new string('é', 900), StringComparison.Ordinal) && accentedPrompt.Length < 6000,
            "accented text stays readable without JSON escaping that inflates the model context");
        using (var json = JsonDocument.Parse(accentedPrompt))
            Require(json.RootElement.GetProperty("passages")[0].GetProperty("texte").GetString() == accented[0].Text,
                "the bounded prompt preserves the original Unicode text");
        var notes = RelaisRagPreparation.Read(JsonSerializer.Serialize(new { informations = new[] { new
        {
            passage = passages[0].Id, extrait = "Le serveur Atlas utilise le port 8443.", information = "Le service Atlas utilise 8443."
        } } }), passages);
        Require(notes.Contains("Page 1", StringComparison.Ordinal) && notes.Contains("8443", StringComparison.Ordinal), "verified notes keep their original location");
        Require(RelaisRagPreparation.Read("```json\n{\"informations\":[]}\n```", passages) == "", "empty analysis is explicit");
        foreach (var raw in new[]
        {
            "Une réponse libre sans format",
            "{\"informations\":[{\"passage\":\"invented\",\"extrait\":\"Le serveur Atlas utilise le port 8443.\",\"information\":\"Faux passage\"}]}",
            "{\"informations\":[{\"passage\":\"document:1\",\"extrait\":\"Le serveur Atlas utilise le port 443.\",\"information\":\"Valeur inventée\"}]}"
        })
        {
            try { RelaisRagPreparation.Read(raw, passages); throw new Exception("invalid analysis accepted"); }
            catch (InvalidDataException) { }
        }
        var source = new string('a', RelaisDocumentLimits.AnalysisCharacters - 10);
        var bounded = RelaisRagPreparation.Append(source, "suite de la synthèse trop longue", out var limited);
        Require(limited && bounded.Length <= RelaisDocumentLimits.AnalysisCharacters && bounded.Contains("Tous les passages originaux", StringComparison.Ordinal), "summary limit is visible and source remains complete");
        Require(RelaisRagPreparation.Append(bounded, "autre lot", out limited) == bounded && limited, "a bounded summary cannot erase its notice");
        return Task.CompletedTask;
    }

    private static void Require(bool good, string why) { if (!good) throw new InvalidOperationException(why); }
}
