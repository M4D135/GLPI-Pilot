# Actions assistées sur les tickets fictifs

Ouvrir **Réglages → Démonstration** puis une fiche dans **Rechercher**. Depuis **Actions assistées**, sélectionner **Relire les formulaires simulés**. Les sept choix couvrent le suivi, la tâche, la solution, l’affectation à un technicien ou à un groupe, la priorité et le statut.

Dans **Réglages du formulaire reconnu**, la mémorisation exige une inspection de cette même fiche. L’oubli ne retire que le formulaire choisi. Une nouvelle inspection invalide l’aperçu précédent. Les choix mémorisés restent en mémoire jusqu’à la fin de la démonstration.

## Vérifier l’action

Sur le ticket fictif n° 4, choisir la priorité **Majeure**. L’aperçu reprend la valeur initiale **Basse** et exige une confirmation distincte. Le client vérifie la fiche, la révision et les cinq minutes de validité. La relecture montre la priorité modifiée et un reçu local. Un second essai avec le même identifiant est refusé.

Ces gestionnaires n’ouvrent aucun site et n’acceptent aucune URL de destination. Les actions ne changent que la copie de démonstration. La conservation durable des formulaires réels, la bibliothèque d’archives et les opérations sur le portail relèvent de parcours distincts. Aucune équivalence générale avec une soumission en production n’est revendiquée.

## Reproduire sur Windows x64

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
& .\tests\FormsReference\Prepare.ps1 -Reference $dir
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Compilation de la référence' }
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" rust/parity/demo.json "$dir/forms.json"
if ($LASTEXITCODE) { throw 'Génération de la référence' }
if ((Get-FileHash "$dir/forms.json").Hash -ne (Get-FileHash rust/parity/forms.json).Hash) { throw 'Référence différente' }
cargo test --locked --manifest-path rust/portal/Cargo.toml original -- --include-ignored --nocapture
```

La sonde extrait les méthodes de simulation de la version 6.3.1 après contrôle de leur empreinte. Les 15 étapes comparent les formulaires, leurs choix, la valeur courante, la mémorisation, les refus et les retraits sur quatre fiches. Les contrôles Rust couvrent séparément les sept changements, l’annulation, le mauvais ticket, l’expiration, les confirmations répétées, la conservation de la sélection et des autres lignes. La comparaison croisée ne porte pas sur la confirmation finale. Les [contrôles du bureau Windows](ORIGINAL.md) incluent le chemin complet de la priorité, de l’inspection au retrait du formulaire.
