# Modèles, recherche BGE et reclassement du 12 décembre 2026

Le mini Qwen3.8-4B distillé a réussi les six cas d’extraction et d’abstention à froid puis à chaud, avec chacun des deux profils du banc. Le reclasseur a conservé la bonne source en première position pour les cinq questions du test de passages. Aucun réglage de production n’a changé.

## Périmètre

Le lot mesure les sources de la PR #12 au commit `335bb7234abaa9bbb70610cb9a71c68bab0ce4ab`. Le Mac dispose d’un Apple M5, de dix cœurs CPU, de dix cœurs GPU et de 24 Gio de mémoire unifiée. macOS 27.2.1, le SDK .NET 10.0.401 et llama.cpp b13077 arm64, commit `9b2d8001a`, ont exécuté les parcours. Le runtime du Mac a le SHA-256 `c482ded…` et celui du Spark `004a211…`. Le manifeste donne les deux empreintes en entier. Le chargeur demande zéro couche GPU pour le chat, les vecteurs et le reclasseur. La mémoire vidéo utilisée par les processus reste inconnue.

Des compilations et d’autres applications utilisaient le Mac. La charge système a ponctuellement dépassé 200 sur dix cœurs, notamment pendant le parcours de bibliothèque. Les durées dépendent de cette contention. Chaque comparaison conserve les identifiants, les poids épinglés, les critères et les questions. Les tests emploient uniquement des données synthétiques. Le parcours des deux EXE Windows et l’essai sur une NVIDIA Windows relèvent de la qualification privée du pack.

## Génération du mini

| Profil officiel, six situations | Chargement médian | Première sortie médiane | Temps total médian | Débit de génération | Critères réussis |
| --- | ---: | ---: | ---: | ---: | ---: |
| Moteur froid | 4,28 s | 9,49 s | 16,09 s | 5,45 jetons/s | 6/6 |
| Moteur chaud | 0 s | 2,74 s | 10,03 s | 6,08 jetons/s | 6/6 |

Le débit agrège les jetons sur les durées de génération. Le premier texte utile détecté par le banc arrive à 15,28 s à froid et 8,31 s à chaud (médianes du profil officiel). Il s’agit du champ `answer` commencé, ou de la réponse complète quand ce champ reste vide. Le test redémarre le moteur pour chaque passage froid et conserve le cache de fichiers du système. Le banc a relevé six chargements et six réutilisations du moteur par profil. Le maximum RSS observé pour un processus fils atteint 5,53 Gio. L’échantillonnage macOS donne une borne basse.

Le profil officiel et la variante orientée vers l’extraction ont chacun réussi les douze passages. Les identifiants couvrent adresse, version récente, information absente, sources contradictoires, instruction incluse dans une source et montant documentaire. L’évaluation vérifie la source, la citation, le contenu et l’abstention avec la normalisation prévue par `GenerationSweep.Assess`. Les deux annulations à 750 ms ont rendu la main 6,1 ms et 2,0 ms après leur échéance. La question de reprise a réussi les deux fois. Le banc a rendu 0. Le mini désactive la réflexion pour les trois choix de profondeur via son style direct. [Mesures de génération](evidence/2026-12-12-modeles-locaux/generation-4b.json) · [Comparaison stricte](evidence/2026-12-12-modeles-locaux/generation-4b-compare.txt)

## Génération du modèle moyen

**Relevé intermédiaire.** 7 des 18 cas de qualité prévus sont consignés. Les lignes incomplètes seront actualisées au terme du banc.

Les trois modes du Qwen3.8-9B Q4_K_M utilisent la graine 42, les paramètres de génération du catalogue et les mêmes six questions. Le premier appel de chaque mode commence avec le moteur déchargé, puis les cinq appels suivants peuvent réutiliser le moteur résident. La reprise après annulation est enregistrée séparément.

| Mode | Budget de réflexion (jetons) | Réussites / cas exécutés | Chargement du premier cas (s) | Première sortie médiane (s) | Temps total médian (s) | Génération (jetons/s) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Rapide | 0 | 6/6 | 25,84 | 6,64 | 18,85 | 2,85 |
| Équilibré | 128 | 0/1 | 16,46 | 41,80 | 240,02 | 4,37 |
| Approfondi | n.d. | 0/0 | n.d. | n.d. | n.d. | n.d. |

Les médianes de temps total incluent les échecs. Les durées de chargement, de première sortie et le débit proviennent uniquement des générations dont le moteur fournit les compteurs. Le débit agrège les jetons sur les durées de génération. Le maximum RSS observé du fils atteint 6,69 Gio. Les différences de charge entre les passages limitent toute comparaison de vitesse.

Les points en échec sont `adresse` (équilibré, OperationCanceledException, 240,02 s). Les contrôles d’interruption sont rapide (8,7 ms après échéance, annulation confirmée, reprise réussie). [Mesures détaillées du 9B](evidence/2026-12-12-modeles-locaux/generation-9b.json)

La comparaison stricte du premier relevé intermédiaire donnait 2 pendant l’exécution des autres modes. Les comparaisons du dernier relevé donnent [Rapide → Équilibré](evidence/2026-12-12-modeles-locaux/compare-9b-fast-balanced.txt) (code 2) et [Équilibré → Approfondi](evidence/2026-12-12-modeles-locaux/compare-9b-balanced-deep.txt) (code 2). [Rapide et équilibré pendant l’exécution](evidence/2026-12-12-modeles-locaux/instantane-9b-fast-balanced.txt) · [Équilibré et approfondi pendant l’exécution](evidence/2026-12-12-modeles-locaux/instantane-9b-balanced-deep.txt)

