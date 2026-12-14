using GlpiPilot.Core;

/// <summary>Two rules taken from the KBZA memory: words written as one or as two, and what a kept ticket cannot tell of the present.</summary>
internal static class RelaisPresentChecks
{
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

    internal static async Task RunAsync(string root)
    {
        foreach (var question in new[]
        {
            "Le serveur de fichiers est-il en panne en ce moment ?", "Y a-t-il une panne réseau actuellement ?", "L’incident du badge est-il toujours en cours ?",
            "Est-ce que le problème du copieur est réglé maintenant ?", "Le copieur est-il réparé ?", "Est-ce que la messagerie marche aujourd’hui ?",
            "Le ticket 4512 est-il toujours ouvert ?", "Quels incidents sont en cours en ce moment sur le réseau ?", "Où en est le ticket 4512 ?", "Est-ce que le VPN est encore coupé ?"
        }) Require(RelaisPresent.Asks(question), "L’état présent est demandé : " + question);
        foreach (var question in new[]
        {
            "Mon imprimante ne marche plus aujourd’hui, que faire ?", "Comment faire maintenant ?", "Est-ce que quelqu’un a déjà eu une panne de badge ?",
            "Ce problème a-t-il déjà été résolu ?", "Comment ce problème est-il résolu ?", "Est-il possible de récupérer un fichier supprimé ?",
            "Maintenant j’ai un écran noir au démarrage", "A-t-on un ticket sur le clavier muet ?", "Le scanner n’envoie plus les mails, est-ce connu ?"
        }) Require(!RelaisPresent.Asks(question), "Rien n’est demandé sur l’état présent : " + question);

        RelaisLocalAnswer Shown(params DateTimeOffset?[] dates) => new("incidents", "Voici les tickets.", [])
            { Similar = dates.Select((date, i) => new RelaisTicketMention("t" + i, new(i.ToString(), "https://atelier.example.test/front/ticket.form.php?id=" + i), "Panne", date)).ToList() };
        var old = new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);
        const string asked = "Le serveur est-il toujours en panne ?";
        Require(RelaisPresent.Notice(asked, Shown(old.AddMonths(-2), old)) == "Les tickets disent ce qui a été noté, pas l’état actuel. Le plus récent montré ici remonte au 02/03/2026.",
            "La date du ticket le plus récent accompagne la réserve.");
        Require(RelaisPresent.Notice(asked, Shown()).Length == 0 && RelaisPresent.Notice(asked, Shown((DateTimeOffset?)null)).Length == 0
            && RelaisPresent.Notice("Liste les tickets du serveur en panne", Shown(old)).Length == 0, "Sans ticket daté ou sans question sur le présent, rien n’est ajouté.");

        Require(TicketLibraryResolutionService.RelaisJoined("Le télé travail ne marche plus").Single() is ("teletravail", "tele", "travail")
            && TicketLibraryResolutionService.RelaisJoined("Connexion en télé-travail").Single() is ("teletravail", "tele-travail", "tele-travail")
            && TicketLibraryResolutionService.RelaisJoined("vidéo projecteur salle 3")[0].Word == "videoprojecteur", "Deux mots voisins ont une forme en un mot.");
        Require(TicketLibraryResolutionService.RelaisJoined("imprimante, scanner").Count == 0 && TicketLibraryResolutionService.RelaisJoined("panne du VPN").Count == 0
            && TicketLibraryResolutionService.RelaisJoined("vidéo projecteur ERR42").Count == 0, "Ni une ponctuation, ni un mot outil, ni un code ne forment un mot.");

        var store = new TicketLibraryStore(Path.Combine(root, "mots-joints.db"));
        const string site = "https://atelier.example.test/glpi";
        var installation = ObjectIdentity.Installation(site + "/front/ticket.form.php?id=1");
        async Task Add(string id, string title, string description)
        {
            var date = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
            var seed = new TicketLibrarySeed
            {
                Ticket = new(id, site + "/front/ticket.form.php?id=" + id), Title = title, StatusCode = 6, Status = "Clos", Category = "Atelier",
                LastModifiedRaw = "2026-01-01 09:00:00", LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddHours(1)
            };
            await store.SaveDetailAsync(seed, new TicketDetailResult
            {
                Ticket = seed.Ticket, Title = title, ReadAt = date.AddHours(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
                {
                    Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Complete = true,
                    Rows = [["Description initiale", "", "", description, "", ""]]
                } }]
            }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "synthetique");
        }
        await Add("9701", "Vidéoprojecteur muet", "Le vidéoprojecteur de la grande salle reste noir après son allumage.");
        await Add("9702", "Montage vidéo lent", "Le montage vidéo prend plusieurs heures sur ce poste.");
        await Add("9703", "Ampoule du projecteur d’atelier", "Le projecteur d’atelier clignote au plafond.");
        foreach (var question in new[] { "Y a-t-il un ticket sur le vidéo projecteur noir ?", "Y a-t-il un ticket sur le vidéo-projecteur noir ?", "Y a-t-il un ticket sur le vidéoprojecteur noir ?" })
        {
            var found = await TicketLibraryRelaisAssistant.AskAsync(store, installation, question, "", default);
            Require(found.Mode == "incidents" && found.Similar is [{ Ticket.Id: "9701" } one] && one.Passages[0].Texte.Contains("vidéoprojecteur", StringComparison.Ordinal),
                "Le mot écrit en un ou en deux retrouve le même ticket : " + question + " → " + string.Join(",", found.Similar.Select(m => m.Ticket.Id)));
        }
    }
}
