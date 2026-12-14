# R01 — Journal d’une question

## CERTAIN — Un avis en cache hérite des mesures du dernier appel
RelaisJournal.cs:52-53,80. Question sans solution vérifiée, un seul ticket proche, assez bien classé pour être relu. Le modèle répond « non » deux fois avec des écarts différents.
RelaisIncidentIntent.cs:486-488 écarte le ticket. RelaisAnswer.cs:974-982,687-688,700-701 reprend le premier « non » en cache, sans nouvelle mesure, puis appelle Judged.
Le journal montre un troisième avis marqué relu=false avec l’écart et l’indicateur de réflexion de la seconde lecture. L’opérateur peut croire à un nouvel appel.
Correctif minimal — signaler le retour du cache et ne pas émettre de nouvel avis dans ce cas. Conserver les deux avis d’origine.

## CERTAIN — Réflexion invisible en processus court
RelaisJournal.cs:52-53,80-84. Avec le niveau high sur un modèle acceptant la réflexion systématique sur les tickets, le moteur résident indisponible, la préparation privée produit une note puis la réponse vaut « oui ».
RelaisLocalModel.cs:411-419,803-807,863 envoie deux mesures dont ThoughtTokens reste à zéro par défaut (ligne 22). La dernière remplace la première.
L’opérateur lit reflechi=false malgré la préparation utilisée. Les deux étapes moteur ne distinguent pas la préparation de la réponse.
Correctif minimal — marquer la passe privée dans la mesure et cumuler cet indicateur sur les passes du même appel avant de journaliser l’avis.
