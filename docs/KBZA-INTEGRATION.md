# KBZA dans GLPI Pilot 5.9 — intégration et qualification

## Origine et périmètre exacts

L’adaptateur utilise les sources du dépôt privé KBZA sur Forgejo, épinglées à `bf935df0529b652a433dbb0ce19b6c58f1072ed7` (KBZA 2.36.14), produit `0.1.0a101`. L’inventaire autorisé comprend **125 fichiers du produit** (`product/src/kbza` et `product/src/kbza_core`, ressources comprises) et **10 fichiers du connecteur vectoriel client**, soit **135 fichiers et 2 502 760 octets** à cet état. `tools/kbza/upstream.json` porte leurs SHA256 et empreintes Git. Son SHA256 épinglé est `b442a10e0428fdf486ece0bdda47ac33ed914ee7ff83a1c6fa5b56954d7efb07`.

**GLPI Pilot 5.9.8 et KBZA 2.36.14.** Depuis `0ea89846`, huit fichiers ont changé à périmètre constant. Le journal ouvre ses bases SQLite avec des chemins POSIX encodés et le filtre de secrets traite davantage de formats avant la conservation des échanges. Le connecteur diffère plusieurs imports, libère les lots de vecteurs traités et contrôle plus strictement les profils, les dates de réussite et les résultats des modèles. Les modèles de recherche et de reclassement restent ceux de GLPI Pilot. Aucun client de flotte ni service supplémentaire n’est livré.

Dans la recherche de conversations, un passage retrouvé à la fois par la demande et par une abréviation locale compte une seule fois après vérification de sa révision et de son empreinte. Pour un message long, l’extrait garde au plus 2 400 caractères contigus de l’original autour des termes retrouvés. Si aucun terme ne correspond, il montre le début. La référence conserve l’empreinte du message entier.

Le pont et l’hôte limitent chaque ligne à 2 Mio en UTF-8, saut de ligne compris. L’hôte lit par blocs et conserve les données de la ligne suivante. Les deux côtés refusent les propriétés JSON en double et contrôlent les numéros d’appel. Un score de reclassement invalide laisse l’ordre de fusion intact. La qualification Windows de cette version reste à faire.

**Mise à niveau du noyau (14 décembre 2026).** Le noyau passe de `eb47675` à KBZA 2.36.11. Sept fichiers de l’inventaire changent, aucun ne s’ajoute : le découpage des mots collés à un nombre, les noms de versions écrits avec ou sans « v », et le lancement anticipé des modèles d’un rappel. Le pont n’emploie aucun de ces chemins : l’application ne change pas de comportement. Les autres améliorations récentes du rappel de KBZA sont dans son moteur de notes, que GLPI n’embarque pas. Celles qui servent à la recherche de tickets y sont portées à part ; voir « Ce que la recherche de tickets reprend de KBZA ». Les 47 contrôles du pont et les cinq contrôles KBZA de l’hôte passent sur le Mac avec ces sources. La qualification Windows privée reste à rejouer sur ce commit avant toute livraison.

**Mise à niveau du noyau (10 décembre 2026, branche 5.9).** Le noyau qualifié avec la 5.8 était épinglé à `01dd0682aec02d75b2daf6be92910b8eada50c0e` (134 fichiers). Depuis ce commit, le seul changement amont dans l’inventaire est la reconnaissance de l’hôte Antigravity : un fichier ajouté, `product/src/kbza_core/transcript_antigravity.py`, et sept fichiers modifiés (registre des hôtes, import et observation des transcripts, description de l’API de conversation, atelier). GLPI ne configure aucun import de transcripts : aucun comportement de l’application ne change. Les 40 contrôles locaux passent contre ces sources. La qualification Windows privée (runtime Cygwin épinglé, BGE réel, second compte) reste celle de `01dd0682` : elle doit être rejouée sur ce commit avant toute livraison, et la copie `M4D135/kbza` doit contenir ce commit pour que l’origine citée reste vérifiable. Le 12 décembre 2026, elle ne l’a toujours pas : ce commit est sur le Forgejo de David. Ses sources y ont été prises en lecture seule, et les contrôles du pont et de l’hôte passent avec elles sur le Mac (cahier du lot R).

