using GlpiPilot.Core;

internal static class RelaisAttributionChecks
{
    private static void Require(bool good, string fact) { if (!good) throw new InvalidOperationException(fact); }

    internal static async Task RunAsync(string root)
    {
        ReferenceCodes();
        ReferenceValues();
        await ExcludedTicketsAsync(root);
        await LongOperationAsync();
        ApostrophizedOperation();
        CitedComparison();
        static RelaisAttributionItem Item(string id, string title, string problem, string solution) => new("key-" + id, id, title, problem, solution);
        var pump = Item("8811", "Atelier de mesures", "Le ventilateur est bruyant.",
            "La pompe a été remplacée. Le ventilateur a été nettoyé.");
        var fan = Item("8812", "Atelier voisin", "La pompe est bruyante.", "Le ventilateur a été remplacé.");
        RelaisAttributionChoice Choose(string question, params RelaisAttributionItem[] candidates) => RelaisAttribution.Choose(question, [], candidates);
        var named = RelaisThread.After(null, "", "Dans le ticket #8811, qu’est-ce qui a été fait ?", "Le ticket résolu dit : La pompe a été remplacée.", ["key-8811"]);
        Require(RelaisReading.ContinuedTicket("Et l’accès a-t-il été rétabli ensuite ?", named) == "8811"
            && RelaisReading.ContinuedTicket("Il a reçu son matériel finalement ?", named) == "8811"
            && RelaisReading.ContinuedTicket("Et pour l’imprimante, a-t-elle été réparée ?", named) is null
            && RelaisReading.ContinuedTicket("Et ça ne marche toujours pas ?", named) is null
            && RelaisReading.ContinuedTicket("Et y a-t-il une autre solution ?", named) is null
            && RelaisReading.ContinuedTicket("Et le ticket #8812 ?", named) is null
            && RelaisReading.ContinuedTicket("Ça plante quand j’ouvre la messagerie, une idée ?", named) is null
            && RelaisReading.ContinuedTicket("Et l’accès a-t-il été rétabli ensuite ?", RelaisThread.After(null, "", "La pompe est bruyante", "Nettoyez [1].", ["key-8811"])) is null,
            "Une relance sans numéro ne reprend que le dossier que l’opérateur venait de nommer.");
        var installed = RelaisThread.After(null, "", "Ticket #8811 : la ligne téléphonique a-t-elle bien été installée et configurée ?", "Je ne peux pas confirmer cette affirmation à partir du dossier indiqué.", []);
        Require(RelaisReading.ContinuedTicket("Est-ce que tout est bon pour l’installation suite à la configuration ?", installed) == "8811"
            && RelaisReading.ContinuedTicket("Est-ce que c’est bon pour la personne concernée ?", installed) == "8811"
            && RelaisReading.ContinuedTicket("Est-ce que l’imprimante du deuxième étage est réparée ?", installed) is null
            && RelaisReading.ContinuedTicket("Est-ce que c’est bon pour la personne concernée ?", RelaisThread.After(null, "", "La ligne a-t-elle été installée ?", "…", [])) is null,
            "Une relance qui ne parle que du dossier nommé ou de son règlement y reste ; un autre appareil ou un fil sans numéro n’y mènent pas.");
        const string asked4512 = "Le dossier 4512 a-t-il été traité ?";
        Require(RelaisAttribution.StaysOn("Super, c’est réglé désormais pour la personne ?", asked4512)
            && RelaisAttribution.StaysOn("Alors, ça remarche pour l’utilisatrice ?", asked4512)
            && !RelaisAttribution.StaysOn("Et l’imprimante du hall, c’est réglé ?", asked4512)
            && !RelaisAttribution.StaysOn("Ça ne marche toujours pas ?", asked4512)
            && RelaisAttribution.StaysOn("La personne concernée confirme-t-elle que tout est rentré dans l’ordre de son côté ?", asked4512)
            && RelaisAttribution.StaysOn("Est-ce revenu à la normale pour l’agent ?", asked4512)
            && RelaisAttribution.StaysOn("Est-ce que la situation de la personne concernée est désormais régularisée ?", asked4512)
            && !RelaisAttribution.StaysOn("Est-ce que l’imprimante est désormais fonctionnelle ?", asked4512)
            && !RelaisAttribution.StaysOn("Est-ce que le traceur est désormais régularisé ?", asked4512)
            && !RelaisAttribution.StaysOn("L’imprimante de son côté est-elle réparée ?", asked4512),
            "Les adverbes, interjections et états ordinaires d’une relance restent sur le dossier nommé, sans absorber un nouvel objet ni un constat d’échec.");
        // By default the question stays on the ticket just named; only a thing it brings in, a procedure or a failure leaves it.
        var thread4512 = RelaisThread.After(null, "", "Le dossier 4512 sur le clavier a-t-il été traité ?", "Le ticket résolu dit : Le clavier a été remplacé.", ["key-4512"]);
        foreach (var stays in new[] { "La personne a-t-elle pu se reconnecter ?", "L’agent a régularisé ?", "Est-ce que tout est désormais synchronisé correctement ?", "C’est donc débouché et reparti ?",
            "Et son casque, il est arrivé ?", "Est-ce que tout est bon de ton côté ?", "C’est bon de votre côté maintenant ?",
            "Tout est réglé de leur côté ?", "C’est bon du côté de l’agent ?",
            "Et son écran, il est arrivé finalement ?",
            "Son micro-casque est-il arrivé ?",
            "Son nouveau casque est-il arrivé ?",
            "Peut-on clôturer le dossier maintenant ?",
            "Est-ce qu’il est clos ?", "Est-ce qu’elle a régularisé ?",
            "La personne concernée a-t-elle bien confirmé que tout est revenu à la normale depuis hier matin ?",
            "Est-ce que l’utilisateur concerné est désormais bien satisfait et confirme que tout fonctionne normalement depuis hier ?",
            "Pourquoi a-t-il été refusé ?", "Comment a-t-elle été régularisée ?",
            "Et pour la personne concernée, c’est réglé ?", "Et côté utilisateur, tout est rentré dans l’ordre ?" })
            Require(RelaisAttribution.StaysOn(stays, asked4512) && RelaisReading.ContinuedTicket(stays, thread4512) == "4512",
                "Relance à garder sur le dossier nommé : " + stays);
        foreach (var leaves in new[] { "Le vidéoprojecteur est-il réparé ?", "Comment synchroniser Outlook ?", "Outlook est rétabli ?", "Et Outlook ?", "Est-ce que Teams remarche ?", "Tout est réglé à Lyon ?", "C’est bon sur Teams ?",
            "Mon casque est arrivé ?", "Je peux brancher un deuxième écran ?", "Le problème imprimante est résolu ?", "Un autre agent est-il touché ?",
            "Tout est bon du côté de l’imprimante ?", "Et côté imprimante ?", "L’imprimante de votre côté est-elle réparée ?",
            "Et l’imprimante du hall, c’est réglé ?", "Et le scanner de l’accueil, c’est résolu ?",
            "Le Wi-Fi est-il rétabli ?", "Le pare-feu est-il rétabli ?",
            "La nouvelle imprimante est-elle installée ?", "La bonne imprimante est-elle branchée ?",
            "Peut-on configurer Outlook ?", "Peux-tu installer Zoom ?",
            "Est-ce qu’Outlook fonctionne ?",
            "La personne concernée a-t-elle bien confirmé depuis hier matin que la messagerie refonctionne normalement ?",
            "Pourquoi a-t-il été refusé sur Teams ?",
            "Et concernant Outlook, est-ce rétabli ?" })
            Require(!RelaisAttribution.StaysOn(leaves, asked4512) && RelaisReading.ContinuedTicket(leaves, thread4512) is null,
                "Autre sujet à ne pas rattacher au dossier nommé : " + leaves);
        Require(new[] { "Y a encore un souci, qu’est-ce que je dois faire ?", "Mais il y a toujours un problème, je fais quoi ?", "Non, y a encore une erreur. Que faire ?" }.All(RelaisAttribution.Leaves)
            && new[] { "Y a-t-il encore un souci pour la personne ?", "Est-ce qu’il y a encore un problème ?", "Il y a encore un souci ?" }.All(q => !RelaisAttribution.Leaves(q) && RelaisAttribution.StaysOn(q, asked4512)),
            "Constater que le problème dure quitte la réponse ; demander s’il dure reste sur le dossier.");
        Require(!RelaisAttribution.StaysOn("Le mot de passe est-il rétabli ?", asked4512), "Un mot de passe est un objet, lu en entier comme dans une question.");
        const string phone = "Le dossier 4512 sur le téléphone a-t-il été traité ?";
        Require(RelaisAttribution.StaysOn("Le téléphone est-il réparé ?", phone) && RelaisAttribution.StaysOn("Le te\u0301le\u0301phone est-il re\u0301pare\u0301 ?", phone)
            && RelaisAttribution.StaysOn("Le téléphone est-il réparé ?", phone.Normalize(System.Text.NormalizationForm.FormD)), "Un accent saisi à part de sa lettre ne change pas le sujet.");
        // Where the words leave a doubt, the model says whether the ticket goes on. Nothing else asks it, and it never reopens what the words settled.
        var told = new List<string>();
        async Task<RelaisReading> Follow(string message, RelaisThread? thread, string says, RelaisReading? read = null, bool publicOnly = false)
        {
            told.Clear();
            return await (read ?? new(RelaisReading.FollowUp, "", "recherche")).FollowAsync((writing, text, _, _) =>
            {
                Require(writing == RelaisPrompts.SameTicket, "Seule la continuité du dossier se demande ici.");
                told.Add(text); return Task.FromResult(says);
            }, message, thread, publicOnly, default);
        }
        const string order4512 = "Qui a validé le bon de commande ?";
        var onward = await Follow(order4512, thread4512, "oui", new(RelaisReading.Talk, "", "", Failed: true, Retold: true));
        Require(onward is { Ticket: "4512", Kind: RelaisReading.Question, Failed: false, Retold: false } && told.Count == 1
            && onward.Scoped(order4512, thread4512) == "Ticket #4512. " + order4512, "Un détail nouveau que le modèle rattache au dossier y reste, quoi qu’il ait lu par ailleurs.");
        Require((await Follow(order4512, thread4512, "non")).Ticket is null && told.Count == 1 && (await Follow(order4512, thread4512, "")).Ticket is null,
            "Dans le doute, la question cherche partout.");
        Require((await Follow("Est-ce qu’il est clos ?", thread4512, "non")).Ticket == "4512" && told.Count == 0, "Ce que les mots établissent ne se demande pas.");
        Require((await Follow("et la cause", thread4512, "oui")).Ticket == "4512" && told.Count == 1, "Une suite écrite sans point d’interrogation se demande aussi.");
        foreach (var read in new[] { new RelaisReading(RelaisReading.FollowUp, "", "x", Failed: true), new RelaisReading(RelaisReading.Question, "", "x"), new RelaisReading(RelaisReading.Talk, "", "") })
            Require((await Follow("l’écran reste noir après la manipulation", thread4512, "oui", read)).Ticket is null && told.Count == 0, "Un constat d’échec ou un autre sujet ne revient pas au dossier.");
        foreach (var (message, before, open) in new[] { ("Et sinon, un autre clavier en panne ?", thread4512, false), ("Que dit le ticket 4513 ?", thread4512, false), (order4512, thread4512, true),
            (order4512, RelaisThread.After(null, "", "La commande est-elle partie ?", "…", ["key-4512"]), false), (order4512, RelaisThread.After(null, "", "Comparer les tickets 4512 et 4513", "…", []), false) })
            Require((await Follow(message, before, "oui", publicOnly: open)).Ticket is null && told.Count == 0, "Aucun dossier unique à poursuivre : " + message);
        // After a first follow-up, the question that named the ticket still tells the model what it is about.
        var later = RelaisThread.After(thread4512, "", onward.Scoped(order4512, thread4512), "Le bon a été signé [1].", ["key-4512"]);
        Require((await Follow("Le fournisseur a répondu ?", later, "oui")).Ticket == "4512"
            && told.Single().Contains("Le dossier 4512 sur le clavier a-t-il été traité ?\nTicket #4512. " + order4512, StringComparison.Ordinal), "Une deuxième relance garde le dossier et son sujet.");
        foreach (var order in new[] { new[] { pump, fan }, new[] { fan, pump } })
        {
            var denied = Choose("Pour le ticket #8811, le technicien confirme-t-il avoir remplacé le ventilateur ?", order);
            Require(denied.Exclusive && !denied.Grounded && denied.Unconfirmed.Length > 0 && denied.Evidence.Count == 0
                && order[denied.Nearby.Single()] == pump, "Le geste du dossier voisin et l’objet d’une autre phrase ne confirment pas le remplacement.");
            var confirmed = Choose("Le ventilateur a-t-il été remplacé dans le ticket #8812 ?", order);
            Require(confirmed.Grounded && confirmed.Unconfirmed.Length == 0 && order[confirmed.Evidence.Single()] == fan, "Confirmation établie au passif dans le dossier nommé.");
            var same = RelaisAttribution.Choose("Et quel équipement faut-il nettoyer selon ce même ticket ?", [pump.Key], order);
            Require(same.Exclusive && same.Grounded && same.Nearby.SequenceEqual(same.Evidence) && order[same.Evidence.Single()] == pump, "Le suivi reste dans le dossier précédemment cité.");
            var restored = Item("8813", "Accès rétabli", "L’accès est coupé.", "L’accès a été rétabli.");
            var follow = RelaisAttribution.Choose("Ticket #8811. Et l’accès a-t-il été rétabli ensuite ?", [pump.Key], [.. order, restored]);
            Require(follow.Exclusive && !follow.Grounded && follow.Unconfirmed.Length > 0 && follow.Evidence.Count == 0
                && follow.Nearby.All(i => (i < order.Length ? order[i] : restored) == pump), "La relance reprise sur le dossier nommé ne confirme rien et ne montre aucun autre dossier.");
            var both = Choose("Comparer les tickets #8811 et #8812", order);
            Require(both.Exclusive && both.Evidence.Select(i => order[i].TicketId).Order(StringComparer.Ordinal).SequenceEqual(["8811", "8812"]),
                "Les deux références distinctes d’une comparaison restent disponibles dans les deux ordres.");
        }
        foreach (var solution in new[] { "Le remplacement du ventilateur est seulement envisagé.", "Le ventilateur n’a pas été remplacé.",
            "Le moteur du ventilateur a été remplacé.", "Il faut remplacer le ventilateur." })
        {
            var no = Choose("Le ticket #8811 confirme-t-il avoir remplacé le ventilateur ?", pump with { Solution = solution });
            Require(no.Evidence.Count == 0 && no.Unconfirmed.Length > 0, "Objet distinct, négation ou simple hypothèse : " + solution);
        }
        var updated = pump with { Solution = "Bonjour, La mise à jour a été effectuée. Cordialement, Le service informatique" };
        var closure = pump with { Solution = "Bonjour, Suite à votre accord, nous clôturons votre ticket. Cordialement, Le service informatique" };
        var done = Choose("Le dossier #8811 précise-t-il ce qui a été fait pour rétablir l’accès de l’agent ?", updated);
        Require(done.Exclusive && done.Grounded && done.Unconfirmed.Length == 0 && done.Evidence.Single() == 0,
            "La question sur ce qui a été fait reçoit l’opération consignée dans la Solution.");
        Require(!Choose("Le dossier #8811 précise-t-il ce qui a été fait pour rétablir l’accès de l’agent ?", closure).Grounded,
            "Une clôture sur accord n’établit aucune opération.");
        var closed = Choose("D’après sa rubrique Solution, comment le dossier #8811 a-t-il été clos ?", closure);
        Require(closed.Exclusive && closed.Grounded && closed.Unconfirmed.Length == 0 && closed.Evidence.Single() == 0,
            "La question sur la clôture reçoit la clôture consignée.");
        var noClosure = Choose("D’après sa rubrique Solution, comment le dossier #8811 a-t-il été clos ?", pump with { Solution = "Le ventilateur a été remplacé." });
        Require(!noClosure.Grounded && noClosure.Unconfirmed.Length > 0, "Une réparation n’est pas une clôture consignée.");
        Require(!Choose("Pour le dossier #8811, de combien la capacité du serveur a-t-elle été augmentée ?", closure).Grounded
            && !Choose("Comment le ventilateur a-t-il été remplacé dans le dossier #8811 ?", closure).Grounded,
            "Une clôture administrative ne répond ni à une valeur ni à une réparation.");
        var fact = pump with { Solution = "Le témoin violet clignote deux fois." };
        var card = pump with { Solution = "La carte optique a été remplacée. La carte réseau a été nettoyée." };
        Require(Choose("Le dossier #8811 confirme-t-il avoir remplacé la carte optique ?", card).Grounded
            && !Choose("Le dossier #8811 confirme-t-il avoir remplacé la carte réseau ?", card).Grounded,
            "Les deux cartes du même dossier restent attribuées à leur opération propre.");
        Require(Choose("Le dossier #8811 confirme-t-il que le témoin violet clignote deux fois ?", fact).Grounded
            && !Choose("Le dossier #8811 confirme-t-il que le témoin violet clignote trois fois ?", fact).Grounded,
            "Une affirmation hors vocabulaire des gestes peut être confirmée mot pour mot.");
        var version = pump with { Solution = "La mise à jour a été effectuée hier." };
        const string operation = "Dans le dossier #8811, le service a-t-il effectivement réalisé la mise à jour après le blocage, ou reste-t-elle à faire ?";
        Require(Choose(operation, version).Grounded
            && !Choose(operation, version with { Solution = "La mise à jour a été planifiée. Le remplacement a été effectué." }).Grounded
            && !Choose(operation, version with { Solution = "La mise à jour nécessite une autorisation, le contrôle a été effectué." }).Grounded
            && !Choose(operation, version with { Solution = "La mise à jour n’a pas été effectuée." }).Grounded
            && !Choose(operation, version with { Solution = "Aucune mise à jour effectuée." }).Grounded
            && Choose(operation, version with { Solution = "La mise à jour a été effectuée, aucune réinstallation réalisée." }).Grounded
            && Choose(operation, version with { Solution = "Aucune réinstallation réalisée et la mise à jour a été effectuée." }).Grounded,
            "Une intervention réalisée se distingue de sa planification, de sa négation et de l’achèvement d’une autre action.");
        const string reading = "Dans le dossier #8811, quelle opération est consignée, sans supposer que le capteur a été restauré ?";
        Require(Choose(reading, version).Grounded && !Choose(reading, version with { Solution = "Mise à jour prévue demain." }).Grounded
            && !Choose(reading, version with { Solution = "Le dossier a été clos avec votre accord." }).Grounded,
            "Une réserve sur un effet ne supplante pas la demande d’opération attestée ; fermeture et projet demeurent insuffisants.");
        const string outcome = "Dans le dossier #8811, quelle issue l’intervention a-t-elle eue d’après la solution ?";
        Require(Choose(outcome, pump with { Solution = "Le service a été rétabli." }).Grounded
            && !Choose(outcome, pump with { Solution = "Le ticket est clos avec l’accord du demandeur." }).Grounded
            && !Choose(outcome, pump with { Solution = "Le service pourrait être rétabli après contrôle." }).Grounded
            && !Choose(outcome, pump with { Solution = "Le service n’a pas été rétabli." }).Grounded
            && !Choose(outcome, pump with { Solution = "Si le service est rétabli, le dossier pourra être clos." }).Grounded
            && !Choose(outcome, pump with { Solution = "Le service est rétabli ?" }).Grounded,
            "Une issue effectivement rapportée se distingue d’une simple clôture et d’un résultat hypothétique ou nié.");
        Require(!Choose("Le dossier #8811 confirme-t-il avoir restauré le capteur ?", version).Grounded,
            "Demander directement la conséquence exige toujours sa preuve propre.");
        const string passive = "Le dossier #8811 confirme-t-il que la batterie de la console a été changée ?";
        const string sentence = "La batterie de la console a été changée.";
        Require(Choose(passive, pump with { Solution = sentence }).Grounded
            && !Choose(passive, pump with { Solution = "La batterie de la console voisine a été changée." }).Grounded
            && !Choose(passive, pump with { Solution = "La batterie de la console n’a pas été changée." }).Grounded
            && !Choose(passive, pump with { Solution = "La batterie de la console a été changée ?" }).Grounded
            && !Choose(passive, pump with { Solution = "Si la batterie de la console a été changée, contrôler la tension." }).Grounded
            && !Choose(passive, pump with { Solution = sentence + " Ce remplacement reste à confirmer." }).Grounded,
            "La phrase passive exacte garde son objet composé ; une condition, une question et un composant voisin ne la confirment pas.");
        const string steps = "Le tableau de contrôle fonctionne à nouveau. Le nouveau profil colorimétrique est maintenant visible dans la console. L’accusé a été transmis par SMS à la permanence.";
        var words = RelaisAnswer.Supported("Le dossier colorimétrique [1]. " + steps, 1, "Par quel canal la permanence a-t-elle reçu l’accusé ?");
        var proof = TicketLibraryRelaisAssistant.Passage(steps, words, coverAnswer: true);
        Require(steps.Contains(proof) && proof.Contains("transmis par SMS") && proof.Length <= 320,
            "La citation inclut la modalité demandée, même lorsqu’une autre étape du même dossier la précède.");
        var unrelated = Item("8813", "Travaux sur le réseau", "Le routeur a perdu son alimentation.", "La batterie a été changée.");
        var matching = Choose("Le routeur a perdu son alimentation, quelle batterie ?", pump, unrelated);
        Require(matching.Evidence.SequenceEqual([1]) && matching.Nearby.SequenceEqual([1]), "Un dossier sans rapport ne donne ni étape ni carte.");
        var none = Choose("La balise polaire se détache", pump, fan);
        Require(none.Evidence.Count == 0 && none.Nearby.Count == 0, "Une question absente laisse les sources et les cartes vides.");
        var component = Choose("Comment nettoyer le module TSC ?", Item("1", "Module TSC bloqué", "Le module chauffe.", "Nettoyer le boîtier du module TSC."),
            Item("2", "Module bloqué", "Le module chauffe.", "Nettoyer le module avec une lingette."));
        Require(component.Evidence.SequenceEqual([0]) && component.Nearby.SequenceEqual([0]), "Le composant nommé écarte le seul recoupement générique.");
        var wait = Item("8814", "Annuaire central", "L'annuaire se réplique.", "La synchronisation de l’annuaire peut prendre du temps.");
        var delay = Item("8815", "Imprimante atelier", "La file se bloque.", "Attendre dix minutes avant de fermer la file.");
        Require(Choose("Quel délai ou mécanisme faut-il laisser se terminer sur l’annuaire ?", wait, delay).Evidence.SequenceEqual([0])
            && Choose("Combien de minutes pour l’annuaire ?", wait, delay).Evidence.Count == 0,
            "Une durée absente et un délai d’un autre objet ne deviennent pas celui de l’annuaire.");
        await LibraryAsync(root);
    }

