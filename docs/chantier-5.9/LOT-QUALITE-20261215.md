# Assistant · Lot qualité du 15 décembre 2026

Ce cahier couvre les changements de l’assistant de `32a964f` à `cb96d29` sur la PR #21. Le technicien interroge la bibliothèque locale avec Qwen4, la recherche par le sens et le reclasseur. OpenCode est désactivé. Le [guide du portable](MISE-EN-SERVICE-PORTABLE.md) indique comment le reproduire.

**Pour une demande de dépannage**, l’assistant cherche d’abord une solution documentée. **Pour une demande de tickets**, il cherche directement les dossiers qui décrivent le problème. **Si la personne nomme un dossier**, ce dossier est prioritaire.

## Comprendre la demande

Quand le modèle lit la demande, il donne en une ligne le genre, l’objet et un titre de ticket sans supposer de cause. Une conversation ou une demande vague peut tenir en un seul mot. Une suite peut signaler que la solution précédente a échoué. Si la ligne est illisible ou coupée à la limite de génération, la recherche reprend le message original. Un titre tronqué ne devient pas une requête. Le chat connecté à GLPI utilise lui aussi cette lecture courte avec les modèles qui lisent les tickets.

Une demande explicite de tickets reconnue à la formulation du message peut aller directement à la recherche des descriptions. En preuve stricte, une longue question terminée par un point d’interrogation et classée comme conversation est tout de même cherchée, sauf si elle porte sur l’assistant.

Quand la question demande des tickets ouverts, en cours, en attente ou en suspens, l’assistant conserve le statut demandé même si le titre proposé par le modèle l’omet. Il recherche directement les descriptions compatibles. Les tickets résolus ou clos ne sont pas lus comme solutions pour cette demande.

Une question au singulier comme « Quel dossier en cours décrit ce problème ? » peut viser un incident dont le statut a changé. Si aucun dossier examiné ne correspond, l’assistant peut signaler à part un seul dossier en attente, reconnu avec assurance par ses symptômes. Il annonce d’abord l’absence de correspondance dans les résultats en cours, puis donne le véritable statut et la date du relevé. Cette piste ne s’applique ni aux listes ni aux demandes explicitement limitées à un statut.

| Statut demandé | Dossiers admis |
| --- | --- |
| Ouvert | Nouveau, en cours ou en attente |
| En cours | Attribué ou planifié |
| En attente, en suspens | En attente |

## Répondre sur un dossier précis

- Pour une demande d’état, l’assistant consulte les numéros demandés. Il indique l’état au relevé en distinguant notamment « clos » et « résolu ». Il signale les dossiers absents de la bibliothèque.
- Pour une question de fond sur un ticket nommé, il présente au modèle des passages numérotés de la description, des suivis, des tâches et de la solution. Les passages portent leur date quand elle est connue. Si le dossier est long, la sélection privilégie les mots de la question et les passages récents.
- Le modèle choisit les passages. L’application vérifie que les dossiers sont toujours à jour dans la bibliothèque et reprend les passages mot pour mot. La rubrique de la source rappelle le type et la date des passages choisis dans le dossier. L’assistant peut aussi reprendre la solution entière si son texte d’origine est disponible.
- Si le modèle ne trouve aucun passage en lecture directe, il peut relire la sélection avec réflexion en mode automatique ou bas. Les modes élevé et très élevé évitent une seconde lecture identique. Quand la sélection est partielle, l’assistant limite son constat aux passages examinés, dossier par dossier.
- Si le dossier nommé ne permet pas de confirmer un geste, la carte peut rappeler un contrôle prévu ou demandé. Elle peut aussi distinguer un fait antérieur de la procédure qui suit. Ces passages datés portent la mention « Contexte ». Ils ne prouvent pas que le geste a eu lieu. Une lecture partielle ne permet pas cet ajout.
- Pour une suite sur le même sujet, l’assistant reprend les tickets cités ou, à défaut, ceux proposés dans le fil quand il y en a un ou deux. Une relance explicite sur le même dossier reste dans celui-ci quand il est identifié sans ambiguïté. Un nouveau numéro explicite prime. Si la personne signale l’échec d’une solution, les recherches suivantes écartent les solutions déjà essayées. L’assistant garde cette information et le sujet de départ même si sa dernière réponse ne montrait que des descriptions.

## Chercher et vérifier une solution

