# GLPI Pilot 5.8 — état de qualification du candidat 539e05b

**État des preuves au 9 décembre 2026 : candidat non qualifié pour la livraison.** Les deux corrections ciblées sont figées dans `539e05b9e80674e4bf9351914b2cd83c7504560c`. Ses deux CI publiques réussissent dès leur première tentative. La qualification privée s’est arrêtée avant l’attribution d’un runner : aucun EXE de pack n’a été lancé, aucun ZIP original de distribution n’a été produit par ce run et aucun reçu de livraison n’existe.

**Reprise du 9 décembre, 17 h 48 à Paris :** une seule relance du même run a créé la tentative 2. Elle échoue également avant attribution d’un runner, avec zéro étape et zéro artefact. L’annotation de cette tentative, relue directement sur la page GitHub, signale toujours un paiement récent refusé ou un plafond de dépenses. Aucune modification du candidat, du workflow ou des délais n’a été effectuée. L’archive de diagnostic User de 6 241 octets a maintenant été téléchargée et vérifiée indépendamment ; elle confirme l’échec de préparation du modèle et ne contient aucun résultat de question.

Le diagnostic User historique du pilote `e30eab0` avait expiré pendant le téléchargement du modèle, avant toute question. La reprise préchauffée sur `539e05b` réussit désormais ses deux questions : elle est documentée dans une section distincte ci-dessous. Les échecs antérieurs restent conservés.

Ce rapport et ses preuves sont enregistrés sur une branche documentaire distincte. Le candidat applicatif et le workflow privé restent figés. Les horaires techniques sont en UTC ; ajouter une heure pour Paris le 9 décembre.

## Identités à conserver pour la reprise