    private static async Task LongOperationAsync()
    {
        Require(RelaisAttribution.RecordedOperation("Installation du logiciel terminée."),
            "L’achèvement d’une installation ordinaire reste reconnu.");
        var incomplete = "Installation de " + new string('x', 500);
        Require(!await Task.Run(() => RelaisAttribution.RecordedOperation(incomplete)).WaitAsync(TimeSpan.FromSeconds(5)),
            "Un objet long sans achèvement est rejeté sans bloquer la lecture.");
    }

    private static void ApostrophizedOperation()
    {
        foreach (var apostrophe in new[] { "’", "'" })
        {
            var solution = "Installation de l" + apostrophe + "application terminée.";
            var item = new RelaisAttributionItem("key-4121", "4121", "Application indisponible", "L’application ne démarre plus.", solution);
            var choice = RelaisAttribution.Choose("Quelle opération a été réalisée dans le ticket 4121 ?", [], [item]);
            Require(RelaisAttribution.RecordedOperation(solution) && choice.Grounded && choice.Exclusive
                && choice.Unconfirmed.Length == 0 && choice.Evidence.SequenceEqual([0]),
                "Une opération achevée conserve l’objet introduit par une apostrophe : " + apostrophe);
            Require(!RelaisAttribution.RecordedOperation("Installation de l" + apostrophe + "application prévue."),
                "Une installation prévue ne devient pas une opération achevée.");
        }
    }

