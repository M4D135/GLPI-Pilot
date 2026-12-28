# Dossiers Windows et export de la bibliothèque

Dans **Tickets • PostgreSQL et dossier**, les deux choix de dossiers renvoient le chemin dans la saisie. Le sélecteur local exclut les lecteurs réseau et les liaisons. La validation structurelle du chemin partagé ne contacte pas le serveur. Le choix seul ne déplace aucune base et ne crée aucun partage. Le réglage du dossier des exports est chiffré par compte Windows et sert aux prochaines boîtes d’enregistrement.

**Exporter la bibliothèque JSONL** demande une destination locale neuve et un accord explicite. Le fichier est en clair et peut contenir des informations sensibles. Le client écrit un manifeste de format 1, les tickets reçus par numéro dans l’ordre lexical, puis les extraits et leurs citations. Les versions antérieures, les conflits alternatifs et les dossiers personnels sont exclus. L’export utilise un fichier provisoire dans le même répertoire. Il vérifie le profil avant publication locale. L’arrêt ou la perte de droits écarte le fichier provisoire. Un fichier existant est refusé.

## Qualification isolée

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/CorpusReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/corpus.json"
if ((Get-FileHash "$dir/corpus.json").Hash -ne (Get-FileHash rust/parity/corpus.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La compilation complète évite qu’un exécutable de contrôle précédent soit réutilisé quand un fichier copié conserve une date plus ancienne. Les identifiants de collecte et les dates du relevé de test sont fixés avant l’import.

La référence Windows crée une bibliothèque SQLite fictive, enregistre deux tickets, exporte le flux puis normalise l’horodatage du manifeste et les identifiants de confirmation aléatoires. Le test Rust compare les 20 objets JSON dans l’ordre, champ par champ. La relecture de trois révisions Rust vérifie que seules les deux dernières fiches distinctes sont présentes, avec interruption, refus d’écriture et conservation d’un fichier existant. Les limites de découpage UTF-16 font l’objet d’un test séparé.

Les essais de fenêtre préparent les trois sélecteurs COM et annulent avant le dialogue interactif. Les six cas de chemin sont comparés aux validateurs 6.3.1 sans ouvrir de partage. L’export traite la bibliothèque native du site. La migration des anciennes bases, l’application du chemin aux recettes automatiques et le choix interactif sur un vrai partage restent à qualifier.
