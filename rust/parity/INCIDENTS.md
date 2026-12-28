# Conserver et reprendre les alertes

Après une lecture contrôlée dans **Collecte et conversations**, choisir **Alertes • ouvrir ou créer le journal chiffré**. Le profil, l’entité, le site et les colonnes doivent correspondre à la série. L’opérateur confirme la conservation locale. Sans ce choix les alertes restent en mémoire.

- À la première ouverture, le journal reprend les règles et les incidents en mémoire. Si un journal existe déjà, ouvrir une série sans règles ni incidents pour le reprendre. Cette précaution évite de perdre une des deux versions.
- Les évaluations, les modifications de règles, les prises en compte, les reports et les résolutions sont ensuite enregistrés pendant la série, y compris les évaluations demandées par une recette. Deux lectures d’un même échantillon ne doublent pas le nombre de déclenchements.
- **Historique d’un incident** affiche les actions et les motifs du numéro choisi. Les contributeurs et les ajouts sont conservés dans le journal chiffré. Les indices de lignes restent en mémoire uniquement et ne sont jamais appliqués à une nouvelle liste.
- **Fermer le journal** laisse la copie sur le poste et réinitialise les alertes du volet. Effacer le relevé, changer de session ou fermer la fenêtre détache aussi le journal. Refaire une collecte contrôlée puis reprendre le journal pour revoir la série.

Les données sont privées au compte Windows sous DPAPI. Le fichier est limité à 16 Mio. Les écritures refusent une révision dépassée, un contexte incompatible, une lecture plus ancienne ou une charge illisible. La modification est appliquée en mémoire seulement après écriture réussie. Aucun appel de modification de ticket, aucun partage.

## Qualification

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/IncidentsReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/incidents.json"
if ((Get-FileHash "$dir/incidents.json").Hash -ne (Get-FileHash rust/parity/incidents.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Les douze étapes comparent la projection de l’état C# après chaque réouverture, avec une série sur deux relevés, une lecture répétée, deux acquittements, un report, un motif trop court, une résolution, un nouveau déclenchement et le retrait de la règle. Les actions, états, motifs de résolution, compteurs, valeurs et contributeurs sont contrôlés, ainsi que l’absence d’indices restaurés. Le test du journal en mémoire conserve les vingt étapes de la référence précédente.

Les tests Rust couvrent aussi le retour après échéance, deux fenêtres en concurrence, un refus de droits, une horloge en retrait, une copie dans un autre contexte, une mesure invalide et la corruption. La fenêtre de démonstration vérifie l’ouverture, la fermeture, la reprise et la lecture du motif. Le journal des opérations enregistre également les lectures de conversations ciblées dans une liste déjà relevée.

Le périmètre qualifié pour les trois actions manuelles porte sur les incidents actifs du journal choisi. L’interface refuse un incident absent ou inactif. Les numéros locaux, le format chiffré, les horodatages exacts, la représentation des motifs de report et la migration du fichier d’origine ne font pas l’objet d’une parité intégrale. Les règles restent limitées aux neuf mesures de la [vue native](ALERTES.md).
