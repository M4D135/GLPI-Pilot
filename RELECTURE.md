# R12 — Date et mots joints

- CERTAIN — RelaisIncidentDescriptions.cs:31,55-56. Recherche « installation scanner », seul ticket confirmé « Installation du clavier », sans validation par modèle.
  « installationscanner » et « installation » deviennent tous deux « install ». Best attribue aussi « scanner » au clavier. Le ticket passe le filtre du matériel et compte deux correspondances (RelaisIncidentIntent.cs:544-555).
  Comparer le composé à la forme normalisée du mot entier avant tout regroupement par famille. Réserver Key aux termes restitués.

- CERTAIN — TicketLibraryResolutionService.cs:207-211. Recherche « cartes et carte mère », description « Cartemère défectueuse ».
  Seul « carte » porte « cartemere ». DistinctBy conserve « cartes » sous la même clé et perd ce collage. Best ne crédite que « mère » au lieu des deux mots, ce qui dégrade le classement.
  Regrouper par clé canonique et réunir les Joined de toutes les graphies avant de retenir le premier libellé.

- PROBABLE — RelaisPresent.cs:26-30. « Le serveur est-il en panne ? » avec une source sans SolvedAt, observée le 12/06/2026 lors de la relecture d’un ancien ticket.
  TicketLibraryRelaisAssistant.cs:621-622 copie ObservedAt dans ReadAt. Le repli annonce le 12/06 comme date du ticket alors que seule la lecture est datée.
  Séparer la date de lecture de celle du ticket et signaler explicitement une date de ticket inconnue.

- CERTAIN — RelaisPresent.cs:28-30. Même question avec deux tickets similaires, l’un daté du 03/03/2026, l’autre sans date.
  OfType écarte la date absente. La réponse affirme que le plus récent remonte au 03/03 sans pouvoir les départager. Si les deux dates manquent, même la mise en garde disparaît.
  Toujours conserver l’avertissement et présenter le maximum comme la dernière date connue si la liste est incomplète.
