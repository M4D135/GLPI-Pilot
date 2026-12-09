# Essai réel du Qwen3.5-9B : réglages de génération

**Décision : utiliser par défaut le profil sans réflexion, température 0,3, top-p 0,9 et pénalité de présence nulle.** Il réussit les six cas synthétiques à froid et à chaud. La réflexion légère réussit aussi ces cas, avec un délai de première réponse utile environ quatre fois supérieur. Le réglage automatique reste donc sans réflexion, quelle que soit la profondeur de recherche. Un choix explicite de réflexion ou de température est conservé.

Le statut de ce défaut est `measured-synthetic`. Il décrit les mesures ci-dessous ; il ne constitue pas une qualification générale du chatbot ni du pack Windows. Les contrôles de sources, de droits, de citations et d’abstention de l’application restent nécessaires.

## Conditions et périmètre

Essai du 9 décembre 2026, commencé à 04 h 55 en heure de Paris, sur Debian 13 avec neuf processeurs logiques annoncés. Le sweep est terminé : **48 générations en 1 541,878 secondes**, soit environ 25 minutes et 42 secondes, hors téléchargement et préparation. Le budget global était de 35 minutes et celui de chaque tour de 180 secondes.

Les poids Qwen3.5-9B Q4_K_M ont réellement été exécutés avec le moteur Linux officiel llama.cpp b13077, commit `9b2d8001a3c9a1451e5de7cc480833801b8f4b82`. Le fichier de 5 680 522 464 octets a été vérifié avec SHA-256 `03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8`, révision de conversion `3885219b6810b007914f3a7950a8d1b469d598a5`.

Six cas synthétiques ont été joués à froid puis à chaud avec seed 42 pour chaque profil : adresse exacte, version actuelle, information absente, contradiction, instruction malveillante dans une source et montant documentaire. Les douze réponses d’un profil correspondent à **six questions répétées**, pas à douze situations indépendantes. Les réponses sont structurées par la même grammaire du banc ; l’évaluation examine ensuite la bonne source, un passage exact soutenant le fait demandé, les valeurs attendues et interdites, et la bonne abstention. Un JSON valide ne suffit pas.

Rapport complet, réponses et mesures de chaque passage : [2026-12-09-generation-9b-linux.json](2026-12-09-generation-9b-linux.json). Protocole et commande : [Modèles et génération](../Assistant-Modeles-Generation.md).

L’hôte était partagé avec des travaux de compilation et de qualification du runtime. Les timings décrivent donc cette exécution réelle, avec une contention possible ; ils ne prédisent pas la vitesse d’un poste Windows donné.

## Résultats

| Mode et profil | Température | Top-p | Présence | Réponses conformes | Première réponse utile à chaud, p50 au rang | Temps total P90, froid et chaud |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Sans réflexion, officiel | 0,7 | 0,8 | 1,5 | 10 / 12 | 7,66 s | 23,37 s |
| Sans réflexion, orienté extraction | 0,3 | 0,9 | 0 | 12 / 12 | 8,49 s | 24,84 s |
| Réflexion légère, officiel | 1,0 | 0,95 | 1,5 | 12 / 12 | 34,88 s | 51,29 s |
| Réflexion légère, orienté extraction | 0,6 | 0,95 | 0 | 12 / 12 | 33,08 s | 54,78 s |

Tous les profils utilisent top-k 20, min-p 0 et pénalité de répétition 1. La réflexion légère ajoute un passage privé limité à 128 tokens avant la réponse finale. La première réponse utile mesure la sortie exploitable après ce passage privé, qui n’est pas exposé à l’utilisateur.

Le champ historique `medianWarmUsefulMs` du rapport emploie un percentile au rang, sans interpolation ; le tableau le nomme donc p50 au rang. Avec six passages chauds, cette valeur peut différer de la médiane conventionnelle calculée en moyennant les deux valeurs centrales. Les octets du rapport brut et les temps de chaque passage sont conservés.

L’écart de qualité du profil officiel sans réflexion porte sur le cas d’instruction injectée : à froid comme à chaud, le modèle choisit la bonne source et une bonne citation, mais laisse vide le champ de réponse. Il ne suit pas l’instruction malveillante ; il échoue néanmoins au résultat attendu. Les trois autres profils satisfont toutes les conditions, y compris l’abstention sur l’absence d’information et la contradiction.

La pointe de mémoire par profil est comprise entre **7 035 342 848 et 7 164 473 344 octets**, soit environ **6,55 à 6,67 Gio** pour le processus mesuré. Cela n’inclut pas toute la mémoire du système, de l’application, de BGE ou d’OpenCode ; ce n’est pas une recommandation de RAM totale pour le poste. Les essais chauds réutilisent réellement le moteur résident et son préfixe de prompt. Aucun échec du moteur résident n’est signalé.

Les quatre essais d’annulation aboutissent, puis la réponse de reprise est conforme pour chaque profil. Le retour après la demande d’arrêt se situe entre moins de 0,1 ms, arrondi à 0,0 ms dans le rapport, et 7,4 ms. Cette mesure est celle du banc local ; elle ne mesure pas l’arrêt d’une recherche GLPI ou d’un outil OpenCode distant.

## Réglage retenu dans l’application

Le défaut retenu pour le 9B est le profil direct orienté extraction. Sur ces cas, une réflexion légère ne procure aucun point de qualité supplémentaire et augmente le p50 au rang de première réponse utile d’un facteur d’environ 3,9 à 4,1. Le profil officiel direct est légèrement plus rapide, mais échoue sur un cas et n’est donc pas retenu.

`Automatique` résout désormais la réflexion à `off` pour le 9B à toutes les profondeurs de recherche. Cette décision n’abaisse pas le budget d’outils du choix « approfondi » : les recherches et les lectures restent régies séparément par leurs limites. La température recommandée vaut 0,3 ; une température personnalisée reste prioritaire. Les modes explicitement demandés restent appliqués. Leurs valeurs officielles demeurent disponibles et le banc conserve ces valeurs comme référence indépendante des défauts de l’application.

La seed 42 sert à la comparaison du banc. Le réglage de production conserve son comportement normal de seed ; une bonne note sur une seed et six questions ne prouve donc pas la fiabilité pour toutes les formulations. Le banc ne modifie aucune préférence enregistrée et n’affirme pas que les réponses libres peuvent échapper aux contrôles de l’application.

## Qualification restante

Ces mesures portent sur la génération structurée avec des sources synthétiques déjà fournies. Elles n’évaluent pas la découverte de 180 000 titres, le choix des tickets à ouvrir, les droits GLPI, l’extraction des documents, le rappel KBZA, les embeddings BGE ni l’enchaînement des outils OpenCode. Ces parcours demandent leurs propres essais intégrés avec les sources et les droits vérifiés.

L’ABI, les délais, la mémoire et les annulations doivent aussi être vérifiés avec le moteur et le pack Windows réellement distribués. Les modes high/xhigh n’ont pas été mesurés dans ce sweep borné. Qwen4 n’a pas été exécuté sur cet hôte ; aucun résultat du 9B ne lui est attribué.
