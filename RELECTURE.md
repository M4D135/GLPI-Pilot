# R08 — Lecture des incidents

- CERTAIN — RelaisIncidentIntent.cs:396-398,485. Pour « Quels tickets parlent de scans blancs ? », un premier candidat reçoit « oui ». Le voisin sémantique near[0], seul ticket décrivant la panne exacte, n’est pas dans leading et son score est inférieur à best − ConfirmedBehind.
  La première sélection l’inclut, mais le second filtre le saute malgré la lecture garantie ligne 393. Le technicien ne le voit pas. Exempter near[0] des deux seuils de la ligne 485.

- CERTAIN — RelaisIncidentIntent.cs:486-488,411-414. Un unique candidat dépasse ConfirmedTwice et MeantScore. Le modèle répond « non », puis sa seconde réponse est vide, ce qui lève une exception (RelaisAnswer.cs:681).
  L’ajout à refused n’a jamais lieu. Le classement réaffiche le ticket refusé. Enregistrer le refus dès le premier « non » et le retirer uniquement sur un « oui » explicite.

- CERTAIN — RelaisIncidentIntent.cs:412-414,427-429. En recherche explicite, A obtient deux « non ». B dépasse MeantScore et WordsScore mais reste sous le score de A moins MeantBehind. La confirmation de B échoue et B est absent des résultats par mots.
  A fixe encore le seuil du repli, puis disparaît. B, seul résultat admissible, disparaît aussi. Calculer le maximum après exclusion des refus et traiter le cas sans candidat restant.

- CERTAIN — RelaisIncidentIntent.cs:502-509,343-345,262. Six tickets à égalité par mots, sans classement sémantique, avec cinq « oui » consécutifs. La boucle s’arrête au cinquième mais renvoie les six avec Read = true.
  Le compteur inclut le sixième sans avis du modèle. Si la première fiche a disparu entre les deux lectures, elle figure même dans les cinq affichées. Renvoyer kept après confirmation réussie et compter séparément les candidats bruts si nécessaire.
