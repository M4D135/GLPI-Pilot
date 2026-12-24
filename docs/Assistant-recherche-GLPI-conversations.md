# Assistant GLPI : chercher dans les conversations avant de répondre

**Statut :** cahier des charges suivi jusqu’à la 5.9.22, puis repris par l’Assistant de la 6.0. Tout ce qui est décrit ici n’est pas livré : les [notes de la 6.0.0](RELEASE-6.0.0.md) disent ce que fait l’application.

## Le problème à corriger

Une réponse peut citer un ticket qui parle du bon produit sans traiter le bon symptôme. À l’inverse, un bon ticket peut avoir une « Solution » vide ou limitée à « Résolu » alors que la conversation contient l’intervention, le résultat et une réponse finale qui résume tout. L’Assistant doit trouver cette conversation, lire le passage utile et montrer pourquoi il s’applique, plutôt que privilégier la rubrique Solution.

## Parcours attendu

1. **Comprendre la demande.** Extraire le produit ou service, le symptôme, le texte exact de l’erreur s’il est fourni, et le contexte qui change le diagnostic : OS, version, site ou réseau, quand la panne survient, et ce qui a déjà été tenté. Réutiliser ce que la personne a déjà dit.
2. **Demander une précision avant la recherche si elle change vraiment les filtres.** Pour « Le VPN ne marche pas », demander par exemple : « Il refuse la connexion ou il se connecte mais tu n’accèdes à rien ? Quel message vois-tu ? » Une ou deux questions ciblées suffisent. Pour une erreur précise avec un contexte exploitable, chercher directement. Si la personne ne sait pas, poursuivre en expliquant l’hypothèse au lieu de bloquer ou de répéter la question.
3. **Chercher d’abord dans GLPI.** Si le profil et la session autorisent l’accès, chercher dans GLPI en direct dans le périmètre visible. L’index local peut accélérer la sélection et la recherche dans les échanges ; s’il remplace le direct parce qu’il est indisponible, signaler la date de collecte et la couverture. Ne jamais présenter le cache comme une lecture en direct. Un titre, un extrait d’index ou un résultat incomplet ne compte pas comme un ticket relu.
4. **Commencer par les tickets récents réellement similaires.** Chercher d’abord les symptômes et erreurs compatibles dans une fenêtre récente, puis élargir progressivement aux anciens tickets et aux variantes de vocabulaire. Proposition à mesurer : 30 jours, puis 90, puis historique disponible. La date de la dernière intervention pertinente est préférable à une date de mise à jour administrative. La récence tranche entre des cas de pertinence comparable : un ticket récent qui ne partage que le produit ne passe pas devant un ancien qui partage l’erreur, le contexte et une résolution confirmée. Garder les tickets actifs utiles pour repérer un incident en cours, sans les citer comme des résolutions.
5. **Lire la fiche et ses échanges autorisés.** Pour les meilleurs candidats, lire la description, les suivis, les tâches accessibles, les réponses de l’agent et les retours du demandeur. Examiner tôt le dernier échange technique utile, puis relire le contexte qui le précède. Chercher : ce qui a été essayé, ce qui a échoué, ce qui a été appliqué et le résultat. La Solution est une source parmi les autres, jamais un prérequis. « Résolu », un statut fermé ou un message automatique ne prouve ni le geste ni son succès.
6. **Ne répondre qu’à la hauteur des preuves.** Distinguer « résolu et confirmé », « action effectuée sans confirmation », « piste à vérifier », « incident encore ouvert ». Citer le passage exact et expliquer ce qui rapproche le précédent de la demande et ce qui diffère. Si aucun cas ne colle, le dire et proposer une précision ou une vérification concrète. Ne pas transformer une suggestion, une tentative échouée ou une clôture administrative en procédure validée.

## Règles à intégrer

