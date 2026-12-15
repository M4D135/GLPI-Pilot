# Assistant · Lot qualité du 15 décembre 2026

Ce cahier couvre `32a964f..d70cdf0`. Il décrit le parcours du technicien dans la bibliothèque locale avec Qwen4, la recherche par le sens et le reclasseur, OpenCode désactivé. Le [guide du portable](MISE-EN-SERVICE-PORTABLE.md) indique comment le reproduire.

**Pour une demande de dépannage**, l’assistant cherche d’abord une solution documentée. **Pour une demande de tickets**, il cherche directement les dossiers qui décrivent le problème. **Si la personne nomme un dossier**, ce dossier est prioritaire.

## Comprendre la demande

Quand le modèle lit la demande, il donne en une ligne le genre, l’objet et un titre de ticket sans supposer de cause. Une conversation ou une demande vague peut tenir en un seul mot. Une suite peut signaler que la solution précédente a échoué. Si la ligne est illisible, la recherche reprend le message original. Le chat connecté à GLPI utilise lui aussi cette lecture courte avec les modèles qui lisent les tickets.

Une demande explicite de tickets reconnue à la formulation du message peut aller directement à la recherche des descriptions. En preuve stricte, une longue question terminée par un point d’interrogation et classée comme conversation est tout de même cherchée, sauf si elle porte sur l’assistant.

## Répondre sur un dossier précis

- Pour une demande d’état, l’assistant consulte les numéros demandés. Il indique l’état au relevé en distinguant notamment « clos » et « résolu ». Il signale les dossiers absents de la bibliothèque.
- Pour une question de fond sur un ticket nommé, il présente au modèle des passages numérotés de la description, des suivis, des tâches et de la solution. Les passages portent leur date quand elle est connue. Si le dossier est long, la sélection privilégie les mots de la question et les passages récents.
- Le modèle choisit les passages. L’application vérifie que les dossiers sont toujours à jour dans la bibliothèque et reprend les passages mot pour mot. Elle peut aussi reprendre la solution entière si elle a retrouvé son texte d’origine.
- Si le modèle ne trouve aucun passage, il relit le dossier avec réflexion quand le réglage le permet. Dire que le ticket ne précise pas un fait laisse ouverte la question de savoir si le geste a eu lieu.
- Pour une suite sur le même sujet, l’assistant reprend les tickets cités ou, à défaut, ceux proposés dans le fil quand il y en a un ou deux. Un nouveau numéro explicite prime. Si la personne signale l’échec d’une solution, la recherche d’une autre solution écarte ce qui a déjà échoué.

## Chercher et vérifier une solution

1. **Réunir les pistes.** La recherche combine les rangs obtenus par les mots et par le sens. Le reclasseur compare la question au titre, à la description et à la solution. Son ordre est combiné à celui de la recherche. Dans la limite de six candidats, la sélection peut aussi récupérer les deux premiers par le sens et le premier par les mots. Même avec une solution identique, chaque ticket doit être reconnu séparément.
2. **Lire le dossier entier dans la limite de place.** Pour juger s’il s’agit du même problème, le modèle lit le titre, la description, les suivis, les tâches et la solution, dans l’ordre chronologique des interventions. La lecture est limitée à 2 400 caractères. Quand tout ne tient pas, le texte réserve de la place à la description et à la solution et privilégie les interventions récentes.
3. **Décider.** La même consigne sert pour les solutions et pour les descriptions. Le modèle répond « oui » ou « non ». L’écart mesure sa préférence entre les deux réponses. Il est positif en faveur du « oui » et négatif en faveur du « non ». La note du reclasseur sert à ordonner les lectures.
4. **Citer.** Parmi les solutions reconnues et utilisables, seule la mieux reconnue sert de source. En preuve stricte, l’application cite la solution telle qu’elle est écrite, sans rédaction libre, fiche ou document supplémentaire. Une simple clôture administrative est écartée des solutions.
5. **Chercher les descriptions.** Pour un problème nouveau sans solution confirmée ni autre pièce pour répondre, l’assistant passe aux descriptions, tickets ouverts compris. Il réutilise les avis déjà obtenus pour la même question, le même texte et la même consigne. Un candidat sauté lors de la recherche des solutions peut encore être lu à cette étape.

### Quand arrêter de lire

| Recherche en cours | Règle |
| --- | --- |
| Solutions, premier « oui » assuré | Arrêt dès un écart d’au moins 2. Un « oui » plus faible laisse la lecture continuer. Même une clôture administrative peut provoquer cet arrêt. Le ticket peut ensuite être montré pour sa description. |
| Solutions, refus dès le départ | Si les trois premiers avis sont tous « non » avec chacun un écart inférieur ou égal à −5, la lecture des solutions s’arrête. Cette règle ne s’applique ni à une relance ni après l’échec signalé d’une solution. Un refus plus proche ou sans écart mesuré empêche cet arrêt. |
| Descriptions après une demande de dépannage | Arrêt dès un « oui » d’écart au moins égal à 6, au premier comme au second tour. |
| Demande explicite de tickets | Tous les candidats du tour engagé sont lus, même après un « oui » net. Un « oui » au premier tour dispense du second. |

Si une lecture de solution échoue techniquement, l’application revient à la sélection habituelle en excluant les tickets déjà refusés. Cette situation est distincte d’un « non » du modèle. La vérifier à part lors de la qualification.

## Élargir la recherche des descriptions

