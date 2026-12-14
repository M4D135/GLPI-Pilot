# Mission 30 — Contrôles qui laisseraient passer un code incorrect
Base relue : `8404b4e179a5ea159b1e4f886d9e13272300a006`.

1. **CERTAIN — `tests/TicketResolutionChecks/RelaisAnswerChecks.cs:774-776` (appel :425).**
   Entrée : le rédacteur factice lève directement `OperationCanceledException`, alors que `Ask` transmet toujours le jeton `default`.
   Effet : remplacer le jeton envoyé au rédacteur par `CancellationToken.None` laisse ce contrôle vert ; une véritable demande d’arrêt peut être perdue sans être détectée.
   Correctif minimal : transmettre un vrai jeton, suspendre le rédacteur sur une attente annulable, annuler après son démarrage et exiger l’annulation sans réponse de repli.

2. **CERTAIN — `tests/TicketResolutionChecks/RelaisAnswerChecks.cs:792` (même lacune à :404).**
   Entrée : le ticket 5501 change pendant `Write`, après préparation de « Remplacez le galet [1]. ».
   Effet : le contrôle exige seulement `Mode == "changed"` et des `Sources` vides ; un retour conservant l’ancien `Message`, ses `Points` ou son `Thread` passe encore.
   Correctif minimal : exiger le message neutre attendu et l’absence de points, de tickets associés et de fil contenant l’ancienne réponse.

3. **CERTAIN — `tests/TicketResolutionChecks/RelaisCudaChecks.cs:56-63`.**
   Entrée : `0/33`, ligne préfixée, `34/33`, allocation CUDA, puis `1/33` sont envoyés à la même instance avant les assertions.
   Effet : accepter zéro passe, car `34/33` remet `layers=false` ; supprimer l’exigence de mémoire (`Confirmed => layers`) passe aussi. Les deux mutations ont été reproduites en C#.
   Correctif minimal : une instance par scénario ; refuser séparément zéro avec allocation, chaque ligne invalide avec allocation, les couches seules et l’allocation seule.

4. **CERTAIN — `tests/TicketResolutionChecks/RelaisCudaChecks.cs:83-94` et :180-188.**
   Entrée : premier ZIP reçu, panne du second, essai préannulé, puis nouvelle installation.
   Effet : vider systématiquement le `.partial` et tout retélécharger passe : seule son existence est contrôlée, et `ArchiveHandler` ressert toujours l’archive complète sans compter les requêtes.
   Correctif minimal : refuser toute nouvelle requête du premier ZIP déjà reçu à la reprise et vérifier que l’essai annulé conserve ses octets.

Validation : suivi pas à pas ; preuve CUDA rejouée sur copies temporaires, sans diagnostic Windows ni téléchargement des archives.
