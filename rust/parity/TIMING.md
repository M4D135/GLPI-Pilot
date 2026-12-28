# Durées, rapports et choix de fichiers sous Windows

**Épreuve de l’assistant** affiche le temps de calcul estimé hors pauses et délai entre questions. Le calcul reprend la durée moyenne des messages sans erreur de la série, ou de la précédente si la nouvelle ne contient pas encore de mesure. Le temps restant utilise les messages effectivement tirés et encore à jouer. Les indications des versions courte et complète partent du maximum de 22 et 51 messages. Une épreuve close n’affiche plus de temps restant. Le détail de chaque question indique le rang et les temps mesurés. Les anciennes questions sans mesure restent lisibles.

Les durées restent dans le dossier chiffré du poste. Elles ne changent pas le format du rapport JSON. Pour l’enregistrer, afficher d’abord le rapport, choisir **Enregistrer** et laisser le champ vide pour ouvrir le dialogue Windows. Un chemin absolu est également possible. L’enregistrement refuse de remplacer un fichier et relit le rapport, le site, le profil et la révision. Les contrôles sont partagés avec les listes CSV et Excel, les sources et les fiches de matériel pour le choix du fichier. Les dialogues sont configurés sans ajout aux documents récents, changement de répertoire ou création de fichier de test.

## Vérification

Sur la référence 6.3.1, sept historiques inventés vérifient l’absence de mesure, les tours en échec, les temps nuls et fractionnaires, les moyennes et les durées des deux longueurs. La suite Rust vérifie en plus les messages restants, la clôture et la lecture des questions de la version précédente.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/TimingReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/timing.json"
if ((Get-FileHash "$dir/timing.json").Hash -ne (Get-FileHash rust/parity/timing.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

La [comparaison des listes](LISTS.md) a été étendue à 22 cas. Le journal `timing-csv-before.log` montre le défaut reproduit avant correction. Deux cellules citées vides étaient perdues et les indices pouvaient alors désigner un autre ticket. Le lecteur de listes distingue désormais ces cellules des lignes physiques vides sans changer le traitement des copies Relais. Un essai croise panier, filtre sur des indices non consécutifs, en-têtes déplacés, retours ligne, guillemets et réouverture des exports CSV et Excel.

Le contrôle de bureau simule l’annulation du choix de fichier et vérifie le refus d’un rapport périmé. Aucun dialogue système n’est validé par un opérateur pendant la simulation. Les durées comparent les calculs sur données identiques, sans comparer la vitesse des moteurs. Les limites de [l’épreuve locale](ASSESSMENT.md) sur la génération et le rapport de diagnostic restent applicables.
