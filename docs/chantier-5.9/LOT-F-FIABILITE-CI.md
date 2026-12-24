# GLPI-AIPilot 5.9 — lot F : fiabilité de la CI

Cahier pour l'agent qui écrit le code (ChatGPT, depuis GitHub), rédigé le 11 décembre 2026 par Claude Code.
Les règles du dépôt sont celles du lot A (`LOT-A-CATALOGUE.md`, « Règles du dépôt ») : tu ne peux pas compiler ; Claude lance la CI et te rapporte les erreurs.

## Où travailler

- Base : branche `ci/59-fiabilite`. Tes commits : branche `agent/chatgpt-59-fiabilite-ci`, créée depuis elle.
- Livraison : une PR **brouillon** vers `ci/59-fiabilite`. Ne pousse ni sur `main`, ni sur `integration/5.9.0`, ni sur `ci/59-fiabilite`. Ne fusionne rien.

## Le problème

La qualification complète (`windows.yml`) échoue par intermittence sur des runners lents, toujours dans des contrôles qui attendent un délai. Le 10 décembre 2026, une même qualification a demandé trois tentatives sans que le code change. Chaque échec ci-dessous a passé à la tentative suivante.

| Contrôle | Fichier | Ce qui s'est passé | Où le lire |
| --- | --- | --- | --- |
| « Cancelling after the last real ticket read commits a durable report without confirming its bodies » | `tests/RuntimeSessionChecks/CaptureChecks.cs`, `CancelFinal` | `Capture did not reach the exact ticket 41 within 15 seconds. Index requests: 1; detail IDs: .` La première fiche n'a pas été demandée dans les 15 s qui suivent l'index. | run 48640172163, tentative 2, job 149511719603 |
| « Real final GLPI index failure leaves received bodies unconfirmed until a successful explicit retry » | même fichier, `FailedFinal`, ligne 101 | `Library runtime capture assertion failed.` Une assertion d'état, pas un délai dépassé. | run 48640172163, tentative 1, job 149487361967 |
| « A standard installation never receives a removed Admin launcher during update or rollback » | contrôles de mise à jour | `TaskCanceledException` dans `UpdateService.CheckSignatureAsync` (`UpdateService.Signature.cs:56`), pendant l'attente du processus de vérification de signature. | run 48640172163, tentative 1, job 149487361854 |
| Transition avec enregistrement en attente, ouverture de la démonstration | `tests/WebViewChecks/Program.LocalFileTest.cs:608` | `app.demo` réglé en 45 392 ms au lieu d'environ 1 100 ms ; l'étape « Fiches fictives enregistrées » a pris 18,9 s au lieu de 0,7 s. | run 48535192750, tentative 2 |

Déjà fait le 10 décembre (`5c005ae`) : le délai global de `CancelFinal` couvre la somme de ses cinq attentes. L'échec restant vient d'une attente à 15 s.

Les deux premiers contrôles tournent à la fin du job « Windows x64 · interfaces WebView complètes », après toutes les suites WebView, dans la même machine.

## À faire

1. Pour chacun des quatre contrôles, trouver pourquoi il dépend de la vitesse de la machine : lire le contrôle, son montage (`TicketLibraryCaptureBrowserFixture`, `ConfigureFixturePacing`, les délais de 5 s des réglages) et le code qu'il exerce. Dire dans la PR, pour chacun, si la cause est dans le contrôle ou dans l'application.
2. Corriger en attendant l'effet réel plutôt qu'un délai fixe, la règle du dépôt : un contrôle attend l'événement qu'il vérifie, avec une borne large qui ne sert qu'à détecter un vrai blocage.
3. Si une cause est dans l'application (une attente trop courte, une course entre deux opérations), la corriger là et l'expliquer : cela peut aussi arriver sur un vrai poste lent.
4. Chaque délai dépassé doit dire ce qui était attendu, ce qui a été observé et combien de temps chaque étape a pris, pour que le prochain échec se lise sans relancer.

## Ce qu'il ne faut pas faire

- Affaiblir ou retirer une assertion, ou marquer un contrôle comme ignoré.
- Allonger un délai sans dire ce qu'il borne.
- Ajouter des relances automatiques d'un contrôle.
- Toucher aux workflows, à `build.ps1`, à `build-tools/`, au moteur, à KBZA ou au reclasseur.

