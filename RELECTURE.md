# R10 — Choix du moteur et reprise

- CERTAIN — RelaisLocalModel.cs:652-655,670 et RelaisGraphicsRuntime.cs:39-53. Toutes les dix minutes, les vecteurs passent sur CPU dans le résident graphique faute de place (RelaisLlamaNative.cs:425-429), puis le modèle de rédaction ne tient toujours pas après déchargement (457-458).
  Chaque succès CPU efface les échecs graphiques avant la rédaction. La limite de trois échecs reste inaccessible et le démarrage inutile se répète. Réinitialiser le compteur de rédaction uniquement après une génération graphique réussie.

- CERTAIN — RelaisLocalModel.cs:599,666 et RelaisLlamaNative.cs:827,885-886. Une allocation temporairement impossible renvoie un contexte vectoriel nul sur la puce.
  Le statut unsupported inscrit les poids dans ResidentRefused. Même après libération de la mémoire et arrêt du résident (502-506), les recherches suivantes perdent les vecteurs. Distinguer l’échec d’allocation de l’incompatibilité et réessayer sur CPU sans mémoriser de refus permanent.

- CERTAIN — RelaisLocalModel.cs:628,667 et RelaisLlamaNative.cs:935,1016-1017. Le contexte de reclassement ne peut être alloué sur la puce alors que le CPU pourrait le créer.
  Le statut declined laisse les passages dans leur ordre initial et bloque les essais suivants sur ce résident, même lorsque la mémoire revient. Sur échec d’allocation graphique, relancer une fois sur CPU avant de suspendre le reclassement.

- CERTAIN — RelaisDecisionHardware.cs:32 et RelaisLocalModel.cs:485-488. Avec le serveur CUDA actif, une mesure réussie indique un total positif et zéro octet physique libre.
  Le test available <= 0 autorise les modèles de recherche malgré la marge de 1 Gio. Même confusion sur puce intégrée si le budget graphique suffit (RelaisLlamaNative.cs:404). Réserver le cas inconnu à Total == 0 et appliquer les seuils dès que le total est connu.

- CERTAIN — RelaisLocalModel.cs:601,639-645,655. La puce s’arrête après avoir consommé 90 % du délai et le CPU prend encore 80 % du délai initial, sans annulation externe.
  La réponse arrive à 170 % du temps imparti car la reprise réarme le délai entier. Transmettre le temps restant après arrêt du résident et signaler le dépassement si ce temps est épuisé.