Les sources privées restent hors de l’index Git public GLPI. `prepare.py` ne copie que cet inventaire, le pont GLPI et la notice de licence ; il ne parcourt pas une bibliothèque de souvenirs et ne découvre aucun transcript. Les fichiers personnels, dont `MEMORY.md`, configurations, journaux, notes, conversations, dépôts de savoir, vault et espaces de pairs, ne sont pas inclus. Aucun poids de modèle de conversation n’est nécessaire au composant.

**Diffusion publique autorisée.** Le titulaire des droits sur KBZA autorise la diffusion publique des packs GLPI Pilot qui contiennent ce noyau : décision du 17 décembre 2026, confirmée le 19 décembre 2026. Elle couvre les packs 5.9 déjà publiés. Ce n’est pas une licence libre : les autres droits restent réservés et les sources du noyau restent hors de ce dépôt.

La notice `NOTICE-KBZA.txt` jointe aux packs est antérieure à cette décision. Elle dit encore **Private alpha for evaluation** et n’accorde aucun droit de redistribution publique ; elle est à remplacer à la prochaine mise à niveau du composant. L’accès au dépôt privé ne vaut pas licence de publication. L’autorisation de diffusion est indépendante des essais techniques et des licences Python, Git et Cygwin. Le code du pont, les inventaires d’empreintes et les tests synthétiques peuvent être examinés sans distribuer le noyau privé.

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
| Extraction | `Learner`, règles lexicales KBZA, filtres de bruit et déduplication exacte | Apprentissage par tour et commande de rattrapage | Oui | Extraits de messages utilisateur seulement. Les propositions ne deviennent pas des faits établis. |
| Consolidation | `ConversationWorkflows.consolidation_plan/apply` | Préparer, vérifier les citations, appliquer ; plans et fiches par catégorie | Oui | Révision de session, graphe de corrections et citations exactes revérifiés. Les propositions restent privées. |
| Classes de mémoire | Vues KBZA épisode, connaissance, procédure, préférence, action, état technique, question, incident, contrainte et référent | Vue des dix catégories ; préparation simple des catégories sans métadonnées de preuve supplémentaires | Oui | Les métadonnées d’action, incident et observation restent obligatoires via les API natives ; la vue ne les invente pas. |
| Correction / conflits | Graphe `ConversationRevisions`, originaux conservés | Correction liée à un nouvel événement ; avertissement lors du rappel | Oui | Ancienne et nouvelle déclarations conservées. Une correction nouvelle invalide les anciennes citations de graphe jusqu’à relecture. |
| Retrait d’une proposition | `LearningState.plan/apply` | Retirer du rappel / rétablir | Oui | Le retrait ne prétend pas supprimer l’original. |
| Rappel lexical | FTS5 et recherche déterministe du noyau | Rappel automatique, recherche d’anciens échanges, outils du chatbot | Oui | Abstention si aucun passage correspondant. Couverture bornée explicitement. |
| Rappel vectoriel | Vrai `E5Connector` injectable, `SegmentIndex`, déduplication et fusion lexicale du client KBZA | BGE fourni par GLPI, préparation en arrière-plan | Oui, avec BGE | Le profil est `glpi-bge-m3-q4_k_m-int8-normalized/1`, séparé du profil ONNX amont. Les tests à encodeur synthétique prouvent stockage/protocole, pas la qualité sémantique du modèle BGE réel. |
| Reclassement | `E5Connector` reçoit un reclasseur injecté : le pont demande les scores au processus GLPI (`rerank`, profil `glpi-bge-reranker-v2-m3/1`), qui appelle le moteur résident avec BGE reranker v2 M3 Q8_0 | Case « Reclasser les souvenirs, tickets et documents » dans Réglages › Assistant, cochée par défaut ; `--rerank` seulement avec ce choix, les poids installés et le résident disponible | Oui, avec le reclasseur et le moteur résident | Raccordé pour les souvenirs et les conversations. La même case ordonne aussi les tickets et les documents de la réponse dans GLPI (lot R3b), sans passer par le pont. L’hôte contrôle le profil et les bornes, refuse un appel sans drapeau et exige un score fini par texte. Un refus ou une réponse de classement inutilisable conserve l’ordre de fusion de KBZA. Les contrôles à score figé ne mesurent pas la qualité ; le contrôle Windows avec les vrais poids reste à exécuter. |
| Fouille des conversations | Recherche KBZA puis fenêtre de huit messages autour d’un événement retrouvé | `chercher_conversations`, `lire_conversation` ; références distinctes `conversation:` / repères C | Oui pour recherche déterministe | Rôle, date, hash, révision, graphe, sources et droits revérifiés ; un extrait de conversation ne prouve pas une résolution GLPI. |
| Traçabilité | `ConversationTrace` | Voir la provenance | Oui | Identifiants et étapes message / index / propositions / usage ; aucune vérité inférée. |
| Oubli | `Forgetting.plan/apply` avec extension de dépendances propres à GLPI | Oubli ciblé et suppression d’une conversation | Oui | Efface aussi les copies connues dans des échanges ultérieurs, titres dérivés, index et sauvegardes gérées. Les liens canoniques de correction/consolidation restent des blocages explicites. |
| Effacement d’espace | Plan et clôture durable de l’espace par le pont, puis suppression des seuls répertoires privés du scope | Action distincte « Effacer tout cet espace », aperçu et confirmation séparée | Oui | Fonctionne aussi après consolidation/correction. Conserve les autres scopes. Une interruption suspend rappel/capture et demande une reprise explicite ; les empreintes des anciens identifiants empêchent leur réapparition. |
| Reconstruction | `Engine.purge_native/run` depuis le journal actuel | Reconstruire, puis poursuivre par lots | Oui, BGE requis pour vecteurs | Le journal est conservé ; un passage oublié n’est pas repris depuis un ancien index ou une sauvegarde gérée. |
| Stockage vectoriel | `VectorStorage.status/plan/apply` natif | Diagnostic et API de maintenance | Oui | La migration concerne les anciens index E5 ; un index BGE actuel répond « migration non nécessaire », sans simuler une compaction. |
| Sauvegarde | `ConversationRecovery.backup/verify` | Sauvegarder et vérifier | Oui | Copie SQLite cohérente, même scope ; hash, intégrité et identité vérifiés. |
| Récupération | Réparation native des écritures interrompues et reconstruction de projection | Lecture/reprise natives | Oui | La restauration d’un backup n’existe pas dans cette version amont : `backupRestore=false`. Aucun bouton ne prétend la fournir. |
| Dates, avis, décisions, filiation, preuves | API canoniques locales du produit | Passerelle d’opérations sous scope serveur | Oui | Les règles et validations amont demeurent ; toutes ces API ne disposent pas d’un formulaire spécialisé GLPI dans ce lot. |

