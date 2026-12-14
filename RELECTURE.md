# R09 — Moteur résident
- CERTAIN — RelaisLlamaNative.cs:299,665,711,312. Avec 4 092 jetons d’entrée sur 4 096, sans réflexion ni grammaire, demander 32 jetons et obtenir quatre jetons ordinaires.
  Au quatrième, 4 095 + 1 provoque une sortie de boucle. Le moteur renvoie « ok » avec quatre jetons et aucune indication de coupure. Signaler la limite atteinte et traiter explicitement cette réponse incomplète.
- PROBABLE — RelaisLlamaNative.cs:698,657,641,666. En mode Plain, si le dernier lot du prompt remplit exactement Batch et que la grammaire impose au moins deux jetons initiaux (par exemple le début du JSON objet), Forced ajoute au moins un jeton au lot plein.
  Decode reçoit plus de jetons que le NBatch demandé ligne 552. Si le plafond natif coïncide avec Batch, le calcul échoue et le moteur résident est perdu. Découper pending en lots de taille Batch avec positions consécutives.
- PROBABLE — RelaisLlamaNative.cs:627,686. Si le vocabulaire découpe « oui » en « ou » puis « i » et garde « non » entier, seul le logit de « ou » est comparé à celui de « non ».
  Un début très probable peut masquer une suite improbable et supprimer la seconde lecture du ticket (RelaisLocalModel.cs:370). Exiger deux jetons uniques distincts, sinon signaler un écart nul pour déclencher la relecture si elle est activée ou comparer les log-probabilités des mots entiers.
- CERTAIN — RelaisLlamaWorker.cs:175-191,204. Annuler après l’écriture lorsque la réponse complète est déjà dans le tube. Si ReplyAsync finit avant WhenAny, les deux tâches sont terminées et la première, answer, gagne.
  Les morceaux peuvent être ignorés puis la réponse annulée rendue comme un succès. Revérifier ct avant de rendre la réponse une fois la trame finale consommée.
- PROBABLE — RelaisLlamaNative.cs:292,491,770-771,277. Si le premier décodage de contrôle graphique est interrompu par annulation et que le processus survit, le chemin des poids reste enregistré.
  Au prochain appel identique, loaded vaut faux et VerifyWriting est sauté. Une puce calculant faux peut alors produire des réponses sans contrôle. Décharger le modèle si le contrôle est interrompu, ou mémoriser sa réussite séparément.
  Même scénario pour les vecteurs (824,829,868) et le classement (932,936,963), où chip reste faux à la réutilisation.
