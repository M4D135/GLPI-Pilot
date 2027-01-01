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
| Bord du menu latéral | Glisser pour régler la largeur ou le sélectionner et utiliser les flèches. Entrée ou un double clic revient à 214 px. |
| Alt + Espace dans la fenêtre Windows | Choisir un placement sur l’écran courant. La fenêtre principale possède aussi une commande de changement d’écran. |

Le menu peut occuper de 160 à 440 px à gauche ou à droite. La place réellement disponible peut en limiter la largeur. La hauteur des lignes se règle de 24 à 56 px par pas de 1 px. Les onglets affichent les titres, les icônes ou les deux. En mode icônes, le nom reste disponible au survol et pour le lecteur d’écran. Le bouton **Sélection** ouvre la vérification des tickets cochés avant [partage avec Relais](CONSOLE.md).

### Reconnaître les commandes

Les titres, le relief des cartes, le dégradé des actions principales et les couleurs des espaces reprennent la palette de GLPI Pilot. La grille conserve les libellés des statuts. En contraste renforcé, les effets de surface laissent place aux couleurs du thème. Sur un volet étroit, le survol des boutons de filtrage indique leur nom. Le texte des boutons reste dans le document pour les technologies d’assistance.

Les pictogrammes communs suivent les [tracés publics de WAPTEXT](https://github.com/M4D135/WAPTEXT/tree/codex/console-wapt-27/Rust/interface). **Détacher** utilise la flèche vers le haut et la droite, **Réunir** deux rectangles, **Répartir** un volet latéral. Les dessins occupent 15 px, avec un trait de 1,75 sur 24 unités. Le filtre en entonnoir garde son trait de 2 unités. Les chevrons et les étoiles des onglets occupent 12 px. Le nom accessible est porté par le bouton. Les icônes métier et le logo restent ceux de GLPI Pilot.

### Retrouver trois dispositions

Dans **Personnaliser le bureau**, choisir **Sauver 1**, **Sauver 2** ou **Sauver 3**. Le bouton applique les réglages du formulaire et garde aussi l’ordre et les épingles des onglets. **Remplacer** écrase uniquement l’emplacement indiqué. **Charger** remet ces réglages en conservant le travail actif, même si son onglet manquait dans la sauvegarde. **Rétablir le bureau standard** conserve les trois emplacements. Les filtres, les données, le thème et le choix des colonnes sont indépendants de ces emplacements.

## Ce qui reste local

Le moteur Rust garde les positions, les dimensions, les identifiants de section et les épingles dans les préférences protégées du profil. La démonstration garde ses modifications en mémoire. La restauration ne valide aucune section au nom de l’utilisateur. Seules les sections effectivement visitées pendant la révision courante fournissent des aperçus. Les commandes et les titres des tickets ne font pas partie des préférences du bureau.

Le trio d’un ticket partage la liste, la fiche et le journal existants. Une répartition de plusieurs espaces distincts garde un seul espace interactif et des aperçus de lecture. Données et Réglages restent seuls. Le détachement natif ouvre une seule fenêtre de texte en lecture seule. La fermer ou masquer le bureau retire cette projection. Les onglets ne sont pas encore des fenêtres éditables indépendantes.

La couche de présentation utilise les ressources WebView2 de la version 6.4 et les adaptations locales de leur DOM et de leurs styles. Les tests les retirent en sens inverse pour vérifier les octets de la référence. Le client Rust applique le nom **GLPI Pilot** au démarrage et dans la fenêtre. La clé de stratégie existante et les formats d’échange historiques sont conservés.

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