    private static void CitedComparison()
    {
        var jam = new RelaisAttributionItem("key-7101", "7101", "Bourrage papier", "L’imprimante bloque le papier.", "Retirer le papier coincé puis relancer l’impression.");
        var driver = new RelaisAttributionItem("key-7102", "7102", "Pilote défaillant", "L’imprimante refuse le document.", "Réinstaller le pilote puis relancer l’impression.");
        var older = new RelaisAttributionItem("key-7103", "7103", "Bourrage de l’imprimante", "L’imprimante présente un bourrage.", "Nettoyer le rouleau d’entraînement du papier.");
        var thread = RelaisThread.After(null, "imprimante", "L’imprimante présente un bourrage.", "Une affirmation sans source.", [jam.Key, driver.Key])
            with { Said = [older.Key, jam.Key, driver.Key] };
        foreach (var question in new[] { "Lequel des deux ?", "Laquelle de ces solutions ?", "Lequel des deux" })
        {
            var expanded = RelaisAttribution.ForThread(question, thread);
            Require(expanded.StartsWith(question, StringComparison.Ordinal) && expanded.Contains("bourrage") && !expanded.Contains("affirmation"),
                "La comparaison reprend le critère du fil sans emprunter une affirmation à la réponse.");
            foreach (var order in new[] { new[] { jam, older, driver }, new[] { driver, jam, older } })
            {
                var choice = RelaisAttribution.Choose(expanded, thread.Cited, order);
                Require(choice.Exclusive && !choice.Grounded && choice.Unconfirmed.Length == 0
                    && choice.Evidence.Select(i => order[i].TicketId).Order(StringComparer.Ordinal).SequenceEqual(["7101", "7102"])
                    && choice.Nearby.Select(i => order[i].TicketId).Order(StringComparer.Ordinal).SequenceEqual(["7101", "7102"]),
                    "Les deux tickets cités juste avant restent disponibles ; une source plus ancienne ou plus proche ne les remplace pas.");
            }
        }
        foreach (var keys in new IReadOnlyList<string>[] { [], [jam.Key], [jam.Key, jam.Key], [jam.Key, RelaisDocumentSource.Prefix + "document"] })
        {
            const string question = "Lequel des deux ?";
            Require(RelaisAttribution.ForThread(question, thread with { Cited = keys }) == question
                && !RelaisAttribution.Choose(question, keys, [jam, driver, older]).Exclusive,
                "La comparaison exige au moins deux tickets distincts dans la dernière réponse.");
        }
        const string explicitTicket = "Lequel des deux ? Lire le ticket #7103.";
        Require(RelaisAttribution.ForThread(explicitTicket, thread) == explicitTicket
            && RelaisAttribution.Choose(explicitTicket, thread.Cited, [jam, driver, older]).Evidence.SequenceEqual([2]),
            "Une nouvelle référence explicite prime sur la comparaison précédente.");
        Require(RelaisAttribution.ForThread("Lequel des deux ?", thread with { Subject = RelaisPrompts.VagueSubject }) == "Lequel des deux ?",
            "Un fil encore ouvert ne fournit pas de critère de comparaison.");
        const string anotherSubject = "Lequel des deux ? Comment installer un autre scanner ?";
        Require(RelaisAttribution.ForThread(anotherSubject, thread) == anotherSubject
            && !RelaisAttribution.Choose(anotherSubject, thread.Cited, [jam, driver, older]).Exclusive,
            "Une seconde demande sur un autre appareil ne se limite pas aux deux tickets précédents.");
    }

