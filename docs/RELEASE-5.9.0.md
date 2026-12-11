# GLPI-AIPilot 5.9.0 — version candidate

**État au 11 décembre 2026 : fusionnée dans `main` sans release.** Ces notes décrivent la 5.9.0, fusionnée dans `main` le 11 décembre 2026 sans publication. Elles ne signifient pas qu'un pack 5.9 a été construit, qualifié avec le vrai noyau KBZA ou publié.

Le détail de chaque lot, ses choix et ses limites sont dans les cahiers de [`docs/chantier-5.9/`](chantier-5.9/).

## Trois modèles de chat

Le catalogue propose trois modèles, choisis selon la mémoire du poste :

- le mini, Qwen3.8-4B distillé ;
- le moyen, Qwen3.8-9B distillé ;
- le grand, Qwen4-35B-A3B en GSQ-RCO IQ3_XXS.

Les anciens modèles, dont les Qwen3.5 2B et 9B, ne sont plus proposés. Ils restent lisibles, installables et utilisables sur les postes qui les ont déjà : aucun poids n'est supprimé. Les trois modes de réflexion gardent leur correspondance : rapide sans réflexion, équilibré en réflexion courte, approfondi en réflexion longue. Voir [Assistant-Modeles-Generation.md](Assistant-Modeles-Generation.md) et le [cahier du lot A](chantier-5.9/LOT-A-CATALOGUE.md).

## Reclasseur des sources, désactivé par défaut

Le reclasseur `bge-reranker-v2-m3`, sous licence Apache 2.0, s'installe à la demande dans Réglages › Assistant. Il demande BGE-M3 et le moteur résident. La case « Reclasser les souvenirs, tickets et documents » est décochée par défaut ; installer les poids ne la coche pas.

Une fois activé, il reclasse les dix premiers candidats d'une recherche de tickets ou de documents, et les souvenirs KBZA :

- les tickets qui contiennent exactement ce que le message nomme restent en tête ;
- au moindre problème (moteur indisponible, délai dépassé, scores inutilisables, poids retirés), la recherche reprend son ordre habituel, sans approximation ;
- la réponse indique « Reclasseur · Ordre des sources », ou la raison du repli.

**Aucun gain de justesse n'est encore mesuré.** Le banc compare les réponses avec et sans reclassement ; l'activation par défaut attend cette mesure sur un vrai poste. Voir le [cahier du lot R](chantier-5.9/LOT-R-RECLASSEUR.md).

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

Le noyau embarqué passe du commit `01dd068` au commit `eb47675`. Les changements concernent l'hôte Antigravity ; l'application ne change pas de comportement.

## État de qualification

- **Qualification publique Windows :** run 48831076534 sur `ab14460`, 16 jobs verts. Le job des interfaces WebView est passé à la seconde tentative, après un runner lent (voir le cahier du lot F). Le job des packs est sauté, car la CI publique ne peut pas construire les packs : ils embarquent le noyau KBZA, dont la redistribution publique n'est pas accordée.
- **Numéro 5.9.0 et fusion :** run 48882457942 sur `f904e80`, 16 jobs verts dès la première tentative. Ce commit ajoute au code qualifié le numéro 5.9.0, la porte de qualification réparée et une correction du contrôle FAQ Utilisateur (cahier du lot F). `main` a été avancé sur ce commit : la porte a reconnu ce run et n'a pas relancé la qualification (run 48889338128, 14 s). Ces notes sont mises à jour ensuite, sans changer de code.
- **Vrais modèles (lot C) :** la qualification complète éprouve désormais le mini avec ses vrais poids, à la place du Qwen3.5-2B, qui sort de la gamme. Le moyen est éprouvé à part, comme diagnostic de ses poids. Les mesures sont dans la section suivante.
- **Non vérifié :**
  - les packs 5.9 avec le vrai noyau KBZA (qualification privée) ;
  - le grand modèle, trop lourd pour un runner ;
  - un vrai poste de 32 Go ;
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

## Reste avant publication

1. Construire et qualifier les packs 5.9 dans la qualification privée, avec le vrai noyau KBZA.
2. Mesurer sur un PC de 32 Go : le grand modèle (mémoire et délais), le gain du reclasseur, `passagesMs` et BGE.
3. Régler les modes de réflexion d'après ces mesures.
4. Prévoir les cartes NVIDIA, avec un composant CUDA téléchargé à la demande. Il faut un emplacement de téléchargement : les releases d'un dépôt privé ne sont pas téléchargeables sans compte.
5. Choisir le modèle du pack livré. Il reste le Qwen3.5-2B (`build-tools/relais_pack.py`) : le lot C n'a changé que la CI.
6. Décider de la publication.

## Dépôt privé depuis le 11 décembre 2026

Le dépôt est repassé en privé le 11 décembre 2026, à la demande de David, une fois la 5.9 intégrée et qualifiée. Le soir même, avec son accord, il a été rendu public environ deux heures, le temps de qualifier la fusion dans `main`, puis remis en privé.

- La mise à jour des postes n'est pas touchée : elle passe par un dossier partagé (`SharedUpdateFolder`), pas par GitHub.
- Les releases et leurs fichiers ne sont plus téléchargeables sans compte autorisé.
- Les liens vers le dépôt dans la documentation ne s'ouvrent plus sans compte.
- L'agent utilisateur des tuiles OpenStreetMap donne l'adresse du dépôt comme contact. La politique d'OpenStreetMap demande un contact joignable : il faudra une autre adresse.
- La CI ne démarre plus. En privé, GitHub refuse les jobs : « recent account payments have failed or your spending limit needs to be increased ». Avant un run, il faut relever la limite de dépense des Actions ou rendre le dépôt public le temps du run. Une qualification complète consomme environ 420 minutes de quota : à peu près 205 minutes Windows, qui comptent double, et 10 minutes Linux.
