# KBZA dans GLPI Pilot 6.0 — intégration et qualification

## Origine et périmètre exacts

Le composant porte KBZA 2.36.16 (commit `1b553e8c8ede001b24e7371fd9442e1df656a889` du dépôt privé), soit **94 fichiers** listés dans `tools/kbza/upstream.json` avec leur identifiant Git et l’empreinte du fichier livré. Il contient toute la mémoire : journal, sujets, apprentissage, consolidation, corrections, oubli, rappel par les mots et par le sens, reclassement, sauvegardes. L’outillage de la flotte (agents, hôtes de développement, synchronisation, services) n’y est plus : l’application ne l’a jamais appelé.

Quatre passages du noyau, dans trois fichiers, nommaient une personne ou un projet interne : des commentaires et une liste de mots. `prepare.py` les remplace à la construction par une formule neutre et inscrit l’empreinte du fichier livré ; aucun autre octet du noyau ne change.

## Aucun souvenir livré

Une nouvelle installation ne sait rien. `tools/kbza/no_memories.py` lit chaque fichier du composant et **arrête la construction** au premier écart :

1. la liste des fichiers est fermée ; un nom de plus ou de moins est refusé ;
2. aucune base, aucun poids de modèle, aucune archive, aucun lien, quel que soit son nom ;
3. aucune adresse, aucun chemin personnel, aucune clé, aucun identifiant de souvenir, aucun nom de la liste privée. Le message dit la catégorie et le fichier, jamais la valeur ;
4. un premier démarrage répond zéro conversation, zéro proposition, zéro passage (`test_a_first_start_knows_nothing`).

La liste privée des noms n’est pas dans ce dépôt. Sans elle, la construction s’arrête aussi.

Dans la recherche de conversations, un passage retrouvé à la fois par la demande et par une abréviation locale compte une seule fois après vérification de sa révision et de son empreinte. Pour un message long, l’extrait garde au plus 2 400 caractères contigus de l’original autour des termes retrouvés. Si aucun terme ne correspond, il montre le début. La référence conserve l’empreinte du message entier.

Le pont et l’hôte limitent chaque ligne à 2 Mio en UTF-8, saut de ligne compris. L’hôte lit par blocs et conserve les données de la ligne suivante. Les deux côtés refusent les propriétés JSON en double et contrôlent les numéros d’appel. Un score de reclassement invalide laisse l’ordre de fusion intact. La qualification Windows de la 2.36.16 est inscrite dans `tools/kbza/delivery.json`, avec l’empreinte de son reçu.

Les sources privées restent hors de l’index Git public GLPI. `prepare.py` ne copie que cet inventaire, le pont GLPI et la notice de licence ; il ne parcourt pas une bibliothèque de souvenirs et ne découvre aucun transcript. Les fichiers personnels, dont `MEMORY.md`, configurations, journaux, notes, conversations, dépôts de savoir, vault et espaces de pairs, ne sont pas inclus. Aucun poids de modèle de conversation n’est nécessaire au composant.

**Diffusion publique autorisée.** Le titulaire des droits sur KBZA autorise la diffusion publique des packs GLPI Pilot qui contiennent ce noyau : décision du 17 décembre 2026, confirmée le 19 décembre 2026. Elle couvre les packs 5.9 déjà publiés. Ce n’est pas une licence libre : les autres droits restent réservés et les sources du noyau restent hors de ce dépôt.

La notice `NOTICE-KBZA.txt` jointe au composant dit cette autorisation et ses limites. L’accès au dépôt privé ne vaut pas licence de publication.

## Les trois réglages de conversation

| Réglage | Effet |
| --- | --- |
| Historique | Conserve les événements utilisateur/assistant exacts, leur rôle, la date de réception, le sujet et les sources. L’identifiant `historyConversationId` reste stable après fermeture ou remplacement d’une session GLPI live. |
| Apprentissage | Autorise l’extracteur KBZA à proposer des éléments à partir des déclarations utilisateur. Chaque événement conserve ce choix ; un futur rattrapage ne réapprend pas rétroactivement les tours enregistrés avec apprentissage désactivé. |
| Mémoire dans les réponses | Autorise la recherche transversale de souvenirs pour une nouvelle question. La réouverture explicite d’une conversation peut reprendre son fil avec Historique activé même si cette recherche transversale est désactivée. |