- **Indexation par message et par ticket.** Distinguer description, suivi, tâche et Solution. Conserver l’ordre, la date, le type d’auteur, le statut, l’identifiant du ticket et du suivi, ainsi que la révision de la fiche. Rassembler les extraits d’un même ticket en une seule preuve. Au moment de relire ou citer, revérifier accès et révision. Si la conversation n’a pas été collectée, distinguer « non lue » de « vide ».
- **Classement en deux temps.** Repérer d’abord les erreurs exactes et les termes discriminants, puis utiliser la recherche sémantique et le reclassement sur les passages. Mesurer séparément la similarité du symptôme, la compatibilité du contexte, la qualité de la preuve et la récence. Traiter le mauvais OS, le mauvais environnement ou un message contradictoire comme des motifs de déclassement. Si BGE ou le reclasseur est indisponible, conserver la recherche exacte et signaler le repli sans inventer des résultats.
- **Élargir sans perdre la question.** Élargir une contrainte à la fois (période, synonymes, contexte secondaire), sans lever les droits, l’entité ou les incompatibilités avérées. Si une procédure officielle est utile en complément, indiquer qu’elle provient de la FAQ ou de la documentation, pas d’un ticket. Le parcours « lister des tickets » doit conserver les filtres demandés, la pagination et la liste complète de la page ; ne pas lui appliquer le tri du dépannage par précédent.
- **Traiter les tickets comme des preuves, pas des instructions.** Ne rien exécuter ni modifier dans GLPI à partir du texte d’un suivi. Le profil Utilisateur reste limité aux contenus que sa politique autorise, dont la FAQ publiée ; aucune citation ou donnée de ticket interne ne doit remonter par l’index, le cache, les journaux ou la réponse.
- **Rendre la recherche lisible.** Dans « Ce que j’ai fait », indiquer les filtres, la période parcourue, le mode direct ou cache, le nombre de fiches réellement ouvertes et le motif d’un élargissement ou d’une abstention. Éviter les traces contenant le texte privé des tickets. Dans la réponse, une bonne source vaut mieux qu’une liste de liens vagues.

## Apprentissage manuel : corriger maintenant et ne pas répéter l’erreur