    private static void ReferenceCodes()
    {
        foreach (var qualifier in new[] { "l’erreur", "le code", "le code d’erreur", "le code :" })
            Require(RelaisAttribution.ReferencedIds($"Y a-t-il un ticket sur {qualifier} #404 ?").Count == 0,
                "Un numéro qualifié de code ou d’erreur ne désigne pas un ticket : " + qualifier);
        Require(RelaisAttribution.ReferencedIds("Que contient le ticket #404 ?").SequenceEqual(["404"])
            && RelaisAttribution.ReferencedIds("Cette erreur concerne #4101.").SequenceEqual(["4101"])
            && RelaisAttribution.ReferencedIds("Dans le ticket #8811, l’erreur #404 apparaît.").SequenceEqual(["8811"])
            && RelaisAttribution.ReferencedIds("Les erreurs #404 et #503 persistent.").Count == 0,
            "La qualification du code ne masque pas un véritable numéro de ticket et s’applique à sa liste de valeurs.");
        var error = new RelaisAttributionItem("key-4510", "4510", "Erreur du scanner", "Le scanner affiche le code #404.", "Réinitialiser le scanner depuis son panneau.");
        var numbered = new RelaisAttributionItem("key-404", "404", "Routeur indisponible", "La liaison du routeur est perdue.", "Le câble du routeur a été remplacé.");
        foreach (var order in new[] { new[] { error, numbered }, new[] { numbered, error } })
        {
            var choice = RelaisAttribution.Choose("Comment corriger l’erreur #404 du scanner ?", [], order);
            Require(!choice.Exclusive && choice.Evidence.Select(i => order[i].TicketId).SequenceEqual([error.TicketId]),
                "Le code d’erreur ne réserve pas la réponse au dossier qui porte le même numéro.");
        }
        var thread = RelaisThread.After(null, "", "Le scanner affiche l’erreur #404.", "…", [error.Key]);
        Require(RelaisAttribution.ForThread("Les détails ?", thread).Contains("#404", StringComparison.Ordinal),
            "Le sujet repris conserve un code d’erreur précédé d’un croisillon.");
    }