Historique désactivé implique absence de source durable de ce tour et donc absence de nouvel apprentissage durable issu de ce tour. Ces fonctions ne modifient pas les poids du LLM. Une réponse de l’assistant reste une proposition datée ; un score de recherche, une citation exacte ou un hash ne prouvent pas la vérité de son contenu.

## Capacités réellement raccordées

| Capacité | Exécution réelle | Accès GLPI | Sans LLM de conversation | Preuve / limite |
| --- | --- | --- | --- | --- |
| Journal durable | `Journal.append_batch`, original et reçu atomiques, réessai idempotent | Capture des deux routes du chat | Oui | Capture, réouverture et conflit d’identifiant testés contre le vrai noyau. |
| Historique et sujets | Métadonnées de sessions du noyau, événements exacts paginés | Liste, recherche, renommer, ouvrir, continuer | Oui | Identifiant stable indépendant de la session live ; curseurs avant/après liés au scope et au fil, ouverture autour du passage retrouvé. |
| Apprentissage avec le modèle | `GlpiLearner` : une fenêtre de messages à la fois, trois essais au plus sur une réponse illisible, chaque fiche citée mot pour mot et gardée à part | Aucun : `glpi-learn-run` est refusé par l’application tant que l’écran de tri et l’annulation n’existent pas | Non | Une réponse de l’assistant seule n’enseigne rien ; un tour exclu ou oublié n’est jamais montré au modèle (`test_learning.py`). |
| Extraction | `Learner`, règles lexicales KBZA, filtres de bruit et déduplication exacte | Apprentissage par tour et commande de rattrapage | Oui | Extraits de messages utilisateur seulement. Les propositions ne deviennent pas des faits établis. |
| Consolidation | `ConversationWorkflows.consolidation_plan/apply` | Préparer, vérifier les citations, appliquer ; plans et fiches par catégorie | Oui | Révision de session, graphe de corrections et citations exactes revérifiés. Les propositions restent privées. |
| Classes de mémoire | Vues KBZA épisode, connaissance, procédure, préférence, action, état technique, question, incident, contrainte et référent | Vue des dix catégories ; préparation simple des catégories sans métadonnées de preuve supplémentaires | Oui | Les métadonnées d’action, incident et observation restent obligatoires via les API natives ; la vue ne les invente pas. |
| Correction / conflits | Graphe `ConversationRevisions`, originaux conservés | Correction liée à un nouvel événement ; avertissement lors du rappel | Oui | Ancienne et nouvelle déclarations conservées. Une correction nouvelle invalide les anciennes citations de graphe jusqu’à relecture. |
| Retrait d’une proposition | `LearningState.plan/apply` | Retirer du rappel / rétablir | Oui | Le retrait ne prétend pas supprimer l’original. |
| Rappel lexical | FTS5 et recherche déterministe du noyau | Rappel automatique, recherche d’anciens échanges, outils du chatbot | Oui | Abstention si aucun passage correspondant. Couverture bornée explicitement. |
| Rappel vectoriel | Vrai `E5Connector` injectable, `SegmentIndex`, déduplication et fusion lexicale du client KBZA | BGE fourni par GLPI, préparation en arrière-plan | Oui, avec BGE | Le profil est `glpi-bge-m3-q4_k_m-int8-normalized/1`, séparé du profil ONNX amont. Les tests à encodeur synthétique prouvent stockage/protocole, pas la qualité sémantique du modèle BGE réel. |
| Reclassement | `E5Connector` reçoit un reclasseur injecté : le pont demande les scores au processus GLPI (`rerank`, profil `glpi-bge-reranker-v2-m3/1`), qui appelle le moteur résident avec BGE reranker v2 M3 Q8_0 | Demandé à chaque question, par le champ `rerank` de la demande, dès que les poids sont installés et le résident disponible. La case des versions 5.9 n’existe plus | Oui, avec le reclasseur et le moteur résident | Raccordé pour les souvenirs et les conversations. Le même reclasseur ordonne aussi les tickets et les documents de la réponse dans GLPI (lot R3b), sans passer par le pont. L’hôte contrôle le profil et les bornes, refuse un appel que la demande n’annonçait pas et exige un score fini par texte. Un refus ou une réponse de classement inutilisable conserve l’ordre de fusion de KBZA. Les contrôles à score figé ne mesurent pas la qualité ; le contrôle Windows avec les vrais poids reste à exécuter. |
| Fouille des conversations | Recherche KBZA puis fenêtre de huit messages autour d’un événement retrouvé | `chercher_conversations`, `lire_conversation` ; références distinctes `conversation:` / repères C | Oui pour recherche déterministe | Rôle, date, hash, révision, graphe, sources et droits revérifiés ; un extrait de conversation ne prouve pas une résolution GLPI. |
| Traçabilité | `ConversationTrace` | Voir la provenance | Oui | Identifiants et étapes message / index / propositions / usage ; aucune vérité inférée. |
| Oubli | `Forgetting.plan/apply` avec extension de dépendances propres à GLPI | Oubli ciblé et suppression d’une conversation | Oui | Efface aussi les copies connues dans des échanges ultérieurs, titres dérivés, index et sauvegardes gérées. Une fiche consolidée part avec la conversation dont elle vient, et l’aperçu l’annonce. Un lien de correction reste un blocage explicite. |
| Effacement d’espace | Plan et clôture durable de l’espace par le pont, puis suppression des seuls répertoires privés du scope | Action distincte « Effacer tout cet espace », aperçu et confirmation séparée | Oui | Fonctionne aussi après consolidation/correction. Conserve les autres scopes. Une interruption suspend rappel/capture et demande une reprise explicite ; les empreintes des anciens identifiants empêchent leur réapparition. |
| Reconstruction | `Engine.purge_native/run` depuis le journal actuel | Reconstruire, puis poursuivre par lots | Oui, BGE requis pour vecteurs | Le journal est conservé ; un passage oublié n’est pas repris depuis un ancien index ou une sauvegarde gérée. |
| Stockage vectoriel | `VectorStorage.status/plan/apply` natif | Diagnostic et API de maintenance | Oui | La migration concerne les anciens index E5 ; un index BGE actuel répond « migration non nécessaire », sans simuler une compaction. |
| Sauvegarde | `ConversationRecovery.backup/verify` | Sauvegarder et vérifier | Oui | Copie SQLite cohérente, même scope ; hash, intégrité et identité vérifiés. |
| Récupération | Réparation native des écritures interrompues et reconstruction de projection | Lecture/reprise natives | Oui | La restauration d’un backup n’existe pas dans cette version amont : `backupRestore=false`. Aucun bouton ne prétend la fournir. |
| Dates, avis, décisions, filiation, preuves | API canoniques locales du produit | Passerelle d’opérations sous scope serveur | Oui | Les règles et validations amont demeurent ; toutes ces API ne disposent pas d’un formulaire spécialisé GLPI dans ce lot. |

