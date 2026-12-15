# Banc GLPI-Pilot · jeu fictif B

Voir [RELEVE.md](RELEVE.md) pour les décisions, les limites, les mesures et la suite sur le Mac. Utiliser cette version des outils ensemble dans un dossier neuf. Elle corrige la première archive du juge du 15 décembre.

## 1. Localiser et vérifier les deux passages

Python 3.9 ou plus récent, bibliothèque standard uniquement. Depuis le dossier de ce fichier, remplacer les chemins par ceux des dossiers de travail existants. Utiliser un répertoire de sortie privé et dédié hors du dépôt.

```sh
python3 -B -m unittest -v test_reperer test_juge
python3 -B reperer.py --repo /chemin/GLPI-Pilot /chemin/essais-B
```

La commande fonctionne avec le seul dépôt ou un ou plusieurs dossiers de test. Elle ne lance ni réseau ni modèle. Les chemins Git indiquent les objets trouvés et leur filiation. Une valeur nulle indique une information indisponible ou une filiation indéterminée. `modifie` inclut les fichiers non suivis et ignore les sous-modules. La commande évite les liens symboliques. Sur macOS, donner les chemins physiques.

Le repérage recherche les sorties JSON ou JSONL locales jusqu’à 64 Mio, d’après le nom du dossier ou du fichier puis la présence des questions ou des identifiants B. Les noms indiquant des données privées et les séries réelles sont exclus. Un dossier nommé `essais-B` permet aussi la découverte de fichiers génériques. Certains exports bruts du jeu fictif peuvent donc lui échapper. Il affiche seulement les métadonnées et les chemins relatifs des candidats. Garder ce résultat local.

« complète » indique une couverture possible des 144 questions. Contrôler les doublons de texte résolus par position (`par_ordre`), le nombre de cartes documentées et la présence des questions. Vérifier la provenance avec les commandes et manifests d’origine. Une ressemblance de nom ne prouve ni la version ni le caractère fictif.

## 2. Construire les lots de relecture

```sh
python3 -B juge_b.py preparer /essais-B/d70cdf0.jsonl /essais-B/6ebb327.jsonl /travail/comparaison
```

Le premier fichier est la référence et le second le candidat. Utiliser des fichiers entièrement fictifs. Le code vérifie questions et numéros et enlève les métadonnées. Les réponses et les extraits restent du texte libre. Les relire localement avant tout partage. Les données réelles N, D, U, M et les journaux privés restent sur le Spark.

Donner 144 objets UTF-8, un par ligne ou en tableau JSON. Exemple rédigé pour illustrer le format.

```json
{"id":"B02-06","question":"Quel dossier encore ouvert parle de scans vides sur deux supports amovibles juste avant la fin de l’enregistrement ?","reponse":"Le 218 est en attente. Le défaut a été reproduit sur les deux clés.","cartes":["218"],"citations":[{"ticket":"218","section":"Suivi","texte":"Même constat sur les deux clés."}]}
```

- `id` ou `questionId` en majuscules ou minuscules. Texte original, réponse affichée et toutes les cartes. Une liste vide signifie absence constatée de carte. Si une liste manque, retrouver la preuve. Ne pas la déduire des candidats.
- Les éléments de `cartes` peuvent aussi contenir `ticket`, `titre`, `texte`, `section` et `passages`. Joindre les citations dans leur ordre réel. Une citation seule n’ajoute aucune carte au décompte.
- Journal d’essai fictif `glpi-aipilot-journal/1` accepté avec début et fin, réponse contenant `sources` et `similar`. Faute d’identifiant B, l’import exige les numéros originaux 1 à 144 dans l’ordre canonique, le texte exact à l’espacement près et des identifiants de conversation reliant les relances à leurs parents. Sans cette preuve, récupérer les vrais identifiants dans le protocole d’origine.
- Journal complet du banc local avec `reponseComplete`, `sourcesCompletes` et `listed` ou `cartes`. Les sources associées à des tickets et les incidents constituent les cartes du banc. Le lecteur ajoute également `cartesProches` lorsqu’il est présent. Une liste explicite `cartes` fait autorité et doit inclure toutes les cartes visibles. Préférer les sorties complètes si les cartes proches manquent. Le score de présence dans ce lecteur peut différer de `ticketAttendu` du logiciel, qui exclut les cartes simplement voisines du score natif.
- Une carte inconnue, un cas en erreur ou ignoré, une référence de relance fausse ou un doublon arrête la préparation. Consigner ces anomalies. Ne jamais les corriger dans les sorties historiques.