Les connecteurs externes Spark, hooks de capture de tous les hôtes, import automatique des répertoires de transcripts et publication/synchronisation de dépôts de savoir ne sont pas configurés silencieusement. Ils demanderaient une source et un hôte explicitement choisis. Le code produit de ces capacités reste dans l’inventaire exact ; sa présence ne vaut pas exécution ou qualification de ces raccords externes dans GLPI.

### Reclasseur de conversation de la 5.9

Le composant `bge-reranker-v2-m3` se télécharge explicitement depuis sa carte « Reclassement des résultats ». La case de reclassement est cochée par défaut ; l’installation ne change pas ce choix et ne sélectionne jamais le composant comme modèle de chat. Le choix reste enregistré dans les préférences locales de l’assistant et accompagne les demandes concernées. Le pont appelle le reclasseur depuis son connecteur de recherche par le sens : BGE-M3 doit donc aussi être disponible ; le reclasseur seul ne modifie pas le rappel lexical. Le résident peut démarrer à la demande après une période d’inactivité ; un processus déjà chaud n’est pas une condition d’utilisation. Lorsque le moteur est confié au harnais, forcé en processus court, en cours de modification ou devenu indisponible, le reclasseur n’est pas annoncé.

Une demande `rerank` contient une question de 4 096 caractères au plus et jusqu’à 64 textes de 1 200 caractères chacun. L’hôte exige le profil partagé, valide les types et les bornes avant tout calcul, puis revérifie l’identité comme pour les vecteurs. Le calcul garde la même priorité et les mêmes règles d’arrière-plan que `embed`. Une absence de résultat, un nombre de scores différent du nombre de textes ou un score non fini est une erreur de rappel pour le pont ; elle ne devient pas un classement partiel. Les droits, les citations et les preuves restent contrôlés par les chemins existants.

