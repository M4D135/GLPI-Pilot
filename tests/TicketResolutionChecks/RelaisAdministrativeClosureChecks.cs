using GlpiPilot.Core;

internal static class RelaisAdministrativeClosureChecks
{
    internal static async Task RunAsync(string root)
    {
        const string closing = "Bonjour. Le dossier est clos avec votre accord. Merci.";
        const string action = "Le condensateur du capteur a été remplacé.";
        const string question = "Quelle solution pour le capteur Xenolithe ?";
        void Expect(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        Expect(RelaisAdministrativeClosure.RequestsProcedure(question) && RelaisAdministrativeClosure.Only(closing),
            "La clôture seule ne fournit pas de procédure.");
        foreach (var today in new[] { "aujourd’hui", "aujourd'hui", "aujourdhui" })
        {
            var datedClosing = $"Le ticket est clos {today}.";
            Expect(RelaisAdministrativeClosure.Only(datedClosing),
                "La date du jour avec ou sans apostrophe conserve une simple clôture.");
            Expect(!RelaisAdministrativeClosure.Only(datedClosing + " Le câble réseau a été remplacé."),
                "Une action ajoutée à la clôture du jour reste une preuve technique.");
        }
        Expect(RelaisAdministrativeClosure.Only("Bonjour,\n\nLe problème étant résolu, nous clôturons ce ticket.\n\nCordialement,\n\nLes correspondants informatiques.\nLe service informatique")
            && RelaisAdministrativeClosure.Only("Bonjour,\n\nSans retour de votre part, nous clôturons ce ticket.\n\nLe département assistance informatique")
            && !RelaisAdministrativeClosure.Only("Le problème étant lié au câble, nous clôturons ce ticket."),
            "Une formule de clôture signée par un service reste une formule ; la cause écrite avec elle reste lisible.");
        Expect(!RelaisAdministrativeClosure.Only(closing + " " + action)
            && !RelaisAdministrativeClosure.Only("Le dossier est clos. Le seuil est 45.")
            && !RelaisAdministrativeClosure.Only(closing + " Ouvrir le client.")
            && !RelaisAdministrativeClosure.Only(closing + " Le service est ouvert.")
            && !RelaisAdministrativeClosure.Only("Le client est fermé suite à votre intervention."),
            "Un geste, une valeur ou un état de l’équipement doit rester lisible.");
        Expect(!RelaisAdministrativeClosure.RequestsProcedure("Quel est le statut du dossier de remplacement ?")
            && !RelaisAdministrativeClosure.RequestsProcedure("Retrouve les dossiers de redémarrage.")
            && RelaisAdministrativeClosure.RequestsProcedure("Retrouve la procédure pour corriger le capteur."),
            "Une demande de statut ou de recherche conserve son objet.");
        var (store, installation) = await RelaisAssistantChecks.LibraryAsync(root,
            new("7821", "Capteur Xenolithe en panne", "Atelier", 3, "Le capteur Xenolithe clignote.", closing),
            new("7822", "Capteur Xenolithe bloqué", "Atelier", 4, "Le capteur Xenolithe ne répond pas.", closing, SecondSolution: action));
        var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, question, "", default);
        Expect(answer.Sources.Any(s => s.Ticket.Id == "7822" && s.Excerpt.Contains("condensateur", StringComparison.Ordinal))
            && answer.Sources.All(s => s.Ticket.Id != "7821")
            && answer.Similar.Any(s => s.Ticket.Id == "7821"),
            "La procédure reste citée et la simple clôture reste un dossier proche.");
        // A written answer to another question never receives a mere closure; a question on that ticket's own closure does.
        var read = new List<string>();
        var judged = new List<string>();
        Task<string> Write(RelaisWriting writing, string text, CancellationToken ct, Action<string>? written)
        {
            if (writing.Instructions == RelaisPrompts.Understand.Instructions)
                return Task.FromResult("{\"objet\":\"capteur\",\"genre\":\"recherche\",\"recherche\":\"capteur Xenolithe\"}");
            if (RelaisPrompts.IsSameProblem(writing))
            {
                judged.Add(text);
                return Task.FromResult("oui");
            }
            read.Add(text);
            return Task.FromResult("Utiles : 1\nVoir [1].");
        }
        var told = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Le capteur Xenolithe clignote encore.", "", default, talk: new() { Write = Write });
        Expect(judged.Count == 2 && judged.All(text => text.Contains("Solution : " + closing, StringComparison.Ordinal))
            && judged.Count(text => text.Contains(action, StringComparison.Ordinal)) == 1, "La confirmation lit aussi les clôtures du dossier.");
        Expect(read.Count > 0 && read.All(text => !text.Contains("clos avec votre accord", StringComparison.Ordinal))
            && told.Sources.All(s => !RelaisAdministrativeClosure.Only(s.Excerpt)),
            "Une simple clôture ne devient pas la preuve d’une réponse sur un autre sujet.");
        read.Clear();
        await TicketLibraryRelaisAssistant.AskAsync(store, installation, "D’après sa rubrique Solution, comment le dossier #7821 a-t-il été clos ?", "", default, talk: new() { Write = Write });
        Expect(read.Any(text => text.Contains("clos avec votre accord", StringComparison.Ordinal)), "La question sur la clôture d’un dossier nommé lit sa clôture.");
        var ranked = await RelaisSearch.RankAsync(store, installation, question, null, false, default);
        var cases = await RelaisSearch.ReadAsync(store, installation, ranked, question, null, false, default);
        Expect(cases.Any(c => c.Ticket.Document.Seed.Ticket.Id == "7822" && c.Ticket.Excerpt.Contains("condensateur", StringComparison.Ordinal)),
            "La lecture avant rédaction doit privilégier la rubrique qui décrit l’action.");
    }
}
