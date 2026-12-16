# GLPI-AIPilot 5.9.3 — correctifs de la 5.9

**Mise à jour privée pour essai manuel.** Le pack Windows x64 inclut BGE-M3, OpenCode et le composant privé KBZA. La qualification Windows reste à effectuer. Ne pas redistribuer.

## 5.9.3 · Recherche des incidents en direct

Dans le chat technique en direct, si OpenCode termine une demande de dépannage identifiable sans outil ou avec le seul historique, l’application peut rechercher les titres directement dans GLPI. Elle vérifie les tickets avec les droits de la session et cite les passages retenus. Le détail des étapes indique les recherches et les lectures effectuées. Une lecture incomplète et une recherche sans solution vérifiable ont des messages distincts.

Pour les produits, équipements ou codes d’erreur reconnus, le rappel automatique KBZA écarte les extraits sans sujet commun avant de les proposer au modèle. Les références techniques restent internes. Les échanges conservés restent accessibles dans l’historique.

## 5.9.2 · Navigation et reclassement

Une recherche en cours garde le même identifiant quand on passe d’une rubrique à l’autre. En revenant dans Assistant, on retrouve la réponse ou sa progression, avec le bouton Arrêter. Les changements de profil, de contexte et les verrouillages gardent la priorité. Une proposition de modification reçue en arrière-plan ne peut pas être validée à l’insu de l’opérateur.

OpenCode peut garder son modèle chargé pendant le calcul des scores. La disponibilité du reclasseur pour les tickets et documents est vérifiée quand il y a des sources à classer. Une simple liste peut donc afficher « Non sollicité ». Un échec du reclassement conserve l’ordre de recherche.

Les listes simples par statut passent directement par la recherche GLPI. Le résumé indique le total. La réponse affiche les tickets autorisés de la page, avec une référence par ligne et le bouton « Voir la suite » quand GLPI propose la page suivante. Une date, un groupe ou une autre précision conserve le parcours avec filtres.

Sur une recherche en plusieurs étapes, le temps limite les nouvelles opérations. Une citation refusée peut encore être corrigée une fois en mode Équilibré ou Approfondi. L’arrêt manuel et les délais du moteur restent actifs.

## 5.9.1 · Indexation

BGE suspend l’indexation pendant l’installation, la réparation ou l’import d’un modèle et la reprend quand le moteur est libéré, même après une annulation. Le compteur indique les tickets résolus prêts. L’état distingue les travaux restants sur les autres contenus.

Le détail de chaque lot, ses choix et ses limites sont dans les cahiers de [`docs/chantier-5.9/`](chantier-5.9/).

## Cinq modèles de chat

Le catalogue propose cinq téléchargements au choix.

- le mini, Qwen3.8-4B distillé ;
- le moyen, Qwen3.8-9B distillé ;
- Qwen4-35B-A3B IQ2_XXS, 21,2 Go en un fichier
- Qwen4-35B-A3B IQ3_XXS, 25,4 Go en un fichier
- Qwen4-35B-A3B GSQ-RCO IQ3_XXS, 37,3 Go en deux fichiers.

Les anciens modèles, dont les Qwen3.5 2B et 9B, ne sont plus proposés. Ils restent lisibles, installables et utilisables sur les postes qui les ont déjà : aucun poids n'est supprimé. Les trois Qwen4 partagent le réglage de réflexion. Les mesures du GSQ-RCO ne sont pas attribuées aux variantes compactes. Voir [Assistant-Modeles-Generation.md](Assistant-Modeles-Generation.md) et le [cahier du lot A](chantier-5.9/LOT-A-CATALOGUE.md).

## Reclasseur des sources, activé par défaut

Le reclasseur `bge-reranker-v2-m3`, sous licence Apache 2.0, s'installe à la demande dans Réglages › Assistant. Il demande BGE-M3 et le moteur résident. La case « Reclasser les souvenirs, tickets et documents » est cochée par défaut ; sans les poids, elle reste sans effet.

Il reclasse les dix premiers candidats d'une recherche de tickets ou de documents, et les souvenirs KBZA :

- les tickets qui contiennent exactement ce que le message nomme restent en tête ;
- au moindre problème (moteur indisponible, délai dépassé, scores inutilisables, poids retirés), la recherche reprend son ordre habituel, sans approximation ;
- la réponse indique « Reclasseur · Ordre des sources », ou la raison du repli.

