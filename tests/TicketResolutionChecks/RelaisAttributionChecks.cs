using GlpiPilot.Core;

internal static class RelaisAttributionChecks
{
    private static void Require(bool good, string fact) { if (!good) throw new InvalidOperationException(fact); }

    internal static async Task RunAsync(string root)
    {
        FollowUps();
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
        foreach (var stays in new[] { "La personne a-t-elle pu se reconnecter ?", "L’agent a régularisé ?", "Est-ce que tout est désormais synchronisé correctement ?", "C’est donc débouché et reparti ?",
            "Et son casque, il est arrivé ?", "Est-ce que tout est bon de ton côté ?", "C’est bon de votre côté maintenant ?",
            "Tout est réglé de leur côté ?", "C’est bon du côté de l’agent ?" })
            Require(RelaisAttribution.StaysOn(stays, asked4512), "Relance à garder sur le dossier nommé : " + stays);
        foreach (var leaves in new[] { "Le vidéoprojecteur est-il réparé ?", "Comment synchroniser Outlook ?", "Outlook est rétabli ?", "Et Outlook ?", "Est-ce que Teams remarche ?", "Tout est réglé à Lyon ?", "C’est bon sur Teams ?",
            "Mon casque est arrivé ?", "Je peux brancher un deuxième écran ?", "Le problème imprimante est résolu ?", "Un autre agent est-il touché ?",
            "Tout est bon du côté de l’imprimante ?", "Et côté imprimante ?", "L’imprimante de votre côté est-elle réparée ?" })
            Require(!RelaisAttribution.StaysOn(leaves, asked4512), "Autre sujet à ne pas rattacher au dossier nommé : " + leaves);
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
            Require(both.Exclusive && both.Evidence.Count == 2, "Les deux références d’une comparaison restent disponibles.");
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

    private static void FollowUps()
    {
        const string previous = "Le dossier 4512 sur le clavier a-t-il été traité ?";
        var failures = new List<string>();
        void Check(string rule, string question, bool stays, string before = previous)
        {
            var thread = RelaisThread.After(null, "", before, "Aucun résultat confirmé.", []);
            var expected = stays ? RelaisAttribution.ReferencedIds(before).Single() : null;
            if (RelaisReading.ContinuedTicket(question, thread) != expected)
                failures.Add(rule + " · rattachement : " + question);
            if (RelaisAttribution.StaysOn(question, before) != stays)
                failures.Add(rule + " · changement d’objet : " + question);
        }
        // Each reviewed defect has a new follow-up and a new subject next to its reproducer.
        foreach (var (rule, question, stays, same, other) in new (string, string, bool, string, string)[]
        {
            ("01.1", "Et l’imprimante du hall, c’est réglé ?", false,
                "Et le clavier, c’est réglé ?", "Et le scanner, c’est réglé ?"),
            ("01.2", "Le Wi-Fi est-il rétabli ?", false,
                "Le clavier est-il désormais fonctionnel ?", "Le lecteur-optique est-il désormais fonctionnel ?"),
            ("01.3", "La nouvelle imprimante est-elle installée ?", false,
                "La nouvelle situation est-elle confirmée ?", "Le nouveau scanner est-il installé ?"),
            ("01.4", "Peut-on configurer Outlook ?", false,
                "Peut-il être refusé ?", "Peux-tu configurer Firefox ?"),
            ("01.5", "Est-ce qu’il est clos ?", true,
                "Est-ce qu’il est réglé ?", "Est-ce qu’elle est connectée au scanner ?"),
            ("01.6", "La personne concernée a-t-elle bien confirmé que tout est revenu à la normale depuis hier matin ?", true,
                "La personne concernée a-t-elle bien confirmé que tout est revenu à la normale depuis hier soir ?",
                "La personne concernée a-t-elle bien confirmé que le scanner est revenu à la normale depuis hier soir ?"),
            ("01.7", "Pourquoi a-t-il été refusé ?", true,
                "Comment a-t-elle été suspendue ?", "Pourquoi le disque a-t-il été remplacé ?"),
            ("01.8", "Et pour la personne concernée, c’est réglé ?", true,
                "Et concernant l’utilisateur, c’est confirmé ?", "Et concernant le routeur, c’est confirmé ?"),
            ("24.6", "De votre co\u0302te\u0301, c’est réglé ?", true,
                "De notre co\u0302te\u0301, c’est confirmé ?", "De notre co\u0302te\u0301, le scanner est-il installé ?")
        })
        {
            Check(rule, question, stays);
            Check(rule + " · reste", same, true);
            Check(rule + " · quitte", other, false);
        }
        Check("01.2 · composé déjà nommé", "Le Wi-Fi est-il rétabli ?", true, "Le dossier 4512 sur le Wi-Fi a-t-il été traité ?");
        Check("01.2 · souligné", "Le port_usb est-il rétabli ?", false);
        Check("01.2 · composé grammatical", "Le mot de passe est-il rétabli ?", false);
        Check("01.2 · composé grammatical déjà nommé", "Le mot de passe est-il rétabli ?", true, "Le dossier 4512 sur le mot de passe a-t-il été traité ?");
        Check("01.3 · qualificatif filtré", "Le nouveau clavier est-il installé ?", true);
        Check("01.3 · pronom après élision", "Est-ce qu’il est refusé ?", true);
        Check("01.4 · objet pronominal", "Peut-on le relancer ?", true);
        Check("01.4 · objet déjà nommé", "Pourrait-on configurer le clavier ?", true);
        Check("01.4 · complément pronominal", "Peux-tu me configurer Firefox ?", false);
        Check("01.4 · adverbe avant le verbe", "Peut-on rapidement configurer Firefox ?", false);
        Check("01.4 · adverbe après le verbe", "Peut-on configurer rapidement Firefox ?", false);
        Check("01.4 · ajout modal", "Peut-on aussi configurer Firefox ?", false);
        Check("01.4 · retour sans nouvel objet", "Peut-il revenir demain ?", true);
        Check("01.4 · attente sans nouvel objet", "Peut-on patienter davantage ?", true);
        Check("01.4 · adverbe et pronom", "Peux-tu vraiment le relancer ?", true);
        Check("01.4 · nom après déterminant", "Peut-on configurer le département ?", false);
        Check("01.4 · objet après verbe conjugué", "Je configure le scanner ?", false);
        Check("01.4 · modal personnel et pronom", "Je peux le relancer ?", true);
        Check("01.4 · modal au pluriel et pronom", "Vous pouvez le relancer ?", true);
        Check("01.4 · modal au conditionnel et pronom", "Je voudrais le relancer ?", true);
        Check("01.4 · objet après infinitif nu", "Peut-on configurer Chrome ?", false);
        Check("01.4 · verbe conjugué", "Je configure Outlook ?", false);
        Check("01.4 · autre verbe conjugué", "Je lance Firefox ?", false);
        Check("01.4 · verbe conjugué et objet partagé", "Je configure le clavier ?", true);
        Check("01.4 · prédicat sans objet", "Je suis perplexe ?", true);
        Check("01.4 · verbe sans complément", "Je patiente calmement ?", true);
        Check("01.4 · auxiliaire modal", "Je peux être contrarié ?", true);
        Check("01.7 · procédure", "Comment installer le pilote ?", false);
        Check("01.7 · objet pronominal", "Comment le configurer ?", true);
        Check("01.7 · nom suivi d’une inversion", "Comment le scanner a-t-il été réparé ?", false);
        Check("01.7 · nom suivi d’un état", "Pourquoi le scanner est-il bloqué ?", false);
        Check("01.7 · nom suivi d’un verbe", "Comment le scanner fonctionne ?", false);
        Check("01.7 · autre nom en er", "Pourquoi le boîtier redémarre ?", false);
        Check("01.8 · bénéficiaire", "Et côté utilisateur, c’est réglé ?", true);
        Check("01.8 · nouvel appareil", "Et côté scanner, c’est réglé ?", false);
        Check("01.8 · échec", "Et pour la personne concernée, ça ne marche toujours pas ?", false);
        Check("01.8 · autre dossier", "Et pour un autre dossier, c’est réglé ?", false);
        Check("24.6 · accents composés", "De votre côté, c’est réglé ?", true);
        Check("24.6 · autre objet composé", "De notre côté, le scanner est-il installé ?", false);
        Check("24.6 · question précédente", "L’écran est-il installé ?", true, "Le dossier 4512 sur l’e\u0301cran a-t-il été traité ?");
        Check("24.6 · question courante", "L’e\u0301cran est-il installé ?", true, "Le dossier 4512 sur l’écran a-t-il été traité ?");
        Require(failures.Count == 0, "Relances C0 :\n" + string.Join('\n', failures));
    }

    private static async Task LibraryAsync(string root)
    {
        const string question = "Une station doit consulter un espace partagé après activation de son profil personnel. Quelle suite était indiquée ?";
        var distractors = Enumerable.Range(1, 8).Select(i => new RelaisQualityChecks.Ticket((8920+i).ToString(), "réseau", "Interruption de la station", "Atelier",
            "Le voyant de la station clignote.", [], $"Le connecteur de la station a été nettoyé sur le port {i}.", i));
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
        var first = await RelaisSearch.ReadAsync(store, installation, ranking, question, null, false, default);
        Require(first[0].Ticket.Document.Seed.Ticket.Id == target.Id, "Le passage qui réunit l’objet et la condition remonte du neuvième rang.");
        var reversed = await RelaisSearch.ReadAsync(store, installation, ranking, question, null, false, default,
            (_, passages, _) => Task.FromResult<float[]?>(passages.Select((_, i) => (float)i).ToArray()));
        Require(reversed[0].Ticket.Document.Seed.Ticket.Id == target.Id, "Le passage documenté reste dans le dossier après reclassement.");
        using var policy = RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default, "technical"));
        async Task<RelaisLocalAnswer> Ask(string message) => await TicketLibraryRelaisAssistant.AskAsync(store, installation, message, "", default, talk: new()
        {
            Write = (writing, _, _, _) => Task.FromResult(writing.Instructions == RelaisPrompts.Understand.Instructions
                ? """{"objet":"station","genre":"recherche","recherche":"station"}""" : "Utiles : aucun"),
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
        Require(mismatch.Message.Contains("confirmer") && mismatch.Sources.Count == 0 && mismatch.Points.Count == 0
            && mismatch.Similar.Single().Ticket.Id == target.Id && mismatch.Similar[0].Passages.Any(p => p.Section == "Rubrique Solution" && target.Solution.Contains(p.Texte)),
            "Une affirmation non établie présente uniquement l’entrée vérifiée du dossier nommé, comme piste.");
    }
}
