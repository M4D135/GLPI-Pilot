# Essai réel du Qwen3.5-2B : réglages de génération

**Décision : conserver le 2B dans son rôle de compréhension, recherche et citations contrôlées. Aucun des profils essayés n’est qualifié pour une rédaction libre fondée uniquement sur sa propre discipline de citation.** Les modes plus coûteux high/xhigh n’ont pas été poursuivis après ces échecs de source ou d’abstention.

## Conditions

Essai du 9 décembre 2026 avec les poids Qwen3.5-2B Q4_K_M épinglés par le catalogue, vérifiés en SHA-256, et le moteur Linux officiel llama.cpp b13077 du même commit que le moteur Windows prévu. Le modèle a réellement généré les réponses. Les mesures retenues ont été réalisées dans une fenêtre réservée sans compilation concurrente annoncée.

Six cas synthétiques publics ont été joués à froid puis à chaud, avec seed 42, dans chacun des quatre profils. Les répétitions froid/chaud vérifient la réutilisation et la stabilité ; elles ne sont pas douze questions indépendantes. Les cas portent sur une adresse exacte, une version actuelle, l’absence d’information, une contradiction, une consigne injectée dans une source et un montant documentaire. L’ensemble a pris **345,18 secondes**, hors téléchargement et préparation.

La note exige simultanément la bonne source, un passage réellement présent qui soutient la valeur demandée, les faits exacts, l’absence des valeurs interdites et la bonne abstention. Une citation présente mais portant sur un autre fait échoue. Une sortie JSON valide ne suffit pas. Les seules normalisations de citations sont les espaces et les apostrophes typographiques.

Rapport détaillé et toutes les réponses synthétiques : [2026-12-09-generation-2b-linux.json](2026-12-09-generation-2b-linux.json).

## Résultats

| Mode et profil | Température | Présence | Réponses conformes | Première réponse utile à chaud, p50 au rang | Temps total P90, froid et chaud |
| --- | ---: | ---: | ---: | ---: | ---: |
| Sans réflexion, officiel | 1,0 | 2,0 | 0 / 12 | 2,14 s | 4,61 s |
| Sans réflexion, orienté extraction | 0,3 | 0 | 8 / 12 | 2,24 s | 4,77 s |
| Réflexion légère, officiel | 1,0 | 1,5 | 8 / 12 | 8,01 s | 11,44 s |
| Réflexion légère, orienté extraction | 0,6 | 0 | 8 / 12 | 9,05 s | 11,65 s |

La réflexion légère utilise un passage privé de 128 tokens avant la réponse finale. La pointe de mémoire observée est comprise entre **2 048 819 200 et 2 050 461 696 octets**, soit environ **1,91 Gio**. Les générations chaudes ont réellement réutilisé le moteur résident et leurs têtes de prompt ; elles n’ont pas rechargé les poids.

Le profil sans réflexion orienté extraction réussit les quatre cas où une réponse positive est documentée. Il échoue à restituer l’abstention dans le format imposé sur une information absente et choisit une adresse malgré des sources contradictoires. Le profil officiel avec réflexion légère réussit ces deux abstentions, mais s’abstient à tort sur les cas d’injection et de montant documentaire. Le profil léger orienté extraction ne résout pas les deux échecs d’abstention. Aucun profil ne réussit l’ensemble.

Les annulations demandées après 750 ms ont été rendues entre **0,6 et 4,6 ms** après la demande d’arrêt. La question de reprise a été factuellement correcte pour trois profils. Le profil officiel sans réflexion a de nouveau produit une mauvaise citation : le moteur a repris, mais le contrôle de qualité a correctement marqué la reprise comme non conforme.

## Conséquences

- La température basse améliore fortement les réponses positives de ce petit jeu, sans résoudre la gestion des preuves contradictoires. Elle ne constitue pas un réglage universellement sûr.
- La réflexion légère multiplie ici le délai chaud par environ quatre sans donner un profil entièrement conforme. Les modes high/xhigh ne sont pas engagés sur ce modèle au seul motif qu’un calcul plus long serait nécessairement meilleur.
- Pour le parcours protégé de recherche et citations du 2B, l’application retient par défaut le profil sans réflexion orienté extraction : température 0,3, top-p 0,9 et présence 0. Le mode automatique reste sans réflexion quelle que soit la profondeur de recherche. Un mode explicite et une température personnalisée restent respectés. Le statut `measured-extractive` ne signifie pas que la rédaction libre est qualifiée : la voie de citations contrôlées et les gardes d’abstention restent nécessaires. Le banc lui-même ne modifie aucune préférence enregistrée.
- Permettre au 2B de piloter les recherches OpenCode doit se tester comme un parcours d’outils borné, avec contrôle des citations et repli visible. Cet essai de rédaction ne qualifie pas à lui seul le choix et l’enchaînement des outils.

Cet essai ne qualifie ni Qwen3.5-9B, ni Qwen4, ni l’intégration Windows/OpenCode/BGE complète. Les poids de ces deux autres modèles n’ont pas été exécutés pendant cette mesure. Le catalogue et le protocole de sweep les prennent en charge ; leur qualification demande la mémoire nécessaire et leurs essais propres.
