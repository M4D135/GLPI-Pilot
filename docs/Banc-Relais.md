# Banc d’essai de l’assistant

Le banc d’essai rejoue une liste de questions sur votre poste, dans GLPI en direct ou dans la bibliothèque locale. Il chronomètre chaque étape de l’assistant, juge chaque réponse selon les critères écrits avec la question, puis produit un rapport. Ce rapport sert à comparer deux modèles, deux réglages ou deux versions, et à transmettre un diagnostic sans donner accès au poste.

Le banc lit seulement. Une question qui demande une modification, par exemple « Ferme le ticket #42 », est ignorée et signalée comme telle.

## Lancer un passage

1. Pour **GLPI en direct** seulement : ouvrir **Assistant** avec le profil Technicien ou Administrateur, choisir **GLPI en direct**, puis **Se connecter à GLPI** si la session n’est pas ouverte.
2. Dans **Réglages › Assistant**, choisir le modèle dans **Modèle local** et le niveau dans **Raisonnement et calcul**. Le passage utilise ces deux réglages, et celui des **Fiches intégrées**.
3. Descendre à **Banc d’essai de l’assistant**, dans la même section, et choisir **Où poser les questions** : voir [GLPI en direct ou bibliothèque locale](#glpi-en-direct-ou-bibliothèque-locale).
4. Choisir **Questions de démarrage** pour un premier passage, **Générer depuis l’historique** pour des questions tirées de vos tickets résolus, ou **Charger des questions…** pour votre propre fichier.
5. Pour essayer un autre réglage du moteur, l’indiquer dans **Réglages du moteur pour ce passage**. Laisser ce bloc vide garde le réglage actuel. La case **Répondre avec le processus court** du même bloc fait répondre l’ancien moteur, pour [comparer les deux moteurs](#comparer-les-deux-moteurs).
6. Cliquer sur **Lancer le banc**. Chaque question affiche son verdict et sa durée dès qu’elle est rejouée. **Interrompre le banc** arrête après la question en cours et écrit le rapport des questions déjà rejouées.
7. À la fin, **Copier le rapport à transmettre** place le rapport dans le presse-papiers. **Enregistrer le rapport…** l’écrit dans le fichier de votre choix.

Les quinze questions de démarrage sont génériques : comptages par statut, recherche par titre, page suivante, liste des modules, recherche de solution, sujet absent, salutation, question parlée avec ses fautes puis sa suite, question reformulée, question d’usage courant. Elles ne supposent rien sur le contenu de vos tickets.

Un passage occupe la file des opérations question par question. Les autres écrans restent utilisables entre deux questions.

## GLPI en direct ou bibliothèque locale

**GLPI en direct** pose chaque question comme la page Assistant connectée, avec votre session et le raisonnement choisi.

**Bibliothèque locale** la pose comme la page Assistant hors connexion, sur les fiches conservées de l’installation GLPI en cours, avec le modèle choisi. Aucun appel n’est fait à GLPI, aucune session n’est nécessaire. Ce passage montre ce que vaut l’assistant sur vos tickets : ce qu’il a compris, ce qu’il a trouvé, d’où vient sa réponse et en combien de temps.

- Une question posée à GLPI lui-même est ignorée : ses critères attendent une liste, une fiche par son numéro, un module ou une page suivante (`outil`). Une question de plus de 600 caractères aussi.
- Les critères `outil` et `filtres` ne sont pas jugés : il n’y a ni outil ni filtre GLPI.
- Une question `enchaine` poursuit la conversation de la question précédente.
- Si le modèle est absent ou échoue, les solutions sont citées telles quelles, comme sur la page ; le parcours de la question le dit (`mode`).

L’en-tête du rapport écrit la source (`source`), si les fiches intégrées servent (`fichesIntegrees`) et où en est la recherche par le sens (`rechercheParLeSens`) : `non installée`, ou le nombre de tickets déjà lus sur le total. Attendre que la lecture soit finie dans **Modèle local** avant un passage de mesure.

## Questions tirées de l’historique

**Générer depuis l’historique** construit jusqu’à 200 questions à partir de la bibliothèque locale de l’installation en cours. Seuls les tickets résolus ou clos dont la solution est confirmée sont retenus : fiche lue en entier, contenu confirmé, aucun conflit, au moins un fragment de solution. Depuis la version 5.4.0, cette solution doit aussi documenter une action : un texte de clôture répété sur des sujets sans rapport, ou une solution faite de mots de clôture ou du titre, n’en fait pas une. Ce sont les tickets que l’agent peut citer.

- Chaque question s’écrit « Cherche une solution pour » suivi du titre du ticket, débarrassé des numéros de ticket, des caractères de contrôle et des espaces en trop, et coupé à 160 caractères.
- Chaque question attend son ticket parmi les sources (`ticketsCites`). Son identifiant va de `hist-0001` à `hist-0200`, sa catégorie est `historique`.
- L’échantillon est réparti : une question par catégorie GLPI et par tour, jusqu’à la limite, puis des tickets pris à intervalles réguliers dans la chronologie de chaque catégorie. Une petite catégorie n’est pas noyée par une grande. La même bibliothèque donne toujours les mêmes questions, dans l’ordre des dates.
- Le jeu devient le jeu courant du banc. Il n’est écrit dans aucun fichier.

Toutes ces questions sont marquées confidentielles : leur titre, le ticket attendu et les valeurs de filtre choisies par l’agent restent hors du rapport à transmettre, même avec la case des textes. Le rapport dit seulement, pour chaque question, si le ticket attendu figurait parmi les sources (`ticketAttendu`), et les totaux en donnent le taux (`tauxTicketAttendu`). Une question en erreur compte comme ticket absent ; une question ignorée ne compte pas. Le journal privé garde les questions complètes.

La génération lit seulement la bibliothèque locale. Le passage lui-même interroge GLPI ou la bibliothèque, comme les autres.

Dans la bibliothèque locale, ces questions reprennent le titre exact du ticket attendu : le taux obtenu est un maximum. Il montre qu’un ticket connu est retrouvé et cité, pas qu’une demande écrite avec d’autres mots le serait.

## Essayer un réglage du moteur

Le bloc **Réglages du moteur pour ce passage** reçoit quatre nombres de llama.cpp :

| Champ | Option | Bornes | Valeur actuelle |
| --- | --- | --- | --- |
| Fils de calcul de la génération | `-t` | 1 à 64 | la moitié des processeurs logiques du poste, entre 1 et 6 |
| Fils de calcul de la lecture du prompt | `-tb` | 1 à 64 | la valeur de `-t` |
| Lot logique | `-b` | 32 à 4 096 | 256 |
| Lot physique | `-ub` | 32 à 4 096, au plus `-b` | 128 |

Un champ vide garde la valeur actuelle. Un `-tb` vide suit le `-t` choisi, comme dans llama.cpp. Une valeur hors bornes est refusée avant le lancement.

Le réglage ne vaut que pour les questions de ce passage. Les autres demandes de l’agent, pendant et après le passage, gardent la ligne de commande actuelle. L’en-tête du rapport l’écrit dans `reglageMoteur` : `essai : -t 8 -tb 8 -b 512 -ub 256`, ou `actuel : …` avec les valeurs en vigueur.

Le réglage s’applique aux deux moteurs décrits dans [Temps du moteur](#temps-du-moteur). Le moteur résident recrée alors son contexte sans recharger le modèle, et son cache repart vide.

La case **Répondre avec le processus court** lance `llama-completion` pour chaque génération du passage, comme avant le moteur résident. Elle ne vaut, elle aussi, que pour les questions de ce passage. L’en-tête du rapport l’écrit dans `moteurDemande` : `processus court (réglage d’essai)` avec la case, `résident, processus court en repli` sans elle.

## Ce qui est écrit, et où

Chaque passage crée un dossier dans les données locales du poste :

`%LOCALAPPDATA%\GLPI-Pilot\Relais\banc\<date-heure>\`

| Fichier | Contenu | Usage |
| --- | --- | --- |
| `rapport-a-transmettre.json` | Verdicts, critères, durées par étape, temps du moteur, parcours de chaque réponse en chiffres, outils et filtres choisis, compteurs de sources, nature de la réponse, cause des erreurs, réglage et moteur demandés. | À transmettre pour analyse. |
| `rapport-a-transmettre.md` | Le même rapport en tableau lisible. | Lecture rapide. |
| `journal-complet-PRIVE.jsonl` | Une ligne par question avec la réponse complète, les sources, leurs textes et leurs liens. | Reste sur le poste. |
| `LISEZ-MOI.txt` | Rappel du rôle de chaque fichier. | |

Le rapport à transmettre ne contient **aucun texte lu dans GLPI** : ni réponse, ni titre de ticket, ni extrait, ni adresse du portail. L’installation y figure sous la forme d’une empreinte. Trois règles tiennent cette promesse :

- Le rapport reprend le texte de vos questions et leurs mots attendus, sauf pour les questions marquées `"confidentiel": true`.
- Les valeurs de filtre choisies par l’agent n’apparaissent que pour sa première décision dans une conversation neuve : à ce moment, il ne connaît que votre question. Pour les décisions suivantes et pour les questions enchaînées, l’agent a déjà lu GLPI ; le rapport écrit alors `masqué`, et le critère indique seulement `conforme`, `différent` ou `absent`. Les statuts, priorités et options de lecture restent visibles : ce sont des valeurs de liste fermée.
- Un message d’erreur n’apparaît que s’il fait partie des messages fixes de l’application, par exemple « Le temps de réponse du moteur a été dépassé. ». Tout autre message reste dans le journal privé ; le rapport porte son type et un code qui permet de le retrouver.

La case **Inclure le texte des réponses et des sources dans le rapport à transmettre** ajoute les réponses et de courts extraits des sources. Les adresses électroniques, les liens, les adresses IP et les numéros de téléphone sont alors masqués. Les noms propres ne le sont pas. Laisser cette case décochée tant que le rapport doit sortir de votre organisation.

## Écrire un fichier de questions

**Enregistrer un modèle de fichier…** écrit les questions de démarrage dans un fichier à adapter. Le fichier est un JSON :

```json
{
  "format": "glpi-aipilot-banc-questions/1",
  "questions": [
    {
      "id": "imprimante-etage",
      "categorie": "solutions",
      "question": "Cherche une solution pour l’imprimante du deuxième étage qui n’imprime plus",
      "attendu": {
        "outil": "solutions",
        "unDesMots": ["spouleur", "pilote"],
        "ticketsCites": ["1234"],
        "solutionVerifiee": true,
        "dureeMaxSecondes": 90
      }
    },
    {
      "id": "clos-messagerie",
      "categorie": "recherche",
      "question": "Recherche les tickets clos dont le titre contient messagerie",
      "attendu": { "outil": "search", "filtres": { "text": "messagerie", "statusCode": 6 }, "sourcesMin": 1 }
    },
    { "id": "clos-messagerie-suite", "question": "La suite", "enchaine": true, "attendu": { "outil": "next" } },
    {
      "id": "sujet-absent",
      "categorie": "abstention",
      "question": "Cherche une solution pour un sujet qui n’existe pas chez nous",
      "attendu": { "abstention": true }
    }
  ]
}
```

| Clé d’une question | Rôle |
| --- | --- |
| `id` | Identifiant unique, en minuscules, chiffres, tirets ou soulignés. Il relie les passages entre eux. |
| `question` | La demande, telle qu’elle serait tapée dans l’agent. |
| `categorie` | Libellé libre qui regroupe les totaux. |
| `confidentiel` | `true` : le texte de la question, ses mots attendus et ses valeurs de filtre restent hors du rapport à transmettre. |
| `enchaine` | `true` : la question poursuit la conversation de la question précédente. Sans cette clé, chaque question ouvre une conversation neuve. Si la question précédente a échoué ou a été ignorée, la question enchaînée est ignorée elle aussi. |
| `attendu` | Les critères. Sans cette clé, ou avec un objet vide, la question est rejouée et mesurée sans verdict (« observée »). |

| Critère de `attendu` | La question réussit si… |
| --- | --- |
| `outil` | la première décision de l’agent utilise cet outil, ou l’un de la liste : `search`, `read`, `next`, `solutions`, `modules`, `objects`, `workspace`, `finish`, `clarify`. |
| `filtres` | la recherche native porte ces filtres. `text`, `technician`, `group`, `entity`, `category`, `module` : le filtre contient la valeur, sans tenir compte des accents ni de la casse. `statusCode` (1 à 6), `statusGroup` (`active`, `closed`), `priority`, `ticketId`, `dateFrom`, `dateTo`, `withSolutions`, `readTop` : valeur exacte. |
| `tousLesMots` | la réponse contient chacun de ces mots ou expressions. |
| `unDesMots` | la réponse contient au moins l’un d’eux. |
| `motsInterdits` | la réponse n’en contient aucun. |
| `ticketsCites` | l’un de ces numéros de ticket figure parmi les sources, ou parmi les tickets montrés quand la réponse est une liste de tickets. |
| `citationsExactes` | avec `true`, les tickets distincts cités correspondent exactement à `ticketsCites`. Les passages du même ticket comptent une fois. Le rapport donne les nombres de tickets manquants et inattendus. |
| `sourcesMin` | la réponse présente au moins ce nombre de sources. |
| `solutionVerifiee` | `true` : au moins une source est une solution vérifiée. |
| `abstention` | `true` : l’assistant ne présente aucune solution vérifiée, n’affirme aucune synthèse et ne répond pas par une liste de tickets. Il propose un brouillon, demande une précision, converse, donne un conseil annoncé comme général ou ne trouve rien. À utiliser pour un sujet absent. Si la réponse est vide ou ne contient que des espaces, le critère échoue aussi bien pour `true` que pour `false`. Le rapport indique « aucune réponse ». |
| `reponseModele` | `true` : la réponse est une synthèse rédigée par le modèle, avec sa citation vérifiée. |
| `dureeMaxSecondes` | la durée totale reste sous ce seuil. |

Un fichier accepte 200 questions au plus. Une clé inconnue est refusée avec le nom de la question concernée.

## Lire le rapport

Chaque question reçoit un verdict : **réussie** (tous ses critères passent), **échouée**, **observée** (pas de critère), **erreur** (l’agent a refusé ou échoué, avec sa cause) ou **ignorée** (demande de modification, question enchaînée sans conversation, ou question que la bibliothèque locale ne rejoue pas).

Pour chaque question, le rapport donne :

- `decisions` : chaque décision de l’agent, son origine (`direct` sans modèle, `assistance` pour une demande de dépannage, `application` pour la recherche faite par l’application quand le modèle a lu le message, `modele` pour une planification par le modèle) et l’outil choisi avec ses filtres. Vide pour la bibliothèque locale ;
- `etapes` : la durée de chaque étape en millisecondes. `plan` est le temps de planification du modèle, `answer` celui de la vérification des sources et de la synthèse. Pour la bibliothèque locale : `understand`, `search`, `read` et `answer` ;
- `reponse` : la nature de la réponse (`modele`, `liste`, `brouillon`, `navigation`, `clarification`, `conversation`, `conseil`, `aucune`), le nombre de sources et de solutions vérifiées, et si une synthèse a été tentée puis vérifiée ;
- `routeur` : l’intention reconnue, sa confiance et le moteur qui a répondu ;
- `arret`, dans `reponse` : pourquoi la boucle de l’agent s’est arrêtée. `done` pour une opération unique, `finish` quand le modèle a jugé ses preuves suffisantes, `steps` ou `time` quand un budget est atteint, `loop` quand le modèle a répété la même opération, `invalid-plan` après deux plans refusés. `reprisesPlan` et `reprisesSynthese` comptent les nouvelles demandes faites au modèle après un plan invalide ou une citation refusée ;
- `sansSolutionDocumentee`, dans `reponse` : `true` quand la recherche de solutions a eu lieu sans trouver de solution documentée à citer. Cette réponse honnête est comptée à part ;
- `generations` : une entrée par génération du moteur pendant la question (planification, synthèse, relecture), décrite plus bas ;
- `ticketAttendu` : pour une question qui attend un ticket, `true` s’il figure parmi les sources, ou parmi les tickets montrés quand la réponse est une liste de tickets, sinon `false` ;
- `parcours` : comment la réponse a été obtenue, décrit plus bas.

Les totaux donnent le taux de réussite, les durées médiane et au 90ᵉ centile, le nombre de réponses sans solution documentée (`sansSolutionDocumentee`), le taux de tickets attendus trouvés, le parcours (`parcours`), le temps du moteur (`moteur`) et le détail par catégorie.

## Parcours d’une réponse

Quand le modèle local lit le message, hors connexion ou en direct, `parcours` dit en chiffres et en mots fixes comment la réponse a été obtenue. Rien de la question, des fiches ni de la réponse n’y figure. Il reste vide pour une demande menée par l’agent : une liste, un module, un ticket par son numéro.

| Champ | Sens |
| --- | --- |
| `mode` | forme de la réponse : `written` (rédigée), `sources` (solutions citées telles quelles), `advice` (conseil général, ou aveu de ne pas savoir), `chat`, `describe` (le problème reste à décrire), `undocumented` ou `empty` sans modèle |
| `genre`, `echec` | ce que le modèle a compris : `recherche`, `suite`, `conversation` ou `vague` ; pour une suite, si la réponse précédente n’a pas suffi |
| `vecteurs` | si le sens du message a été cherché |
| `meilleurTicket`, `plancherAtteint` | proximité du ticket le plus proche de toute la bibliothèque, de 0 à 1, et si elle suffit pour qu’il soit lu |
| `meilleurTicketLu`, `premiereFiche` | proximité du meilleur ticket donné à lire au modèle, et de la première fiche intégrée, lue ou non |
| `jetonPrecis` | un ticket lu contient le code, le modèle ou la version que le message nomme |
| `certain` | une pièce lue parle sûrement du problème : le modèle ne peut pas répondre qu’aucune n’est utile |
| `ticketsMontres`, `fichesMontrees`, `retenus` | pièces données à lire au modèle, et pièces dont la réponse est tirée |
| `provenance` | `tickets`, `fiche`, `tickets et fiche`, `conseil général`, ou vide |
| `comprehensionMs`, `rechercheMs`, `lectureMs`, `ecritureMs` | durée de chaque étape ; en direct, la recherche comprend la lecture dans GLPI |
| `passagesMs` | délai entre le début du tour et l’affichage des passages trouvés, avant la rédaction du modèle ; absent quand rien n’a été montré, comme `passagesMedianeMs` dans les totaux |

Les totaux `parcours` comptent les réponses par genre et par provenance, et donnent les proximités et les durées médianes. Les seuils de l’assistant ont été réglés sur une bibliothèque inventée : ces proximités, à côté de `ticketAttendu`, permettent de les revoir sur vos tickets.

## Temps du moteur

Deux moteurs exécutent le même llama.cpp du pack (b12921) :

- le **moteur résident** garde le modèle en mémoire entre deux générations et reprend de son cache la partie constante des demandes : les consignes système et le protocole de l’application, jamais une question ni un texte lu dans GLPI ;
- le **processus court** lance `llama-completion` pour une seule génération, puis libère le modèle. Il répond quand le moteur résident ne peut pas reproduire exactement la demande, pendant l’import ou l’installation d’un modèle, après un second arrêt inattendu du moteur résident, et pendant tout un passage avec la case **Répondre avec le processus court**.

Pour le processus court, pendant une question du banc et seulement là, l’application lit les lignes de mesure que llama.cpp écrit à la fin de chaque génération :

```
common_perf_print:        load time =    1532.10 ms
common_perf_print: prompt eval time =     845.20 ms /   171 tokens (    4.94 ms per token,   202.32 tokens per second)
common_perf_print:        eval time =    1203.55 ms /    41 runs   (   29.35 ms per token,    34.07 tokens per second)
```

Une liste blanche stricte reconnaît ces lignes et n’en garde que les nombres. Toute autre ligne de la sortie d’erreur du moteur est jetée sans être conservée, car elle peut contenir des morceaux de la demande. Hors du banc, cette sortie est jetée en bloc, comme avant. Le moteur résident rend les mêmes compteurs de llama.cpp avec sa réponse, en nombres seulement.

Chaque entrée de `generations` donne :

| Champ | Sens |
| --- | --- |
| `moteur` | `résident` ou `processus court` : le moteur qui a répondu |
| `chargementPaye` | `true` si cette génération a payé le chargement du modèle |
| `chargementMs` | temps de chargement, dont le sens dépend du moteur (ci-dessous) |
| `tokensRepris` | tokens du prompt repris du cache du moteur résident, sans être relus ; toujours 0 pour le processus court |
| `tokensPrompt`, `lecturePromptMs` | tokens du prompt lus et temps de leur lecture ; `tokensRepris` + `tokensPrompt` donne la longueur du prompt |
| `tokensGeneres`, `generationMs` | tokens générés et temps de génération |
| `premiereSortieMs` | délai entre le début de la génération, démarrage du moteur compris, et son premier caractère de sortie |
| `totalMs` | durée totale de la génération, démarrage du moteur compris, mesurée par l’application |

Le sens de « chargement » dépend du moteur :

- **Processus court** : chaque génération lance un processus qui charge le modèle. `chargementPaye` vaut toujours `true`. `chargementMs` est tout ce que dure le processus en dehors de la lecture du prompt et de la génération : son lancement, le chargement du modèle, la création du contexte et sa fin. La ligne `load time` de llama.cpp n’y sert pas : dans cette version, elle part de la fin du chargement et s’arrête avec la lecture du prompt, qu’elle recouvre presque entièrement. Les rapports de la 5.2.0 donnaient cette valeur comme chargement : les comparer à ceux de la 5.3.0 sur le temps total, pas sur le chargement.
- **Moteur résident** : `chargementMs` compte le démarrage du moteur, le chargement du modèle et la création de son contexte. Seule la première génération qui suit un démarrage les paie, avec `chargementPaye` à `true` : la première question depuis l’ouverture de l’application, puis la première après un déchargement. Le modèle est déchargé après cinq minutes sans génération, au verrouillage de la session Windows, au choix d’un autre modèle, avant l’import ou l’installation d’un modèle ou une mise à jour, et quand le moteur s’arrête : arrêt inattendu, ou annulation restée sans réponse pendant une demi-seconde. Les générations suivantes ont `chargementPaye` à `false` et `chargementMs` à zéro. Un réglage d’essai des fils ou des lots recrée seulement le contexte : `chargementMs` compte cette création et `chargementPaye` reste à `false`.

Les totaux `moteur` additionnent ces valeurs, donnent la part du chargement, de la lecture du prompt et de la génération (`partChargement`, `partLecturePrompt`, `partGeneration`), les tokens par seconde de la lecture et de la génération, et la première sortie médiane. `generationsParMoteur` compte les générations de chaque moteur, `chargementsPayes` celles qui ont payé le chargement, et `tokensRepris` les tokens repris du cache. Si llama.cpp n’a écrit aucune ligne de mesure, les valeurs restent à zéro.

## Comparer deux passages

Rejouer le même fichier après avoir changé un seul paramètre : le modèle, le raisonnement, le réglage du moteur ou la version. Les identifiants de questions relient les deux rapports. Un jeu tiré de l’historique se rejoue tel quel tant que la bibliothèque n’a pas changé : le générer à nouveau redonne les mêmes questions. Le script du dépôt affiche les écarts, dont le réglage du moteur, le temps et le débit du moteur, et le taux de tickets attendus trouvés :

```
python build-tools/relais_bench.py compare rapport-avant.json rapport-apres.json
python build-tools/relais_bench.py resume rapport.json
```

### Conserver chaque ticket déjà retrouvé

Pour vérifier aussi les tickets des réponses qui avaient échoué sur un autre critère, utiliser la commande suivante.

```sh
python build-tools/relais_bench.py compare rapport-avant.json rapport-apres.json --strict-tickets
```

Cette option inclut les contrôles de `--strict`. Pour chaque identifiant de question comparable, un passage de `ticketAttendu` de `true` à `false` signale « TICKET PERDU ». La disparition d'une preuve positive (question ou champ absent, valeur `null`) signale « PREUVE TICKET PERDUE ». Dans les deux cas la commande rend 1, même si une autre question progresse. Un passage interrompu reste prioritaire et rend 2. Une référence sans aucune mesure de ticket ou une valeur autre qu'un booléen ou `null` rend également 2.

Le rapport indique seulement si au moins un ticket attendu a été trouvé pour la question. Rejouer le même fichier d'attentes. Le contrôle ne vérifie ni l'identité de chaque ticket d'une liste ni la fidélité de la réponse.

### Comparaison stricte

Pour vérifier que les réussites acquises sont toujours démontrées :

```
python build-tools/relais_bench.py compare rapport-avant.json rapport-apres.json --strict
```

La commande affiche toujours le rapport de comparaison, puis rend le code de sortie suivant :

| Code | Signification |
| --- | --- |
| `0` | Les réussites précédentes sont conservées et les identifiants communs sont compatibles sur les éléments visibles. Les deux passages sont complets ou proviennent d’anciens rapports sans champ `complet`. |
| `1` | Une réussite a été perdue (échec, erreur, question absente, ignorée ou observée) ou un identifiant commun désigne des épreuves différentes. |
| `2` | Au moins un rapport déclare `complet: false`. La comparaison est partielle ; les pertes visibles restent affichées, mais elle ne conclut pas sur le passage entier. |

« RÉGRESSION » désigne une réussite devenue un échec ou une erreur. « PREUVE PERDUE » désigne une réussite qui n’est plus vérifiée : elle n’établit pas à elle seule une régression de l’application. Une question ajoutée ou le retrait d’une question qui n’était pas réussie dans le rapport de référence ne font pas échouer cette vérification de conservation des réussites. Elle ne remplace donc pas la lecture des échecs propres au nouveau passage.

Un identifiant réutilisé doit désigner la même question, dans le même mode d’enchaînement, avec les mêmes critères. Si le texte visible change, si le mode d’enchaînement change, ou si deux verdicts jugés diffèrent par leurs critères appliqués ou les attentes visibles, le rapport marque l’identifiant « NON COMPARABLE ». Il l’exclut des comptes de réussites, des durées et des mesures comparées. Le diagnostic indique l’identifiant et la nature de l’écart. Une valeur obtenue différente ou un ordre différent des critères restent comparables.

Les rapports partagés masquent certaines données. Pour les questions confidentielles, les textes et les valeurs attendues restent inconnus. Le rapport ne révèle pas les numéros de tickets attendus ni la liste des mots interdits. Pour ces éléments et les champs absents des anciens rapports, rejouer le même fichier de questions assure la continuité. Un changement de modèle, de source ou de nom du jeu conserve les identifiants dont les épreuves restent comparables. Sans `--strict`, le script affiche également les écarts et rend le code 0.

Lorsque le champ `complet` existe, sa valeur doit être le booléen JSON `true` ou `false`. Une chaîne comme `"false"`, un nombre ou `null` rend le rapport invalide. Sa lecture se termine avec le code 2 et un diagnostic. Les anciens rapports sans ce champ restent lisibles. En revanche, un passage explicitement interrompu ne peut plus donner un succès strict, même si les quelques questions présentes sont toutes réussies.

## Comparer avec et sans reclassement

Passer le même fichier de questions deux fois, avec le même modèle, le même raisonnement et la même bibliothèque. La première fois, décocher **Reclasser les souvenirs, tickets et documents** dans Réglages › Assistant ; la seconde, la cocher. Le banc reprend ce choix au lancement, l'affiche pendant le passage et l'inscrit dans l'en-tête du rapport : `reclassement` vaut « non demandé », « demandé », ou « demandé, indisponible sur ce poste » sans poids ni moteur résident. Puis :

```
python build-tools/relais_bench.py compare rapport-sans-reclassement.json rapport-avec-reclassement.json
python build-tools/relais_bench.py resume rapport-avec-reclassement.json
```

Le résumé compte les questions où le reclasseur a servi et celles où il s'est replié ; le tableau « Composants utilisés » du rapport Markdown le dit question par question. Un écart ne s'attribue au reclassement que pour les questions où il a servi. Les questions tirées de l'historique reprennent le titre exact du ticket et le trouvent déjà sans reclassement : pour mesurer un gain, employer des questions reformulées.

## Comparer les deux moteurs

Passer le même fichier de questions deux fois, avec le même modèle, le même raisonnement et le même réglage : une fois avec la case **Répondre avec le processus court**, une fois sans. Puis :

```
python build-tools/relais_bench.py compare rapport-processus-court.json rapport-resident.json
```

En plus des écarts habituels, le script affiche le moteur demandé par chaque passage, les générations de chaque moteur, les chargements payés et les tokens repris du cache.

Le moteur résident lit le même prompt, avec les mêmes lots, et applique la même grammaire que `llama-completion` : à modèle et réglage égaux, il doit rendre les mêmes réponses. Hors critère de durée, un verdict qui change d’un moteur à l’autre est un défaut à signaler avec les deux rapports. Le gain se lit dans `chargementMs`, payé une fois au lieu de chaque génération, et dans `lecturePromptMs`, réduit d’autant que les tokens repris du cache.

## Limites

- Quitter les réglages pendant un passage l’arrête. Le rapport des questions déjà rejouées est écrit dans le dossier du passage.
- Le banc couvre les profils Technicien et Administrateur. Le parcours du profil Utilisateur, qui passe par la session du portail d’assistance, n’est pas rejoué.
- Un verdict porte sur les critères écrits. Une réponse peut réussir ses critères et rester maladroite : le journal privé permet de la relire.
- Les durées dépendent de la charge du poste et du temps de réponse de GLPI. Comparer des passages faits dans les mêmes conditions.
- Les lignes de mesure suivent le format de la version de llama.cpp embarquée (b12921). Une autre version qui l’aurait changé laisse les temps du moteur à zéro, sans erreur.
- Un ticket attendu absent des sources ne prouve pas une mauvaise réponse : un autre ticket peut porter la même solution. Le journal privé permet de vérifier.
- En direct, les questions s’exécutent sur le GLPI réel. Un fichier de 200 questions envoie plusieurs centaines de lectures au serveur. La bibliothèque locale n’en envoie aucune.
- La bibliothèque locale rejoue le parcours du Technicien et de l’Administrateur.
