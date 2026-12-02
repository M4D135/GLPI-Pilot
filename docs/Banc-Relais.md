# Banc d’essai de l’agent GLPI

Le banc d’essai rejoue une liste de questions dans GLPI en direct, sur votre poste, avec votre session. Il chronomètre chaque étape de l’agent, juge chaque réponse selon les critères écrits avec la question, puis produit un rapport. Ce rapport sert à comparer deux modèles, deux réglages ou deux versions, et à transmettre un diagnostic sans donner accès au poste.

Le banc lit seulement. Une question qui demande une modification, par exemple « Ferme le ticket #42 », est ignorée et signalée comme telle.

## Lancer un passage

1. Ouvrir **Agent GLPI** avec le profil Technicien ou Administrateur, puis **Passer en direct sur GLPI**.
2. Choisir le modèle dans **Modèle local** et le niveau dans **Raisonnement**. Le passage utilise ces deux réglages.
3. Ouvrir **Banc d’essai de l’agent**.
4. Choisir **Questions de démarrage** pour un premier passage, ou **Charger des questions…** pour votre propre fichier.
5. Cliquer sur **Lancer le banc**. Chaque question affiche son verdict et sa durée dès qu’elle est rejouée. **Interrompre le banc** arrête après la question en cours et écrit le rapport des questions déjà rejouées.
6. À la fin, **Copier le rapport à transmettre** place le rapport dans le presse-papiers. **Enregistrer le rapport…** l’écrit dans le fichier de votre choix.

Les dix questions de démarrage sont génériques : comptages par statut, recherche par titre, page suivante, liste des modules, recherche de solution, sujet absent. Elles ne supposent rien sur le contenu de vos tickets.

Un passage occupe la file des opérations question par question. Les autres écrans restent utilisables entre deux questions.

## Ce qui est écrit, et où

Chaque passage crée un dossier dans les données locales du poste :

