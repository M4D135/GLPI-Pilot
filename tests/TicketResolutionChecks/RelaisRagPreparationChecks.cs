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
        OriginalQuotes();
        return Task.CompletedTask;
    }

    private static void OriginalQuotes()
    {
        // Real Qwen 2B fixture: the model reproduced both lines, changing only U+2019 at index 15 to U+0027.
        const string vpn = "Pour rétablir l’accès VPN après un changement de mot de passe, fermez le client VPN puis ouvrez-le à nouveau.\n"
            + "Saisissez le nouveau mot de passe et validez la double authentification.";
        var actual = Analyze(vpn, vpn.Replace('’', '\''));
        Require(actual.Contains("Extrait : « " + vpn + " »", StringComparison.Ordinal), "The real two-line VPN quote must restore the source apostrophe instead of storing the model's copy.");

        const string original = "À l’été,\u00a0\u00a0le serveur\u202fAtlas\tutilise\r\nle port 8443.";
        const string flatAscii = "À l'été, le serveur Atlas utilise le port 8443.";
        var restored = Analyze("Introduction.\n\n" + original + "\nSuite.", flatAscii);
        Require(restored.Contains("Extrait : « " + original + " »", StringComparison.Ordinal)
            && !restored.Contains("Extrait : « Introduction", StringComparison.Ordinal), "Original offsets must restore exactly the matching slice, including nonbreaking spaces, tabs and CRLF.");
        const string ascii = "L'accès au réseau Atlas utilise le port 8443.";
        Require(Analyze(ascii, ascii.Replace('\'', '’')).Contains("Extrait : « " + ascii + " »", StringComparison.Ordinal), "Curly model apostrophes must also restore an ASCII source.");

        const string curly = "L’accès au réseau Atlas utilise le port 8443.";
        Require(Analyze(curly + "\n" + ascii, ascii).Contains("Extrait : « " + ascii + " »", StringComparison.Ordinal), "An exact occurrence must win over an earlier normalized match.");
        Require(CountNotes(Analyze(curly + "\n" + curly, curly, curly)) == 1, "A repeated exact source remains valid and identical notes remain deduplicated.");
        Require(Analyze(curly + "\n" + curly, ascii).Contains("Extrait : « " + curly + " »", StringComparison.Ordinal), "Repeated normalized source matches remain verifiable within the identified passage.");
        Require(CountNotes(Analyze(original, original, flatAscii, "À l’été,\nle serveur Atlas  utilise le port 8443.")) == 1,
            "Equivalent model quotations must deduplicate on their restored original slice.");

        foreach (var invalid in new[]
        {
            curly.Replace("8443", "443", StringComparison.Ordinal),
            curly.Replace("réseau", "service", StringComparison.Ordinal),
            curly.Replace("accès", "acces", StringComparison.Ordinal),
            curly.Replace("Atlas", "atlas", StringComparison.Ordinal),
            curly.Replace('’', '‘'),
            curly.Replace("réseau Atlas", "réseauAtlas", StringComparison.Ordinal)
        })
        {
            try { Analyze(curly, invalid); throw new Exception("A changed value, word, accent, case or unsupported punctuation was accepted."); }
            catch (InvalidDataException) { }
        }
    }

    private static string Analyze(string source, params string[] quotes)
    {
        var passage = new RelaisDocumentPassage("document:vpn", "document", 1, "Lignes 1–2", source, "fixture-hash");
        var raw = JsonSerializer.Serialize(new { informations = quotes.Select((quote, i) => new
        {
            passage = passage.Id, extrait = quote, information = "Information vérifiée " + i
        }) });
        return RelaisRagPreparation.Read(raw, [passage]);
    }

    private static int CountNotes(string text) => text.Split("Extrait : « ", StringSplitOptions.None).Length - 1;

    private static void Require(bool good, string why) { if (!good) throw new InvalidOperationException(why); }
}
