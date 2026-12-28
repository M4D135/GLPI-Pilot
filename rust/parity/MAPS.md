# Carte locale et copie des numéros

Dans **Carte**, l’aperçu accepte un identifiant exact, **sites**, **sites;id1,id2** ou **tournée**. La liste distingue les repères sans position et les communes. Une adresse peut reprendre le code postal et le nom de la commune. Le point de la commune ne remplace jamais celui d’un site. La carte ne reçoit ni titres, ni notes, ni coordonnées de contact.

Pour **Copier les numéros des tickets de la page**, laisser la saisie vide pour prendre tous les numéros visibles ou préciser la clé d’un lieu et sa colonne, par exemple **PAR;Lieu**. Le contrôle exige un seul champ d’identifiants. Les noms de lieux ambigus sont écartés. Les cellules non numériques font refuser la copie. Le dialogue de confirmation annonce les compteurs. La page, le profil et le contenu sont revérifiés avant la copie sans synchronisation ni historique Windows.

## Comparaison isolée

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/MapsReference/Prepare.ps1 "$dir"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/maps.json"
if ((Get-FileHash "$dir/maps.json").Hash -ne (Get-FileHash rust/parity/maps.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Le script extrait la méthode de copie de la révision épinglée. Les tickets, le périmètre et le presse-papiers sont simulés. Les tests comparent les quatre repères, trois textes avec séparateurs Windows et deux refus. L’annulation est testée séparément dans chaque environnement. La fenêtre prépare les données Windows en simulation puis annule avant toute écriture.

Les filtres historiques du tableau de bord, les tournées avancées, la projection depuis les brouillons, la collation régionale et le chargement autorisé de tuiles en ligne restent à qualifier. Aucun appel réseau cartographique.