**Aucun gain de justesse n'est encore mesuré.** Le banc compare les réponses avec et sans reclassement ; l'activation par défaut attend cette mesure sur un vrai poste. Voir le [cahier du lot R](chantier-5.9/LOT-R-RECLASSEUR.md).

## Puce graphique Intel

Sur un poste Windows dont la puce graphique Intel a des cœurs matriciels, le modèle de chat, BGE-M3 et le reclasseur calculent sur cette puce. Sur un portable de 32 Go, Qwen4 y donne un avis sur un ticket en 1,6 s au lieu de 6,5 s, et les résultats sont les mêmes que sur le processeur. Le processeur reprend la demande si la puce échoue. Le réglage se trouve dans Réglages › Assistant › Puce graphique. Voir le [cahier de la puce graphique](chantier-5.9/LOT-PUCE-INTEL-WINDOWS.md).

## Réponses à preuve stricte

- **Passages montrés pendant la rédaction.** Juste avant que le modèle rédige, l'application montre les étapes des passages trouvés, marquées « Passages trouvés · le modèle vérifie sa réponse ». La réponse finale les remplace. Avec un 9B, la personne attendait auparavant 39 à 49 s devant « J'écris ». Voir le [cahier du lot P](chantier-5.9/LOT-P-PASSAGES.md).
- **Étapes citées quand la rédaction est écartée.** Quand la vérification écarte la rédaction du modèle parce qu'elle ne reprend pas les sources mot pour mot, l'application cite les étapes des passages que le modèle avait retenus, telles qu'elles sont écrites, avec la mention « Rédaction du modèle écartée ». Auparavant, la personne ne recevait que les sources.
- **« Chercher dans les sources ».** Quand l'assistant répond qu'il ne dispose pas d'une source vérifiée suffisante à un message pris pour de la conversation, un bouton relance le même message comme une recherche.

Voir le [cahier du lot S](chantier-5.9/LOT-S-PREUVE-STRICTE.md).

## Collecte des tickets

- **Mise en veille.** À la mise en veille de Windows, la collecte s'arrête après la lecture en cours et garde son point de reprise. Au réveil, elle reprend une seule fois, dans le même passage et le même journal. Voir le [cahier du lot V](chantier-5.9/LOT-V-VEILLE.md) et [COLLECTE-REPRENABLE.md](COLLECTE-REPRENABLE.md).
- **Échecs d'enregistrement nommés.** Un enregistrement local qui échoue dit sa cause :
  - bibliothèque occupée par une autre opération, avec les codes SQLite ;
  - autre erreur SQLite, avec ses codes ;
  - fichier tenu ouvert par un autre programme, comme un antivirus ou une sauvegarde.
- **Moins de conflits sur un disque lent.** Le journal de la collecte écrit ses événements par lots, en une seule transaction, au lieu d'une transaction par événement. Sur un disque lent, cette rafale de validations pouvait occuper la base plus longtemps que l'attente des écritures de la collecte.

## Analyse des documents

Chaque lot d'analyse d'un document dispose de la limite de génération de son modèle : 4 minutes, 12 pour un modèle lent. Il était coupé à 2 minutes, quel que soit le modèle. Sur le processeur d'un runner, le moyen met environ 2 minutes pour un lot : au premier essai, il a dépassé ce délai. La reprise retombait alors sur le même lot, l'analyse n'aboutissait jamais, et seule la recherche dans le texte restait possible.

## Mise à jour

La vérification de signature d'une mise à jour dispose de 120 s par fichier, au lieu de 30 s, et nomme le fichier en cause si elle n'aboutit pas. Un poste lent pouvait dépasser l'ancien délai. Voir le [cahier du lot F](chantier-5.9/LOT-F-FIABILITE-CI.md), qui fiabilise aussi plusieurs contrôles de la CI.

## KBZA embarqué

Le noyau embarqué passe du commit `01dd068` au commit `0ea8984` (KBZA 2.36.11, 13 décembre 2026). Ce noyau seul ne change pas le comportement de l'application. La qualification Windows privée reste à rejouer avec lui. Voir [KBZA-INTEGRATION](KBZA-INTEGRATION.md).

## État de qualification

