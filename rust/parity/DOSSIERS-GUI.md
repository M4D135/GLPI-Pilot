# Dossiers, vues de tickets et collecte

La comparaison prend comme point de départ le client `1ed1cba`. Le code C# et les fichiers de l’interface dans `web/` restent inchangés. La référence métier est `b8b521dc998dc695e1e393f50fa58309617747ce` (6.3.1).

## Ce que mesure le banc

Les 537 noms sont ceux du registre d’origine. Ce lot ajoute **115 gestionnaires** au pont de la fenêtre. **97** font partie des 138 commandes partielles mentionnées dans le JavaScript qui manquaient dans le registre du client précédent. Les autres disposaient d’une fonction ciblée dans les outils du client. **41** de ces 138 commandes restent à raccorder.

Les scénarios de `tests/WindowsPortalReport/exercice.js` passent par le pont du véritable WebView2. Les étapes 123 à 126 de `ui/original/check.rs` ouvrent depuis l’écran Tickets les outils du tableau, puis les vues mémorisées. Elles chargent la vue « Tickets résolus » et contrôlent les dix résultats affichés. Deux captures servent de référence pour la prochaine révision. Les autres commandes vérifiées par le pont ne sont pas toutes exercées par un clic. Les étapes 127 et 128 vérifient le retour à l’état initial et le masquage d’une colonne dans l’atelier local.

Le vérificateur indépendant exige un succès et aucune erreur pour chaque nouvelle commande dans les deux parcours graphiques, avec et sans modèle. Il contrôle séparément la visibilité pour les trois profils. Les trois commandes de création d’une demande sont visibles côté demandeur selon la liste d’origine. La simulation technique n’accorde aucun droit d’écriture réelle au demandeur.

## Périmètre et limites

- La simulation travaille sur 60 tickets fictifs. La grille conserve les recherches, colonnes et tris durant la session. La sélection de collecte borne les fiches par numéro, date, symptôme, sujet et champ. L’aperçu périmé est refusé. Le total distant reste indisponible en simulation. La collecte est synchrone et son journal local ne démontre ni pagination distante ni reprise après coupure.
- Le calendrier gère les révisions d’un conflit fictif. Le référentiel CSV compare les rattachements et requiert une confirmation avant de modifier le brouillon. Une tournée enregistrée et vérifiée peut entrer dans l’espace simulé sans notes ni contacts. Cette recette ne valide pas une réplication multi-postes.
- L’import des requêtes et des effectifs vérifie tout le fichier avant de proposer la fusion. Une modification de l’état courant ou une nouvelle révision rend l’aperçu inutilisable. Le tableau peut afficher les calculs des requêtes et préparer des rapports HTML, CSV et Excel. L’impression PDF et la capture PNG de la présentation restent à qualifier.
- Les avis, alertes et modèles restent locaux. Le banc observe les étapes sur les fiches sans noter les réponses du modèle. L’épreuve prépare des questions à partir de solutions de la simulation. Son bilan distingue les questions préparées des questions notées. Le partage et la création de demandes sont limités à la mémoire de l’exercice. La confirmation d’un suivi passe par le même formulaire et le même reçu local que l’écran Tickets.
- L’assistant de simulation traite les demandes de synthèse par répartition et prépare des brouillons de requête à partir d’un vocabulaire limité. Il refuse les moteurs externes, les clés et les révisions périmées. La génération n’exécute pas la requête.
- Les dialogues de fichiers sont natifs. Le banc utilise des données en mémoire et annule les écritures et le presse-papiers. L’atelier de fichiers accepte aussi le texte saisi hors exercice. Les validations de la copie contrôlent l’opérateur, la session et la destination. Il reste à qualifier le collage depuis Windows et les dialogues sur un poste interactif.
- Les essais ne touchent aucun GLPI réel. Le routage, la préparation d’un export et la similitude de quelques captures ne certifient ni parité complète ni absence de dépendances non Rust. Le client conserve WebView2 et la génération locale utilise un exécutable distinct.

## Reproduire les comparaisons

Dans une copie isolée de la référence C#, créer un répertoire frère de `tests/AssistantChecks` sous `tests`. Y copier uniquement `AssistantChecks.csproj` et le fichier [Probe.cs](../../tests/ViewsGuiReference/Probe.cs) de cette révision. Avec le SDK .NET 10 sur Windows, exécuter depuis la racine du candidat en remplaçant les chemins de référence et de sortie par deux dossiers de test distincts.

