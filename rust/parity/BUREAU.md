# Personnaliser GLPI Pilot

## Organiser ses tickets

Ouvrir **Tickets**, puis choisir le numéro d’un ticket du relevé. À partir de 1 200 × 720 pixels utiles, la liste reste à gauche, la fiche occupe la partie supérieure droite et le suivi la partie inférieure droite. Sur un écran plus petit, **Retour à la liste** ramène à la recherche. Le lien du numéro ouvre la fiche. Le clic droit permet aussi de lire la cellule source.

À 1 920 × 1 080 et 100 %, le menu de 214 px et le bandeau de 60 px laissent place aux menus, aux onglets, à la barre d’actions et au bureau. Les deux lignes de pied commencent à y = 1 008. Les séparateurs sont au centre des surfaces utiles. La grille affiche des lignes de 31 px. La recherche du journal porte sur les quatre premiers événements déjà affichés. **Consulter les observations** donne accès aux rubriques recueillies et signale les limites du relevé.

| Geste | Effet |
| --- | --- |
| Glisser le titre d’un volet sur un autre | Échanger leurs places. Le premier clic sur un volet inactif lui donne la main. |
| Alt avec une flèche sur le titre du volet | Déplacer le volet sans changer de ticket. |
| Glisser un séparateur ou le sélectionner au clavier | Régler sa position entre 35 et 65 %. Les flèches déplacent de deux points. Entrée ou un double clic recentre. |
| Flèche sortante dans le titre d’un volet | Détacher une copie du texte de ce volet en lecture seule. La liste, la fiche et le suivi ont chacun leur commande. |
| Deux rectangles dans un titre de volet | Agrandir ce volet ou rétablir les trois. La même icône sur un aperçu de section réunit les sections. |
| Répartir → Personnaliser le bureau | Choisir les trois positions, les proportions, le côté et la largeur du menu, le contenu des onglets et la hauteur des lignes. Rétablir le bureau standard recentre les volets, réordonne les onglets ouverts et remet les épingles par défaut. |
| Glisser un onglet ou employer Alt avec gauche, droite, Début ou Fin | Modifier l’ordre des onglets. Échap ou la perte de focus annule le glissement. |
| Menu d’onglet ou clic droit | Épingler, désépingler, déplacer, détacher la section active si elle le permet ou fermer. Le bouton + rouvre les sections autorisées. |
| Alt + M, Alt + R, Alt + Z | Ouvrir Répartir, réunir ou annuler un placement. |
| Alt + P, Alt + D | Personnaliser le bureau, détacher un aperçu de la section active si elle le permet. |
| Alt + Maj + D ou glisser l’onglet actif hors du bureau | Déplacer l’onglet avec ses commandes dans une fenêtre Windows. |
| Rattacher, croix Windows ou Alt + R | Rendre les commandes au bureau. Glisser le titre intérieur vers le repère bleu de la barre pour choisir la position de retour. |
| Bord du menu latéral | Glisser pour régler la largeur ou le sélectionner et utiliser les flèches. Entrée ou un double clic revient à 214 px. |
| Alt + Espace dans la fenêtre Windows | Choisir un écran ou l’un des treize placements sur l’écran courant. Chaque fenêtre dispose de ces deux commandes. |

Le menu peut occuper de 160 à 440 px à gauche ou à droite. La place réellement disponible peut en limiter la largeur. La hauteur des lignes se règle de 24 à 56 px par pas de 1 px. Les onglets affichent les titres, les icônes ou les deux. En mode icônes, le nom reste disponible au survol et pour le lecteur d’écran. Le bouton **Sélection** ouvre la vérification des tickets cochés avant [partage avec Relais](CONSOLE.md).

### Reconnaître les commandes

Les titres, le relief des cartes, le dégradé des actions principales et les couleurs des espaces reprennent la palette de GLPI Pilot. La grille conserve les libellés des statuts. En contraste renforcé, les effets de surface laissent place aux couleurs du thème. Sur un volet étroit, le survol des boutons de filtrage indique leur nom. Le texte des boutons reste dans le document pour les technologies d’assistance.