- **Qualification publique Windows :** run 48831076534 sur `ab14460`, 16 jobs verts. Le job des interfaces WebView est passé à la seconde tentative, après un runner lent (voir le cahier du lot F). Le job des packs est sauté, car la CI publique ne peut pas construire les packs : ils embarquent le noyau KBZA, dont la redistribution publique n'est pas accordée.
- **Numéro 5.9.0 et fusion :** run 48882457942 sur `f904e80`, 16 jobs verts dès la première tentative. Ce commit ajoute au code qualifié le numéro 5.9.0, la porte de qualification réparée et une correction du contrôle FAQ Utilisateur (cahier du lot F). `main` a été avancé sur ce commit : la porte a reconnu ce run et n'a pas relancé la qualification (run 48889338128, 14 s). Ces notes sont mises à jour ensuite, sans changer de code.
- **Réponse Utilisateur avec le vrai modèle :** run 48910003058 sur `bfe1545`, 16 jobs verts dès la première tentative. Ce commit ajoute un contrôle de la réponse Utilisateur avec le vrai mini installé, et rend opérantes trois vérifications qui ne pouvaient pas échouer (cahier du lot F). Le mini y a répondu en 73 s en citant deux articles FAQ. `main` a été avancé sur ce commit : la porte a reconnu ce run et a tout sauté en 9 s (run 48914834702).
- **Vrai noyau KBZA, hors Windows :** le 12 décembre, les 42 contrôles du pont et les cinq contrôles KBZA de l'hôte ont été joués sur le Mac avec le noyau épinglé, pris sur le Forgejo de David. Ils ont révélé deux défauts de contrôle, corrigés sur `integration/5.9.0` : l'essai du reclasseur enregistrait son historique sans vecteurs, et le script de qualification Windows attendait quatre contrôles au lieu de cinq (cahier du lot R). Ces corrections ne touchent pas l'application. Elles attendent une CI pour entrer dans `main`.
- **Vrais modèles (lot C) :** la qualification complète éprouve désormais le mini avec ses vrais poids, à la place du Qwen3.5-2B, qui sort de la gamme. Le moyen est éprouvé à part, comme diagnostic de ses poids. Les mesures sont dans la section suivante.
- **Non vérifié :**
  - les packs 5.9 avec le vrai noyau KBZA sous Windows (qualification privée) ;
  - le grand modèle, trop lourd pour un runner ;
  - l'application ouverte sur un vrai poste de 32 Go : seuls le moteur, la recherche et les réponses y ont été mesurés, par un banc (voir le [cahier de la puce graphique](chantier-5.9/LOT-PUCE-INTEL-WINDOWS.md)) ;
  - une carte NVIDIA.

## Essais des vrais modèles sur un runner Windows

Runner hébergé à 4 processeurs logiques, sans carte graphique. Ces temps donnent un ordre de grandeur pour un poste modeste ; ils ne remplacent pas la mesure sur un PC de 32 Go.

| | Mini (Qwen3.8-4B distillé) | Moyen (Qwen3.8-9B distillé) |
| --- | --- | --- |
| Douze messages de la bibliothèque inventée | 12/12 | 12/12 |
| Parcours de l'agent dans le portail de test | 26/26 contrôles | non éprouvé |
| Lecture de la demande | 42 tokens/s | 17 tokens/s |
| Écriture | 11 tokens/s | 2 tokens/s |
| Plan sans cache (1 710 tokens) | 45 s | 111 s |
| Plan avec la tête de demande en cache | 6 s | 13 s |
| Réponse avec citation exacte | 14 s | 40 s |
| Analyse d'un lot de document | 23 s | 120 s |
| Mémoire de pointe du moteur résident | 5,1 Gio | 8,1 Gio |

Runs : mini 48812403428 (qualification complète) et 48811425801 ; moyen 48811441803, puis 48825014675 avec la nouvelle limite d'analyse.

## Reste avant diffusion en production

