# R05 — Journal de l’Assistant
Chemins relatifs à web/js/pages/.

- CERTAIN — relais.js:240 et relais-journal.js:57-72. Arrêter A, démarrer B dans le même fil, poser une question dans B puis noter la première réponse de A.
  Seul le numéro 1 est envoyé. L’hôte l’accepte pour B et attribue l’avis à la mauvaise réponse. Lier chaque formulaire à l’identifiant d’essai, le vérifier à l’enregistrement et désactiver les anciens formulaires à l’arrêt.
- CERTAIN — relais.js:617,985-992 et relais-journal.js:15,72. Quitter la page pendant un essai, revenir puis cliquer sur « Bonne » sous une réponse antérieure.
  Le fil réutilisé conserve le signal annulé. bridge.js:8 rejette avant envoi et ui.js:31 masque AbortError. Le choix reste coché sans être enregistré. Rebrancher les formulaires de l’essai actif sur le signal de la nouvelle page.
- CERTAIN — relais.js:716,806-810. Double-cliquer sur « Envoyer » pendant une recherche lente.
  Le premier clic définit chat.pending (178), le second appelle stopPending (95-97) sur le même bouton et interrompt la réponse. Ignorer les clics de détail supérieur à 1 lors du passage à « Arrêter ».
- CERTAIN — relais-journal.js:63-75. Enregistrer « Fausse », puis modifier le commentaire ou le ticket attendu sans recliquer sur « Noter cet avis ».
  « Avis noté » reste affiché pour des valeurs absentes du rapport. Signaler toute saisie non enregistrée et ne confirmer que si les champs correspondent encore aux valeurs envoyées.
- CERTAIN — relais-journal.js:28,63-75. Choisir « Incomplète », saisir un commentaire puis arrêter l’essai avant de valider.
  L’arrêt ferme le journal sans avertissement. Le formulaire reste visible mais la validation est désormais refusée. Vérifier les avis en attente avant l’arrêt et proposer de les enregistrer ou de les abandonner.
- PROBABLE — relais-journal.js:63-73. Valider « Fausse » avec un ticket attendu puis cliquer sur « Bonne » pendant la recherche du ticket.
  Seul le bouton cliqué est verrouillé. Si le premier appel termine en dernier, le journal reçoit « Fausse » après « Bonne » alors que « Bonne » reste cochée. Sérialiser les envois par réponse et verrouiller tout le groupe pendant la sauvegarde.
- CERTAIN — relais.js:200-214. Pendant un essai en direct, obtenir une préparation d’action dont l’état diffère de « search ».
  La question est comptée mais answer reste null et judged(answer) ne propose aucun avis. Renvoyer le numéro enregistré avec l’action et appeler judged(answer ?? action).
