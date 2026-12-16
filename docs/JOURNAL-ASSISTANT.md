# Journal d’essai de l’assistant

Le journal garde sur le poste les questions posées pendant l’essai, les étapes enregistrées par l’assistant, ses réponses ou ses erreurs et vos avis. La relecture signale des incohérences et aide à retrouver où un ticket attendu a été écarté. La justesse de la réponse reste à apprécier en lisant les échanges.

**Seuls les rapports à transmettre sont prévus pour le partage.** Le journal, la page privée, les questions du banc et l’écran de relecture peuvent contenir des textes ou des numéros GLPI.

## Enregistrer et noter les réponses

1. Dans **Assistant**, avec le profil **Technicien** ou **Administrateur**, session déverrouillée et simulation fermée, cliquer sur **Enregistrer un essai**. Le journal exclut les questions du profil Utilisateur.
2. Attendre **Essai en cours** avant de poser la première question. La barre compte les questions et celles déjà jugées. Une question commencée avant le démarrage ou terminée après l’arrêt échappe à cet essai.
3. Sous chaque réponse, cliquer sur **Bonne** pour l’enregistrer immédiatement. Pour **Incomplète** ou **Fausse**, indiquer si possible le numéro du ticket attendu et ce qui manque, puis cliquer sur **Noter cet avis**. Attendre **Avis noté**. Si la bibliothèque a pu être consultée et que le ticket manque, le message le précise.
4. Attendre la dernière réponse, puis cliquer sur **Arrêter l’essai**. L’application attend les avis en cours d’envoi. Un avis en cours de saisie reste en attente même si une nouvelle conversation a fait disparaître son formulaire. Choisir **Enregistrer et arrêter**, **Abandonner et arrêter** ou **Annuler** pour revenir à l’essai.
5. Lire le bilan, puis examiner les questions signalées dans la **Page privée**.

### Les questions à poser

| Exemple | À vérifier en relisant la réponse |
| --- | --- |
| « Y a-t-il un ticket sur l’imprimante du hall ? » | Chaque ticket proposé décrit-il bien ce problème ? |
| « Le scanner n’envoie plus les mails, que faire ? » | La procédure figure-t-elle dans les sources citées ? |
| « Que dit le ticket 12345 ? » | La réponse porte-t-elle sur le dossier nommé ? |
| « Et si ça ne suffit pas ? » | La suite tient-elle compte de ce qui a déjà été proposé ? |
| Même problème formulé autrement | Retrouve-t-on le ticket attendu ou un autre dossier du même problème ? |
| « Ça ne marche plus » | L’assistant demande-t-il ce qui manque pour chercher ? |
| Problème inconnu ou demande hors sujet | L’assistant évite-t-il de proposer un dossier sans rapport ou une solution inventée ? |

Lors du rejeu, comparer aussi les questions précédemment jugées bonnes pour repérer les régressions.

## Retrouver le bon essai

**Relire le dernier** recherche le journal dont l’en-tête valide indique le début le plus récent. En cas d’égalité, l’ordre enregistré les départage. La relecture recalcule les rapports à partir du journal privé.

La relecture, l’enregistrement du rapport, le chargement dans le banc et l’effacement ciblent **l’identifiant de l’essai affiché**. Si cet essai est introuvable, si son identifiant manque ou si un enregistrement est en cours, la commande est refusée. Aucun autre essai ne prend sa place. La copie utilise directement le rapport affiché.

### Arrêt, fermeture et récupération

- **Arrêter l’essai** attend les écritures, ajoute la ligne `fin` et lance la relecture. L’arrêt est aussi déclenché à 300 questions, au bout de 12 heures ou avant qu’un ajout dépasse le budget de 96 × 1 024 × 1 024 caractères, fin comprise.
- **Fermer normalement l’application** attend les écritures déjà lancées ou la fin d’un arrêt en cours. Fermer sans arrêter l’essai peut laisser le fichier sans ligne `fin`. Pour conserver les brouillons, les enregistrer avant de fermer.
- **Après une interruption**, utiliser **Relire le dernier** et vérifier le rapport JSON. `complet` indique uniquement la présence d’une ligne `fin`. Même avec `complet` à `true`, examiner `lignesIllisibles` et les nombres de questions et d’avis.
- Après un en-tête valide, la relecture ignore les lignes blanches. Elle compte les lignes illisibles, notamment un JSON cassé, un événement inconnu, une séquence Unicode échappée avec un substitut isolé ou un avis sans numéro de question entier positif ou sans verdict reconnu. Elle poursuit la lecture. **Le dernier avis valide** de chaque question prévaut, même si un avis ultérieur est abîmé.
- Si l’écriture échoue, l’enregistrement s’arrête avec un avertissement. L’échec du journal ne remplace pas la réponse de l’assistant.

