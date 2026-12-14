# R14 — Temps de réponse sur portable 32 Go sans carte dédiée
Analyse statique de de5fae9, profil technicien. Chemins relatifs à src/GlpiPilot/Core.
- CERTAIN — TicketLibraryRelaisAssistant.cs:336, RelaisIncidentIntent.cs:357,473,502-506, RelaisAnswer.cs:679-688,974.
  « Cherche les tickets concernant le scanner bloqué », lecture activée, sans reclassement, deux tickets retenus de même titre et description.
  FindAsync reçoit Confirmation sans mémoire. PlacedAsync attend deux fois le modèle sur le même texte avant affichage. Réutiliser Remembered par demande en conservant la clé (question, texte, again) et les deux fiches.
- CERTAIN — RelaisAnswer.cs:195,666,677,860,971-976, RelaisRecall.cs:51-55, RelaisIncidentIntent.cs:274-275,290-293,372-378.
  « imprimante bloquee » sans fil ni enrichissement, vecteur obtenu, réponse vide sans solution ni exclusion, reclassement actif et recherche lexicale non nulle.
  Described conserve le message. Le repli sur les descriptions attend un deuxième encodage BGE identique. Réutiliser le vecteur réussi par texte exact après Cut, pour cette question seulement.
- CERTAIN — RelaisIncidentIntent.cs:372,378-381,465,521-540,572.
  Recherche explicite avec classement et vectorisation actifs, résultat lexical non vide et aucun voisin vectoriel.
  WordsAsync(rank) répète les comptages, les deux recherches et la lecture séquentielle des candidats avant de rendre le même résultat. Si found.Kept est non vide, passer directement found à PlacedAsync.
- CERTAIN — RelaisSearch.cs:141-142,154-157,178-192.
  « Scanner bloqué », reclassement actif et un seul candidat lisible. RankedAsync construit le cas puis renvoie null faute de deux cas à ordonner.
  L’utilisateur attend une seconde lecture des clôtures et du ticket et une seconde sélection de solution. Renvoyer le lot déjà construit quand il contient au plus un cas.
- CERTAIN — RelaisDocumentRecall.cs:67-77,85-86,100-101,117.
  Question avec un seul passage documentaire valable et reclassement actif. Pick(limit) puis Pick(RerankPassages) refont la fusion et attendent deux contrôles du même passage avant de renoncer au classement.
  Construire un seul lot de taille max(limit, RerankPassages) et utiliser son début en secours. Garder la validation finale de RelaisAnswer.cs:913.
- CERTAIN — TicketLibraryRelaisAssistant.cs:324-325,341, RelaisAnswer.cs:814,823-827, RelaisDocumentRecall.cs:110,128-132.
  « Merci » après une réponse citant un document toujours valide, modèle actif. Les deux AskAsync attendent chacun ReadPassageAsync pour chaque citation avant la réponse fixe.
  Transmettre le fil déjà vérifié au second appel et conserver le contrôle pour les appels directs.