1. Construire et qualifier les packs 5.9 dans la qualification privée, avec le vrai noyau KBZA. Il faut une machine Windows. La qualification de la 5.8 tournait dans la copie GitHub `M4D135/kbza`, qui n'a pas le commit épinglé : celui-ci est sur le Forgejo de David.
2. Mesurer sur un PC de 32 Go : le grand modèle (mémoire et délais), le gain du reclasseur, `passagesMs` et BGE.
3. Régler les modes de réflexion d'après ces mesures.
4. Prévoir les cartes NVIDIA, avec un composant CUDA téléchargé à la demande. La [release officielle llama.cpp b13077](https://github.com/ggml-org/llama.cpp/releases/tag/b13077), déjà épinglée pour le moteur CPU, fournit des archives publiques Windows CUDA et leur runtime. Leurs tailles et empreintes sont publiées ; leur contenu, le choix du moteur, le repli CPU et le fonctionnement sur une carte NVIDIA restent à qualifier. Un hébergement GLPI-Pilot supplémentaire n'est donc pas nécessairement requis.
5. Vérifier sur les packs construits l'absence de poids de chat, conformément à la politique depuis la 5.8. Les packs complets incluent BGE, OpenCode et KBZA ; les modèles de chat s'installent séparément. Le Qwen3.5-2B conservé par `build-tools/relais_pack.py` sert à une ancienne archive séparée : `release58_policy.model_archive()` l'exclut de l'inventaire des versions 5.8 et suivantes. Il ne faut pas le remplacer par un LLM embarqué dans les packs 5.9.
6. Décider de la publication.

## Dépôt privé depuis le 11 décembre 2026

Le dépôt est repassé en privé le 11 décembre 2026, à la demande de David, une fois la 5.9 intégrée et qualifiée. Depuis, avec son accord, il a été rendu public deux fois, le temps d'une qualification, puis remis en privé :

- le 11 décembre, de 21 h 04 à 22 h 38 UTC, pour qualifier la fusion dans `main` ;
- le 12 décembre, de 00 h 50 à 01 h 55 UTC, pour qualifier le contrôle de la réponse Utilisateur avec le vrai modèle.

En privé :

- La mise à jour des postes n'est pas touchée : elle passe par un dossier partagé (`SharedUpdateFolder`), pas par GitHub.
- Les releases et leurs fichiers ne sont plus téléchargeables sans compte autorisé.
- Les liens vers le dépôt dans la documentation ne s'ouvrent plus sans compte.
- L'agent utilisateur des tuiles OpenStreetMap donne l'adresse du dépôt comme contact. La politique d'OpenStreetMap demande un contact joignable : il faudra une autre adresse.
- La CI ne démarre plus. En privé, GitHub refuse les jobs : « recent account payments have failed or your spending limit needs to be increased ». Avant un run, il faut relever la limite de dépense des Actions ou rendre le dépôt public le temps du run. Une qualification complète consomme environ 420 minutes de quota : à peu près 205 minutes Windows, qui comptent double, et 10 minutes Linux.

## Branches du dépôt, 12 décembre 2026

Huit branches déjà contenues dans `main` ont été supprimées. Leurs commits restent dans l'historique de `main`, et chacune se recrée avec `git push origin <SHA>:refs/heads/<branche>`.

| Branche | SHA |
| --- | --- |
| `assistant/repondre` | `15749e2eea8c56df97b7b890110c440376f52630` |
| `ci/packs-prives-5.8` | `51bd99dcfe686d6ff08ee191fc791b9c931deee5` |
| `docs/qualification-539e05b` | `45d0db2f9503c69a4f10f55ced5165233f3b7738` |
| `feat/assistant-central-5.7.0` | `306c6ca92df5f128a6278d194c87979328281eb1` |
| `feat/chat-context-index-memory-5.8.0` | `539e05b9e80674e4bf9351914b2cd83c7504560c` |
| `fix/model-downloads-20261207` | `e895ce5f89152ae52f5ae05d107e8c76c8823c7b` |
| `fix/startup-filter-5.6.2` | `23a44a56650e61527ee6ada86fb8e448a2e51211` |
| `integration/5.6.0` | `391d5bd85eefe6ed7c2c7065f9b075512128f190` |

Les workflows `chatbot-58-check.yml` et `chatbot-58-models.yml` partaient d'eux-mêmes sur un push vers `feat/chat-context-index-memory-5.8.0`. Ils ne partent plus que sur demande.

Restent :

- `main`, `integration/5.9.0` et `master`, l'ancienne branche par défaut, qui déclenche encore `windows.yml` ;
- `release/v5.4.1` et `release/v5.5.0` : aucun tag ne marque ces versions ;
- quatre branches dont des commits manquent à `main`, laissées à trier par David :
  - `ops/glpi-shared-sync-timing-20261117` : 11 commits, archive 4.0.0 ;
  - `qualification-4.0.13` : 1 commit de documentation ;
  - `test/user-opencode-22ede42` : 3 commits de test ;
  - `test/user-opencode-539e05b` : 1 commit de test.