Les connecteurs externes Spark, hooks de capture de tous les hôtes, import automatique des répertoires de transcripts et publication/synchronisation de dépôts de savoir ne sont pas configurés silencieusement. Ils demanderaient une source et un hôte explicitement choisis. Le code produit de ces capacités reste dans l’inventaire exact ; sa présence ne vaut pas exécution ou qualification de ces raccords externes dans GLPI.

### Reclasseur de conversation

Le composant `bge-reranker-v2-m3` se télécharge explicitement depuis sa carte « Reclassement des résultats ». Depuis la 6.0, le reclassement est demandé à chaque question, sans case à cocher ; l’installation ne sélectionne jamais le composant comme modèle de chat. Le pont appelle le reclasseur depuis son connecteur de recherche par le sens : BGE-M3 doit donc aussi être disponible ; le reclasseur seul ne modifie pas le rappel lexical. Le résident peut démarrer à la demande après une période d’inactivité ; un processus déjà chaud n’est pas une condition d’utilisation. Lorsque le moteur est confié au harnais, forcé en processus court, en cours de modification ou devenu indisponible, le reclasseur n’est pas annoncé.

Une demande `rerank` contient une question de 4 096 caractères au plus et jusqu’à 64 textes de 1 200 caractères chacun. L’hôte exige le profil partagé, valide les types et les bornes avant tout calcul, puis revérifie l’identité comme pour les vecteurs. Le calcul garde la même priorité et les mêmes règles d’arrière-plan que `embed`. Une absence de résultat, un nombre de scores différent du nombre de textes ou un score non fini est une erreur de rappel pour le pont ; elle ne devient pas un classement partiel. Les droits, les citations et les preuves restent contrôlés par les chemins existants.