**Premier tour.** L’assistant réunit les résultats par les mots et par le sens. Il sélectionne les trois premiers du reclasseur, le plus proche par le sens et les premières pistes de la recherche de solutions présentes dans ce groupe. Un même candidat ne compte qu’une fois.

**Second tour, uniquement sans « oui » au premier.** La recherche va plus loin par le sens. Elle ajoute les voisins du titre proposé par le modèle si ce titre est disponible, différent de la question et utilisable pour la recherche. Parmi les candidats restants classés, elle sélectionne les cinq premiers du reclasseur et ceux qui figurent parmi les deux plus proches du titre, même au-delà de la cinquième place. La règle d’arrêt dépend toujours du type de demande.

Si la recherche par le sens ou le reclassement manque, la recherche par les mots peut encore fournir des tickets à vérifier. Les deux tours décrits ici supposent que les deux composants fonctionnent.

## Relire avant de conclure

- **Relecture des refus.** Si aucun ticket n’est reconnu à l’issue des lectures de solutions ou des tours de descriptions, le modèle relit jusqu’à trois refus, du plus proche du « oui » au plus éloigné. Il faut un écart mesuré strictement supérieur à −5. La question passe avant le dossier. Un refus repris d’une lecture précédente est exclu de cette sélection. Le premier « oui » met fin à ces relectures.
- **Réflexion automatique.** En l’absence de « oui » d’écart au moins égal à 2, Qwen4 peut réfléchir sur les avis dont l’écart absolu est strictement inférieur à 2. Les solutions et le repli sur les descriptions se partagent au plus deux réflexions pour la même question. Si cette vérification est engagée, le premier « oui » réfléchi suffit. Si tous les avis réfléchis sont négatifs, aucun ticket n’est retenu à cette étape.
- **Résultat vide.** Après avoir lu les tickets, l’assistant peut indiquer qu’il n’a trouvé aucune description correspondante dans les résultats examinés. L’absence d’un mot ne suffit pas à exclure un problème décrit autrement.

## Choisir les tickets à montrer

Le premier ticket retenu est celui dont le « oui » est le plus net. Pour proposer un voisin, deux conditions doivent être réunies, pour les solutions comme pour les descriptions.

- Son propre « oui » a un écart **d’au moins 2**.
- Il est **à moins de 2 points** du premier. Une différence d’exactement 2 points l’écarte.

Si aucun « oui » ne dispose d’un écart mesuré, la recherche des descriptions garde les tickets reconnus dans la limite d’affichage. La sélection des solutions garde alors seulement le premier.

Dans les résultats par description, l’assistant montre jusqu’à cinq tickets avec leur état au relevé quand il est connu. Pour un ticket encore ouvert, il ajoute le dernier suivi ou la dernière tâche datée disponible. Quand un seul ticket est proposé, la phrase de présentation le nomme. Un ticket reconnu peut aussi montrer sa solution enregistrée, hors simple formule de clôture.

## Relire un essai

La [notice du journal](../JOURNAL-ASSISTANT.md) détaille les commandes et les fichiers privés.

- La relecture, l’enregistrement du rapport, le chargement dans le banc et l’effacement ciblent l’essai affiché par son identifiant. Un essai disparu ne peut pas en désigner un autre.
- Le rapport copié ou enregistré reste sans texte des échanges. Les alias remplacent les références entières, y compris les numéros longs dans les constats.
- Un avis en cours de saisie reste disponible à l’arrêt après un changement de conversation. La fermeture normale attend les écritures engagées. Seul l’arrêt de l’essai ajoute la ligne de fin.
- La relecture compte les lignes abîmées, poursuit avec les suivantes et conserve le dernier avis valide. Vérifier séparément la présence de la fin et le nombre de lignes illisibles.
- Le juge local reçoit les citations affichées dans la limite du dossier transmis. Une simple politesse ne remplace plus le contexte technique précédent. Un critère rejeté suffit à classer la réponse comme mauvaise, même si un autre reste indéterminé.

## Mesures fournies sur le portable de production

Les chiffres ci-dessous reprennent les agrégats du prompt maître du 15/12/2026. **La dernière version mesurée est `6291e86`.** Ces résultats précèdent le seuil propre à chaque voisin, l’arrêt après trois refus nets et les corrections du journal. Leur effet sur la version actuelle reste à mesurer.

Coûts : une lecture de dossier coûte 1,1 à 1,5 s (médiane ≈ 300 jetons lus, 9 sur 10 sous ≈ 700) ; une réflexion ≈ 12 s ; la première lecture ≈ 1 s.

Jeu public inventé (144 questions, 288 tickets ; sert à la mise au point) :

| Version | Ticket attendu | Bonnes (juge) | Inventions | Hors sujet | Durée totale | Médiane |
|---|---:|---:|---:|---:|---:|---:|
| 0e4bfeb (avant le lot) | 106 | 74 | 8 | 8 | 756 s | 4,6 s |
| 5a677b3 | 134 | 133 | 1 | 2 | 860 s | 4,0 s |
| 6291e86 | 134 | 132 | 0 | 1 | 818 s | 3,5 s |

Séries réelles (questions et tickets réels, jamais visibles ici ; « étendu » = le ticket prévu ou un autre du même problème) : 6291e86 donne N 48/49, D 14/17, U 13/13 en étendu, comme avant le lot, mais plus lentement — médianes 6,0 s, 6,7 s et 13,4 s contre 3,6 s, 7,4 s et 3,3 s avant le lot. Sur U : 66 lectures (110 s), 4 réflexions (48 s), 11 rédactions (22 s) pour 16 questions.