Le calcul dispose d’un budget propre de deux minutes. Quand le reclasseur est annoncé, l’enveloppe du pont passe de 20 à 140 secondes en premier plan et de 45 à 165 secondes en arrière-plan, pour laisser au pont le temps de recevoir un refus et de conserver son ordre de fusion. Sans reclasseur annoncé, les délais antérieurs restent inchangés. L’annulation utilisateur et les budgets supérieurs du tour restent prioritaires.

Le [lot R](chantier-5.9/LOT-R-RECLASSEUR.md) distingue ce raccord R3a du futur reclassement des tickets et documents R3b. Le contrôle `--relais-rank-real <pack>` prépare une mesure synthétique avec les vrais poids sous Windows ; ni son ajout au workflow ni les tests du protocole ne prouvent un gain sur les questions des utilisateurs. La case reste décochée tant que le banc avec et sans reclassement et les mesures sur un PC de 32 Go n’ont pas justifié un autre défaut.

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

Un échange qui continue une conversation est relié à la dernière réponse, et à elle seule. Le journal donne à une question et à sa réponse les mêmes sources et remonte de parent en parent : tous les échanges précédents sont donc revérifiés et oubliés avec elle. Relié à chaque message de la fenêtre, un échange serait revérifié une fois par chemin, et ces chemins doublent à chaque échange. Le pont remonte douze parents au plus : une conversation conserve treize échanges à la suite. Au-delà, la réponse est donnée mais n’est pas conservée, et l’application le dit. Pour une même question, un ticket dont dépendent plusieurs messages n’est relu qu’une fois dans GLPI ; au-delà de 24 tickets ou de 12 secondes, la suite est annoncée comme non vérifiée au lieu d’être présentée comme entière.

La préparation BGE du dernier échange commence une seconde après sa conservation, alors que la question suivante peut déjà être posée. Le journal peut alors refuser une lecture qu’il accepterait un instant plus tard : fichier tenu par une autre opération, ou graphe modifié pendant la lecture. L’application demande de nouveau cette lecture, deux fois au plus, avec la même identité et les mêmes droits. La conservation d’un échange est reprise de la même façon quand le fichier était occupé, car un échange garde son identité. Un droit retiré, une source non confirmée, un effacement ou un délai dépassé ne sont jamais rejoués. Le journal de l’application garde l’opération et le code du refus, sans texte de la conversation.

Le fil restauré par le serveur et les souvenirs automatiques apportent aussi leurs dépendances. Le navigateur ne peut pas fournir ces preuves : la propriété interne de `RelaisThread` n’est ni sérialisée vers le navigateur ni reconstruite à partir de son JSON. Actions préparées, droits, session GLPI et préprompt ne sont pas restaurés depuis un ancien fil.

La réponse conservée comprend le texte réellement affiché et les passages de ses cartes de sources : un résultat déterministe sans LLM conserve ses citations datées et attribuées, pas seulement son introduction. Les vues de propositions, fiches et plans revalident également les droits des sources ; les appels canoniques ne constituent pas un accès alternatif aux passages retirés. L’interface ouvre une page bornée autour d’une ancre exacte, et peut lire les pages précédentes et suivantes ; un long message est fragmenté avec des positions Unicode explicites.