Les pictogrammes communs suivent les [tracés publics de WAPTEXT](https://github.com/M4D135/WAPTEXT/tree/codex/console-wapt-27/Rust/interface). **Détacher** utilise la flèche vers le haut et la droite, **Réunir** deux rectangles, **Répartir** un volet latéral. Les dessins occupent 15 px, avec un trait de 1,75 sur 24 unités. Le filtre en entonnoir garde son trait de 2 unités. Les chevrons et les étoiles des onglets occupent 12 px. Le nom accessible est porté par le bouton. Les icônes métier et le logo restent ceux de GLPI Pilot.

### Retrouver trois dispositions

Dans **Personnaliser le bureau**, choisir **Sauver 1**, **Sauver 2** ou **Sauver 3**. Le bouton applique les réglages du formulaire et garde aussi l’ordre et les épingles des onglets. **Remplacer** écrase uniquement l’emplacement indiqué. **Charger** remet ces réglages en conservant le travail actif, même si son onglet manquait dans la sauvegarde. **Rétablir le bureau standard** conserve les trois emplacements. Les filtres, les données, le thème et le choix des colonnes sont indépendants de ces emplacements.

## Ce qui reste local

Le moteur Rust garde les positions, les dimensions, les identifiants de section et les épingles dans les préférences protégées du profil. La démonstration garde ses modifications en mémoire. La restauration ne valide aucune section au nom de l’utilisateur. Seules les sections effectivement visitées pendant la révision courante fournissent des aperçus. Les commandes et les titres des tickets ne font pas partie des préférences du bureau.

Le trio d’un ticket partage la liste, la fiche et le journal existants. Dans la grille du bureau principal, un espace est interactif et les autres sont des aperçus de lecture. Données et Réglages restent hors de cette grille. Les fenêtres Windows détachées restent interactives indépendamment de la grille. Alt + D conserve la fenêtre de texte en lecture seule pour les sections qui proposent un aperçu.

### Travailler sur plusieurs écrans

1. Activer un onglet autorisé parmi **Accueil**, **Tickets**, **Interventions**, **Supervision**, **Données** et **Réglages**. Utiliser **Alt + Maj + D** ou **Détacher dans une fenêtre interactive** dans le menu de l’onglet ou dans **Répartir**. On peut aussi glisser l’onglet actif hors du bureau. Le glissement commence après 7 px. Échap ou la perte du focus l’annule.
2. Ouvrir un autre onglet et répéter le geste. Les six peuvent rester ouverts en même temps, chacun dans sa propre fenêtre. Dans la barre d’onglets, la flèche sortante signale une fenêtre détachée. Cliquer sur son onglet pour la ramener au premier plan.
3. Dans chaque fenêtre, utiliser **Alt + Espace → Déplacer vers un écran…** pour choisir un moniteur, puis **Placer cette fenêtre…** pour la positionner. On peut aussi la déplacer par sa barre de titre Windows. Si un écran disparaît, le bureau vérifie que la barre de titre reste accessible. Quand un seul écran reste actif, les fenêtres détachées en taille normale reviennent entièrement dans la zone de travail. Un second contrôle après le changement d’échelle corrige les décalages de bord sans activer les fenêtres.
4. Dans une fenêtre, utiliser **Alt + R**, **Rattacher** ou la croix Windows pour rendre cet onglet au bureau. Les autres fenêtres restent ouvertes. Pour choisir la position de retour, glisser le titre intérieur vers le repère bleu de la barre d’onglets.
5. Pour les récupérer toutes, utiliser **Alt + R** dans le bureau principal ou **Répartir → Tout rattacher**. Les commandes et saisies restent dans les pages d’origine pendant la session.

Le document principal reste seul responsable des commandes. Chaque fenêtre partage la session et ses droits. Une ouverture manuelle exige une visite de la section et un geste. La reprise locale exige une visite autorisée et une demande unique pour la fenêtre mémorisée. Une disposition enregistrée ne donne aucun droit. Le masquage, les changements de profil, de révision ou de source et les confirmations interrompent le détachement. Le placement ne lance ni collecte, ni enregistrement de formulaire.

Sur un paquet isolé sans données personnelles, lancer `Check.ps1` avec `-Tabs -InteractiveDesktop` et les paramètres `-Client` et `-Reports` habituels. Le scénario `--check-tabs` compare les rectangles Windows aux placements demandés, effectue 30 allers-retours puis ouvre les six fenêtres ensemble deux fois. Il dénombre les écrans de la session, vérifie chaque fenêtre, ferme Données seule, contrôle la récupération des saisies et vérifie le masquage collectif. Il utilise des gestes générés dans WebView2 et des messages Windows. Un seul moniteur détecté ne permet pas de valider le déplacement physique entre écrans. La recette ne change pas la configuration du poste.

### Contrôler le premier plan et plusieurs moniteurs

Au clic sur un onglet détaché, GLPI Pilot demande une seule activation. La fenêtre doit être visible, restaurée, active et au premier plan de Windows. Si le système garde une autre application au premier plan, le bureau suggère **Alt + Tab**. Il ne recommence pas la demande.

Pour une recette stricte, ouvrir une session Windows déverrouillée et étendre le bureau sur deux écrans. Lancer `Check.ps1` avec `-InteractiveDesktop -Tabs -RequireForeground -RequireTwoScreens`. Donner le focus initial au bureau de test et le laisser dérouler le scénario. La recette passe par les six boutons d’onglet et exige trois mesures consécutives du premier plan par fenêtre. Elle mesure les treize placements de chaque fenêtre sur chaque écran, puis vérifie la présence de trois fenêtres distinctes sans recouvrement par écran. Si le bureau est verrouillé ou si une autre application conserve le premier plan, le contrôle strict échoue.

Avec exactement deux écrans de test, ajouter `-WaitForUnplug` pour contrôler aussi le retour sur un écran. Retirer le second écran à l’apparition de `native waiting for display removal` dans le journal. Le banc attend jusqu’à une minute que les six fenêtres, avec leurs champs, reviennent dans la zone de travail restante. Les six rectangles doivent rester identiques dans cette zone pendant au moins une seconde. Le journal conserve leurs coordonnées finales. Le client ne pilote aucun périphérique et n’installe aucun pilote.

La couche de présentation utilise les ressources WebView2 de la version 6.4 et les adaptations locales de leur DOM et de leurs styles. Les tests les retirent en sens inverse pour vérifier les octets de la référence. Le client Rust applique le nom **GLPI Pilot** au démarrage et dans la fenêtre. La clé de stratégie existante et les formats d’échange historiques sont conservés.

## Reprendre les fenêtres au lancement

La fermeture normale du bureau retient la fenêtre principale, les onglets interactifs détachés, leurs rectangles, leur état agrandi et la section active. Dans **Répartir**, **Enregistrer la position des fenêtres** effectue la même sauvegarde immédiatement. Les trois emplacements de personnalisation conservent aussi les fenêtres. Rattacher toutes les fenêtres puis fermer le bureau permet de repartir avec les seuls onglets.

Chaque combinaison de moniteurs garde sa dernière disposition, dans la limite de huit configurations par contexte et profil. À défaut de correspondance, le bureau reprend la plus récente. Les dimensions sont recalculées dans la surface de travail disponible. Les fenêtres d’un écran absent peuvent se superposer sur l’écran principal. Une fenêtre réduite revient en taille normale. La prévisualisation temporaire en lecture seule reste fermée.

La sauvegarde locale protégée par Windows contient les clés des sections et la géométrie. Elle ne contient aucune saisie, ligne de ticket, confirmation, identité de demandeur ni autorisation. La reprise repasse par les pages et les droits de la session courante. Une seule ouverture locale est admise par clé enregistrée et visite autorisée. Un changement de contexte, une modale ou une interaction de l’opérateur interrompt la reprise. La simulation et le profil utilisateur n’enregistrent pas ces dispositions.

Sur un paquet isolé, exécuter **Check.ps1** avec `-InteractiveDesktop -Tabs -SaveWindows`. Relancer avec `-InteractiveDesktop -Tabs -RestoreWindowsFrom` suivi du premier dossier de rapports et avec un nouveau dossier pour `-Reports`. Le second processus reçoit uniquement le fichier de géométrie du banc. Comparer les lignes `native tile` et `native resumed` sur deux écrans. Répéter la seconde étape sur un seul écran et vérifier que les six rectangles restent dans la zone utile.

## Essayer la disposition hors connexion

Le terminal et la fenêtre utilisent le même moteur de placement. La commande suivante crée une session en mémoire uniquement. Chaque ligne produit un état JSON. La fermeture du flux oublie cet état.

```bash
printf '%s\n' \
  '{"op":"visit","tab":"home"}' \
  '{"op":"visit","tab":"records"}' \
  '{"op":"visit","tab":"interventions"}' \
  '{"op":"move","tab":"records","to":0}' \
  '{"op":"configure","frame":{"right":true,"titles":"icons","x":50,"y":50,"sidebar":214,"rows":31,"panes":["list","case","events"]}}' \
  '{"op":"split","mode":"three","tab":"records"}' \
  '{"op":"undo"}' | glpi-pilot desk
```

Dans le JSON, `right` vaut `false` par défaut. Les valeurs de `titles` sont `both` par défaut, `icons` et `text`. Les préférences précédentes restent lisibles. Remplacer `configure` par `store` et ajouter `"slot":1` au même niveau que `"frame"` pour mémoriser une disposition. Utiliser `{"op":"load","slot":1}` pour la rappeler.

Le test Rust couvre la rotation des placements, les données interdites, la restauration après redémarrage du moteur et le changement de révision. L’exercice du bureau dans WebView2 vérifie la séparation des raccourcis et conserve le même champ de saisie. Restent à valider sur matériel les écrans multiples, les variations de DPI entre écrans et le lecteur d’écran.
