using GlpiPilot.Core;

internal static class RelaisAdministrativeClosureChecks
{
    internal static async Task RunAsync(string root)
    {
        const string closing = "Bonjour. Le dossier est clos avec votre accord. Merci.";
        const string action = "Le condensateur du capteur a été remplacé.";
        const string question = "Quelle solution pour le capteur Xenolithe ?";
        void Expect(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        foreach (var proof in new[]
        {
            "Réinstallation du client, connexion OK.",
            "Correctif déployé. Connexion : OK.",
            "Réinitialisation du compte effectuée. L’utilisateur confirme que cela fonctionne.",
            "J’ai vidé le cache du navigateur.\nL’accès est rétabli.",
            "Le pilote de l’imprimante a été remplacé. Test d’impression réussi.",
            "Câble réseau remplacé, le poste est de nouveau opérationnel.",
            "Nous avons redémarré le service. L’utilisatrice peut à nouveau se connecter.",
            // The failure told first, the abbreviations and the courtesy of real follow-ups.
            "Le client ne se connectait plus au VPN. Profil recréé, connexion OK.",
            "Poste lent et erreur au démarrage : MAJ du pilote + reboot, tout fonctionne.",
            "Reset mdp + déblocage du compte, l’utilisatrice peut se connecter.",
            "Suppr. du profil puis reinstall du client VPN. Connexion rétablie.",
            "Barrette mémoire remplacée. Plus aucun plantage depuis.",
            "Certificat expiré, renouvelé et importé. L’application s’ouvre correctement.",
            "Cache vidé, problème résolu.",
            "Câble remplacé, tout fonctionne. Je reste à votre disposition.",
            "Compte débloqué, l’utilisateur a pu se connecter.",
            "Extension supprimée. Le message d’erreur n’apparaît plus.",
            "Suppression des travaux bloqués dans la file. Impression OK.",
            "Bonjour,\nLe copieur n’imprimait plus depuis hier. Rouleaux nettoyés, les pages sortent correctement.\nN’hésitez pas à nous recontacter si besoin.\nCordialement."
        })
            Expect(RelaisHistoryProof.Confirmed(proof) && RelaisHistoryProof.Completed(proof) && RelaisHistoryProof.Restored(proof),
                "Un suivi contenant un geste technique réalisé et un résultat fonctionnel explicite fournit une preuve.");
        const string operation = "Le pilote de l’imprimante a été réinstallé.";
        const string restored = "L’impression fonctionne de nouveau.";
        Expect(RelaisHistoryProof.Completed(operation) && !RelaisHistoryProof.Restored(operation)
            && !RelaisHistoryProof.Completed(restored) && RelaisHistoryProof.Restored(restored)
            && !RelaisHistoryProof.Confirmed(operation) && !RelaisHistoryProof.Confirmed(restored),
            "Le geste et le résultat restent distincts tant que le suivi ne confirme pas les deux.");
        static RelaisLiveEvidence Entry(string kind, string date, string text) => new(kind, text)
        {
            Event = kind, Date = date, Body = text, Reserve = BrowserService.Dispute(kind, text, ""),
            Visibility = "Publique", PublicHistory = kind is "Tâche" or "Suivi"
        };
        var repair = Entry("Tâche", "14/02/2031 08:15", operation);
        var confirmation = Entry("Suivi", "14/02/2031 09:30", restored);
        var timeline = new List<RelaisLiveEvidence> { confirmation, repair };
        BrowserService.IdentifyHistoryResolutions(timeline);
        Expect(timeline[1].HistoryResolution && timeline[1].Confirmation?.Text == restored &&
            !timeline[1].IsSolution && !timeline[1].PublicSolution && timeline[1].Text == operation,
            "Les deux événements sont datés, indépendants du tri d’affichage et distincts de la rubrique Solution.");
        foreach (var excluded in new List<RelaisLiveEvidence>[]
        {
            [repair, confirmation with { PublicHistory = false, Visibility = "Privée" }],
            [repair, confirmation with { Date = repair.Date }],
            [repair, Entry("Suivi", confirmation.Date, "Le VPN fonctionne de nouveau.")],
            [repair, confirmation, Entry("Suivi", "14/02/2031 10:00", "Le problème est toujours présent.")],
            [repair, confirmation, Entry("Validation", "", "Solution refusée.")],
            [repair, Entry("Suivi", "14/02/2031 09:00", "Un autre contrôle est en cours."), confirmation]
        })
        {
            BrowserService.IdentifyHistoryResolutions(excluded);
            Expect(excluded.All(e => !e.HistoryResolution), "Les événements ne permettent pas de confirmer le résultat.");
        }
        foreach (var uncertain in new[]
        {
            "Réinstallation du client prévue. Connexion OK.", "Réinstallation du client à confirmer. Connexion OK.",
            "Je n’ai pas réinstallé le client, connexion OK.", "Si le compte est réinitialisé, la connexion fonctionne.",
            "Le compte serait réinitialisé. L’accès est rétabli.", "Essai provisoire de réinstallation du client, connexion OK.",
            "Sans réinstallation du client, connexion OK.", "Le client demande la réinstallation du pilote. Connexion OK.",
            "Client réinstallé. Cela fonctionne mal.", "Client réinstallé. Confirmez que cela fonctionne.",
            "Client réinstallé, la connexion fonctionne-t-elle ?", "Client réinstallé, connexion OK mais le problème persiste.",
            "Client réinstallé, connexion OK.\nLe problème est toujours présent.", "Client réinstallé, connexion OK pour le moment.",
            "Réinitialisation du compte effectuée. Cela ne fonctionne pas.", "Compte réinitialisé. L’accès n’est plus rétabli.",
            "Réinstallation du client, connexion OK. Nouvel échec au second essai.",
            "Devis envoyé pour le remplacement du disque, le poste fonctionne.", "RDV pris pour remplacer l’écran, l’affichage fonctionne.",
            "Reboot du poste conseillé par téléphone. La connexion fonctionne."
        })
            Expect(!RelaisHistoryProof.Confirmed(uncertain) && !RelaisHistoryProof.Completed(uncertain)
                && !RelaisHistoryProof.Restored(uncertain), "Une réserve dans le suivi empêche aussi de réutiliser ses deux moitiés séparément.");
        foreach (var insufficient in new[]
        {
            closing, "Compte réinitialisé. Ticket résolu.", "Compte réinitialisé. L’utilisateur confirme la prise de contact.",
            "Pilote mis à jour. Appel OK.", "Client réinstallé. OK.", "J’ai relancé le client. Connexion OK.",
            "Compte réinitialisé. Il est OK pour un appel.", "La connexion est restaurée.",
            "Mise à jour du dossier. L’impression fonctionne de nouveau.", "L’accès est rétabli. Merci.",
            "Compte réinitialisé. Clôturé sans retour du demandeur.", "Réinstaller le client. Connexion OK.",
            "Reboot demandé à l’utilisateur, la connexion fonctionne.", "Reset du compteur de relances, le dossier est accessible.",
            "Documentation du poste remise à l’utilisateur, tout fonctionne.", "MAJ de la fiche du poste. L’accès fonctionne.",
            "Le poste fonctionne de nouveau. Câble remplacé, l’écran clignote encore.", "Pilote mis à jour, service réinstallé correctement.",
            // The gesture is named and nobody made it, or what follows is about something else than the failure.
            "Réinstallation reportée. La connexion fonctionne.", "Remplacement du poste refusé par l’utilisateur. Tout fonctionne.",
            "Disque remplacé. Poste bien récupéré par l’utilisateur.", "Toner remplacé. Une autre cartouche est disponible.",
            "Cache vidé, service redémarré correctement.", "Poste remplacé. L’ancien poste est opérationnel.",
            "Câble remplacé. Le blocage ne dépend plus de nous.", "Carte réseau remplacée. Plus de coupures que la veille.",
            "Cache vidé. L’erreur bloque toujours l’application qui ne répond plus.", "Profil recréé. L’application fonctionne au ralenti.",
            "Pilote réinstallé. Problème résolu pour un seul utilisateur.", "Câble remplacé. L’utilisateur confirme la réception du matériel.",
            "Le second écran reste noir après raccordement. L’écran intégré est opérationnel.", "Câble remplacé. Le second écran reste noir. L’écran intégré fonctionne."
        })
            Expect(!RelaisHistoryProof.Confirmed(insufficient), "Une clôture, une consigne ou la validation d’un contact ne documente pas une résolution.");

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
        const string unanswered = "Solution · 2031-02-14 08:15:00 · Auteur fictif\r\nBonjour !\r\n"
            + "En l’absence de réponse à notre demande d’informations complémentaires, nous clôturons votre ticket.\r\n"
            + "Si le problème perdure, nous vous invitons à ouvrir une nouvelle demande.\r\n"
            + "Bien cordialement,\r\nLe département Production Informatique.";
        Expect(RelaisAdministrativeClosure.Only(unanswered)
            && RelaisAdministrativeClosure.Only("Solution · 14/02/2031 à 08:15 · [PERSONNE]\n"
                + "Sans retour de votre part suite à notre demande d'information.\nNous procédons à la clôture de votre dossier.\n"
                + "Merci d'ouvrir une nouvelle demande si le problème persiste !\nSalutations,\nDépartement de la production informatique")
            && RelaisAdministrativeClosure.Only("BONJOUR, EN L'ABSENCE DE RETOUR A NOTRE DEMANDE D'INFORMATION, "
                + "NOUS CLOTURONS CE TICKET ; SI LE PROBLEME PERDURE, VOUS POUVEZ OUVRIR UNE NOUVELLE DEMANDE.\n"
                + "CORDIALEMENT,\nDEPARTEMENT\u00a0PRODUCTION INFORMATIQUE")
            && RelaisAdministrativeClosure.Only("N’ayant reçu aucune réponse de votre part, nous clôturons cette demande.\n"
                + "Si le problème perdure,\nmerci de bien vouloir ouvrir une nouvelle demande.\nSincères salutations."),
            "La relance sans réponse, l’invitation à rouvrir et la signature ne constituent pas une réparation.");
        Expect(!RelaisAdministrativeClosure.Only(unanswered + "\n" + action)
            && !RelaisAdministrativeClosure.Only(unanswered.Replace("Bonjour !", action, StringComparison.Ordinal))
            && !RelaisAdministrativeClosure.Only(unanswered.Replace("nous clôturons", "nous avons réparé le capteur et nous clôturons", StringComparison.Ordinal))
            && !RelaisAdministrativeClosure.Only("Nous clôturons le ticket pour absence de réponse du serveur.")
            && !RelaisAdministrativeClosure.Only("Solution · 2031-02-14 · Auteur fictif\nCode 503. Le dossier est clos.")
            && !RelaisAdministrativeClosure.Only("Solution · 2031-02-14 · Auteur fictif : " + action + "\nLe dossier est clos.")
            && !RelaisAdministrativeClosure.Only("Sans retour à notre demande d’information, merci d’ouvrir une nouvelle demande."),
            "Les gestes, les symptômes et les codes restent lisibles. Un silence seul ne prouve pas une clôture.");
        foreach (var label in new[]
        {
            "Clôturé sans réponse", "Clôturée faute de retour", "Clos en l’absence de réponse du demandeur",
            "Sans retour de votre part, nous clôturons la demande", "Ticket fermé faute de retour du demandeur après deux relances",
            "Clôturée\r\nfaute de\nretour.", "Sans retour de votre\npart, nous clôturons\nla demande.",
            "Ticket fermé faute de retour\ndu demandeur après 2\nrelances."
        })
        {
            Expect(RelaisAdministrativeClosure.Only(label) && RelaisAdministrativeClosure.States(label),
                "La formule courte signale la clôture sans décrire de solution, même sur plusieurs lignes.");
            Expect(!RelaisAdministrativeClosure.Only(action + "\n" + label) && !RelaisAdministrativeClosure.Only(label + ". " + action),
                "La formule courte ne masque pas une intervention placée avant ou après.");
        }
        // The ticket is not always named, and the reason is often an automatic rule, a review or another request.
        foreach (var label in new[]
        {
            "Clôture automatique : aucune réponse de l'utilisateur après trois relances.", "Sans retour du demandeur. Clôture.", "Fermeture administrative.",
            "Ticket clos administrativement lors de la revue mensuelle des demandes anciennes.", "Fermeture : doublon d'une autre demande.", "Clôture pour inactivité.",
            "Ticket fermé à la demande du responsable, sans intervention.", "Ticket clôturé automatiquement après 30 jours d'inactivité.", "Doublon du ticket 4521.",
            "Clôture automatique du ticket après 15 jours sans réponse.", "Demande clôturée : l'utilisateur ne s'est pas manifesté.", "Demande annulée par le demandeur.",
            "Doublon, déjà traité dans le ticket #4521.", "Demandeur injoignable, ticket clos.", "Relances sans réponse, nous clôturons la demande.",
            "Ticket fermé en masse lors du nettoyage annuel des tickets anciens."
        })
            Expect(RelaisAdministrativeClosure.Only(label) && RelaisAdministrativeClosure.States(label) && !RelaisAdministrativeClosure.Only(label + " " + action)
                && !RelaisAdministrativeClosure.Only(action + "\n" + label), "Une clôture automatique, périodique ou en doublon ne décrit aucune solution : " + label);
        foreach (var state in new[] { "Résolu.", "Réglé", "OK", "RAS", "Bonjour,\nRésolu.\nCordialement", "Sans objet." })
            Expect(RelaisAdministrativeClosure.Only(state) && !RelaisAdministrativeClosure.States(state) && !RelaisAdministrativeClosure.ClosingStep(state),
                "Un état sans méthode n’est ni une solution ni une clôture : " + state);
        foreach (var technical in new[]
        {
            "Ticket clos après deux relances du service.", "Ticket clos après relance du spouleur.", "Fermeture automatique du client.", "Doublon d'adresse IP sur le réseau.",
            "Compte en doublon supprimé, ticket clos.", "Ticket clos suite à la purge de la file.", "Nettoyage du cache, ticket fermé.", "Session fermée après 30 jours.",
            "Délai porté à 30 jours, ticket clos.", "Demande annulée dans la file d'impression.", "Utilisateur ajouté au groupe VPN, ticket clos.", "Fermeture sans enregistrement du fichier.",
            "Déjà traité par la mise à jour 4.2.", "Redémarrage.", "Vu avec le réseau : port activé."
        })
            Expect(!RelaisAdministrativeClosure.Only(technical), "Un geste, une cause ou une valeur écrit avec la clôture reste une solution lisible : " + technical);
        Expect(!RelaisAdministrativeClosure.Only("Clôturé sans réponse du serveur.")
            && !RelaisAdministrativeClosure.Only("Le client est fermé faute de retour.")
            && !RelaisAdministrativeClosure.Only("Clos en l’absence de réponse du capteur.")
            && !RelaisAdministrativeClosure.Only("Ticket fermé faute de retour du serveur après deux relances.")
            && !RelaisAdministrativeClosure.Only("Clôturée faute de retour.\nCode 502.")
            && !RelaisAdministrativeClosure.Only("Sans retour de votre part après deux relances."),
            "Un incident, un état technique ou une relance isolée ne vaut pas clôture administrative.");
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