## Conserver, transmettre ou effacer

Chaque essai a son propre dossier sous `%LOCALAPPDATA%\GLPI-Pilot\Relais\journaux\`. Son nom associe date, heure et suffixe. La relecture indique le chemin de la page privée.

| Fichier | Usage |
| --- | --- |
| `rapport-a-transmettre.json` | Bilan et détail par question, durées, constats, tickets montrés et attendus sous alias. |
| `rapport-a-transmettre.md` | Tableaux lisibles tirés du même rapport sans texte. |
| `journal-PRIVE.jsonl` | Événements de l’essai avec les textes. À garder sur le poste. |
| `journal-PRIVE.html` | Relecture locale avec questions, avis, extraits et réponses. |
| `questions-PRIVE.json` | Questions confidentielles préparées pour le banc. |
| `LISEZ-MOI.txt` | Notice du dossier. |

**Copier le rapport sans texte** place le JSON dans le presse-papiers. **Enregistrer le rapport…** écrit toujours un JSON sans texte. Les rapports produits par la relecture suivent la même règle. Vérifier `textesInclus` à `false` dans le JSON. Les questions, réponses, commentaires et extraits GLPI restent privés. Les rapports conservent notamment les dates, la version, le modèle, les codes des constats et les mesures.

Un même ticket conserve le même alias (`T1`, `T2`…) dans un rapport. Dans les détails des constats, le remplacement couvre **tous les chiffres** de chaque référence précédée de `#`, quelle que soit sa longueur. Les détails d’erreur technique et les noms de composants indisponibles sont retirés. Vérifier les fichiers avant partage, surtout pour un ancien essai à relire avec la version actuelle.

**Effacer cet essai › Effacer** supprime définitivement les six fichiers connus ci-dessus. L’application retire le dossier seulement s’il est vide. Les autres fichiers et les copies enregistrées ailleurs restent en place.

## Interpréter le bilan

Les totaux `erreurs` et `attentions` comptent les questions touchées dans chaque catégorie. Une même question peut figurer dans les deux. Les tickets montrés regroupent les sources et les tickets proposés, sans doublon.

| Constat | Gravité | Ce que la relecture a observé |
| --- | --- | --- |
| `ticket-hors-recherche` | erreur | Ticket montré sans trace dans les étapes examinées, la demande ou les tickets déjà montrés dans le fil. |
| `ticket-refuse-montre` | erreur | Le dernier avis enregistré du modèle sur ce ticket montré est « non ». |
| `numero-inconnu` | erreur | Numéro écrit sans origine retrouvée dans la question, le fil, les résultats, les pièces ou les textes lus. |
| `dossier-ignore` | erreur | Dossier demandé et repéré, absent des tickets montrés et des numéros de la réponse. |
| `dossier-absent` | attention | Dossier nommé signalé absent de la bibliothèque. |
| `citation-infidele` | erreur | Un fragment de citation de ticket d’au moins huit caractères est introuvable dans les passages disponibles de sa source. |
| `texte-sans-source` | erreur | Réponse rédigée sans source, renvoi ni marque. |
| `question-en-erreur` | erreur | Échec de la question, hors arrêt demandé. |
| `accepte-non-montre` | attention | Dernier avis favorable, ticket absent d’une réponse achevée montrant moins de cinq tickets. |
| `avis-contradictoire` | attention | Le modèle a donné les deux avis sur un même ticket. |
| `hesitation` | attention | Au moins un avis présente un écart absolu inférieur à deux. |
| `non-verifie` | attention | La réponse signale des valeurs non vérifiées. |
| `recherche-eloignee` | attention | Aucun début de mot significatif commun détecté entre recherche et question, même avec la question précédente du fil. |
| `composant-absent` | attention | Composant indisponible ou remplacé par un autre traitement. |
| `lent` | attention | Durée supérieure à trente secondes. |
| `rien-montre` | attention | Malgré une note de classement positive ou nulle, aucun ticket montré ni numéro classé repris dans la réponse contrôlée. |
| `instable` | attention | Pour la même question normalisée et la même source, hors suites, les tickets montrés diffèrent. |
| `etapes-omises` | attention | Des étapes de cette question manquent au journal. |

### Où chercher la cause

Pour une réponse jugée **Incomplète** ou **Fausse**, la relecture suit le ticket attendu. Ces indications décrivent les traces disponibles. Par exemple, un arrêt anticipé peut expliquer qu’un ticket classé n’ait aucun avis.