```powershell
$probe = Join-Path $reference 'tests/ViewsTest11'
dotnet build "$probe/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Référence non compilée' }
foreach ($i in 1,2) {
    dotnet "$probe/bin/Release/net10.0/AssistantChecks.dll" rust/parity/demo.json "$out/views-$i.json" "$out/scopes-$i.json"
    if ($LASTEXITCODE) { throw 'Sonde interrompue' }
    foreach ($n in 'views','scopes') {
        if ((Get-FileHash "$out/$n-$i.json").Hash -ne (Get-FileHash "rust/parity/$n-gui.json").Hash) { throw $n }
    }
}
cargo test --locked --manifest-path rust/portal/Cargo.toml --all-features ui::original:: -- --nocapture
```

La sonde recalcule les dix filtres de grille, les colonnes, l’empreinte des en-têtes et le cycle des vues. Elle vérifie aussi sept sélections de tickets, les valeurs du statut et les rôles de dates. Les fichiers `views-gui.json` et `scopes-gui.json` contiennent les résultats C# utilisés par les tests Rust. Le catalogue de collecte ajoute une comparaison partielle à la matrice. Une ligne déjà comparée conserve son statut. Les compteurs de portage restent à 64 opérations au périmètre ciblé et 473 partielles.

Voir la [procédure du contrôle Windows](../../tests/WindowsPortalReport/README.md) et la [matrice](operations.tsv).

Les files de collecte (`library.collection.queues`) portent désormais les reports des passages précédents : `Journal::deferrals` rejoue, sur le journal local, la règle de `CollectionDeferralsAsync` de la 6.4 (dernier passage d’abord, refus `access-denied` et `no-longer-visible` exclus, lecture propre qui annule un échec plus ancien), et le planificateur les applique dans `review::prepare` — motif compté par file, ticket exclu absent des candidats, poids majoré de `min(passages, 12)`. La référence `captureledger-session.json` enregistre quatre appels `deferrals` rejoués par le test Rust du journal ; l’ancrage sur la session connectée (`collection_proof`) n’est vérifié que par compilation Windows, l’opération reste donc partielle dans la matrice.

Les événements de collecte (`library.collection.events`) restent lisibles sans session GLPI connectée : quand `monitor_collection` est hors liaison, il ouvre la bibliothèque locale de l’installation des réglages et `Journal::saved_offline` sert la page stockée du passage demandé (ou du dernier passage terminé), refusant toujours un passage inconnu. La lecture ne dépend plus de la portée live du lecteur ; la tranche complète de la carte (liaison source figée dans le journal, archives rouvertes) n’est pas appliquée, l’opération reste partielle dans la matrice.

`library.collection.get` sans fenêtre connectée restitue désormais le dernier passage terminé : `Journal::saved_summary` remplit, en lecture seule et sans écrire dans le journal, le rapport, la disponibilité et la préparation du modèle de `original_read`, et le plafond de fenêtre passe de 10000 à 25 comme la 6.4. Le plan gelé du passage et la liaison d’installation des relevés restaurés restent à raccorder ; l’opération reste partielle dans la matrice.

`library.collection.scope` sans colonne restitue le dernier plan figé : `Journal::saved_plan` sert le périmètre et l’inventaire du passage le plus récent du contexte et recalcule la couverture sur ses identifiants depuis la bibliothèque actuelle, quand la session connectée fournit la preuve de contexte. Sans session, le relevé vérifié reste la réponse ; la couverture par dates et la reprise des relevés restaurés restent à raccorder, l’opération reste partielle dans la matrice.


## Lot 74 — Planificateur de collecte

Le cas `--collectionplanner` prépare deux passages dans un profil temporaire puis interroge la version 6.4. Les 24 appels couvrent deux lectures du périmètre, deux aperçus et vingt demandes de files. Un refus d’accès suivi d’un dépassement de délai maintient l’exclusion. Le test vérifie les motifs, les candidats, la pagination, les droits et le rejet d’un jeton provenant d’une sélection antérieure ou d’une autre source. Le rejeu Rust rouvre la bibliothèque entre les passages et avant la consultation.

La date de modification observée, sa représentation d’origine et sa précision accompagnent maintenant chaque entrée datée. Les anciennes pages restent lisibles. Quand cette preuve manque, une fiche complète ne peut pas être déclarée à jour. La référence contient dix décisions de classement de la version 6.4, dont les changements de date et de précision, les conflits et le changement de lecteur.

Hors session, le bilan utilise le plan du passage terminé qu’il présente, même si un autre passage vient de commencer. Une erreur de lecture du journal remonte à la fenêtre au lieu de produire des files sans exclusions. Le rétablissement du lien entre un relevé GLPI conservé et son installation reste à vérifier. Les opérations restent partielles.