## Ce que la PR doit dire

- La cause trouvée pour chaque contrôle, avec fichier et ligne, et ce qui reste une hypothèse.
- Les fichiers modifiés et pourquoi.
- Ce qui n'est pas vérifié : tu ne peux ni compiler ni reproduire un runner lent.

## Réalisation, 11 décembre 2026

ChatGPT n'étant pas joignable, l'analyse a été faite par le Spark à partir des journaux et du code, puis relue, complétée et compilée par Claude Code. Les horodatages des journaux sont ceux de la vidange en fin de processus : aucune durée n'en sort, d'où les mesures ajoutées.

| Contrôle | Cause retenue | Correction |
| --- | --- | --- |
| `CancelFinal` | Dans le contrôle : 15 s par étape, alors qu'entre l'index et la première fiche l'application enchaîne des navigations cadencées à 1 s, des écritures du journal et des attentes bornées par `ListTimeoutSeconds`. La collecte progressait encore. | `StageTimeout` de 45 s, la même borne que `CaptureTimeout` ; le message donne la durée de chaque étape franchie, les requêtes servies et les trois derniers messages de l'application. Délai global du cas : 5 × 45 s + 2 × 45 s. |
| `FailedFinal` | Non établie ce jour-là ; nommée ensuite : base SQLite occupée (5/5), voir « Cause nommée » plus bas. La relance a publié un seul message, puis rendu la main sans lire une fiche : relance vide ou index en échec, le message générique ne permettait pas de trancher. | Chaque `Require` dit ce qui était attendu et ce qui a été reçu : statut, cibles, lectures, limites, requêtes servies par le faux GLPI et durée de la relance. |
| Lanceur Admin, mise à jour | Dans l'application : 30 s pour un `powershell.exe` démarré à froid qui vérifie un fichier, et une annulation nue sans nom de fichier. Un vrai poste lent la subirait aussi. | Budget de 120 s par fichier, `InvalidDataException` qui nomme le fichier, le démarrage, l'attente, l'état des sorties et l'arrêt forcé ; l'annulation de l'appelant reste une annulation. |
| Ouverture de la démonstration | Dans le contrôle : 45 s présentées comme un budget, alors que l'opération travaillait encore (60 fiches fictives écrites en 17,8 s au lieu de 1 s). Cause de la lenteur des écritures non établie ; piste non vérifiée : la même contention que `FailedFinal`, entre le journal de collecte et les écritures de la bibliothèque. | Borne de 120 s qui ne détecte qu'un blocage ; trois étapes de progression de plus dans `PilotApplication.DemoData.cs` ; le message liste chaque étape avec son temps depuis le clic. |

Plafonds extérieurs relevés pour que chaque contrôle lent se nomme avant d'être coupé :
- `RuntimeSessionChecks` : de 360 à 600 s, la suite ayant pris 255 et 292 s le 10 décembre.
- `UpdateChecks` : de 180 à 420 s.
- `WebViewChecks` : de 240 à 360 s.
- Étape `BclChecks` de `windows.yml` : de 18 à 24 minutes, pour 13,6 minutes observées.

Ajout : `--library-capture-only` rejoue les trois cas de collecte réelle. Ils passent sur le Mac avec Chrome (65 s).

Non vérifié : le comportement sur un runner lent. Le prochain échec, s'il y en a un, dira lui-même l'étape lente.

### Qualification, 11 décembre 2026

- Run 48750150218 sur `702da3b` : vert à la deuxième tentative. Tous les contrôles visés par le lot ont passé dès la première.
- L'échec de la première tentative est nouveau : « Relais documents: explicit import… », dans `relais-v5`. Le contrôle attendait 15 s la fin d'un import aux vecteurs factices. Il l'a trouvé en cours, au premier lot de vecteurs (0 sur 21), sans pause.
- Le même contrôle a passé en relançant le seul job, puis dans le run 48755931277 de R3b. Cause non établie.
- Diagnostic ajouté au message de délai :
  - le dernier message de progression ;
  - le temps écoulé depuis son dernier changement (`unchangedMs`) ;
  - si une étape scriptée est en vol (`stepInFlight`). Si aucune ne l'est, l'attente se situe dans le magasin, entre deux étapes.