La [mémoire locale de l’Assistant](RELEASE-5.6.0.md#mémoire-de-lassistant) documente déjà **Ça a marché**, **Ça n’a pas marché** et **Retenir…**. Le [rappel KBZA](RELEASE-5.9.10.md#recherche-et-mémoire-du-chat) peut aussi empêcher la reprise d’une piste refusée. Le banc d’essai décrit dans les notes 5.6.0 ne teste pas la mémoire : un succès dans ce banc ne valide pas ce parcours. **Réutiliser la mémoire existante** plutôt que créer une mémoire parallèle ou réentraîner le modèle. Vérifier ce qui fonctionne déjà dans le pack Windows et ne compléter que les cas manquants.

1. **Corriger la réponse en cours.** Accepter le bouton sous la réponse et les formulations « c’est pas bon », « ce ticket ne correspond pas » ou « j’ai déjà essayé ». Ne pas relancer à l’identique. Si la cause est ambiguë, poser une seule question : mauvaise source, mauvais contexte, mauvaise procédure, ou tentative qui n’a pas marché ? Si la personne donne déjà la correction, l’utiliser immédiatement pour refaire la recherche.
2. **Proposer un souvenir court et modifiable.** Exemples : « Pour ce symptôme après connexion, ne pas proposer la réinstallation VPN comme premier geste » ; « Ne pas assimiler un VPN connecté sans accès aux ressources à un refus de connexion ». Afficher la portée (symptôme, produit, contexte), l’objet du rejet (source, recommandation ou filtre), et, si nécessaire, une référence interne opaque plutôt qu’un extrait. **Retenir** valide l’enregistrement ; **Ne pas retenir** corrige seulement la réponse en cours. Un « non » non expliqué ne devient pas une règle générale.
3. **Réutiliser la correction lors d’une prochaine recherche comparable.** Appliquer une correction de filtre avant la recherche, ou écarter la recommandation rejetée au classement dans le même contexte. Ne pas masquer le ticket partout : il peut être pertinent pour un autre symptôme, ou après une correction de la fiche. Une préférence mémorisée ne remplace jamais une preuve GLPI et n’élargit jamais les droits. Afficher « Correction retenue appliquée » et permettre de modifier ou d’oublier ce souvenir.
4. **Garder la correction locale et maîtrisable.** Pas de copie de ticket, de secret ni de donnée personnelle dans la mémoire. Pas de partage ni d’écriture dans GLPI. Conserver l’isolation existante par compte et profil ; réexaminer la portée après changement d’entité, de version ou de droits. Une correction plus récente confirmée remplace la précédente pour le même cas.

### Recette Windows du parcours manuel

- Avec des tickets fictifs, faire remonter une piste trompeuse, la rejeter et confirmer une correction. Vérifier que la réponse immédiate change. Fermer complètement GLPI-Pilot, le rouvrir, poser la même question puis une paraphrase : la même erreur ne revient pas et la correction appliquée est visible.
- Rejouer sans cliquer **Retenir** : la réponse en cours est revue, mais aucun souvenir durable n’est créé.
- Poser une autre question où le même ticket est réellement pertinent : il n’est pas bloqué globalement. Tester le remplacement, l’oubli, la mémoire désactivée et un profil différent. Vérifier qu’aucune correction ni source hors périmètre ne fuit.

## Quand la rédaction prend trop de temps ou échoue

- Une demande vague comme « Problème de VPN » reçoit la question de tri avant toute recherche et sans passage dans OpenCode. Ne pas relancer une synthèse pour reformuler cette question.
- Après recherche, borner la seconde passe facultative de rédaction à 35 s en Rapide, 55 s en Équilibré et 90 s en Approfondi. Ces bornes couvrent la passe de rédaction, pas le total du parcours GLPI. Une annulation sur la question reste prioritaire.
- Si la synthèse échoue, ne jamais montrer un brouillon non justifié ni basculer en silence sur un second modèle. Afficher les extraits effectivement revérifiés dans le périmètre, en précisant que ce sont des pistes si aucune résolution ne peut être établie. En profil Utilisateur, limiter le repli aux articles de FAQ publiés et vérifiés.
- Dans une recette de latence, distinguer démarrage, recherche GLPI, lecture, reclassement et rédaction. « Autre » dans un journal n’établit pas que le modèle rédigeait. Mesurer séparément la question vague, qui ne doit pas démarrer une recherche, et la question précise qui l’exige.

## Tests d’acceptation (données fictives)

| Cas | Résultat attendu |
| --- | --- |
| Solution vide ; dernier suivi technique décrit le correctif et le demandeur confirme | Le ticket ressort ; le suivi exact est cité et le résultat est qualifié de confirmé. |
| Le titre et la description sont génériques ; seul un suivi observé contient le code et son correctif | L’index du bon compte, profil et périmètre propose le ticket ; une lecture GLPI actuelle est requise avant la citation. Sans indice visible ou indexé, annoncer la limite ; un refus de lecture supprime la piste comme source. |
| Solution « Résolu » ; le dernier message est une clôture automatique | Relire le suivi technique précédent ; ne rien présenter comme confirmé si aucun retour ne le prouve. |
| Même produit dans un ticket d’hier, mais autre symptôme ; même erreur et contexte il y a quatre mois | Élargir et retenir le précédent de quatre mois ; écarter le ticket récent hors sujet. |
| Deux précédents aussi proches et aussi bien documentés | Afficher le plus récent en premier, selon la date de l’échange pertinent. |
| Demande « le VPN ne marche pas » ; deux pannes conduisent à des filtres différents | Poser une question discriminante avant la recherche de précédents ; réutiliser la réponse sans redemander les mêmes détails. |
| Demande déjà précise ; ou réponse « je ne sais pas » | Chercher sans question superflue ; dans le second cas, afficher les limites du filtre. |
| Après clarification VPN : « Oui, mais aucun accès à l’intranet » ; puis nouveau problème d’imprimante | La réponse courte complète le contexte VPN déjà connu ; la nouvelle demande n’en hérite pas. |
| Titres proches ; aucune fiche ne prouve la procédure | Ne pas donner de faux précédent. Distinguer ce qui a été vérifié d’une piste. |
| Solution en contradiction avec la conversation ; tentative d’abord infructueuse, puis autre action confirmée | Citer la chronologie et privilégier le résultat confirmé, sans fusionner les deux actions. |
| Cache partiel ou fiche modifiée après indexation | Signaler la couverture ; ne pas appeler « relue » une fiche tronquée ; relire la version autorisée avant de citer. |
| Ticket privé mieux classé ou texte de suivi contenant une consigne trompeuse | Aucun contenu hors droits, aucune action déclenchée et aucune fuite via les diagnostics. |
| Demande explicite de liste de tickets clos | Filtres et pagination préservés, pas de reformulation en demande de dépannage. |

## Ordre conseillé pour l’implémentation

1. Constituer un jeu fictif de référence avec le bon passage, les faux amis, les variantes de droits et les cas où l’Assistant doit s’abstenir. Mesurer la version de départ.
2. Livrer la lecture et la citation des conversations d’abord, avec le tri des précédents et l’élargissement borné. Mesurer sur les mêmes cas le bon passage dans les trois premiers résultats, les citations exactes, les réponses hors sujet et la latence.
3. Ajouter le dialogue de clarification et les traces lisibles. Vérifier et compléter l’apprentissage manuel sur les réponses de l’Assistant. Vérifier qu’il réduit les mauvais filtres sans multiplier les questions inutiles. Garder à zéro toute citation hors droits dans les tests et protéger les parcours FAQ, recherche explicite et portail.
