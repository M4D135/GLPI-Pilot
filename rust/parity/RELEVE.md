# Relevé des tickets dans le client Windows

Dans la collecte, terminer la vérification des titres ou la lecture des conversations. Les commandes **Relevé** nécessitent un contexte vérifié et un profil technique. Le relevé réutilise huit champs de la collecte. Une valeur manquante peut signaler une colonne indisponible sur le portail.

| N° | Champ | N° | Champ |
| ---: | --- | ---: | --- |
| 1 | ID | 5 | Groupe attribué |
| 2 | Titre | 6 | Technicien attribué |
| 3 | Date d’ouverture | 7 | Statut |
| 4 | Dernière modification | 8 | Lieu |

- **Parcourir et chercher** accepte par exemple `vpn résolu;0`. Les mots peuvent se trouver dans des cellules différentes du même ticket. La recherche porte sur les huit champs, même masqués. Les pages affichent 50 lignes et 500 caractères au plus par valeur. **Détail de cellule** accepte `102;3` pour voir la date du ticket 102.
- **Colonnes affichées** accepte `1,2,7`. **Enregistrer une vue** accepte `Accès;vpn`. La vue enregistre la recherche et les numéros de colonnes visibles. La rouvrir interroge le relevé courant. Les vues sont limitées à 64 par contexte. Un changement de structure masque les anciennes vues. La commande de vérification des en-têtes permet d’accepter la nouvelle structure après comparaison.
- **Gérer le panier** accepte une liste de numéros séparés par des virgules ou `vider`. Le panier conserve au plus 10 000 numéros. Le filtre et l’export ne retiennent que les tickets présents dans le relevé courant.
- **Qualité des données** indique les valeurs renseignées, vides, non interprétées et distinctes par champ. La diversité est plafonnée à 5 000. Le calcul ne vérifie pas toutes les incohérences chronologiques du client historique.
- **Exporter en CSV** demande un nouveau chemin local absolu et une recherche facultative séparée du chemin par un point-virgule. **Exporter le panier** attend seulement le chemin. Les valeurs des colonnes affichées sont exportées intégralement, en clair et avec protection contre les formules. Le plafond de 16 Mio interrompt la préparation avant toute création de fichier.

Les en-têtes acceptés, numéros, préférences et recherches sont conservés avec DPAPI dans un fichier distinct lié au site, au rôle et au contexte vérifié. Chaque écriture requiert un accord. Un changement de page, de rôle ou de révision pendant l’aperçu empêche l’écriture. L’import de fichiers, les divergences entre cellules, le tri composé, les largeurs personnalisées et le classeur Excel restent à porter.

## Reproduire sur Windows

La sonde utilise l’inventaire synthétique de `index.json` et le projet C# épinglé, dans un répertoire neuf. Les fichiers de la sonde sont isolés du profil utilisateur.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/RecordReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" rust/parity/index.json "$dir/records.json"
if ((Get-FileHash "$dir/records.json").Hash -ne (Get-FileHash rust/parity/records.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Les deux tests `reference_631_grid_and_projection` et `reference_631_basket_views_and_failures` vérifient les résultats C# de huit opérations. Les contrôles de la fenêtre passent par une vraie liste fictive dans WebView2. Vérifier `records list cell quality basket cancelled views no POST ok` dans le journal de la fenêtre. La simulation refuse l’écriture du panier. Le test `encrypted_records_refuse_other_scope_and_stale_view` contrôle la persistance dans un dossier Windows distinct.