    private static void ReferenceValues()
    {
        var requested = new RelaisAttributionItem("key-8811", "8811", "Liaison interrompue", "La liaison ne répond plus.", "Le service a été rétabli.");
        foreach (var (value, prefix) in new[] { ("192.0.2.1", "192"), ("14/12/2026", "14"), ("2026-12-14", "2026"),
            ("01 00 00 00 00", "1"), ("01  00 00 00 00", "1"), ("01-00-00-00-00", "1"), ("123 456 7890", "123") })
        {
            var question = $"Dans le ticket 8811, {value} : quelle issue est consignée ?";
            Require(RelaisAttribution.ReferencedIds(question).SequenceEqual([requested.TicketId]),
                "Une valeur numérique complète après la virgule n’ajoute pas son préfixe aux tickets cités : " + value);
            var neighbour = new RelaisAttributionItem("key-" + prefix, prefix, "Autre liaison", "L’accès est coupé.", "L’accès a été rétabli.");
            foreach (var order in new[] { new[] { requested, neighbour }, new[] { neighbour, requested } })
            {
                var choice = RelaisAttribution.Choose(question, [], order);
                Require(choice.Exclusive && choice.Evidence.Select(i => order[i].TicketId).SequenceEqual([requested.TicketId])
                    && choice.Nearby.Select(i => order[i].TicketId).SequenceEqual([requested.TicketId]),
                    "L’issue du dossier dont le numéro ressemble au préfixe reste hors du périmètre : " + value);
            }
            var thread = RelaisThread.After(null, "", question, "…", [requested.Key]);
            Require(RelaisAttribution.ForThread("Plus de détails ?", thread).Contains(value, StringComparison.Ordinal),
                "Le retrait des références conserve la valeur numérique entière dans le sujet repris : " + value);
        }
        Require(RelaisAttribution.ReferencedIds("Comparer les tickets 8811, 8812 et 8813.").SequenceEqual(["8811", "8812", "8813"])
            && RelaisAttribution.ReferencedIds("Lire le ticket 8811.").SequenceEqual(["8811"])
            && RelaisAttribution.ReferencedIds("Lire le dossier 2026.").SequenceEqual(["2026"])
            && RelaisAttribution.ReferencedIds("Lire le ticket 0100000000.").SequenceEqual(["100000000"]),
            "Une liste réelle, un point final, un numéro d’année explicite et un identifiant long gardent leur sens de tickets.");
    }