La clé de correspondance et les empreintes restent dans `cle-privee.json`. Si des traces sont disponibles, `parcours-locaux.json` donne seulement des positions, tailles de listes et avis. Une position nulle signifie que le ticket n’apparaît pas dans la liste enregistrée. Des listes peuvent être tronquées.

## 3. Juger à l’aveugle

Le programme répartit les 288 réponses dans 48 lots de six. Pour chaque paire, une réponse est tirée au hasard de chaque côté. Les deux versions d’un cas sont séparées. Chaque relance reçoit la réponse de sa propre version. La consigne fournie est nouvelle. Si la consigne historique réapparaît, comparer les critères et documenter toute différence avant de choisir le protocole commun. Refaire les deux passages de jugement si la consigne change.

**Avec Claude Code ou un autre juge indépendant** confier à chaque contexte vierge uniquement le contenu d’un fichier `aveugle/lot-NN.json`. Un juge ayant vu les scores ne doit pas connaître la correspondance des versions. Le ZIP `lots-B-aveugles.zip` regroupe uniquement ces lots. Le juge suit le champ `consigne` et rend un seul objet JSON, sans Markdown. Déposer ses réponses dans `avis/` sous les mêmes noms. Consigner séparément le modèle, la date et la consigne. Les avis importés ne sont pas authentifiés par le programme.

```sh
python3 -B juge_b.py bilan /travail/comparaison
```

**Avec Codex CLI** la commande ci-dessous envoie les lots fictifs au modèle choisi via le CLI installé. Vérifier au préalable le caractère inventé de tout le contenu. Choisir un modèle disponible sur le compte. Un premier lot sert de contrôle. Les lots déjà validés sont conservés à la reprise.

```sh
python3 -B juge_b.py codex-fictif /travail/comparaison --modele MODELE_DISPONIBLE --un-lot
python3 -B juge_b.py codex-fictif /travail/comparaison --modele MODELE_DISPONIBLE
```

En cas de refus avant tout avis valide, on peut changer de modèle. Après un premier avis valide, conserver le même modèle ou recréer les deux côtés dans un dossier neuf. Les empreintes par lot permettent de détecter un mélange accidentel d’avis manuels et automatiques. Le modèle enregistré est celui demandé. L’outil ne certifie pas l’identité du serveur.

## 4. Lire les résultats

Les 48 lots et 288 avis complets sont nécessaires. Le bilan privé ne déclenche aucune publication. Un code de sortie nul signifie que le calcul est terminé, sans préjuger de la qualité du candidat.

| Champ de bilan.json | Interprétation |
|---|---|
| attendus, abstentions | Présence de la carte attendue sur 120 cas et absence de carte sur les 24 autres |
| respect_attendu | Somme des deux comptes bruts sur 144 |
| bonnes | Attente respectée, aucune carte interdite, fidélité, pertinence, complétude, aucun doute ni conflit du référentiel |
| pertes, gains | Changements de verdict qualitatif par question |
| pertes_attendus, gains_attendus | Disparitions et gains concernant la carte ou l’abstention |
| divergences_identiques | Avis différents sur un même contenu |
| a_revoir | Pertes, divergences, incertitudes, conflits et cas candidats non validés |

B08-05 reste dans le score brut. Dans la grille de relève, elle reste en arbitrage même si le juge oublie le conflit. Le maximum qualitatif est donc provisoirement de 143 bonnes sur 144. Les réponses brutes du juge sont conservées. Une erreur de fidélité demande une qualification du motif avant de la compter comme une invention.

## 5. Si un nouveau passage devient nécessaire

```sh
python3 -B juge_b.py rejeu /travail/questions-B.json
```

Le fichier `glpi-aipilot-banc-questions/1` contient 144 questions, 120 attentes de numéro et 24 observations sans critère de numéro. Les identifiants sont en minuscules. Les 12 relances suivent leur parent. Les 24 abstentions sont vérifiées par la relecture. L’outil ne charge ni bibliothèque ni modèle. Utiliser une bibliothèque de test isolée contenant exactement les 288 fiches du référentiel. Si le protocole historique était différent, nommer les nouveaux passages séparément et rejouer les deux versions. Ne pas substituer ces mesures aux originales.
