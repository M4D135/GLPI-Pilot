# Démonstration du poste

Dans **Listes locales et simulations**, choisir **Démonstration • 60 tickets fictifs**. Cette commande recrée en mémoire les exemples de la version 6.3.1 avec la date locale d’ouverture. Les colonnes, les cas et les noms fictifs sont conservés dans le fichier de données `rust/src/copies/lists/demo.json`. Le code Rust recalcule les dates, les statuts, les groupes et les affectations à chaque ouverture.

La fiche numérotée de 1 à 60 affiche le contenu complet, deux suivis, une tâche et la solution lorsqu’elle existe. Les trois commandes de recherche et de statistiques de démonstration utilisent la sélection visible, y compris le panier. Saisir par exemple `diagnostic` pour retrouver les suivis, ou `imprimante;2026-12-01;2026-12-31` pour une période. Une recherche de liste vide rétablit les 60 lignes.

La simulation a son propre panier et ses propres correspondances. **Quitter la simulation** restaure la liste privée et sa sélection. Quitter entièrement le volet efface les deux listes. Aucun contenu fictif n’est ajouté aux fichiers importés, aux résultats du portail ou à la bibliothèque privée. Les commandes de démonstration ne font aucune requête GLPI.

## Vérification

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
& .\tests\DemoReference\Prepare.ps1 -Reference $dir
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/demo.json"
if ((Get-FileHash "$dir/demo.json").Hash -ne (Get-FileHash rust/parity/demo.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La référence extraite de PilotApplication.DemoData.cs est contrôlée par empreinte. Seule la date système de CreateDemo est remplacée par un paramètre pour reproduire le 1er mars 2024 et le 1er janvier 2026. La comparaison porte sur les 23 en-têtes et les 1 380 valeurs de la première liste, les six textes de tâches et les six auteurs, puis une ligne sur dix de la seconde liste. Les tests de conversation contrôlent séparément le 29 février, les limites inclusives, les solutions absentes, les paniers et les 260 passages, titres compris. Le contrôle de bureau ouvre l’exercice au-dessus d’une liste fictive privée et vérifie le retour à sa sélection sans envoi.

La simulation reste limitée au volet des listes. Les ressources d’agenda, les interventions, les tournées, les notes et les adaptateurs de services de la simulation C# complète restent à intégrer. La construction des conversations est testée en Rust, sans comparaison du rendu de la fiche complète avec le client historique.