Un oubli du parent entraîne l’oubli des événements ultérieurs connus qui le recitent, puis des propositions qui en dépendent. Le noyau recalcule les chaînes et empreintes. Les index natifs et les sauvegardes privées gérées du scope sont purgés pour ne pas conserver une copie de résurrection. Les exports ou copies extérieurs au composant ne sont pas modifiés. Si une purge échoue, l’application annonce une opération incomplète ; elle ne prétend pas avoir achevé l’oubli.

Le noyau refuse un oubli qui casserait une correction, une consolidation appliquée, une preuve ou un autre lien canonique. L’interface conserve alors le fil et explique les liens bloquants. Une consolidation appliquée n’a pas d’opération amont d’annulation. Fermer une prévisualisation laisse le plan sans application ; ce n’est pas une annulation de fiches déjà conservées. La suppression atomique d’un fil gère jusqu’à 1 000 événements et leur fermeture de dépendances bornée ; au-delà, elle refuse explicitement plutôt que de supprimer les cinquante premiers messages et de déclarer le fil entier effacé.

Lorsque ces liens empêchent l’oubli ciblé, une **action distincte** permet d’effacer tout l’espace sélectionné. Le plan énumère les nombres de conversations, messages, propositions, fiches consolidées, corrections, sauvegardes et fichiers concernés, avec l’installation et le profil établis côté serveur. Un changement périme l’aperçu. La confirmation porte explicitement sur tous les fils et savoirs de cet espace ; supprimer un seul fil ne déclenche jamais cette opération. Le pont prend un verrou exclusif commun aux opérations du host, écrit une clôture durable avant le premier effacement, retire journal/index/sauvegardes/état privé du scope, puis garde uniquement des empreintes d’identifiants oubliés. Les autres installations et profils ne sont pas touchés. Si le processus est interrompu, la clôture empêche tout rappel ou capture de ce scope jusqu’à la reprise explicitement confirmée. Ce mécanisme ne prétend pas effacer des copies extérieures au composant ni les traces physiques récupérables du support.

## Scopes et protections locales

Le scope est calculé côté serveur à partir de **profil + propriétaire prouvé + installation**. Le profil Utilisateur requiert l’identité GLPI prouvée ; aucun owner arbitraire fourni par l’interface n’est accepté. Le profil technique reste dans l’espace du compte Windows actuel avec owner vide : les anciens souvenirs techniques ne disparaissent pas après une migration d’identité. Le mode documentaire seul et le chat local vide emploient `poste-local`. Aucune requête de tickets vide n’élargit implicitement l’accès à toutes les installations.

L’historique KBZA est un journal privé POSIX/SQLite ; **le noyau ne chiffre pas ce journal**. Le chiffrement DPAPI des anciennes notes manuelles ne doit pas être attribué à KBZA. Les contrôles du noyau exigent propriétaires et permissions, absence de liens symboliques, verrous et identité de scope. Les sources GLPI/documentaires restent revérifiées au rappel ; un index vectoriel n’accorde aucun nouveau droit.

## Bundle Windows et premier lancement

Disposition du composant : `wad/components/kbza`. Le bundle contient `glpi_bridge.py`, `upstream/upstream.json`, les 135 fichiers source explicitement autorisés, la notice, `component.json`, `runtime.json`, `qualification-manifest.json` et `cygwin/`. Le produit utilise Python ≥ 3.10 et SQLite/FTS5 de la bibliothèque standard ; Git appartient au runtime privé. Les embeddings GGUF arrivent par le processus GLPI : aucun NumPy, PyTorch ou poids de conversation n’est requis par ce pont.

`stage.py` vérifie les empreintes source et celles du runtime contre un manifeste approuvé fourni séparément, refuse tout fichier supplémentaire, puis copie uniquement les chemins explicitement autorisés et revérifie la copie. Les licences et la fourniture des sources des dépendances doivent être inventoriées. Un fichier de base de données personnelle ou un GGUF dans cette arborescence fait échouer le staging.