- La borne de 15 s reste : le travail légitime prend environ une seconde.

**Cause établie le 24 décembre 2026 : le disque système de la machine GitHub, pas l'application.** Le même contrôle, et celui de la reprise après annulation, échouaient encore au hasard.
- Environ onze minutes après le démarrage de la machine, Windows occupe lui-même le disque `C:`. Une validation SQLite y prend jusqu'à 11,6 s au lieu de 20 ms, alors que `D:` reste normal. La base des contrôles est dans le dossier temporaire, donc sur `C:`, et la préparation enchaîne une vingtaine de validations.
- Mesuré sur 14 machines (run 51591828054). Rallonger les seules validations redonne les mêmes échecs et les mêmes traces (run 51592679316).
- Déclencheur probable, non prouvé : le service de clichés instantanés de Windows, qui démarre seul à ce moment sur les 14 machines.
- Les contrôles suivent maintenant l'avancée de la préparation et n'échouent que si elle reste immobile 60 s ; le plus long silence mesuré est de 26,4 s.

### Nouveaux échecs intermittents, 11 décembre 2026

Run 48762281698 sur `cb99a44`, première tentative. Deux échecs sans rapport avec le diagnostic qualifié, verts en relançant les seuls jobs en échec :

| Contrôle | Ce qui s'est passé | Suite |
| --- | --- | --- |
| `TargetedRetry`, `tests/RuntimeSessionChecks/CaptureChecks.cs` | Assertion sans détail : impossible de dire si la relance ciblée a lu, échoué ou n'a rien relancé. | Le message donne désormais les compteurs des deux passages (`observed`, `targeted`, `read`, `failed`, `partial`, `retryCount`, `finalScopeVerified`) et les détails demandés à GLPI (`e6ffd3b`). |
| Fenêtre surgissante des contrôles d'automatisation | `WaitForLoadStateAsync` coupé à 30 s (`Program.cs:329`). | Cause non établie ; à surveiller. |

Les deux ont passé à la deuxième tentative du même run.

### `FailedFinal` de nouveau, 11 décembre 2026

Run 48775047149 sur `6044372`, job « interfaces WebView complètes ». Le contrôle est sans lien avec le lot qualifié. Son message enrichi tranche enfin entre les hypothèses du 11 décembre :
- la relance explicite n'a rien lu : `processed=0`, `read=0`, `failed=0`, `partial=0`, `retryCount=3`, `finalScopeVerified=false` ;
- elle a échoué à l'enregistrement local, avec la limite « L'enregistrement local n'a pas abouti. Vérifiez le dossier et l'espace… ».

Ce n'est donc ni une relance vide ni un index GLPI en échec, mais un échec de stockage local sur le runner, avant toute lecture. La piste à vérifier est un verrou de fichier ou de base SQLite encore tenu par l'opération précédente. Le message ne donne pas l'exception d'origine : la prochaine étape est de l'ajouter au diagnostic du contrôle.

Suite donnée le même jour :
- **Hypothèse :** la relance a duré 16,6 s, avec une seule requête d'index servie et aucune fiche, et la bibliothèque ouvre SQLite avec un délai de 10 s. La relance est donc probablement restée bloquée sur une base occupée par une autre opération.
- **Message précis :** l'échec d'enregistrement de la bibliothèque dit maintenant sa cause.
  - Une base occupée (SQLite 5 ou 6) est nommée comme telle, avec ses codes.
  - Les autres erreurs SQLite donnent leurs codes.
  - Un fichier tenu par un autre programme (antivirus, sauvegarde) est signalé.
  - Le prochain échec de `FailedFinal` donnera sa cause dans `limitations`, et la personne qui voit ce message saura quoi faire.
- **Contrôle sans navigateur :** il fixe ces trois messages et rejoint `--library-capture-only` (4 cas sur 4 sur le Mac).

### Cause nommée : base occupée (SQLite 5/5), 11 décembre 2026

