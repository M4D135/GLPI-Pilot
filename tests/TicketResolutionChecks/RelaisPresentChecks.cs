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

        static IReadOnlySet<string> Hits(string question, string description)
        {
            var terms = TicketLibraryResolutionService.RelaisQueryTerms(question);
            var keys = terms.Select(t => RelaisIncidentDescriptions.Key(t.Key)).ToHashSet(StringComparer.Ordinal);
            return RelaisIncidentDescriptions.Best(description, keys, RelaisIncidentDescriptions.Joined(terms)).Keys;
        }
        const string device = "installation scanner";
        Require(Hits(device, "Installationscanner").SetEquals(["install", "scanner"])
            && Hits(device, "Installer le scanner").SetEquals(["install", "scanner"]), "Le composé exact et les deux mots restent reconnus.");
        const string board = "Cartemère défectueuse";
        Require(Hits("carte mère", board).SetEquals(["carte", "mere"]), "Le composé accentué reste reconnu.");
        var source = new RelaisSolutionSource("t1", new("1", ""), "Panne", "Solution", new DateTimeOffset(2026, 6, 12, 9, 0, 0, TimeSpan.Zero), "", "", "");
        const string warning = "Les tickets disent ce qui a été noté, pas l’état actuel. ";
        var view = new RelaisTicketView
        {
            Document = new() { ReadAt = source.ReadAt },
            Cited = new() { ObservedAt = source.ReadAt, Excerpt = "Le serveur a redémarré." }
        };
        var converted = TicketLibraryRelaisAssistant.Source(view, 0, false);
        Require(view.Date is null && view.RankingDate == source.ReadAt && converted.SolvedAt is null && TicketLibraryRelaisAssistant.Mention(view).Date is null
            && RelaisPresent.Notice(asked, Shown() with { Sources = [converted] }) == warning + "Date du ticket inconnue (relevé du 12/06/2026).",
            "Le relevé ne date ni la solution ni la mention.");
        var card = RelaisPresent.ForDisplay(asked, Shown() with { Sources = [converted] }, "");
        Require(card.Sources.Single() is { SolvedAt: null, ReadAt: null } && converted.ReadAt == source.ReadAt
            && card.Notice == warning + "Date du ticket inconnue (relevé du 12/06/2026).",
            "La réserve date le relevé sans l’afficher comme date du ticket sur la carte.");
        view.Document.Seed.LastModifiedAt = old;
        var dated = TicketLibraryRelaisAssistant.Source(view, 0, false);
        Require(view.RankingDate == old && dated.SolvedAt == old && TicketLibraryRelaisAssistant.Mention(view).Date == old
            && RelaisPresent.ForDisplay(asked, Shown() with { Sources = [converted, dated] }, "").Sources[1] == dated,
            "Une date de ticket connue reste visible.");
        Require(RelaisPresent.Notice(asked, Shown() with { Sources = [source with { SolvedAt = old }] }) == warning + "Le plus récent montré ici remonte au 02/03/2026.",
            "Une date de ticket connue prime sur celle du relevé.");

        Require(Hits(device, "Installation du clavier").SetEquals(["install"]) && Hits("carte mère", "Cartemères").Count == 0,
            "Une famille ou un radical ne suffit pas à reconnaître un mot joint.");
        Require(Hits("cartes et carte mère", board).SetEquals(["carte", "mere"])
            && TicketLibraryResolutionService.RelaisQueryTerms("cartes et carte mère")[0].Text == "cartes",
            "La première graphie conserve les mots joints des suivantes.");
        Require(RelaisPresent.Notice(asked, Shown() with { Sources = [source] }) == warning + "Date du ticket inconnue (relevé du 12/06/2026)."
            && RelaisPresent.Notice(asked, Shown() with { Sources = [source with { ReadAt = null }] }) == warning + "Date du ticket inconnue.",
            "La date de lecture est celle du relevé.");
        const string partial = warning + "La dernière date de ticket connue est le 02/03/2026.";
        Require(RelaisPresent.Notice(asked, Shown(old, null)) == partial
            && RelaisPresent.Notice(asked, Shown(old) with { Sources = [source] }) == partial
            && RelaisPresent.Notice(asked, Shown(null, null)) == warning + "Dates des tickets inconnues.",
            "Des dates manquantes empêchent de désigner le dernier ticket sans supprimer la réserve.");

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