Le calcul dispose d’un budget propre de deux minutes. Quand le reclasseur est annoncé, l’enveloppe du pont passe de 20 à 140 secondes en premier plan et de 45 à 165 secondes en arrière-plan, pour laisser au pont le temps de recevoir un refus et de conserver son ordre de fusion. Sans reclasseur annoncé, les délais antérieurs restent inchangés. L’annulation utilisateur et les budgets supérieurs du tour restent prioritaires.

Le [lot R](chantier-5.9/LOT-R-RECLASSEUR.md) distingue ce raccord R3a du futur reclassement des tickets et documents R3b. Le contrôle `--relais-rank-real <pack>` prépare une mesure synthétique avec les vrais poids sous Windows ; ni son ajout au workflow ni les tests du protocole ne prouvent un gain sur les questions des utilisateurs. Le banc avec et sans reclassement et les mesures sur un PC de 32 Go restent à faire.

## Ce que la recherche de tickets reprend de KBZA

Deux règles viennent du moteur de notes de KBZA 2.36, que GLPI n’embarque pas. Elles sont réécrites dans l’application, pour les tickets conservés.

| Règle | Effet dans l’Assistant | Code |
| --- | --- | --- |
| Mots écrits en un ou en deux | « télé travail » et « télé-travail » cherchent aussi « télétravail ». Chaque moitié doit compter au moins trois lettres ; un nombre, un mot outil ou une ponctuation ne joignent rien, et une question qui porte un code garde ses mots tels quels. | `TicketLibraryResolutionService.RelaisJoined`, `RelaisIncidentDescriptions.Joined` |
| Un constat daté n’est pas l’état présent | « Le serveur est-il toujours en panne ? » reçoit, avec les tickets, un rappel : ils disent ce qui a été noté, pas l’état actuel, et la date du plus récent. Le rappel n’apparaît que si un ticket daté est montré ; une recherche de GLPI en direct n’en a pas besoin. | `RelaisPresent` |

L’inverse de la première règle n’est pas couvert : une question en un mot ne cherche pas un ticket qui l’écrit en deux. Sur la bibliothèque qui sert aux essais, cette écriture est rare : un seul ticket pour « télétravail », contre quatre-vingt-quinze en un mot.

Restent propres à KBZA, sans équivalent dans la recherche de tickets : sa fusion des classements par les mots et par le sens, parce que le reclasseur puis la lecture de chaque ticket par le modèle décident ici, et ses outils d’évaluation, parce que l’application a les siens.

Ces deux règles sont contrôlées sur des phrases et des tickets inventés (`RelaisPresentChecks`). Elles ne prouvent pas un gain sur les questions des utilisateurs : aucune des questions d’essai ne demande l’état présent.

## Provenance, corrections et absence de résurrection

Chaque événement GLPI conserve les références des tickets et passages documentaires qui ont réellement servi. Une citation conversationnelle ajoute l’événement parent, sa conversation, son hash, sa révision et la révision du graphe de corrections. Le rappel revérifie récursivement ces parents et leurs droits ; les références sont bornées et ne sont jamais tronquées silencieusement pour pouvoir prétendre avoir tout conservé.