Le run 48780301677, sur `a396323`, porte le message précis. `FailedFinal` y est retombé avec « La bibliothèque locale est restée occupée par une autre opération (SQLite 5/5) » :
- la relance avait lu ses trois fiches (`processed=3`, `read=3`) ;
- elle n'a pas pu les confirmer (`unconfirmed=3`) ;
- elle a duré 38 s, pour deux requêtes d'index et trois lectures de fiche.

Chaque opération de la bibliothèque ouvre sa propre connexion SQLite, sans ordre d'écriture partagé, avec 10 s d'attente au plus. Pendant une collecte, le journal écrit ses événements depuis une boucle de fond, en parallèle des écritures de la collecte, à raison d'une transaction par événement.

- **Hypothèse retenue :** sur un disque Windows lent, une rafale d'événements enchaîne les validations. L'écriture de la collecte, qui réessaie à intervalles, n'obtient pas le verrou avant 10 s.
- **Mesure sur le Mac :** avec une attente ramenée à 1 s et une trace des opérations longues (instrumentation locale, non commitée), aucune opération n'a dépassé 250 ms et aucun conflit n'est apparu en deux passages. Le conflit ne se reproduit donc que sur un disque lent.
- **Correction :** le journal écrit d'un coup, dans une seule transaction, tout ce qui attend dans sa file (200 événements au plus). L'écriture de la collecte attend désormais une seule validation, plus une rafale.
- **Contrôle ajouté :** un lot s'écrit en entier et dans l'ordre, ou pas du tout s'il contient un événement invalide.
- **Non vérifié :** que ce soit la seule source de conflit. Si l'échec revient, le message dira de nouveau sa cause.

### `FailedFinal` coupé par le budget du contrôle, 11 décembre 2026

Après le regroupement des écritures du journal, `FailedFinal` n'est plus retombé sur une base occupée. Une troisième forme est apparue sur `44df8fa` (run 48822333551) :
- la relance explicite lisait encore sa troisième fiche quand le contrôle l'a annulée (`OperationCanceledException`) ;
- le budget du contrôle, 45 s pour toute une collecte, ne laissait pas de marge : une relance saine des trois fiches, cadencées à 1 s, avait pris 38 s sur un runner (run 48780301677).

Le budget d'une collecte passe à 90 s. Il ne sert qu'à détecter un blocage ; le budget d'une transition reste à 45 s. La suite dure environ 3 minutes sur un runner, pour un plafond de 10 minutes dans la CI.

### Runner lent, 11 décembre 2026

Sur `ab14460` (run 48831076534, tentative 1), deux contrôles de la collecte au démarrage ont dépassé leur délai : « the demonstration never dispatches a real or simulated startup collection » et « ordinary home and identity reads do not interrupt automatic collection » (`StartupCollectionChecks.cs:296`).

Dans le même job, la démonstration a mis 46 s à enregistrer ses 60 fiches fictives, contre 1,2 s sur le run vert de `05c7970`, et 68 s pour ses ressources de planning. Ces fiches sont écrites en une seule transaction : la lenteur ne vient donc pas des validations, mais du runner lui-même. `FailedFinal` est passé dans ce job.

Aucune correction : un runner 38 fois plus lent que d'habitude dépasse n'importe quel délai raisonnable. Le job a été relancé.

### Porte « commit déjà qualifié », 11 décembre 2026

Depuis la 5.8, le job des packs est toujours sauté dans cette CI. La porte « Commit déjà qualifié par un run complet ? » de `windows.yml` cherchait ce job réussi. Elle ne reconnaissait donc plus aucun run complet : chaque avance rapide de `main` sur un commit qualifié relançait toute la qualification.

Sans pack public, la preuve devient : tous les autres jobs ont réussi, dont les interfaces WebView complètes (`a510b10`). Une répétition sautée ne donne jamais cette preuve, et une API indisponible lance toujours la qualification complète. La porte a été vérifiée sur le run complet 48831076534 et sur deux listes de jobs fabriquées. En vrai, l'avance de `main` sur `f904e80` a reconnu le run 48882457942 et a tout sauté en 14 s (run 48889338128).

### Contrôle FAQ Utilisateur et vrai modèle, 11 décembre 2026