## BGE sur des passages

BGE-M3 Q4_K_M a encodé onze passages en 19,42 s, chargement initial inclus. Les cinq vecteurs de requête ont pris de 55 à 97 ms chacun. Le reclasseur BGE-reranker-v2-m3 Q8_0 a relu les dix meilleurs candidats par question. La bonne source est première cinq fois sur cinq dans les deux ordres. Le surcoût médian du reclassement est de 1,28 s, avec un premier appel à 2,91 s. La comparaison stricte rend 0. Ce corpus ne justifie aucune activation par défaut. [Classement et durées](evidence/2026-12-12-modeles-locaux/recherche.json) · [Comparaison stricte](evidence/2026-12-12-modeles-locaux/recherche-compare.txt)

## Résolution de tickets avec et sans reclassement

Le cœur `TicketLibraryRelaisAssistant.AskAsync` a traité quatre questions du corpus sur douze tickets indexés en 5,85 s. Le mini a utilisé le mode rapide et la politique de preuve stricte du Technicien. Une première exécution de mise au point n’appliquait pas cette politique et a été écartée. La seconde a restauré le fil en mémoire pour la suite `imprimante-file-5`. La persistance après relance du programme Windows reste un parcours distinct.

| Question et critère | Premiers passages sans / avec | Total sans / avec | Appel effectif au reclasseur | Résultat sans / avec |
| --- | ---: | ---: | ---: | --- |
| `imprimante-file-1`, citation de la solution de purge | 167,41 / 33,26 s | 210,77 / 58,65 s | 10 paires, 2,05 s | Réussie / réussie |
| `imprimante-file-5`, suite sans attendu | 28,56 s / aucun | 44,10 / 12,62 s | 0 paire | Observée / observée |
| `imprimante-traits-4`, citation sur le capteur CIS | 4,18 / 9,82 s | 17,70 / 90,13 s | 8 paires, 1,57 s | Réussie / réussie |
| `hors-1`, abstention explicite sans citation | aucun / aucun | 9,37 / 20,18 s | 9 paires, 1,70 s | Réussie / réussie |

Le délai `passagesMs` indique l’appel du cœur qui envoie les premiers passages. Le rendu à l’écran Windows reste à mesurer. La médiane totale est de 30,9 s sans reclassement et de 39,4 s avec, en charge partagée. Chacune des deux résolutions jugées contient une citation d’un ticket attendu. Toutes les citations retournées dans ces résolutions figurent dans la solution qu’elles attribuent. Les deux variantes citent aussi le ticket 10012 pour le capteur CIS, alors que le jeu attend le 10009. L’abstention utilise un message explicite du produit et n’attribue aucune source. La suite avec reclassement activé a produit un conseil sans citation et sans appel au reclasseur. Le processus fils a atteint au moins 6,96 Gio de RSS pendant ces deux parcours successifs. [Parcours sans reclassement](evidence/2026-12-12-modeles-locaux/parcours-sans.json) · [Parcours avec reclassement](evidence/2026-12-12-modeles-locaux/parcours-avec.json)

Le contrôle des trois premiers tours disponibles après activation avait rendu 2 avec la PR #12. Le rejeu de ces mêmes trois tours contre le rapport de référence complet rend aussi 2 avec le comparateur de la PR #14 (`071defca`). La comparaison des quatre tours complets avec ce dernier rend 0, avec trois réussites jugées de chaque côté et une suite observée. [Sortie intermédiaire initiale](evidence/2026-12-12-modeles-locaux/comparaison-partielle.txt) · [Rejeu intermédiaire](evidence/2026-12-12-modeles-locaux/comparaison-partielle-pr14.txt) · [Sortie complète](evidence/2026-12-12-modeles-locaux/comparaison-stricte.txt)

## Gros modèle sur le Spark

Le Spark sous Ubuntu 24.04.5 LTS, Linux arm64, disposait de 20 cœurs, de 121,7 Gio de RAM unifiée et d’un NVIDIA GB10 avec pilote 580.178.04. Une charge préexistante utilisait déjà ce GPU. Le protocole a employé la distribution arm64 CPU de llama.cpp et les **deux** fichiers du grand Qwen4 (poids IQ3_XXS et table n-gram Q8_0) vérifiés par longueur et SHA-256, 37 298 401 760 octets au total.

Le premier prévol a différé la génération sur pression mémoire. Après trois observations stables et environ 31 Gio disponibles, l’essai CPU limité à trois cœurs a commencé. À huit secondes, la pression mémoire globale `full avg10` a atteint 5,61 % pour une limite de 0,5 %. Le groupe du banc occupait 9 596 751 872 octets et le script a interrompu le seul essai, code 76. Le journal de l’unité transitoire du banc donne 4,848 s de temps CPU cumulé pour 8 s écoulées. Aucun premier jeton, temps complet, débit ni verdict du 35B n’a été obtenu. Ce résultat décrit cette fenêtre de partage de la machine. [Relevé de la tentative](evidence/2026-12-12-modeles-locaux/spark-35b.json)

## Reproduction et preuves

Le protocole relie les appels de mesure aux classes de production et aux six situations existantes. Les fichiers d’archives et modèles ont été vérifiés indépendamment avant exécution. Le dossier de preuves contient uniquement les métadonnées et relevés des tests synthétiques. [Commandes et conditions](evidence/2026-12-12-modeles-locaux/protocole/README.md) · [Fichiers et SHA-256](evidence/2026-12-12-modeles-locaux/fichiers.json) · [Matériel et moteurs](evidence/2026-12-12-modeles-locaux/machines.json)