`%LOCALAPPDATA%\GLPI-Pilot\Relais\banc\<date-heure>\`

| Fichier | Contenu | Usage |
| --- | --- | --- |
| `rapport-a-transmettre.json` | Verdicts, critères, durées par étape, outils et filtres choisis, compteurs de sources, nature de la réponse, cause des erreurs. | À transmettre pour analyse. |
| `rapport-a-transmettre.md` | Le même rapport en tableau lisible. | Lecture rapide. |
| `journal-complet-PRIVE.jsonl` | Une ligne par question avec la réponse complète, les sources, leurs textes et leurs liens. | Reste sur le poste. |
| `LISEZ-MOI.txt` | Rappel du rôle de chaque fichier. | |

Le rapport à transmettre ne contient **aucun texte lu dans GLPI** : ni réponse, ni titre de ticket, ni extrait, ni adresse du portail. L’installation y figure sous la forme d’une empreinte. Trois règles tiennent cette promesse :

- Le rapport reprend le texte de vos questions et leurs mots attendus, sauf pour les questions marquées `"confidentiel": true`.
- Les valeurs de filtre choisies par l’agent n’apparaissent que pour sa première décision dans une conversation neuve : à ce moment, il ne connaît que votre question. Pour les décisions suivantes et pour les questions enchaînées, l’agent a déjà lu GLPI ; le rapport écrit alors `masqué`, et le critère indique seulement `conforme`, `différent` ou `absent`. Les statuts, priorités et options de lecture restent visibles : ce sont des valeurs de liste fermée.
- Un message d’erreur n’apparaît que s’il fait partie des messages fixes de l’application, par exemple « Le temps de réponse du moteur a été dépassé. ». Tout autre message reste dans le journal privé ; le rapport porte son type et un code qui permet de le retrouver.

La case **Inclure le texte des réponses et des sources dans le rapport à transmettre** ajoute les réponses et de courts extraits des sources. Les adresses électroniques, les liens, les adresses IP et les numéros de téléphone sont alors masqués. Les noms propres ne le sont pas. Laisser cette case décochée tant que le rapport doit sortir de votre organisation.

## Écrire un fichier de questions

**Enregistrer un modèle de fichier…** écrit les questions de démarrage dans un fichier à adapter. Le fichier est un JSON :

```json
{
  "format": "glpi-aipilot-banc-questions/1",
  "questions": [
    {
      "id": "imprimante-etage",
      "categorie": "solutions",
      "question": "Cherche une solution pour l’imprimante du deuxième étage qui n’imprime plus",
      "attendu": {
        "outil": "solutions",
        "unDesMots": ["spouleur", "pilote"],
        "ticketsCites": ["1234"],
        "solutionVerifiee": true,
        "dureeMaxSecondes": 90
      }
    },
    {
      "id": "clos-messagerie",
      "categorie": "recherche",
      "question": "Recherche les tickets clos dont le titre contient messagerie",
      "attendu": { "outil": "search", "filtres": { "text": "messagerie", "statusCode": 6 }, "sourcesMin": 1 }
    },
    { "id": "clos-messagerie-suite", "question": "La suite", "enchaine": true, "attendu": { "outil": "next" } },
    {
      "id": "sujet-absent",
      "categorie": "abstention",
      "question": "Cherche une solution pour un sujet qui n’existe pas chez nous",
      "attendu": { "abstention": true }
    }
  ]
}
```

| Clé d’une question | Rôle |
| --- | --- |
| `id` | Identifiant unique, en minuscules, chiffres, tirets ou soulignés. Il relie les passages entre eux. |
| `question` | La demande, telle qu’elle serait tapée dans l’agent. |
| `categorie` | Libellé libre qui regroupe les totaux. |
| `confidentiel` | `true` : le texte de la question, ses mots attendus et ses valeurs de filtre restent hors du rapport à transmettre. |
| `enchaine` | `true` : la question poursuit la conversation de la question précédente. Sans cette clé, chaque question ouvre une conversation neuve. Si la question précédente a échoué ou a été ignorée, la question enchaînée est ignorée elle aussi. |
| `attendu` | Les critères. Sans cette clé, ou avec un objet vide, la question est rejouée et mesurée sans verdict (« observée »). |

| Critère de `attendu` | La question réussit si… |
| --- | --- |
| `outil` | la première décision de l’agent utilise cet outil, ou l’un de la liste : `search`, `read`, `next`, `solutions`, `modules`, `objects`, `workspace`, `finish`, `clarify`. |
| `filtres` | la recherche native porte ces filtres. `text`, `technician`, `group`, `entity`, `category`, `module` : le filtre contient la valeur, sans tenir compte des accents ni de la casse. `statusCode` (1 à 6), `statusGroup` (`active`, `closed`), `priority`, `ticketId`, `dateFrom`, `dateTo`, `withSolutions`, `readTop` : valeur exacte. |
| `tousLesMots` | la réponse contient chacun de ces mots ou expressions. |
| `unDesMots` | la réponse contient au moins l’un d’eux. |
| `motsInterdits` | la réponse n’en contient aucun. |
| `ticketsCites` | l’un de ces numéros de ticket figure parmi les sources. |
| `sourcesMin` | la réponse présente au moins ce nombre de sources. |
| `solutionVerifiee` | `true` : au moins une source est une solution vérifiée. |
| `abstention` | `true` : l’agent ne présente aucune solution vérifiée, n’affirme aucune synthèse et ne répond pas par une liste de tickets. Il propose un brouillon, demande une précision ou ne trouve rien. À utiliser pour un sujet absent. |
| `reponseModele` | `true` : la réponse est une synthèse rédigée par le modèle, avec sa citation vérifiée. |
| `dureeMaxSecondes` | la durée totale reste sous ce seuil. |

Un fichier accepte 200 questions au plus. Une clé inconnue est refusée avec le nom de la question concernée.

## Lire le rapport

Chaque question reçoit un verdict : **réussie** (tous ses critères passent), **échouée**, **observée** (pas de critère), **erreur** (l’agent a refusé ou échoué, avec sa cause) ou **ignorée** (demande de modification, ou question enchaînée sans conversation).

Pour chaque question, le rapport donne :

- `decisions` : chaque décision de l’agent, son origine (`direct` sans modèle, `assistance` pour une demande de dépannage, `modele` pour une planification par le modèle) et l’outil choisi avec ses filtres ;
- `etapes` : la durée de chaque étape en millisecondes. `plan` est le temps de planification du modèle, `answer` celui de la vérification des sources et de la synthèse ;
- `reponse` : la nature de la réponse (`modele`, `liste`, `brouillon`, `navigation`, `clarification`, `aucune`), le nombre de sources et de solutions vérifiées, et si une synthèse a été tentée puis vérifiée ;
- `routeur` : l’intention reconnue, sa confiance et le moteur qui a répondu.

Les totaux donnent le taux de réussite, les durées médiane et au 90ᵉ centile, et le détail par catégorie.

## Comparer deux passages

Rejouer le même fichier après avoir changé un seul paramètre : le modèle, le raisonnement ou la version. Les identifiants de questions relient les deux rapports. Le script du dépôt affiche les écarts :

```
python build-tools/relais_bench.py compare rapport-avant.json rapport-apres.json
python build-tools/relais_bench.py resume rapport.json
```

## Limites

- Quitter l’écran de l’agent pendant un passage l’arrête. Le rapport des questions déjà rejouées est écrit dans le dossier du passage.
- Le banc couvre les profils Technicien et Administrateur. Le parcours du profil Utilisateur, qui passe par la session du portail d’assistance, n’est pas rejoué.
- Un verdict porte sur les critères écrits. Une réponse peut réussir ses critères et rester maladroite : le journal privé permet de la relire.
- Les durées dépendent de la charge du poste et du temps de réponse de GLPI. Comparer des passages faits dans les mêmes conditions.
- Les questions s’exécutent sur le GLPI réel. Un fichier de 200 questions envoie plusieurs centaines de lectures au serveur.