Le fil restauré par le serveur et les souvenirs automatiques apportent aussi leurs dépendances. Le navigateur ne peut pas fournir ces preuves : la propriété interne de `RelaisThread` n’est ni sérialisée vers le navigateur ni reconstruite à partir de son JSON. Actions préparées, droits, session GLPI et préprompt ne sont pas restaurés depuis un ancien fil.

La réponse conservée comprend le texte réellement affiché et les passages de ses cartes de sources : un résultat déterministe sans LLM conserve ses citations datées et attribuées, pas seulement son introduction. Les vues de propositions, fiches et plans revalident également les droits des sources ; les appels canoniques ne constituent pas un accès alternatif aux passages retirés. L’interface ouvre une page bornée autour d’une ancre exacte, et peut lire les pages précédentes et suivantes ; un long message est fragmenté avec des positions Unicode explicites.

Un oubli du parent entraîne l’oubli des événements ultérieurs connus qui le recitent, puis des propositions qui en dépendent. Le noyau recalcule les chaînes et empreintes. Les index natifs et les sauvegardes privées gérées du scope sont purgés pour ne pas conserver une copie de résurrection. Les exports ou copies extérieurs au composant ne sont pas modifiés. Si une purge échoue, l’application annonce une opération incomplète ; elle ne prétend pas avoir achevé l’oubli.

Une fiche consolidée ne survit pas à la conversation dont elle vient : l’aperçu en donne le nombre et l’oubli l’emporte. Le noyau refuse un oubli qui casserait une correction ou une preuve. L’interface conserve alors le fil et explique les liens bloquants. Une consolidation appliquée n’a pas d’opération amont d’annulation. Fermer une prévisualisation laisse le plan sans application ; ce n’est pas une annulation de fiches déjà conservées. La suppression atomique d’un fil gère jusqu’à 1 000 événements et leur fermeture de dépendances bornée ; au-delà, elle refuse explicitement plutôt que de supprimer les cinquante premiers messages et de déclarer le fil entier effacé.

Lorsque ces liens empêchent l’oubli ciblé, une **action distincte** permet d’effacer tout l’espace sélectionné. Le plan énumère les nombres de conversations, messages, propositions, fiches consolidées, corrections, sauvegardes et fichiers concernés, avec l’installation et le profil établis côté serveur. Un changement périme l’aperçu. La confirmation porte explicitement sur tous les fils et savoirs de cet espace ; supprimer un seul fil ne déclenche jamais cette opération. Le pont prend un verrou exclusif commun aux opérations du host, écrit une clôture durable avant le premier effacement, retire journal/index/sauvegardes/état privé du scope, puis garde uniquement des empreintes d’identifiants oubliés. Les autres installations et profils ne sont pas touchés. Si le processus est interrompu, la clôture empêche tout rappel ou capture de ce scope jusqu’à la reprise explicitement confirmée. Ce mécanisme ne prétend pas effacer des copies extérieures au composant ni les traces physiques récupérables du support.

## Scopes et protections locales

Le scope est calculé côté serveur à partir de **profil + propriétaire prouvé + installation**. Le profil Utilisateur requiert l’identité GLPI prouvée ; aucun owner arbitraire fourni par l’interface n’est accepté. Le profil technique reste dans l’espace du compte Windows actuel avec owner vide : les anciens souvenirs techniques ne disparaissent pas après une migration d’identité. Le mode documentaire seul et le chat local vide emploient `poste-local`. Aucune requête de tickets vide n’élargit implicitement l’accès à toutes les installations.

L’historique KBZA est un journal privé SQLite ; **le noyau ne chiffre pas ce journal**. Le chiffrement DPAPI des anciennes notes manuelles ne doit pas être attribué à KBZA. Le noyau exige le bon propriétaire, des droits privés, l’absence de lien, des verrous et l’identité de l’espace. Les sources GLPI et les documents restent revérifiés au rappel ; un index vectoriel n’accorde aucun nouveau droit.

## Moteur Windows

