using GlpiPilot.Assistant;
using GlpiPilot.Core;

internal static class ContextGuideChecks
{
    internal static async Task RunAsync(string folder, Action<string, bool, string> check)
    {
        var (store, installation) = await RelaisQualityChecks.OpenAsync(Path.Combine(folder, "contexte-aide"), new([], []));
        foreach (var (title, wrong, right, advice) in new[]
        {
            ("Libérer de l'espace disque", "La synchro est bloquée. Le disque est plein ? Non, il reste de la place.",
                "La synchro est bloquée, le disque est plein et il ne reste plus de place.", "Libérez de l’espace disque en vidant la corbeille."),
            ("Carte à puce ou lecteur de badge non reconnu", "Le lecteur de badge à l’entrée ne s’allume plus. Impossible de rentrer dans le bâtiment.",
                "Le lecteur de badge USB branché sur mon PC ne reconnaît plus ma carte à puce.", "Rebranchez le lecteur de carte à puce sur un autre port USB du PC.")
        })
        {
            var sheet = RelaisSheets.All.Single(item => item.Title == title);
            foreach (var (message, fits) in new[] { (wrong, false), (right, true) })
            {
                var question = new LibraryQuestion(installation, message, Access.Requester);
                var help = await AssistantAnswer.AskAsync(store, question, new() { Sheets = [sheet] }, "balanced", CancellationToken.None);
                check("fiche adaptée à la situation · " + message, help.View.Gestures.Any(item => item.Key == sheet.Key) == fits, help.Answer.Message);

                var note = new Guide("kbza:essai", "Note du service", advice) { Note = true };
                var kept = await AssistantAnswer.AskAsync(store, question with { Access = Access.Technician, Notes = [note] }, new(), "balanced", CancellationToken.None);
                check("note adaptée à la situation · " + message, kept.View.Gestures.Any(item => item.Key == note.Key) == fits, kept.Answer.Message);
            }

            const string useful = "Relevez le message affiché.";
            var written = await AssistantAnswer.AskAsync(store, new(installation, wrong, Access.Requester), new()
            {
                Write = (_, _, _, _) => Task.FromResult($"UTILES : aucun\nCONSEIL : {advice}\nCONSEIL : {useful}")
            }, "balanced", CancellationToken.None);
            check("seul le conseil hors contexte disparaît · " + wrong, written.View.Advice is [useful], written.Answer.Message);
        }
    }
}