Le bootstrap de production `RelaisKbzaWindows` prépare automatiquement une copie de Cygwin privée au compte, ferme son ACL NTFS et crée le montage utilisateur `/kbza-home` vers le dossier de données. Il obtient le nom du compte avec le `id -un` épinglé, écrit son seul `fstab.d`, vérifie la conversion avec son `cygpath`, puis demande à son Python les modes POSIX et les ouvertures privées. Aucun réglage manuel, service ou installation machine n’est demandé à l’utilisateur. Aucune option `noacl`, aucun faux UID et aucun affaiblissement du journal ne sont autorisés.

Le SHA du manifeste runtime est épinglé indépendamment dans le code/lock de la version, pas accepté sur la foi du fichier fourni par le bundle. Le premier lancement a un délai de préparation distinct ; les requêtes ordinaires ne recopient pas le runtime à chaque tour.

Pour cette version, le manifeste approuvé vaut `438707af86f4005750b410a4b3a9bb573e89c1f3878857ff34a76e5aa257ef33`. La préparation est unique et bornée à trois minutes ; le chat continue avec une notice explicite lorsqu’un échange ne peut pas encore être conservé. Le bouton Vérifier / réessayer relance une préparation échouée sans supprimer les conversations. Le host ferme puis rejoint les processus et attend ses tâches avant de rendre les dossiers de test supprimables. Les variables Git héritées, configurations Git globales et hooks sont neutralisés dans le processus privé.

Le chemin de qualification du bootstrap est :

```text
dotnet run --project tests/RuntimeSessionChecks -- --kbza-windows-prepare PACK DATA
```

Cette commande fonctionne seulement sous Windows et écrit un JSON de chemins `python`, `cygpath`, `runtimeRoot`, `dataRoot`, `home` et `manifestSha256`. Les essais suivants doivent utiliser ces exécutables privés, `TMPDIR=/kbza-home/tmp`, les sources synthétiques et le même inventaire approuvé.

## Qualification et limites de preuve

Les contrôles Python du pont s’exécutent contre les sources exactes, avec conversations synthétiques. Les **47 contrôles locaux** (39 de conformité du pont et huit de staging) couvrent persistance, extraction utilisateur, idempotence, filtre de secrets, scopes, droits retirés y compris les vues canoniques, historique sans apprentissage, consolidation source/plan périmé/citation falsifiée, correction, oubli et copies dérivées, effacement d’espace après consolidation, reprise après interruption, backup, trace, reconstruction, recherche française naturelle sans modèle, ouverture du 80e événement d’un fil de 100 et fragmentation Unicode. Un encodeur synthétique est explicitement utilisé pour les contrôles de protocole vectoriel ; il ne remplace pas un essai BGE réel.

```bash
GLPI_KBZA_SOURCE=/chemin/source-audit python3 -m unittest discover -s tools/kbza -p 'test_*.py' -v
GLPI_KBZA_PACK=/chemin/composant-prive dotnet run --project tests/RuntimeSessionChecks -- --kbza-only
```

Les contrôles .NET utilisent les vrais processus Python et le vrai noyau. Sous Windows ils doivent prendre la branche bootstrap de production ; la substitution `/usr/bin/python3` est réservée au banc Linux. Un environnement KBZA absent ne devient pas un test réussi.

La qualification Windows doit encore établir, sur le runtime réellement épinglé : capture/réouverture après redémarrage, scopes, correction et consolidation, oubli sans résurrection, BGE réel, annulation de l’arbre de processus, fermeture des dépendances, ainsi que le refus de lecture/écriture par un second compte Windows. Le probe de `tools/kbza/windows` décrit précisément les primitives testées et ce qu’elles ne prouvent pas.

`boundedKbzaSearch` reste **false sous Cygwin**. Le noyau épinglé ne reconnaît que Linux/macOS dans sa mesure de l’espace virtuel ; une limite Windows de mémoire engagée ne démontre pas la borne de réservation virtuelle attendue. Capture, historique et rappel ordinaire ont leurs propres capacités. Un timeout ne remplace pas cette preuve et ne doit jamais être présenté comme une limite mémoire qualifiée.