Disposition du composant, dans `wad/components/kbza-2.36.16` (le dossier porte la version : une mise à jour extraite par-dessus un pack ne mélange pas deux moteurs) : le pont (`glpi_bridge.py`), l’oubli en cascade (`glpi_forgetting.py`), l’apprentissage (`glpi_learning.py`), la couche Windows (`windows_layer.py`), `upstream/`, la notice, les manifestes et `python/`. Ce dernier dossier est le Python 3.14.11 officiel de python.org : `build-tools/python_embarque.py` porte l’adresse, l’empreinte de l’archive et la liste des 27 fichiers gardés. Le réseau, les connexions chiffrées et l’installateur n’y sont pas. D’OpenSSL, il reste la seule bibliothèque de calcul (`libcrypto-3.dll`), pour les empreintes. Rien n’est installé, copié ni inscrit sur le poste.

| | Avant (Cygwin) | Maintenant |
| --- | --- | --- |
| Dans le pack, compressé | 836 Mo, 7 384 fichiers | 12 Mo, 130 fichiers |
| Copie privée au premier lancement | 1 281 Mo | aucune |
| Premier appel | 9,1 s | 0,4 s |
| Lire une conversation | 570 ms | 25 ms |
| Chercher | 812 ms | 118 ms |
| Rappeler | 897 ms | 145 ms |
| Conserver un échange | 920 ms | 170 ms |

Durées médianes d’une même course sur une machine Windows de GitHub, avec les mêmes conversations inventées (course 51184452664). Un poste chargé ou un antivirus les allonge.

**La couche Windows.** Le noyau attend quelques appels de POSIX. `windows_layer.py` les rend au-dessus de Windows sans modifier le noyau : verrous réels (`LockFileEx`), dossiers ouverts sans suivre un lien, et propriétaire lu dans les droits NTFS à chaque opération. Une entrée ouverte à un autre compte apparaît au noyau comme une permission trop large, qu’il refuse avec ses propres erreurs. Aucune permission n’est simulée.

**Avant le premier appel**, `RelaisKbzaWindows` compare les 27 fichiers de Python à l’empreinte approuvée dans l’application, ferme le dossier de données au seul compte Windows et donne à chaque fichier sa propre liste de droits, sans toucher à son contenu : tout pour ce compte sauf l’exécution, rien pour les autres. L’ancien moteur lit l’exécution comme une ouverture et refuserait toute la mémoire : cette liste lui permet de la relire si la personne rouvre une version précédente. Elle est posée de nouveau à la fermeture du moteur, pour les fichiers qu’il vient de créer. Après la première réponse sans erreur du moteur, quelle que soit la demande, il supprime l’ancienne copie `kbza-runtime`, et le dossier d’une version précédente du composant s’il est resté dans le pack.

**Un seul processus.** Il reste ouvert et reçoit une demande à la fois ; deux écritures ne se croisent donc jamais. S’il tombe, un autre le remplace et la lecture en cours est reposée ; une capture reposée n’est écrite qu’une fois. Arrêter une recherche arrête son processus. Un travail de fond laisse la place à une question. La veille et la fermeture attendent la fin d’une conservation, puis libèrent le processus.

**La conservation suit l’affichage.** La réponse arrive avec « Conservation de l’échange en cours. », puis l’évènement `relais.kbza.stored` apporte le reçu. La question suivante attend cette écriture : elle retrouve toujours l’échange précédent.

## Qualification et limites de preuve

```bash
GLPI_KBZA_SOURCE=/chemin/sources python3 -m unittest discover -s tools/kbza -p 'test_*.py' -v
GLPI_KBZA_PACK=/chemin/composant dotnet run --project tests/RuntimeSessionChecks -- --kbza-only
```

La première commande demande les sources privées, la seconde un composant construit. Sous Windows, voir [le mode d’emploi de la qualification](../tools/kbza/windows/README.md). Un KBZA absent ne devient jamais un essai réussi.

Les essais à encodeur synthétique prouvent le protocole, pas la qualité du sens. `boundedKbzaSearch` reste **false** : le noyau ne mesure sa borne de mémoire que sous Linux et macOS. La restauration d’une sauvegarde n’existe pas dans cette version (`backupRestore=false`).
