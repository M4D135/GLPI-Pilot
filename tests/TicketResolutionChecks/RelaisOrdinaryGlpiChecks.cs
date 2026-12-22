using GlpiPilot.Core;

/// <summary>A GLPI without any plugin: it marks what is private and nothing else. A technician reads the rest with the ticket; a requester
/// still gets nothing of it.</summary>
internal static class RelaisOrdinaryGlpiChecks
{
    private const string Site = "https://essai.example";

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static async Task RunAsync(string root)
    {
        string[] headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"];
        bool Shared(params string[] row) => TicketLibrarySearch.IsSharedHistory(headers, row);
        Require(Shared("Suivi", "", "", "Câble remplacé.", "", "") && Shared("Tâche", "", "", "Câble remplacé.", "Fait", "Publique"), "Un suivi sans marque doit être lu avec son ticket.");
        Require(!Shared("Suivi", "", "", "Câble remplacé.", "", "Privée") && !Shared("Suivi", "", "", "Câble remplacé.", "Privé", "") && !Shared("Suivi", "", "", "Câble remplacé.", "", "Ambiguë")
            && !Shared("Suivi", "", "", "Câble remplacé.", "", "Inconnue") && !Shared("Suivi", "", "", "Câble remplacé."), "Un suivi privé, ambigu ou d’une page non reconnue est lu.");
        Require(!TicketLibrarySearch.IsSharedHistory(["Colonne 1", "Colonne 2", "Colonne 3", "Colonne 4", "Colonne 5", "Colonne 6"], ["Suivi", "", "", "Câble remplacé.", "", ""]), "Une page inconnue est lue comme la chronologie de GLPI.");

        Directory.CreateDirectory(root);
        var store = new TicketLibraryStore(Path.Combine(root, "ordinaire.db"));
        var installation = ObjectIdentity.Installation(Site + "/front/ticket.form.php?id=1");
        // Closed with « Résolu »: what was done, and that it works, are in a follow-up without a mark.
        await RelaisWordsChecks.SaveAsync(store, "21", "Borne Altaïr muette", "La borne Altaïr n’affiche plus rien.", "Résolu", ["Le câble réseau de la borne Altaïr a été remplacé. La borne fonctionne de nouveau."]);
        await RelaisWordsChecks.SaveAsync(store, "22", "Borne Véga muette", "La borne Véga n’affiche plus rien.", "Résolu", ["Le câble réseau de la borne Véga a été remplacé. La borne fonctionne de nouveau."], privately: true);
        await RelaisWordsChecks.SaveAsync(store, "23", "Borne Rigel muette", "La borne Rigel n’affiche plus rien.", "Le bloc d’alimentation de la borne Rigel a été remplacé.");
        Task<RelaisLocalAnswer> Ask(string question, bool publicOnly = false) => TicketLibraryRelaisAssistant.AskAsync(store, installation, question, "", default, publicOnly: publicOnly);
        Require((await Ask("La borne Altaïr est muette")).Sources is [{ Ticket.Id: "21" } done, ..] && done.Excerpt.Contains("câble réseau", StringComparison.Ordinal), "Le remède écrit dans un suivi sans marque n’est pas proposé au technicien.");
        Require((await Ask("La borne Véga est muette")).Sources.All(source => source.Ticket.Id != "22"), "Le remède d’un suivi privé est proposé.");
        foreach (var question in new[] { "La borne Altaïr est muette", "La borne Rigel est muette" })
            Require((await Ask(question, publicOnly: true)).Sources.Count == 0, "Une solution sans marque sort pour une audience limitée aux solutions publiées.");

        // Modified on the 20th; solved on the 3rd by the column of the list, else on the 5th by its own solution.
        async Task<string> Solved(string id, string written, string column)
        {
            await RelaisWordsChecks.SaveAsync(store, id, "Sujet daté " + id, "Rien de commun.", "Fait.", day: 20, solved: written, column: column);
            return RelaisTicketView.Solved((await store.GetAsync(new TicketReference(id, Site + "/front/ticket.form.php?id=" + id)))!)!.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }
        Require(await Solved("31", "2026-03-05 10:00", "03-03-2026 09:00") == "2026-03-03" && await Solved("32", "2026-03-05 10:00", "") == "2026-03-05"
            && await Solved("33", "", "") == "2026-03-20" && await Solved("34", "2026-12-03 10:00", "") == "2026-03-20", "La date de résolution lue dans GLPI n’est pas celle retenue.");
    }
}