1. **Réunir les pistes.** La recherche combine les rangs obtenus par les mots et par le sens. Le reclasseur compare la question au titre, à la description et à la solution. Son ordre est combiné à celui de la recherche. Dans la limite de six candidats, la sélection peut aussi récupérer les deux premiers par le sens et le premier par les mots. Même avec une solution identique, chaque ticket doit être reconnu séparément.
2. **Lire le dossier entier dans la limite de place.** Pour juger s’il s’agit du même problème, le modèle lit le titre, la description, les suivis, les tâches et la solution, dans l’ordre chronologique des interventions. La lecture est limitée à 2 400 caractères. Quand tout ne tient pas, le texte réserve de la place à la description et à la solution et privilégie les interventions récentes.
3. **Décider.** La même consigne sert pour les solutions et pour les descriptions. Le modèle répond « oui » ou « non ». L’écart mesure sa préférence entre les deux réponses. Il est positif en faveur du « oui » et négatif en faveur du « non ». Le moteur ne fournit un écart que si chaque choix correspond à un jeton distinct et si le premier jeton choisi est bien l’un des deux. La note du reclasseur sert à ordonner les lectures.
4. **Citer.** Parmi les solutions reconnues et utilisables, seule la mieux reconnue sert de source. En preuve stricte, l’application cite la solution telle qu’elle est écrite, sans rédaction libre, fiche ou document supplémentaire. Une simple clôture administrative est écartée des solutions.
5. **Chercher les descriptions.** Pour un problème nouveau sans solution confirmée ni autre pièce pour répondre, l’assistant passe aux descriptions, tickets ouverts compris. Il réutilise les avis déjà obtenus pour la même question, le même texte et la même consigne. Un candidat sauté lors de la recherche des solutions peut encore être lu à cette étape.

### Quand arrêter de lire

| Recherche en cours | Règle |
| --- | --- |
| Solutions, premier « oui » assuré | Arrêt dès un écart d’au moins 2. Un « oui » plus faible laisse la lecture continuer. Même une clôture administrative peut provoquer cet arrêt. Le ticket peut ensuite être montré pour sa description. |
| Solutions, refus dès le départ | Il faut trois lectures donnant chacune « non » avec un écart inférieur ou égal à −5, uniquement des refus nets depuis le début et un repli possible sur les descriptions. Un avis réutilisé ne compte pas comme une nouvelle lecture. Voir les exceptions ci-dessous. |
| Descriptions après une demande de dépannage | Arrêt dès un « oui » d’écart au moins égal à 6, au premier comme au second tour. |
| Demande explicite de tickets | Tous les candidats du tour engagé sont lus, même après un « oui » net. Un « oui » au premier tour dispense du second. |

**Après trois refus nets**, l’assistant poursuit la lecture des solutions pour une relance, après un essai infructueux ou pour le profil Utilisateur. Il continue aussi si un candidat restant a été écarté ou n’a pas de description exploitable, si une fiche ou un document peut répondre avant les descriptions, ou si cette vérification échoue. Il vérifie de nouveau la validité des documents trouvés avant les dernières lectures.

### Si la lecture s’interrompt

- Seuls les tickets déjà reconnus peuvent encore servir de source ou apparaître comme voisins. Sans solution reconnue, l’assistant peut encore chercher dans les descriptions. Les tickets refusés, exclus ou déjà essayés restent écartés.
- Si le moteur dépasse le délai, l’assistant ne lui envoie plus de demande pour cette question. Il peut restituer une solution déjà reconnue sans nouvelle rédaction. La question suivante dispose de ses propres essais.
- Un « oui » provisoire en cours de vérification ne suffit pas si la réflexion échoue. Une réflexion interrompue compte dans les deux essais automatiques. Une fois les deux essais consommés, une panne ne rétablit aucun avis incertain en attente de confirmation.

## Élargir la recherche des descriptions

**Premier tour.** L’assistant réunit les résultats par les mots et par le sens. Il sélectionne les trois premiers du reclasseur, le plus proche par le sens et les premières pistes de la recherche de solutions présentes dans ce groupe. Un même candidat ne compte qu’une fois.