Sur `a510b10` (run 48875406242), « la demande Utilisateur cite deux articles FAQ vérifiés sans précédent privé » (`PublicFaqChecks.cs:84`) a échoué dans l'étape qui éprouve le vrai modèle. Il était passé dans l'étape sur fixtures du même job.

- **Cause :** le profil Utilisateur prend le modèle installé et ignore le `modelId` demandé (`PilotApplication.RelaisAgent.cs:231`). Le contrôle attendait une réponse sans modèle, mais ne le demandait pas.
- **Effet :** l'étape avec le vrai modèle installe le mini, et la demande passait par lui. Elle prenait 113 s sur le run vert 48831076534, contre 2 s sur fixtures. Sur le run en échec, elle a rendu d'autres sources après 37 s. C'est le premier échec relevé de ce contrôle pendant le chantier 5.9.
- **Correction (`f904e80`) :** la demande passe `useModel=false`, comme `UserHelpChecks` et `UserHelpHistoryChecks`, et le message d'échec donne les sources reçues. Sur le run 48882457942, la demande prend 1,2 s dans les deux étapes.
- **Non couvert à cette date :** aucun contrôle n'éprouvait la réponse Utilisateur avec un vrai modèle installé, alors que c'est le cas d'un poste réel où le mini est installé. C'est couvert le lendemain (section suivante).

### Réponse Utilisateur avec le vrai modèle, 12 décembre 2026

Le contrôle ajouté par `e47244d` tourne dans l'étape de `relais-v5-check.yml` qui installe le vrai mini (`RelaisLiveChecks --with-model`). Après les réponses scriptées, `PublicFaqChecks` pose « Mon imprimante USB ne fonctionne plus » comme l'écran Utilisateur par défaut, modèle et fiches activés, et laisse le mini répondre.

Le modèle peut rédiger, voir sa rédaction écartée, se taire ou ne rien trouver d'utile : chacun de ces chemins est admis. Quel que soit le chemin, la réponse doit :

- ne montrer que des cartes « FAQ GLPI » publiées et vérifiées, sans ticket ni lien, citées mot pour mot, avec au plus des fiches publiques de l'application à côté ;
- contenir l'étape de la FAQ, ou sinon proposer un brouillon à transmettre ;
- ne contenir aucun ticket proche, aucun texte privé ou réservé ;
- n'avoir lu que la FAQ et l'accueil du portail, sans aucune écriture ;
- arriver en moins de 5 minutes.

La ligne du contrôle donne le chemin suivi, le nombre de sources et la durée. En cas d'échec, elle cite la réponse reçue, ce qui manquait au run 48875406242. La même règle s'applique aux quatre réponses Utilisateur scriptées du parcours : elle a ainsi été éprouvée sur le Mac (22 contrôles FAQ verts) avant la CI.

**Résultat :** run 48910003058 sur `bfe1545`, 16 jobs verts dès la première tentative. La réponse du mini est passée par sa rédaction (mode `written`) : deux cartes FAQ citées, aucune fiche ni brouillon, en 73 s. Ce n'est qu'un essai : sur un runner plus lent ou plus rapide, le mini peut suivre un autre chemin, que le contrôle admet aussi.

### Vérifications de textes accentués inopérantes, 12 décembre 2026

Trois vérifications d'absence cherchaient un texte accentué dans du JSON sérialisé avec les options par défaut. Ces options écrivent « é » sous la forme `é`, ce qui a été vérifié sur le Mac avec les options de l'application. La recherche ne pouvait donc rien trouver, et la vérification passait toujours :

- `PublicFaqChecks` : « réservés » dans la réponse Utilisateur sans modèle (`e47244d`). La recherche porte désormais sur les textes décodés.
- `NativeImportChecks` : « synthétique » dans les observations de qualité d'un import (`bfe1545`).
- `TicketLibraryChecks` : « Solution synthétique » dans une page du journal de capture (`bfe1545`).

Les deux dernières sérialisent désormais sans échappement. Rendues opérantes, les trois restent vertes : aucun défaut ne se cachait derrière. Dans les tests, aucune autre vérification n'applique `.Contains("…")` à un texte accentué ou à un caractère échappé (`<`, `>`, `&`, `'`, `+`) juste après `Serialize(…)`, `GetRawText()`, `ToJsonString(…)` ou `ToString()`.
