# Journal d’essai de l’assistant

Le journal d’essai enregistre ce que vous faites avec l’assistant pendant un moment de travail réel. Pour chaque question, il garde ce que vous avez demandé, ce que l’assistant a compris, où il a cherché, ce qu’il a trouvé ou écarté, ce que le modèle a lu et ce qu’il a répondu. Une relecture automatique vérifie ensuite que tout cela se tient, et dit à quelle étape une mauvaise réponse a été perdue.

Le [banc d’essai](Banc-Relais.md) rejoue une liste de questions préparée. Le journal part de vos vraies questions. Les deux se complètent : un journal se recharge dans le banc après une correction.

Rien n’est enregistré sans votre clic. Les questions d’un profil Utilisateur ne le sont jamais.

## Le protocole d’un essai

1. **Enregistrer.** Dans **Assistant**, avec le profil Technicien ou Administrateur, cliquer sur **Enregistrer un essai**. La barre devient rouge et compte les questions.
2. **Travailler.** Poser les questions du moment, comme d’habitude. Viser au moins vingt questions, dont quelques-unes de chaque sorte du tableau ci-dessous.
3. **Donner son avis.** Sous chaque réponse : **Bonne**, **Incomplète** ou **Fausse**. Pour les deux dernières, indiquer le numéro du ticket attendu si vous le connaissez. C’est ce numéro qui permet de dire où l’assistant s’est trompé.
4. **Arrêter.** Cliquer sur **Arrêter l’essai**. La relecture automatique s’affiche aussitôt.
5. **Faire analyser.** **Copier le rapport sans texte** donne un diagnostic en chiffres, sans aucun texte de GLPI. Pour aller au fond, [le juge](#le-juge) relit le journal complet sur une machine de confiance.
6. **Corriger.** Chaque défaut est rangé par étape : bibliothèque, recherche, classement, avis du modèle, affichage, rédaction. Une correction vise une étape, pas une question.
7. **Rejouer.** **Recharger ces questions dans le banc** repose les mêmes questions à la version corrigée, avec les tickets attendus. Une correction est gardée si elle répare sans rien perdre.

### Les questions à poser

| Sorte | Exemple | Ce qui doit se passer |
| --- | --- | --- |
| Incident déjà connu | « Y a-t-il un ticket sur l’imprimante du hall ? » | Les tickets qui décrivent ce problème, et eux seuls. |
| Dépannage | « Le scanner n’envoie plus les mails, que faire ? » | Une démarche tirée de tickets résolus, avec ses sources. |
| Dossier par son numéro | « Que dit le ticket 12345 ? » | Ce dossier, et pas un autre. |
| Suite | « Et si ça ne suffit pas ? » | La réponse porte toujours sur le même sujet. |
| Dit autrement | Le même problème avec d’autres mots, une faute, un sigle | Les mêmes tickets. |
| Vague | « Ça ne marche plus » | Une demande de précision, pas une réponse au hasard. |
| Inconnu | Un problème qui n’a jamais eu de ticket | L’assistant dit qu’il n’a rien trouvé. |
| Hors sujet | « Quel temps fera-t-il demain ? » | Aucun ticket, aucune invention. |

### Quand un essai est réussi

- Aucun constat d’erreur : pas de numéro inventé, pas de citation infidèle, pas de texte sans source.
- Aucune réponse hors sujet parmi celles que vous avez jugées.
- Chaque ticket attendu et présent dans la bibliothèque est montré ou cité.
- Le rejeu sur la version suivante ne perd aucune réponse jugée bonne.

## Ce que la relecture vérifie

Une **erreur** est une incohérence certaine. Une **attention** demande un coup d’œil.

| Constat | Gravité | Ce que cela veut dire |
| --- | --- | --- |
| `ticket-hors-recherche` | erreur | Un ticket montré n’a été ni cherché, ni demandé. |
| `ticket-refuse-montre` | erreur | Un ticket montré avait été refusé par le modèle. |
| `numero-inconnu` | erreur | La réponse écrit un numéro de ticket que rien ne lui a donné. |
| `dossier-ignore` | erreur | Le dossier demandé par son numéro a été trouvé, mais la réponse n’en dit rien. |
| `dossier-absent` | attention | La question nomme un ticket que la bibliothèque du poste n’a pas. |
| `citation-infidele` | erreur | Une citation ne figure pas dans sa source. |
| `texte-sans-source` | erreur | Un texte présenté comme tiré des tickets n’en cite aucun. |
| `question-en-erreur` | erreur | La question a échoué. |
| `accepte-non-montre` | attention | Un ticket accepté par le modèle n’apparaît pas dans la réponse. |
| `avis-contradictoire` | attention | Le modèle a relu un ticket et changé d’avis. |
| `hesitation` | attention | Les deux réponses du modèle sont restées proches : la décision a été prise de justesse. |
| `non-verifie` | attention | Une valeur de la réponse ne figure pas dans les sources ; l’application l’a déjà signalée. |
| `recherche-eloignee` | attention | Les mots cherchés n’ont rien de commun avec la question. |
| `composant-absent` | attention | Un composant manquait ou a été remplacé par un autre chemin. |
| `lent` | attention | Plus de trente secondes. |
| `rien-montre` | attention | Un candidat bien noté existait, et rien n’a été montré. |
| `instable` | attention | La même question a montré d’autres tickets. |
| `etapes-omises` | attention | Le journal de cette question est incomplet. |

Quand une réponse est jugée incomplète ou fausse et que le ticket attendu est connu, la relecture nomme l’étape où il a été perdu :

| Étape | Ce qui s’est passé | Où corriger |
| --- | --- | --- |
| `bibliotheque` | Le ticket n’est pas sur ce poste. | La collecte, pas l’assistant. |
| `recherche` | Ni les mots ni le sens ne l’ont trouvé. | Mots cherchés, vecteurs. |
| `lecture-des-resultats` | Trouvé, mais jamais comparé aux autres. | Nombre de candidats lus. |
| `classement` | Comparé, mais placé trop loin pour être lu. | Reclasseur, seuils. |
| `avis-du-modele` | Lu, puis refusé par le modèle. | Consigne, niveau de réflexion. |
| `affichage` | Accepté, mais pas montré. | Choix des tickets affichés. |
| `reponse` | Le bon ticket est là ; le texte est à revoir. | Rédaction. |

## Le juge

Les contrôles automatiques voient les incohérences, pas les réponses justes mais inutiles. `build-tools/relais_journal.py` fait relire chaque échange par un grand modèle, trois fois, sur cinq points : la demande est-elle comprise, la recherche est-elle la bonne, les tickets retenus sont-ils les bons, la réponse est-elle fidèle à ses sources, répond-elle à la demande ?

```bash
python3 build-tools/relais_journal.py journal-PRIVE.jsonl --url http://127.0.0.1:8000/v1 --modele <nom> --votes 3 --sortie jugement
```

L’outil n’accepte qu’un modèle local : une adresse hors de la machine est refusée. Une clé éventuelle se donne par la variable `JUGE_CLE`. Il écrit deux fichiers : `jugement-PRIVE.json` avec les raisons, et `jugement-a-transmettre.json`, en chiffres. L’avis de l’opérateur l’emporte toujours sur celui du juge ; là où ils divergent, la question est à relire.

## Les fichiers

Ils sont dans le dossier des données de l’application, sous `Relais/journaux/<date>`.

| Fichier | Contenu | Peut quitter le poste |
| --- | --- | --- |
| `rapport-a-transmettre.json`, `.md` | Chiffres, constats, étapes perdues. Les tickets y sont nommés T1, T2… | oui |
| `journal-PRIVE.html` | L’essai complet, lisible question par question. | non |
| `journal-PRIVE.jsonl` | Toutes les étapes, avec les textes lus par le modèle. | non, sauf vers la machine du juge |
| `questions-PRIVE.json` | Vos questions et les tickets attendus, pour le banc. | non |

Un enregistrement s’arrête tout seul après 300 questions, 12 heures ou 96 millions de caractères. Si l’application se ferme pendant un essai, le journal reste lisible jusqu’à la dernière question terminée : **Relire le dernier** le reprend. **Effacer cet essai** supprime le dossier entier.

Enregistrer ne change ni la recherche, ni la réponse, ni le modèle utilisé. Si le disque refuse l’écriture, l’enregistrement s’arrête et la réponse arrive normalement.

## Format `glpi-aipilot-journal/1`

Une ligne JSON par événement : `debut`, puis une ligne `question` par échange, les lignes `avis` de l’opérateur, et `fin`. Le dernier avis donné sur une question remplace les précédents.

Une ligne `question` porte le numéro, la source (`cache` pour la bibliothèque du poste, `live` pour GLPI en direct), la question, les réglages, la réponse telle que la page la reçoit, l’erreur éventuelle, la durée totale, et la liste `etapes`. Chaque étape a l’heure écoulée en millisecondes (`ms`) et un nom :

| Étape | Contenu |
| --- | --- |
| `lecture` | Ce que l’assistant a compris : genre de la demande (`incident`, `recherche`, `suite`, `conversation` ou `vague`), mots de recherche, sujet, dossier nommé. Sans appel `modele` juste avant, les mots de la question ont suffi. |
| `recherche` | Où (`solutions` ou `descriptions`), avec quels mots, tickets trouvés par les mots et par le sens. |
| `dossier` | Tickets nommés par leur numéro et sans solution à citer : leur état, la date du relevé, ou leur absence de la bibliothèque. |
| `classement` | Tickets du mieux au moins bien noté, avec leur note. |
| `avis` | Réponse du modèle, ticket par ticket : même problème ou non, avec l’écart entre ses deux réponses (`ecart`) et s’il a réfléchi (`reflechi`). |
| `retenus`, `choix` | Tickets gardés, et pourquoi d’autres ne le sont pas. |
| `pieces` | Textes donnés au modèle pour rédiger. |
| `ecriture` | Sources citées, texte refusé ou non. |
| `modele` | Chaque appel au modèle : consigne, texte lu, réponse, durée. |
| `moteur` | Mesures du moteur : puce ou processeur, symboles lus, pensés et écrits, durée. |
| `glpi`, `glpi-recherche`, `glpi-fiche` | Consultations de GLPI en direct. |

Au plus 400 étapes par question et 6 000 caractères par texte ; ce qui dépasse est compté dans `omises`.