**Second tour, uniquement sans « oui » au premier.** La recherche va plus loin par le sens. Elle ajoute les voisins du titre proposé par le modèle si ce titre est disponible, différent de la question et utilisable pour la recherche. Parmi les candidats restants, elle sélectionne les cinq premiers du reclasseur et les deux descriptions les plus proches du titre. Si aucune de ces lectures ne donne de réponse à une recherche de tickets, le reclasseur peut examiner les nouveaux dossiers encore non lus dont la catégorie, les suivis ou la solution ajoutent un mot de la demande absent du titre et de la description. Le modèle lit ceux qui entreraient dans les cinq premiers avec ce complément. Aucun dossier déjà retenu ne perd sa place. Pour une procédure sans solution confirmée, elle peut ensuite lire les deux solutions les plus proches du titre, dans ce même tour, sans déplacer une description ni relire un dossier. Le modèle doit toujours reconnaître le problème sur la question d’origine. Un candidat refusé reste exclu. La règle d’arrêt dépend toujours du type de demande.

Si la recherche par le sens ou le reclassement manque, la recherche par les mots peut encore fournir des tickets à vérifier. Les deux tours décrits ici supposent que les deux composants fonctionnent.

## Relire avant de conclure

- **Relecture des refus.** Si aucun ticket n’est reconnu à l’issue des lectures de solutions ou des tours de descriptions, le modèle relit jusqu’à trois refus, du plus proche du « oui » au plus éloigné. Il faut un écart mesuré strictement supérieur à −5. La question passe avant le dossier. Un refus repris d’une lecture précédente est exclu de cette sélection. Le premier « oui » met fin à ces relectures.
- **Réflexion automatique.** En l’absence de « oui » d’écart au moins égal à 2, Qwen4 peut réfléchir sur les avis dont l’écart absolu est strictement inférieur à 2. Les solutions et le repli sur les descriptions se partagent au plus deux réflexions pour la même question. Si cette vérification est engagée, le premier « oui » réfléchi suffit. Un avis écarté après vérification ou faute d’essai disponible ne bloque pas la recherche élargie. Si tous les avis réfléchis sont négatifs, aucun ticket n’est retenu à cette étape.
- **Résultat vide.** Après avoir lu les tickets, l’assistant peut indiquer qu’il n’a trouvé aucune description correspondante dans les résultats examinés. L’absence d’un mot ne suffit pas à exclure un problème décrit autrement.

## Choisir les tickets à montrer

Le premier ticket retenu est celui dont le « oui » est le plus net. Pour une question d’existence au singulier (« Y a-t-il un ticket… ? »), l’assistant s’en tient au meilleur exemple si les avis permettent de le départager. Les ex æquo restent visibles. La recherche d’une liste garde également les voisins admissibles. Pour proposer un voisin, deux conditions doivent être réunies, pour les solutions comme pour les descriptions.

- Son propre « oui » a un écart **d’au moins 2**.
- Il est **à moins de 2 points** du premier. Une différence d’exactement 2 points l’écarte.

Si aucun « oui » ne dispose d’un écart mesuré, la recherche des descriptions garde les tickets reconnus dans la limite d’affichage. La sélection des solutions garde alors seulement le premier.

Dans les résultats par description, l’assistant montre jusqu’à cinq tickets avec leur état au relevé quand il est connu. Pour un ticket encore ouvert, il garde le symptôme dans son contexte et ajoute le dernier suivi ou la dernière tâche datée disponible. Un constat antérieur daté peut aussi figurer sur la carte, par exemple si le dernier suivi indique seulement la transmission du dossier. Quand un seul ticket est proposé, la phrase de présentation le nomme. Un ticket reconnu peut aussi montrer sa solution enregistrée, hors simple formule de clôture.

### Citer une solution trouvée dans les descriptions

Si la personne demande quel dépannage a fonctionné ou comment procéder, l’assistant peut citer la solution du seul ticket retenu par la recherche des descriptions. En preuve stricte, la lecture doit s’être terminée sans panne et le « oui » doit avoir un écart d’au moins 2. L’application reprend le texte enregistré et vérifie l’extrait dans la bibliothèque, sans nouvel appel au modèle.

Une demande de liste garde ses cartes. Une clôture administrative, un voisin, un refus, une exclusion ou un essai déjà signalé ne suffisent jamais à produire cette citation. Une référence explicite conserve la priorité.

### Vérifier la version et la date

Avant de joindre la solution à une description reconnue, l’assistant compare les empreintes des contenus. Si elles diffèrent, il signale le changement de la bibliothèque. La date de relevé peut servir au classement. Elle ne sert pas de date de modification quand celle-ci manque. Un état observé reste daté du relevé.

