# Modifier une intervention dans le planning de démonstration

Dans **Réglages → Démonstration**, choisir l’intervention liée au ticket n° 4 depuis l’accueil. Donner un autre titre et cliquer sur **Enregistrer**. Le rendez-vous commence à neuf heures et inclut un trajet de quinze minutes avant la première plage de présence. Vérifier l’avertissement et choisir **Enregistrer malgré les conflits**. Si le filtre des tickets actifs masque ce ticket résolu, cliquer sur **Tout afficher**. Le planning montre le nouveau titre. Cliquer sur **Annuler cette modification** pour retrouver l’intitulé précédent.

Le contrôle **Vérifier** laisse le planning inchangé. Lors de l’enregistrement, un changement de contenu ou une nouvelle version du planning invalide la confirmation des conflits. La suppression d’une intervention rend son ticket actif de nouveau disponible dans la liste des tickets à planifier. Une annulation restaure la version antérieure avec un nouveau numéro de révision. Le client conserve au plus vingt possibilités d’annulation pendant une heure.

Ce parcours travaille en mémoire dans la fenêtre d’origine. Il accepte les réservations simples de sept jours au plus, un participant du catalogue fictif, zéro ou un ticket du même exercice et les heures de Paris. Les séries restent en lecture seule. La démonstration refuse un nouvel enregistrement après 200 changements et conserve l’accès aux annulations encore disponibles. Elle ne modifie aucun calendrier partagé et ne distribue aucun rappel. Les équipes personnalisées, les changements de série, les tournées et les horaires individuels restent hors de ce périmètre.

## Contrôles comparés

La sonde utilise le moteur de conflits de la version 6.3.1 et sa vérification de révision, isolée du stockage. Elle compare 15 situations et cinq états de version. Les cas incluent les limites exactes des horaires, les trajets, les conflits avec une absence, les annulations, le week-end, les capacités et les messages correspondants. La comparaison porte sur les catégories, la gravité, le participant, les messages et les clés concernées. Les contrôles Rust séparés vérifient la création, le déplacement, la suppression, la restauration et le refus d’un retour à une version périmée. La persistance réelle et le cycle complet d’annulation C# ne sont pas comparés.

## Reproduire sur Windows x64

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
& .\tests\BookReference\Prepare.ps1 -Reference $dir
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Compilation de la référence' }
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/book.json"
if ($LASTEXITCODE) { throw 'Génération de la référence' }
if ((Get-FileHash "$dir/book.json").Hash -ne (Get-FileHash rust/parity/book.json).Hash) { throw 'Référence différente' }
cargo test --locked --manifest-path rust/portal/Cargo.toml original -- --include-ignored --nocapture
```
