# Référentiel local et relecture géographique

Dans Administration, les entrées « Référentiel » gèrent les villes, sites et bâtiments du site actif. Le profil administrateur ouvre un brouillon en mémoire. Les rôles techniques peuvent consulter les repères et relire la liste de tickets ouverte depuis la carte. Le profil demandeur n’accède pas à ces volets.

## Parcours vérifiable

1. Créer une ville avec `Ville;;Lyon;;;45,76;4,83` ou choisir un CSV UTF-8 limité à 8 Mio. Le CSV contient une ligne d’en-têtes, des colonnes séparées par un point-virgule et au minimum la colonne Nom. Le service traite les villes avant les sites puis les bâtiments. Un nom de parent ambigu bloque la fusion. Une cellule VilleId vide peut détacher un site. L’absence de la colonne conserve le lien existant.
2. Relire le comparatif par pages de vingt. Recopier son code de fusion et confirmer pour intégrer la version comparée au brouillon. Une modification ultérieure du fichier source ne change pas cette version. Les retraits sont individuels, sans cascade. Les liens vers un site, un bâtiment ou une étape de tournée bloquent les retraits incompatibles.
3. Vérifier un titre et, si nécessaire, ajouter manuellement une règle de ville avec contexte. Configurer une colonne de titre et une colonne facultative de lieu. Simuler les écarts du dictionnaire et, si une liste est ouverte, des détections de cette page. Sans liste ouverte, le bilan précise que seul le dictionnaire a été comparé.
4. Recopier le code d’application et confirmer. Une modification du brouillon, de la révision, du site ou de la génération de page invalide le parcours. La carte et le dictionnaire sont enregistrés ensemble sous verrou, avec chiffrement DPAPI, après sauvegarde. Les anciens fichiers sans dictionnaire restent lisibles. Un ancien lecteur strict ne connaît pas le champ supplémentaire d’une carte enrichie. Conserver la sauvegarde antérieure pour le retour en arrière.
5. Depuis la carte, filtrer la page avec `review`, `matched`, `unmatched`, `ambiguous` ou `all`. Exemple de recherche paginée avec `matched;atelier;1`. Le détail reprend le numéro de ligne de la liste courante à partir de 1. Une commune ne se déduit jamais d’un site isolé sans rattachement, même si le titre contient aussi un nom de ville.
6. L’export du brouillon crée un nouveau CSV en clair. Il comprend les coordonnées et les contacts et exclut les tickets et repères libres. Une cellule textuelle pouvant être interprétée comme une formule est refusée. Les valeurs numériques négatives sont protégées pour le tableur et relues comme nombres.

## Comparaisons et limites

Le programme de référence utilise la version C# 6.3.1 épinglée. Les 20 étapes de `terrain.json` comparent succès ou refus, nature des changements, identifiants, noms, les 21 en-têtes et les valeurs métier après chaque étape. Un test Rust relit le CSV produit. L’essai des 16 titres compare l’état et les identifiants ville, site et bâtiment. La règle promue est comparée en JSON après fixation de son identifiant aléatoire. Les textes détaillés des erreurs, la sérialisation octet par octet, les droits et le rendu des écrans ne font pas partie de cette preuve croisée.

Les autres contrôles Rust couvrent les confirmations, la persistance, la restauration, les conflits, les contextes absents, le filtrage, les dates, les contrôles de saisie et la protection des cellules. Le test de bureau vérifie les commandes de relecture et la barrière de profil. Les opérations d’administration mutables sont exercées en tests Rust sur des dossiers fictifs.

La portée reste partielle. Les sources historiques, les corrections persistantes par ticket, la priorité complète des sources, les géoservices, les expressions régulières .NET et le rendu de référence restent à qualifier ou à porter. Les expressions régulières non vides bloquent l’import. Les règles importées exigent le schéma complet de l’export 6.3.1. Les créneaux, dates et contacts sont conservés sans calcul d’itinéraire. La carte existante avec repères libres reste distincte du dictionnaire. Avec un dictionnaire actif, le remplacement direct de la carte par CSV ou JSON est bloqué pour éviter une perte de structure. Utiliser le comparatif pour importer et la restauration pour revenir à une carte sauvegardée.

## Reproduire sur Windows avec des données fictives

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/TerrainReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/terrain.json"
if ((Get-FileHash "$dir/terrain.json").Hash -ne (Get-FileHash rust/parity/terrain.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```