| Élément | Identité vérifiée |
| --- | --- |
| [Commit applicatif](https://github.com/M4D135/GLPI-Pilot/commit/539e05b9e80674e4bf9351914b2cd83c7504560c) | `539e05b9e80674e4bf9351914b2cd83c7504560c` |
| Arbre du candidat | `2f46259af31a7fd2d06c5aaa1d6f185adf316fcb` |
| Branche applicative | `feat/chat-context-index-memory-5.8.0` |
| [PR conservée en brouillon](https://github.com/M4D135/GLPI-Pilot/pull/9) | PR 9 |
| Dépôt / branche du workflow privé | `M4D135/kbza` / `glpi/qualification-5.8.0` |
| Commit du workflow privé | `cd4018af43832e1d706d26d5908b424751d2dea7` |
| Blob du workflow | `1105c1b97cb15768e11b490dd9e8ce484ae4393f` |
| SHA-256 du workflow | `f4581871d0718046a7cae039b8f7745f71b709ccefd768bce63732e2ac5d6716` |
| Source KBZA épinglée | `01dd0682aec02d75b2daf6be92910b8eada50c0e` |
| Manifeste du runtime KBZA | `438707af86f4005750b410a4b3a9bb573e89c1f3878857ff34a76e5aa257ef33` |

La comparaison du [workflow privé figé](https://github.com/M4D135/kbza/blob/cd4018af43832e1d706d26d5908b424751d2dea7/.github/workflows/glpi-58-private.yml) avec celui de la qualification précédente établit un seul changement : la valeur `GLPI_SOURCE_COMMIT` passe de `22ede4261822513b9a16ff70dc913fe04f31260c` à `539e05b9e80674e4bf9351914b2cd83c7504560c`.

## Deux corrections productives

### Priorité de l’historique KBZA

Les appels KBZA au premier plan tiennent désormais une pause de l’index normal et des travaux documentaires jusqu’à la fin de l’appel, y compris sur refus ou annulation. Les pauses détenues par une autre opération restent indépendantes.

Les projections KBZA conservent leur chemin `background: true`. Cette correction ne leur donne pas une préemption générale ; une projection déjà engagée peut encore partager le sémaphore d’inférence. La revue n’a pas établi d’interblocage recherche/projection, ni attribué les deux échecs natifs antérieurs à cette seule concurrence.

Le contrôle local `RuntimeSessionChecks --kbza-only` réussit **4/4** avec un interpréteur Python local, une fixture de 134 fichiers upstream épinglés et des vecteurs synthétiques pour le scénario de coordination. Le quatrième cas prépare réellement le journal et sa projection par `glpi-rebuild`, puis exige un callback vectoriel de recherche : un simple succès lexical ne suffit pas.

Il vérifie l’interruption d’un lot d’indexation engagé, l’absence de reprise pendant l’appel, une reprise unique après libération, le maintien d’une pause externe lors d’un refus et l’absence de pause résiduelle après annulation. La compilation Release associée réussit sans avertissement ni erreur. Ces contrôles ne mesurent pas BGE réel dans un pack Windows.

### Décor Accueil pendant une opération

Les animations décoratives d’Accueil sont suspendues lorsque `#app[data-busy=true]` est actif. L’indicateur de progression reste visible et animé.

Le [contrôle navigateur ciblé](evidence/2026-12-09-539e05b/home-motion-busy.json) réussit **9/9** dans Chromium 151 sous Linux avec les modules et CSS de production. Sept animations couvrent les cinq familles visées : leurs horloges avancent avant l’opération, restent stables pendant 200 ms, puis reprennent sur les mêmes objets sans remise à zéro.

L’API et le changement d’état sont synthétiques. Ce contrôle n’exécute ni le pont C# ni le véritable EXE Windows. **Aucun gain CPU Windows n’est encore démontré.**

Le [rapport de préparation inclus dans le candidat](https://github.com/M4D135/GLPI-Pilot/blob/539e05b9e80674e4bf9351914b2cd83c7504560c/docs/benchmarks/2026-12-09-kbza-preparation-diagnostic.md) conserve ces corrections et leurs preuves initiales.

## CI publiques : réussies à la première tentative

[Chatbot 48311178834](https://github.com/M4D135/GLPI-Pilot/actions/runs/48311178834) réussit **1/1 job** et [Interface 48311179181](https://github.com/M4D135/GLPI-Pilot/actions/runs/48311179181) réussit **5/5 jobs**, sur le SHA et l’arbre exacts de `539e05b`. Aucun run n’a été relancé pour obtenir ces résultats.

| Suite | Résultat dans les journaux |
| --- | ---: |
| Contrats maîtres Chatbot | 82/82 |
| Génération, fragments de modèles et benchmark synthétique | 134 assertions |
| Harnais | 21/21 |
| Parcours User synthétique | 3/3 |
| Mémoire et sessions | 10/10 |
| Résolution de tickets | 76/76 |
| Pauses de l’index et de la simulation | 3/3 |
| Documents à l’exécution | 5/5 |
| Navigation, dans chacun des deux profils | 43/43 |
| Palette, dans chacun des deux profils | 15/15 |
| Mouvement continu, dans chacun des deux profils | 34/34 |
| Bibliothèque, dans chacun des deux profils | 22/22 |
| Téléchargement de modèles | 3/3 |
| Sessions de modèles | 2/2 |
| Limites des pages natives | 24/24 |
| Acquisition de bibliothèque | 19/19 |
| Navigation native après création | 1/1 |

La pagination complète de **180 000 titres synthétiques** porte son marqueur PASS. Les cas de panne du harnais, de remplacement et d’annulation de simulation, de fermeture sans reprise de l’index et de premier import documentaire sont présents.

Les suites Python réussissent avec **92 tests découverts dont 1 ignoré**, puis **10 tests de probe dont 5 ignorés**. Une invocation Chromium auxiliaire est ignorée faute de navigateur configuré ; les suites d’interface dédiées s’exécutent ensuite. Aucun contrôle ignoré n’est compté comme une réussite.

Les six journaux complets décodés, métadonnées et résumés sont dans [les preuves publiques](evidence/2026-12-09-539e05b/public-ci/summary.md). Les 17 fichiers de ce jeu ont été vérifiés contre leur manifeste SHA-256. Les digests des archives d’artefacts restent des valeurs fournies par GitHub : ces archives n’ont pas été téléchargées ni rehachées.

Ces CI valident leurs contrats et interfaces synthétiques. Elles ne qualifient ni les deux packs privés, ni une réponse du vrai 9B par OpenCode, ni les performances Windows de BGE. Les 34 contrôles de mouvement par profil ne constituent pas une répétition du contrôle ciblé Accueil à neuf assertions.

## Qualification privée : aucune étape exécutée

Le [run 48311248319](https://github.com/M4D135/kbza/actions/runs/48311248319), tentative 1, a été créé à **13:20:45 UTC**. Son job `148328679270` commence à 13:20:46 et termine à 13:20:48. L’API indique `steps: []`, `runner_id=0`, aucun nom de runner et aucun artefact. La lecture du log retourne HTTP 404 `BlobNotFound`.

L’annotation GitHub de la page du run, observée le 9 décembre 2026, attribue l’absence de démarrage à un problème de paiement récent ou de plafond de dépenses. Ce rapport conserve uniquement ce diagnostic générique du job ; aucune donnée privée de facturation du compte n’est incluse.

Le [constat structuré](evidence/2026-12-09-539e05b/private-run-not-executed.json) distingue ce blocage des résultats applicatifs :

- Qualification autonome : **non exécutée**.
- Quatre cas KBZA Windows : **non exécutés**.
- Véritable EXE PROD : **non exécuté**.
- Véritable EXE PROD-LIGHT : **non exécuté**.
- Reçu de livraison et originaux ZIP de ce run : **absents**.

Aucune empreinte d’EXE, aucun succès natif et aucun ZIP d’un candidat antérieur ne doit être réattribué à `539e05b`.

### Tentative 2 : blocage GitHub confirmé lors de la reprise

Le même run a été relancé une seule fois pour vérifier si son lancement était de nouveau possible. Le workflow reste `cd4018af43832e1d706d26d5908b424751d2dea7` et son entrée `GLPI_SOURCE_COMMIT` reste `539e05b9e80674e4bf9351914b2cd83c7504560c`.

Le [job 148480910278](https://github.com/M4D135/kbza/actions/runs/48311248319/job/148480910278) de la tentative 2 commence à **16:48:25 UTC** et termine à **16:48:27 UTC**. L’API renvoie `steps: []`, `runner_id=0`, un nom de runner vide et zéro artefact pour le run. La page affiche explicitement `Latest #2` et l’annotation de paiement ou plafond. Elle ne permet pas de choisir entre ces deux causes ; aucune page de facturation ni donnée de paiement n’a été consultée.

Le [constat de la tentative 2](evidence/2026-12-09-539e05b/private-run-attempt-2-not-executed.json) conserve les identités et les observations. La tentative 1 reste conservée séparément. Ce résultat n’est pas un nouveau timeout du produit : la qualification autonome, les quatre cas Windows et les deux EXE restent tous **non exécutés sur ce candidat**. Aucune autre relance n’est lancée tant que le blocage de démarrage n’est pas levé.

## Échecs natifs historiques conservés

| Source et run | Résultats établis | Limite du verdict |
| --- | --- | --- |
| `d07de17bf6efefff507a16b94248641facbdd4b6` — [48290157473](https://github.com/M4D135/kbza/actions/runs/48290157473) | 9 étapes autonomes, 18 empreintes de journaux et 4 cas KBZA conformes. Les deux vrais EXE passent la préparation, les échanges, la recherche et la restauration exacte des quatre messages. | Les deux parcours complets échouent ensuite sur la limite UI de 420 s : PROD pendant la préparation terrain, LIGHT au troisième lancement. Aucun reçu. |
| `22ede4261822513b9a16ff70dc913fe04f31260c` — [48301136929](https://github.com/M4D135/kbza/actions/runs/48301136929) | 9 étapes autonomes, 18 empreintes et 4 cas conformes. Les deux runtimes sont prêts. PROD réussit 33 assertions, dont les quatre messages exacts après redémarrage ; LIGHT réussit 15 assertions et relit le premier échange. | Recherche interrompue après redémarrage en PROD vers 20,165 s, et dès la première recherche en LIGHT vers 20,220 s. Aucun budget global épuisé, aucune simulation atteinte, aucun reçu. |
| `539e05b` — [48311248319](https://github.com/M4D135/kbza/actions/runs/48311248319), tentatives 1 et 2 | Pins et octets du workflow vérifiés ; la tentative 2 reprend les mêmes entrées. | Blocage avant runner dans les deux tentatives ; aucun résultat natif. |

Le petit artefact final de `22ede42`, identifiant `16285654882`, compte 356 628 octets et son SHA-256 a été recalculé : `6524c02820698c1204ae1f3de039723cc0f1aa30c1b8c5a091f022b45462548d`. Les gros ZIP échoués de ce run n’ont pas été retéléchargés ni inspectés localement.

La pause du profil normal pendant une simulation, déjà présente dans `22ede42`, attend toujours une mesure dans un parcours natif qui atteint cette simulation. Les diagnostics séparés après échec ne remplacent aucun verdict complet.

## User avec le vrai 9B : trois diagnostics antérieurs

Ces trois diagnostics portent sur les sources applicatives de `22ede4261822513b9a16ff70dc913fe04f31260c`, pas sur un pack qualifié de `539e05b`. La FAQ et les identités sont synthétiques ; aucun de ces essais ne représente la session GLPI réelle de l’utilisateur.

| Diagnostic | Résultat |
| --- | --- |
| À froid — [48304420285](https://github.com/M4D135/GLPI-Pilot/actions/runs/48304420285), pilote `a7a66d93d9054262f24fad73c1370b400ea21f51` | Les deux questions atteignent la limite OpenCode de 60 s après leurs deux outils. Repli vers les bons extraits FAQ, sans accès interdit ni passage non vérifié observé. Durées complètes : 139,481 s et 134,751 s. |
| Première observation du préchauffage — [48308220292](https://github.com/M4D135/GLPI-Pilot/actions/runs/48308220292), pilote `ff93b08b6536dc87d641deef3da20f393d5788d4` | Expiration de la barrière après 187,520 s, aucune question. Elle demandait un groupe de statistiques finales alors que le préchauffage peut annuler normalement sa génération après le premier fragment. Résultat non concluant sur le préchauffage produit. |
| Fin applicative du préchauffage — [48312943928](https://github.com/M4D135/GLPI-Pilot/actions/runs/48312943928), pilote `e30eab07236e3a57a415f5001286c63deaa17023` | Installation du 9B expirée à dix minutes. L’étape des essais est ignorée : le nouvel observateur et les questions ne sont pas exécutés. |

### Correction de l’observation du préchauffage

Le dernier pilote se rattache au vrai `RelaisHarnessHost()` et observe ses phases existantes `warm.first` ou `warm.complete`. Il attend ensuite la sortie du préchauffage par lecture seule de `warming` et de `one.CurrentCount`, puis vérifie les deux processus actifs. Il conserve les erreurs tardives, y compris après le premier fragment.

L’attachement ne change que le callback `Trace` existant. Les références de lancement et de limites, les autres champs et l’absence de factories factices sont vérifiés. Le pilote n’acquiert pas le sémaphore, ne modifie pas ses tokens et n’allonge aucun délai du produit. Les deux attentes partagent le même budget d’observation de **187 s** ; chaque question conserve **60 s et deux outils au maximum**.

La compilation et les revues de cette correction réussissent. Un contrôle portable vérifie son mécanisme d’attachement et de restauration. **Son comportement avec le vrai modèle n’était pas exécuté dans le run historique `48312943928`.** La reprise réussie sur `539e05b` est présentée séparément ci-dessous.

### Échec de préparation du diagnostic e30eab0

L’étape d’installation du 9B commence à **13:31:33 UTC** et expire à **13:41:33 UTC**. Son dernier progrès est :

- 1 421 873 416 octets reçus sur 5 680 522 464 ;
- **25 %** à **595,5 s** ;
- le transfert progressait encore, mais le modèle n’était ni complet ni attesté.

L’identité du produit, sa compilation et la préparation d’OpenCode, BGE et du runtime CPU avaient réussi. L’étape des questions est `skipped`. Le contrôle de nettoyage et le dépôt des petites preuves réussissent. Le verdict est un échec de préparation du banc, pas un échec de réponse du modèle ou du nouveau contrôle de préchauffage.

L’[artefact 16291444513](https://github.com/M4D135/GLPI-Pilot/actions/runs/48312943928/artifacts/16291444513) compte **6 241 octets**. Son digest annoncé par l’API et le log d’upload concorde :

`7f56218a5fab56641f5063691a76bf508730bc591c088f229e0d13919c8e6971`

Lors de la première passation, l’environnement local était devenu indisponible avant l’extraction. Cette vérification a été achevée pendant la reprise : les **6 241 octets originaux** sont conservés sans recomposition dans [l’archive de preuve](evidence/2026-12-09-539e05b/user-trace/original-artifact-16291444513.zip). Le SHA-256 recalculé correspond exactement au digest GitHub ci-dessus. Les 11 entrées ont été lues, leurs CRC vérifiés et leurs empreintes individuelles consignées dans [le contrôle indépendant](evidence/2026-12-09-539e05b/user-trace/original-artifact-inspection.json).

`context.json` confirme les sources applicatives `22ede42`, le pilote `e30eab0` et le scénario `application-prewarmed`. `9b-download.log` s’arrête à 25 % et 595,5 s ; `cleanup.json` confirme le nettoyage, avec une liste de processus vide. L’archive contient les journaux de préparation et de compilation, aucun résultat de question. Ses métadonnées déclarent des données synthétiques, aucune inclusion de KBZA privé et aucun poids de chat téléversé. La vérification de ces octets ferme une limite documentaire ; elle ne qualifie ni le modèle, ni le préchauffage, ni un EXE de `539e05b`. Le [bilan structuré](evidence/2026-12-09-539e05b/user-trace/summary.json) distingue ces points.

### Portée des mesures de modèles antérieures

Le [benchmark technique 48230313322](https://github.com/M4D135/GLPI-Pilot/actions/runs/48230313322) sur `a8195c64aa7c4693e2e7acde281448e3f2420639` conserve ses propres résultats : le profil 9B à température 0,3, top-p 0,9, présence 0 et réflexion désactivée réussit six questions synthétiques à froid puis à chaud, soit 12/12, contre 10/12 pour le profil comparé. Il ne qualifie pas le parcours User ajouté ensuite.

Le 2B conserve une portée d’extraction et de citations ; sa rédaction technique libre n’est pas qualifiée. Qwen4-35B-A3B figure au catalogue, mais n’a pas été exécuté ni benchmarké sur Windows. Les limites restent celles des [essais de modèles](https://github.com/M4D135/GLPI-Pilot/blob/539e05b9e80674e4bf9351914b2cd83c7504560c/docs/benchmarks/2026-12-09-models-windows.md).

## User préchauffé sur 539e05b : deux questions réussies

Le [run 48402600714](https://github.com/M4D135/GLPI-Pilot/actions/runs/48402600714), tentative 1, réussit le 9 décembre 2026 à 20:57:26 UTC. Son pilote `36fad602ca2ead5feadad9c2ad7d870c0e6e5b43`, sur la branche `test/user-opencode-539e05b`, a directement `539e05b` pour parent. La preuve exécutée sous Windows confirme le même arbre applicatif `src` ; seuls le workflow et les deux fichiers de points d’entrée et d’observation du diagnostic diffèrent. Aucune source applicative, aucun catalogue, ni aucun délai du produit n’a été modifié.

Les sources C# du pilote reprennent exactement l’observateur revu `e30eab0`. La préparation CI des poids passe de 10 à 45 minutes et le plafond du job de 35 à 70 minutes. Ces limites de préparation sont distinctes des 187 secondes d’observation du préchauffage et des **60 secondes / deux outils par question**, qui restent inchangés. Dans ce run, le téléchargement atteint 100 % à 20,6 secondes ; l’étape complète de téléchargement et d’attestation dure environ 39 secondes.

| Mesure réelle | Résultat |
| --- | ---: |
| Préchauffage normal et libération constatée en lecture seule | **80,270 s**, phase `warm.first`, aucun échec tardif |
| Question FAQ imprimante USB | **49,239 s** pour l’appel applicatif ; **44,021 s** dans le harnais |
| Question FAQ VPN | **39,211 s** pour l’appel applicatif ; **39,112 s** dans le harnais |
| Appels d’outil par question | Exactement **2** : `chercher_aide`, puis `lire_aide` |
| Lectures de l’article par question | **3**, avec revalidation |
| Accès non autorisés / article non publié lu | **0 / 0** |
| Nettoyage applicatif et contrôle CIM final | Réussis, aucune instance ni répertoire de travail restant |

Le vrai Qwen3.5-9B, BGE, OpenCode 2.4.2 et le runtime llama.cpp sont installés et attestés. La température effective reste **0,3** et la réflexion effective désactivée. Le composant OpenCode est déclaré `used` pour les deux réponses, sans motif d’arrêt en échec. Les réponses visibles sont les **extraits FAQ protégés et cités**, exactement identiques aux passages attendus ; ce résultat ne qualifie pas la rédaction libre arbitraire du modèle.

BGE a préparé les demandes, mais le scénario n’a aucun contenu indexé prêt et annonce correctement un **repli lexical**. KBZA est absent et `skipped` ; historique, mémoire et apprentissage sont désactivés dans ce banc. Il s’agit du chemin applicatif au sein d’un pilote Windows séparé, avec FAQ et identités synthétiques, et non du démarrage d’un EXE de distribution ou d’un portail GLPI réel.

La CI Interface déclenchée automatiquement sur le **pilote `36fad602`**, [run 48402601022](https://github.com/M4D135/GLPI-Pilot/actions/runs/48402601022), réussit également **5/5 jobs**, à la première tentative. Elle n’est pas réattribuée comme nouvelle exécution des CI du commit applicatif `539e05b`.

Le [rapport autonome](evidence/2026-12-09-539e05b/user-prewarmed/RAPPORT.md), le [rapport brut](evidence/2026-12-09-539e05b/user-prewarmed/extracted/user-real.json) et la [synthèse indépendante](evidence/2026-12-09-539e05b/user-prewarmed/summary.json) conservent les provenances, réponses, durées et limites. L’[archive originale 16333976861](evidence/2026-12-09-539e05b/user-prewarmed/original-artifact-16333976861.zip) compte **12 209 octets** ; ses **14 entrées** ont été lues, leurs CRC et empreintes vérifiés. Son SHA-256 recalculé correspond au digest GitHub :

`0b7c34277432aef654fc44a84530503a56ded16e226c591774c17bdb49f19bed`

L’archive contient seulement les preuves textuelles synthétiques, sans poids du modèle, noyau KBZA privé ni mémoire personnelle. Les poids restent dans le profil temporaire du runner, sans cache persistant et sans téléversement. La relecture indépendante des octets et du rapport confirme ces résultats.

**Les packs complets restent non qualifiés.** Au moment de cette mise à jour documentaire, le [nouveau run des packs 48403016168](https://github.com/M4D135/glpi-kbza-qualification/actions/runs/48403016168) est encore en cours, sans verdict final retenu ici. Le succès User ne remplace pas le succès requis des deux EXE PROD et PROD-LIGHT, leurs reçus et l’inspection de leurs ZIP originaux. Les échecs des deux tentatives privées historiques restent conservés.

## Délais de qualification conservés

| Contrôle | Limite |
| --- | ---: |
| Préparation initiale du pack par le harnais | 180 s |
| Préparation privée du runtime KBZA | 180 s |
| Opération KBZA interactive | 20 s |
| Cumul des scénarios KBZA natifs | 300 s |
| Interactions d’interface | 420 s |
| Interactions et injections de défauts | 480 s |
| Nettoyage | 60 s |

Le sampler garde sa cadence de cinq secondes. Le harnais, les assertions, les contrôles d’empreintes et d’ACL et les conditions de génération du reçu ne sont pas assouplis. Les délais de préparation CI du modèle sont distincts de ces limites productives. Aucun résultat tardif, annulé ou absent n’est converti en réussite.

## Reprendre le travail

1. Après résolution du blocage de lancement côté GitHub, reprendre **le même run privé 48311248319** avec sa tentative suivante. Vérifier le numéro effectivement attribué : la tentative 2 est désormais consommée, la suivante est attendue à 3 si aucune autre relance n’est intervenue. Conserver le workflow `cd4018af…` et l’application `539e05b…` ; aucun nouveau push du candidat n’est requis.
2. Vérifier les neuf étapes autonomes, leurs codes de sortie et les dix-huit empreintes stdout/stderr. Vérifier les quatre cas KBZA Windows de cette tentative, y compris les nouvelles assertions de priorité.
3. Exiger le succès des deux véritables EXE **PROD et PROD-LIGHT** du même run et de la même tentative : préparation, conservation et recherche, reprise exacte après redémarrage, reste du parcours natif et nettoyage. Conserver les petites preuves intermédiaires et finales ; ne pas effacer un échec par une répétition sans diagnostic.
4. Vérifier le reçu `private-delivery.json` et ses liens exacts vers source, workflow, qualification, EXE, manifestes et empreintes des deux packs.
5. Seulement ensuite, télécharger et inspecter **les deux ZIP originaux qualifiés**. Recalculer leurs SHA-256, vérifier chaque entrée, les identités de source et d’EXE, le composant KBZA, l’absence de poids de chat et de données personnelles. Ne pas recomposer les archives.
6. Le diagnostic User `application-prewarmed` sur `539e05b` est maintenant réussi dans le run `48402600714`, avec son modèle attesté, ses deux questions et ses preuves originales inspectées. Conserver ce résultat dans son périmètre exact ; il ne remplace ni les essais natifs des packs, ni les tests de mémoire KBZA.

## Publication et migration

La qualification privée ne donne aucune autorisation de redistribution publique de KBZA. Le composant épinglé reste réservé à l’évaluation privée. Les gardes publiques avant upload restent actives : un artefact Actions public contenant ce composant serait déjà une redistribution.

Le raccordement public complet de `windows.yml` et du parcours de promotion aux **deux éditions et à leurs preuves KBZA** reste à réaliser. Un reçu privé ne remplace pas une qualification publique. Il reste donc du travail technique distinct d’une décision de redistribution.

Les lecteurs de mise à jour 5.6.1 et 5.7 limitent le ZIP entrant à 768 Mio et son contenu extrait à 2 Gio. Le passage prévu utilise un nouveau dossier d’application, après remise d’un pack qualifié, avec sauvegarde du profil partagé et de toute bibliothèque externe. Le même compte Windows conserve le même profil ; déplacer l’EXE ne crée pas un profil isolé. Le retour à l’ancien EXE seul ne restaure pas les données modifiées.

Voir l’[audit de publication](https://github.com/M4D135/GLPI-Pilot/blob/539e05b9e80674e4bf9351914b2cd83c7504560c/docs/RELEASE-5.8-PUBLICATION-AUDIT.md) et la [procédure de migration et de retour arrière](https://github.com/M4D135/GLPI-Pilot/blob/539e05b9e80674e4bf9351914b2cd83c7504560c/docs/RELEASE-5.8.0.md).

## Pièces conservées dans cette branche

- Les preuves des deux CI publiques de `539e05b`, avec six journaux complets, métadonnées, synthèse et manifeste SHA-256.
- Le contrôle ciblé de pause des animations Accueil.
- Le constat structuré du run privé sans exécution, sans données privées du compte.
- Le constat distinct de la tentative 2, relancée une seule fois et arrêtée avant runner avec la même annotation générique.
- Les métadonnées, le journal final et le bilan du dernier diagnostic User.
- Les octets originaux du petit artefact User, avec SHA-256 et empreintes des 11 entrées vérifiés indépendamment.
- Le diagnostic User préchauffé réussi sur `539e05b`, son rapport autonome, les 14 entrées de preuve et l’archive originale de 12 209 octets, ainsi que les métadonnées des CI du pilote `36fad602`.
- Ce rapport lié au candidat figé ; aucun code applicatif supplémentaire.

Les gros ZIP échoués des candidats antérieurs conservent leur statut de diagnostic privé. Aucun original de distribution de `539e05b` ne figure dans ces preuves.