| Étape | Indice |
| --- | --- |
| `bibliotheque` | L’absence du ticket sur le poste a été établie lors de l’avis. |
| `recherche` | Aucune trace du ticket dans les étapes examinées. |
| `lecture-des-resultats` | Ticket repéré, sans classement ni avis enregistré. |
| `classement` | Ticket classé, sans avis enregistré. |
| `avis-du-modele` | Dernier avis défavorable. |
| `affichage` | Dernier avis favorable, ticket absent des résultats montrés. |
| `reponse` | Ticket attendu montré, réponse à examiner. |

Pour une demande de procédure, la recherche des descriptions peut aboutir à une citation directe. Dans la page privée, vérifier l’avis sur le ticket et la pièce citée. Une étape `ecriture` avec `citation` à `true` peut correspondre à une reprise mot pour mot sans nouvel appel de rédaction. En cas de panne de lecture, seuls les avis déjà acquis peuvent justifier les tickets montrés.

Sans ticket attendu, la relecture indique seulement `recherche` ou `reponse`. Comparer les sources à la demande avant de conclure.

## Rejouer dans le banc

**Recharger ces questions dans le banc** prépare la série dans **Réglages › Assistant › Banc d’essai**. La lancer depuis le [banc d’essai](Banc-Relais.md) pour comparer les versions.

Le banc reçoit au plus 200 questions. La préparation écarte les textes vides ou de plus de 2 000 caractères, les échanges sans réponse et les actions. Elle enchaîne une suite si la question précédente retenue appartient au même fil identifié. Elle reprend le ticket attendu sauf si son absence de la bibliothèque a été établie. À défaut de numéro saisi, pour une réponse jugée bonne, elle reprend jusqu’à vingt tickets montrés.

## Le juge

Sur un poste autorisé disposant déjà d’un modèle local compatible, `build-tools/relais_journal.py` peut examiner la compréhension, la recherche, le choix des tickets, la fidélité aux sources et l’utilité. Depuis la racine du dépôt, adapter le chemin du journal et le nom du modèle. Cette commande demande trois votes par échange admissible.

```bash
python3 build-tools/relais_journal.py journal-PRIVE.jsonl --url http://127.0.0.1:8000/v1 --modele "nom-du-modele" --votes 3 --sortie jugement
```

Le script accepte comme hôte `127.0.0.1`, `localhost` ou `::1`. Il écarte notamment les erreurs, les actions et les échanges de simple conversation. Une formule de politesse écartée laisse au juge le contexte technique précédent du même fil. Le dossier transmis au juge inclut les citations affichées dans la limite de la place disponible.

Chaque critère est décidé à la majorité des votes valides. Une égalité laisse ce critère indéterminé. Un seul critère rejeté suffit à classer la réponse comme mauvaise, même si un autre reste indéterminé. Le script compare le résultat à l’avis de l’opérateur. Examiner les désaccords dans `jugement-PRIVE.json`, qui contient les motifs. `jugement-a-transmettre.json` résume les verdicts et les totaux sans les échanges ni les motifs.

## Format `glpi-aipilot-journal/1`

Le fichier JSONL contient un événement par ligne. Après `debut` viennent les `question` et les `avis` de l’opérateur, reliés par le rang `n`, puis `fin` à l’arrêt. Une question indique sa source (`cache` pour la bibliothèque, `live` pour le direct), le message, les réglages enregistrés, les étapes, la réponse ou l’erreur et la durée en millisecondes.

| Étape possible | Contenu |
| --- | --- |
| `lecture` | Genre de demande, recherche et, selon le cas, sujet et dossier nommé. |
| `recherche`, `classement` | Recherche de solutions ou de descriptions, résultats par mots ou par sens, ordre et notes disponibles. |
| `dossier`, `passages` | Dossiers trouvés ou absents, état au relevé, sélection de passages numérotés ou de la solution. |
| `avis` | Décision du modèle sur un ticket, écart, relecture et réflexion. Un avis réutilisé ne crée pas de nouvelle étape. |
| `retenus`, `choix`, `pieces`, `ecriture` | Tickets retenus, sélection des pièces, extraits et résultat de la rédaction ou de la citation. |
| `modele` | Nom de la consigne, texte lu, réponse ou type d’erreur et durée. |
| `moteur` | Calcul sur puce ou processeur, CUDA ou emplacement non confirmé, compteurs de jetons et durée. |
| `glpi`, `glpi-recherche`, `glpi-fiche` | Opération en direct, résultats et consultation d’une fiche. |

Chaque étape porte le temps écoulé `ms`. Le journal garde au plus 400 étapes par question. `omises` compte les étapes en excès ou impossibles à enregistrer. La coupe de certains textes, notamment les entrées et sorties du modèle à 6 000 caractères, est indépendante de ce compteur.