### Si la mémoire graphique manque

Un manque de mémoire au chargement du modèle principal provoque une attente avant un nouvel essai. Il n’incrémente pas le compteur des pannes qui écartent la puce graphique pour le reste de la session.

## Relire un essai

La [notice du journal](../JOURNAL-ASSISTANT.md) détaille les commandes et les fichiers privés.

- La relecture, l’enregistrement du rapport, le chargement dans le banc et l’effacement ciblent l’essai affiché par son identifiant. Un essai disparu ne peut pas en désigner un autre.
- Le rapport copié ou enregistré reste sans texte des échanges. Les alias remplacent les références entières, y compris les numéros longs dans les constats.
- Un avis en cours de saisie reste disponible à l’arrêt après un changement de conversation. La fermeture normale attend les écritures engagées. Seul l’arrêt de l’essai ajoute la ligne de fin.
- La relecture compte les lignes abîmées, poursuit avec les suivantes et conserve le dernier avis valide. Vérifier séparément la présence de la fin et le nombre de lignes illisibles.
- Le juge local reçoit les citations affichées dans la limite du dossier transmis. Une simple politesse ne remplace plus le contexte technique précédent. Un critère rejeté suffit à classer la réponse comme mauvaise, même si un autre reste indéterminé.

## Mesures sur le portable de production

Le HP EliteBook X Flip G2i de 32 Go utilise Qwen4-35B-A3B en réflexion automatique avec reclasseur. Ces séries ont servi à la mise au point. Chaque ligne correspond à une version effectivement mesurée. Les durées additionnent les temps de réponse.

### Jeu inventé de 144 questions sur 288 tickets

Le score automatique exige notamment une citation pour les demandes de solution et tous les tickets attendus pour une liste. Le juge Codex examine aussi le texte et les sources visibles.

| Version | Critère automatique | Bonnes selon le juge | Inventions signalées | Hors sujet | Durée totale | Médiane |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `0e4bfeb` | 106 | 74 | 8 | 8 | 756 s | 4,6 s |
| `5a677b3` | 134 | 133 | 1 | 2 | 860 s | 4,0 s |
| `6291e86` | 134 | 132 | 0 | 1 | 818 s | 3,5 s |
| `d70cdf0` | 134 | 132 | 1 | 0 | 773 s | 3,5 s |
| `22b42fb` | 134 | 132 | 1 | 0 | 787 s | 3,5 s |
| `06c5336` | 136 | 134 | 0 | 1 | 748 s | 3,0 s |

Pour B07-09, le 22 mars 2026 figure dans la ligne de solution du ticket inventé 707. Le relevé date du 14 décembre. Le juge a signalé la date comme invérifiable sur `d70cdf0` et `22b42fb`, car la source affichée omettait la date de la ligne.

À la révision `06c5336`, la source du ticket 707 affiche la date du passage. Les questions B02-05 et B04-04 retrouvent les tickets attendus, sans perte de ticket attendu sur le jeu. Sur B02-04, le juge relève un voisin hors sujet à côté du bon ticket. Cette mesure précède la citation directe depuis les descriptions et le traitement des questions d’existence au singulier.

Le cas B08-05 demande un dossier « en cours » et attend le ticket 817, classé « en attente ». Ces deux statuts sont distincts dans GLPI. Le cas reste dans le score avec son critère initial.

### Séries réelles

Le juge du Spark compte les cas avec un ticket attendu. Le score strict exige ce ticket. Le score étendu accepte aussi un autre ticket décrivant le même problème. Les durées incluent toutes les questions de chaque série, y compris celles sans ticket attendu.

| Version | N sur 49, strict / étendu | D sur 17, strict / étendu | U sur 13, strict / étendu | Durées N / D / U |
| --- | ---: | ---: | ---: | ---: |
| `d70cdf0` | 46 / 48 | 10 / 14 | 12 / 13 | 564 / 202 / 190 s |
| `22b42fb` | 46 / 48 | 11 / 15 | 12 / 13 | 571 / 207 / 192 s |

Le cas D06 explique le gain d’un ticket sur D. Les deux versions montrent aussi trois tickets jugés proches sur N et D. Ces tickets ne sont pas assimilés à des réponses au même problème.