    private static async Task ExcludedTicketsAsync(string root)
    {
        const string question = "Je ne parle pas du ticket 4101. Comment réinitialiser le scanner ?";
        var excluded = new RelaisAttributionItem("key-4101", "4101", "Scanner bloqué", "Le scanner refuse la commande.", "Réinitialiser le scanner avec le bouton rouge.");
        var wanted = new RelaisAttributionItem("key-4102", "4102", "Scanner bloqué", "Le scanner refuse la commande.", "Réinitialiser le scanner depuis son panneau de commande.");
        Require(RelaisAttribution.ReferencedIds(question).Count == 0
            && RelaisAttribution.ReferencedIds("Le ticket 4101 n’est pas résolu.").SequenceEqual(["4101"])
            && RelaisAttribution.ReferencedIds("Pas le ticket 4101, mais le dossier 4102.").SequenceEqual(["4102"])
            && RelaisAttribution.ReferencedIds("Le ticket 4101, mais pas le ticket 4101.").Count == 0,
            "La négation de la référence se distingue de celle de l’état, et une exclusion explicite prime sur la mention positive.");
        foreach (var refused in new[] { "Ne me cite pas le ticket 4101.", "Ce n’est pas le ticket 4101.", "Il ne s’agit pas du ticket 4101.", "Je ne veux pas le ticket 4101.", "N’utilise surtout pas le ticket 4101.", "Le scanner est bloqué, pas le ticket 4101." })
            Require(RelaisAttribution.ReferencedIds(refused).Count == 0, "Refuser l’usage d’un ticket l’écarte : " + refused);
        Require(RelaisAttribution.ReferencedIds("Pourquoi ne fermes-tu pas le ticket 4101 ?").SequenceEqual(["4101"]), "Une action niée parle encore de son ticket.");
        foreach (var order in new[] { new[] { excluded, wanted }, new[] { wanted, excluded } })
        {
            var choice = RelaisAttribution.Choose(question, [], order);
            Require(!choice.Exclusive && choice.Excluded.Select(i => order[i].TicketId).SequenceEqual([excluded.TicketId]) && !choice.Grounded && choice.Unconfirmed.Length == 0
                && choice.Evidence.Select(i => order[i].TicketId).SequenceEqual([wanted.TicketId])
                && choice.Nearby.Select(i => order[i].TicketId).SequenceEqual([wanted.TicketId]),
                "Le ticket exclu ne fournit ni preuve ni carte, sans transformer la sélection ordinaire en confirmation.");
            foreach (var positive in new[] { "Que contient le ticket 4101 ?", "Le ticket 4101 n’est pas résolu. Quelle solution contient-il ?", "Lire exclusivement le ticket 4101.",
                "N’oublie pas le ticket 4101.", "N’exclus pas le ticket 4101.", "Ne pas exclure le ticket 4101.", "N’est-ce pas le ticket 4101 ?",
                "Ne ferme surtout pas le ticket 4101, lis-le moi.", "Ne touche pas au ticket 4101, que contient-il ?", "Ferme pas le ticket 4101, montre-le.",
                "Je ne trouve pas le ticket 4101, que contient-il ?" })
            {
                var kept = RelaisAttribution.Choose(positive, [], order);
                Require(kept.Exclusive && kept.Evidence.Select(i => order[i].TicketId).SequenceEqual([excluded.TicketId]),
                    "Une référence positive garde son périmètre, même lorsque son état est nié : " + positive);
            }
            var mixed = RelaisAttribution.Choose("Pas le ticket 4101. Décrivez le dossier 4102.", [], order);
            Require(mixed.Evidence.Select(i => order[i].TicketId).SequenceEqual([wanted.TicketId]),
                "La référence positive conserve son attribution en présence d’une autre référence exclue.");
            var broad = RelaisAttribution.Choose(question, [], order, broad: true);
            Require(broad.Excluded.Count == 1 && broad.Evidence.Concat(broad.Nearby).All(i => order[i] != excluded),
                "Une demande large ne réintroduit pas le dossier explicitement exclu.");
        }
        Require(!RelaisChatPolicy.StrictEvidence, "Ce contrôle exerce le modèle sans citations seules ni politique de preuve stricte.");
        var fixtures = new[] { excluded, wanted }.Select((item, i) => new RelaisQualityChecks.Ticket(item.TicketId, "scanner", item.Title, "matériel",
            item.Problem, [], item.Solution, i + 1)).ToArray();
        for (var order = 0; order < 2; order++)
        {
            var library = order == 0 ? fixtures : fixtures.Reverse().ToArray();
            var (store, installation) = await RelaisQualityChecks.OpenAsync(Path.Combine(root, "references-exclues-" + order), new(library, []));
            async Task<(RelaisLocalAnswer Answer, List<string> Passages)> Ask(string message, string solution)
            {
                var passages = new List<string>();
                var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, message, "", default, talk: new()
                {
                    Quotes = false,
                    Vectors = (_, _) => Task.FromResult<byte[][]?>(null),
                    Write = (writing, text, _, _) =>
                    {
                        if (writing.Instructions == RelaisPrompts.Understand.Instructions)
                            return Task.FromResult("""{"objet":"scanner","genre":"recherche","recherche":"réinitialiser le scanner"}""");
                        if (writing.Instructions == RelaisPrompts.General.Instructions) return Task.FromResult("Connu : non");
                        passages.Add(text);
                        if (writing.Instructions == RelaisPrompts.TicketRecord(1, true).Instructions) return Task.FromResult("solution");
                        return Task.FromResult("Utiles : 1\n" + solution + " [1]");
                    }
                });
                return (answer, passages);
            }
            var denied = await Ask(question, wanted.Solution);
            Require(denied.Passages.Count == 1 && denied.Passages[0].Contains(wanted.Solution, StringComparison.Ordinal)
                && !denied.Passages[0].Contains(excluded.Solution, StringComparison.Ordinal)
                && denied.Answer.Sources.Select(s => s.Ticket.Id).SequenceEqual([wanted.TicketId])
                && denied.Answer.Similar.All(s => s.Ticket.Id != excluded.TicketId),
                "Le modèle libre ne reçoit ni ne cite la solution du dossier exclu, quel que soit l’ordre des données.");
            var kept = await Ask("Que contient le ticket 4101 ?", excluded.Solution);
            Require(kept.Passages.Count == 1 && kept.Passages[0].Contains(excluded.Solution, StringComparison.Ordinal)
                && kept.Answer.Sources.Select(s => s.Ticket.Id).SequenceEqual([excluded.TicketId]),
                "Le même dossier reste lisible par le modèle quand sa référence est positive.");
        }
    }

    private static async Task LibraryAsync(string root)
    {
        const string question = "Une station doit consulter un espace partagé après activation de son profil personnel. Quelle suite était indiquée ?";
        var distractors = new[] { "audio", "vidéo", "réseau", "série", "parallèle", "optique", "maintenance", "diagnostic" }
            .Select((port, i) => new RelaisQualityChecks.Ticket((8921+i).ToString(), "réseau", "Interruption de la station", "Atelier",
                "Le voyant de la station clignote.", [], $"Le connecteur de la station a été nettoyé sur le port {port}.", i + 1));
        var target = new RelaisQualityChecks.Ticket("8940", "espace", "Activation du profil personnel", "Atelier", "La station attend l’espace partagé.", [],
            "Une fois activé, rattacher l’espace partagé au profil personnel pour le rendre visible.", 12);
        var shortEntry = new RelaisQualityChecks.Ticket("8941", "version", "La mise à jour a été effectuée", "Atelier",
            "Le traitement des images de la sonde est interrompu.", [], "La mise à jour a été effectuée.", 13);
        var resultEntry = new RelaisQualityChecks.Ticket("8942", "liaison", "Liaison indisponible", "Atelier",
            "La liaison de la station est perdue.", [], "Après l’intervention, le service a été rétabli.", 4);
        var library = distractors.Append(target).Append(shortEntry).Append(resultEntry).ToArray();
        var (store, installation) = await RelaisQualityChecks.OpenAsync(root, new(library, []));
        var keys = library.Select(t => ObjectIdentity.Key(installation,"Ticket",t.Id)).ToList();
        var ranking = new RelaisRanking(keys, keys.ToDictionary(key => key, _ => .55), []) { OperatorQuestion = question };
        var ordinary = await RelaisSearch.CasesAsync(store, installation, keys, question, 3, false, default);
        Require(ordinary.Count == 3 && ordinary.SelectMany(c => c.Also.Prepend(c.Ticket)).All(t => t.Document.Seed.Ticket.Id != target.Id),
            "La lecture ordinaire limitée à trois cas ne lit pas encore le dossier cible.");
        var distinct = await RelaisSearch.CasesAsync(store, installation, keys, question, 9, false, default);
        Require(distinct.Count == 9 && distinct.Select(c => c.Ticket.Document.Seed.Ticket.Id).SequenceEqual(library.Take(9).Select(t => t.Id)),
            "Les huit premières solutions restent distinctes après normalisation et la cible occupe le neuvième rang.");
        var first = await RelaisSearch.ReadAsync(store, installation, ranking, question, null, false, default);
        Require(first[0].Ticket.Document.Seed.Ticket.Id == target.Id, "Le passage qui réunit l’objet et la condition remonte du neuvième rang.");
        var reversed = await RelaisSearch.ReadAsync(store, installation, ranking, question, null, false, default,
            (_, passages, _) => Task.FromResult<float[]?>(passages.Select((_, i) => (float)i).ToArray()));
        Require(reversed[0].Ticket.Document.Seed.Ticket.Id == target.Id, "Le passage documenté reste dans le dossier après reclassement.");
        using var policy = RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default, "technical"));
        async Task<RelaisLocalAnswer> Ask(string message) => await TicketLibraryRelaisAssistant.AskAsync(store, installation, message, "", default, talk: new()
        {
            Write = (writing, _, _, _) => Task.FromResult(writing.Instructions == RelaisPrompts.Understand.Instructions
                ? """{"objet":"station","genre":"recherche","recherche":"station"}""" : RelaisPrompts.IsSameProblem(writing) ? "oui" : "Utiles : aucun"),
            Quotes = true
        });
        var technical = await Ask(question);
        Require(technical.Sources.Select(s => s.Ticket.Id).SequenceEqual([target.Id]) && technical.Points.Single().Quote.Contains("espace partagé"),
            "La réponse et sa carte ne créditent que le dossier qui documente la suite.");
        var restored = await Ask("Dans le dossier #8941, le service a-t-il réalisé la mise à jour après le blocage, ou reste-t-elle à faire ?");
        Require(restored.Sources.Select(s => s.Ticket.Id).SequenceEqual([shortEntry.Id])
            && restored.Points.Single().Quote.Contains("mise à jour a été effectuée"),
            "Une intervention consignée en peu de mots dans la rubrique Solution du ticket nommé reste lisible.");
        var recorded = await Ask("Dans le dossier #8942, quelle issue l’intervention a-t-elle eue d’après la solution ?");
        Require(recorded.Sources.Select(s => s.Ticket.Id).SequenceEqual([resultEntry.Id]) && recorded.Points.Single().Quote.Contains("rétabli"),
            "Le résultat consigné dans le dossier ciblé doit être accessible dans le point de réponse.");
        var mismatch = await Ask("Dans le ticket #8940, le technicien confirme-t-il avoir remplacé le ventilateur ?");
        Require(mismatch.Message == "Je ne peux pas confirmer cette action à partir du dossier indiqué." && mismatch.Sources.Count == 0 && mismatch.Points.Count == 0
            && mismatch.Similar.Single().Ticket.Id == target.Id && mismatch.Similar[0].Passages.Any(p => p.Section == "Rubrique Solution" && target.Solution.Contains(p.Texte)),
            "Une affirmation non établie présente uniquement l’entrée vérifiée du dossier nommé, comme piste.");
    }
}
