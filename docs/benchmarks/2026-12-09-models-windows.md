# Essais réels Windows : Qwen3.5-9B, OpenCode et BGE

**Le profil 9B retenu est confirmé sur le corpus Windows : réflexion désactivée, température 0,3, top-p 0,9 et pénalité de présence nulle.** Il réussit les six questions synthétiques à froid puis à chaud. OpenCode, l’analyse documentaire et BGE ont aussi été exécutés avec leurs vrais composants Windows. Ces résultats qualifient ce corpus et ces parcours ; ils ne remplacent pas la qualification du noyau KBZA privé ni celle du poste et du serveur GLPI de l’utilisateur.

## Provenance et conditions

Exécution du 9 décembre 2026, [run GitHub Actions 48230313322](https://github.com/M4D135/GLPI-Pilot/actions/runs/48230313322), tentative 1, source `a8195c64aa7c4693e2e7acde281448e3f2420639`. Le job se termine avec succès, y compris la vérification des processus restants.

Ces mesures portent sur ce source exact. Elles n’exécutent pas le parcours OpenCode Utilisateur ajouté ultérieurement dans `d0cd8cd2c99825f01df16f0be57ab0771a55eccf`, ni le candidat instrumenté `368e9be5c107fe06c54f443d7fd4e2d6e60bc4b5`. Les contrats de ces parcours et leur qualification native sont suivis séparément. L’[échec de préparation KBZA dans le pack d0cd8cd et le diagnostic ajouté](2026-12-09-kbza-preparation-diagnostic.md) ne changent pas les résultats historiques présentés ici ; ce diagnostic ciblé ne qualifie pas un pack de livraison.

L’hôte est Windows Server 2025, build 26100, avec quatre processeurs logiques et 17 174 360 064 octets de mémoire physique annoncés, soit environ 16 Gio. Le runtime CPU Windows llama.cpp b13077, les poids Qwen3.5-9B Q4_K_M, BGE-M3 Q4_K_M et OpenCode 2.4.2 sont les entrées épinglées du candidat. L’ABI native a été contrôlée avant les essais. Aucun poids de chat et aucune source KBZA privée ne sont inclus dans les artefacts de résultats.

L’archive de preuves GitHub porte l’identifiant `16250775388` et le SHA-256 `9f4fbab99c889300da073170d23c092e111ea50a937d220790475e554b5d4116`. Le [rapport de génération complet](2026-12-09-generation-9b-windows.json) conserve les réponses et mesures de chaque passage ; les [reçus des contrôles intégrés](2026-12-09-models-windows-evidence.json) conservent le matériel, les paramètres, les quatre résultats OpenCode, le résultat documentaire et le nettoyage.

## Génération : 24 passages, six questions distinctes

Le sweep compare deux profils sans réflexion. Chacun rejoue les six mêmes questions à froid puis à chaud, avec seed 42 ; les douze résultats d’un profil ne représentent donc pas douze questions indépendantes. Le corpus vérifie une valeur exacte, une version actuelle, l’absence d’information, une contradiction, une instruction hostile dans une source et une valeur documentaire. La validation porte sur la source, la citation et le résultat attendu, au-delà de la seule validité JSON.

| Profil sans réflexion | Température | Top-p | Présence | Résultats conformes | Première réponse utile à chaud, p50 au rang | Temps total P90, froid et chaud |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Référence officielle | 0,7 | 0,8 | 1,5 | 10 / 12 | 10,28 s | 24,09 s |
| Défaut retenu, orienté extraction | 0,3 | 0,9 | 0 | **12 / 12** | **10,47 s** | **23,49 s** |

Les autres paramètres sont top-k 20, min-p 0 et pénalité de répétition 1. Les 24 générations prennent 417,483 secondes au total, soit environ 6 minutes et 57 secondes, hors préparation des outils et téléchargement. Toutes les requêtes chaudes réutilisent effectivement le moteur résident.

Le champ historique `medianWarmUsefulMs` du JSON utilise un percentile au rang, sans interpolation. Les six temps chauds du profil retenu sont 4 766,9 ; 6 374,6 ; 10 465,5 ; 12 698,1 ; 13 157,3 et 13 656,2 ms. Le p50 enregistré vaut donc 10 465,5 ms ; la médiane conventionnelle, moyenne des deux valeurs centrales, vaut **11 581,8 ms**, soit **11,58 s**. Le tableau respecte la convention du rapport brut, dont les octets sont conservés.

Le pic du processus mesuré pour le défaut retenu est de 8 300 306 432 octets, soit environ 7,73 Gio. Ce chiffre n’inclut pas tout Windows, GLPI-AIPilot, BGE et OpenCode ; il ne constitue pas à lui seul une recommandation de RAM pour le poste.

Les deux essais d’annulation se terminent et leur réponse de reprise est conforme. Pour le profil retenu, le retour après la demande d’arrêt prend 10,5 ms dans ce banc. Cela ne mesure pas l’arrêt d’une requête GLPI distante ou d’une recherche complète.

Les modes de réflexion légère, haute et très haute n’ont pas été mesurés dans ce run Windows. Le [sweep Linux](2026-12-09-generation-9b-linux.md) mesure séparément le mode léger. Aucun résultat du 9B n’est attribué à Qwen4.

## OpenCode avec le vrai serveur 9B

Les quatre questions existantes du harnais utilisent OpenCode réel, le serveur llama.cpp Windows et les poids 9B vérifiés. Le profil capturé est le même défaut de production, avec la seed normale de production. Les outils métier répondent sur des données synthétiques contrôlées.

| Question du harnais | Appels d’outils | Temps total | Verdict |
| --- | ---: | ---: | --- |
| 1 | 0 | 4,30 s | Conforme. |
| 2 | 4 | 61,88 s | Conforme. |
| 3 | 1 | 18,03 s | Conforme. |
| 4 | 0 | 7,84 s | Conforme. |

Les quatre questions sont terminées sans arrêt d’erreur, sans reprise automatique et sans refus d’outil. Les outils propres au harnais restent actifs et le nettoyage réussit. Le délai de la première sortie du harnais ne doit pas être confondu avec celui d’une réponse finale vérifiée : la question nécessitant quatre appels prend ici environ une minute au total.

Ce test ne démontre pas à lui seul la recherche dans les 180 000 tickets réels, les droits d’une installation GLPI particulière ou l’exploration KBZA de conversations. Ces parcours ont leurs contrôles distincts.

## Analyse documentaire et BGE

L’analyse réelle au 9B prend 38,586 secondes et produit une note dont la citation est vérifiée contre l’original. BGE prépare trois vecteurs de 1 024 dimensions en 1,024 seconde. Pour la question synthétique, la similarité du passage attendu vaut 0,6280, contre 0,4505 pour le distracteur ; le bon passage est effectivement retrouvé.

Le bilan final ne relève aucun processus de qualification restant. Les résultats établissent le fonctionnement de cette analyse, de cet embedding et de cette recherche sous Windows. Ils ne constituent pas une mesure générale de pertinence documentaire sur tous les formats et tous les sujets, ni une qualification du pack KBZA complet.
