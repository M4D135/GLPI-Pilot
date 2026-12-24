# Modèles et réglages de GLPI-Pilot 6.0

État au 22 décembre 2026. « Mesuré » veut dire : par nous, sur une machine à nous. « Publié » veut dire : par d'autres, pas encore vérifié ici. « Calculé » : déduit de l'en-tête du fichier ou du code.

## Quel modèle pour quelle machine

| Machine | Modèle conseillé | À comparer ensuite (« à l'essai ») | Pourquoi |
|---|---|---|---|
| **Portable 32 Go sans carte graphique** | Qwen4-35B-A3B GSQ-RCO IQ3_XXS, déjà conseillé par la 5.9.22. Il se télécharge (37,3 Go) : le pack ne contient que le 4B distillé | 1. Qwen4 IQ3_S ; 2. UD-IQ2_M ; 3. Gemma 4 26B QAT | Mesuré sur un Core Ultra 5 325 : 237 tokens par seconde en lecture et 21 en écriture sur la puce, contre 52 et 14 sur le processeur. |
| **32 Go, beaucoup d'applications ouvertes** | IQ3_XXS puis IQ2_XXS d'Openference, selon la mémoire libre | Qwen4 IQ2_S, UD-IQ2_M | Moins de mémoire prise. La qualité des quatre reste à comparer. |
| **16 Go** | 9B distillé si 9,2 Gio sont libres, sinon 4B distillé | Gemma 4 12B QAT et E4B QAT | Le 9B écrit à 11,9 tokens par seconde sur le portable de 32 Go. Il n'a pas été mesuré sur un vrai poste de 16 Go. |
| **8 Go** | 4B distillé, ou la recherche sans modèle | aucun | Calculé. |
| **Carte NVIDIA, 8 à 32 Go** | le même que pour la mémoire du poste | Qwen4 IQ3_S ; IQ2_S pour une carte de 16 Go | Vulkan est la voie par défaut. Rien n'est mesuré sur une carte. |

Aucun modèle conseillé n'a changé : il faudrait une mesure à nous. Les six modèles à l'essai se choisissent à la main dans les réglages. L'application ne les conseille jamais et ne les prend jamais d'elle-même.

## Les six modèles à l'essai

Dépôt, révision, taille et empreinte ont été relus le 22 décembre 2026 dans les dépôts publics, sans télécharger les poids. Aucun n'a encore tourné chez nous. La mémoire est une estimation.

| Modèle | À télécharger | Mémoire | Ce qu'on en attend | Ce qui inquiète |
|---|---:|---:|---|---|
| Qwen4 GSQ-RCO IQ3_S | 38,4 Go | 17,5 Gio | Publié : il suit 4 ordres cachés sur 128, contre 52 pour IQ3_XXS | 1 Gio de plus que GSQ-RCO IQ3_XXS |
| Qwen4 GSQ-RCO IQ2_S | 35,1 Go | 14,5 Gio | Publié : 1 ordre caché suivi sur 128. Il tient entier sur une carte de 16 Go (calculé) | Plus compressé |
| Qwen4 UD-IQ2_M (Unsloth) | 26,6 Go | 16,1 Gio | Une table deux fois plus légère sur le disque | Aucun essai d'ordre caché publié |
| Gemma 4 26B A4B QAT | 14,4 Go | 15,2 Gio | Les meilleures preuves publiques en français | Faites sur une autre version du fichier ; texte abîmé signalé sur une puce AMD |
| Gemma 4 12B QAT | 7 Go | 8,2 Gio | Rival du 9B | Lent sur un processeur |
| Gemma 4 E4B QAT | 5,2 Go | 5,8 Gio | Rival du 4B | Aucune comparaison publiée avec un 9B en français |

Les Qwen4 IQ3_S et IQ2_S lisent la même table de 21,8 Go que GSQ-RCO IQ3_XXS (même empreinte). Si elle est déjà sur le poste, l'application la recopie : il ne reste à télécharger que 16,6 Go ou 13,4 Go. Chaque modèle garde sa copie, et la place sur le disque est donc prise à chaque fois.

Pour une carte de 16 Go, Qwen3.8-27B UD-IQ3_XXS tiendrait lui aussi entier (calculé). L'application sait encore le lire, mais ne le propose plus au téléchargement. Ce serait le premier rival à mesurer sur NVIDIA.

## Ce que fait le moteur

- **Mémoire de la puce.** L'application lit l'en-tête du fichier. Elle ne compte ni la partie qui prédit plusieurs mots, ni la table lue sur le disque, et compte la table des mots à l'ordinateur. Avant, un modèle qui tenait pouvait passer au processeur.
- **Puce non employée.** Les réglages disent pourquoi : mémoire nécessaire et mémoire libre, puce trop lente, démarrage impossible ou arrêt. Le processeur répond aussitôt.
- **Carte trop petite pour le modèle entier.** Les couches restent sur la carte ; les experts des premières couches vont dans la mémoire de l'ordinateur, juste assez pour que le reste tienne, avec 1 Gio de réserve et la place de la recherche.
- **CUDA.** L'attention flash est coupée : avec elle et de petits lots, llama.cpp s'arrête au-delà d'environ 2 000 tokens (ticket public 33871). Sur une puce ou une carte, les lots passent de 256 à 512 et les micro-lots de 128 à 512.
- **Réponses directes.** Température 0,3, sans pénalité de présence, pour tous les modèles proposés. Publié : les mots d'une autre langue passent de 49,4 % à 36,7 % des réponses entre 0,7 et 0,3, sur quinze langues. L'effet en français n'est pas mesuré ici.
- **Lettres du français.** Un texte écrit ne peut contenir que des caractères latins, des chiffres, la ponctuation et quelques signes courants, quel que soit le modèle. Une traduction, ou un texte donné dans un autre alphabet, échappe à cette règle.
- **Fils.** Sept sur huit cœurs non partagés : 13 % de lecture en plus que quatre (mesuré). Quatre au plus quand la puce calcule.
- **Première question.** `relais.warm` charge le modèle et lit les consignes à l'ouverture de la page. Mesuré : la toute première lecture sur la puce prend 3,5 s, les suivantes 1,6 s.
- **Conseil de modèle.** La mémoire du modèle déjà chargé n'est plus comptée contre lui.

## Comment départager deux modèles

```
RelaisExamRun --coeur --double --modele gemma-4-26b-a4b --sortie rival/double.json
RelaisExamRun --coeur --double --sortie temoin/double.json
RelaisExamRun --bilan rival --temoin temoin
```

Le jeu double pose 48 messages, avec leurs bons tickets puis sans. Bonne décision : le bon cas nommé en premier, ou aucun cas affirmé quand il n'y en a pas. Un cas « proche, à comparer » n'est pas un cas affirmé. `--reserve` pose les 48 autres messages, gardés pour confirmer. La note de l'examen ne change pas.

## Ce qui reste à mesurer

1. Les six modèles à l'essai sur le portable : bonnes décisions, vitesse, mémoire.
2. La température 0,3 contre 0,7, en français, sur nos questions.
3. Une carte NVIDIA : couches d'experts, Vulkan contre CUDA.
4. Le 9B sur un vrai poste de 16 Go.
