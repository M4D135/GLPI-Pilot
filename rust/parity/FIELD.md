# Préparer le matériel sur le poste

Dans Collecte, après un relevé vérifié en profil technique, utiliser les commandes Matériel. Ouvrir la fiche avec le numéro de ticket. Pour ajouter une ligne, saisir par exemple `cable-roll;2,125;1,02;non`. Pour la modifier, saisir `1;2,125;2;non`, pour la retirer `1;retirer`. Une fiche vide peut être explicitement marquée `aucun`. La fermeture abandonne le brouillon. Une révision dépassée ou un brouillon vieux de trente minutes impose la réouverture.

Les données sont privées, chiffrées par DPAPI et limitées au périmètre du relevé. L’enregistrement et l’archivage d’une référence ne modifient pas les libellés déjà copiés sur les fiches. Le catalogue initial de `workspace/materials.json` reprend `src/GlpiPilot/Core/FieldMaterialDefaults.cs`. Le catalogue reste modifiable en JSON avec son numéro de révision. Les suggestions de kits utilisent au plus cent préparations visibles. Aucune commande ne modifie les stocks ni GLPI.

L’aperçu prend jusqu’à 200 numéros séparés par des virgules. Une sélection répétée ne double pas les quantités. L’export HTML en clair sur disque local demande confirmation et refuse l’écrasement. La trace d’impression enregistre une déclaration de l’opérateur pour le dernier aperçu, sans lancer l’imprimante.

## Vérification

Sur données inventées, comparaison à la version C# 6.3.1 des 16 catégories et 49 références, cinq modifications de catalogue, neuf cas de quantités, clés, identifiants et états de sept préparations ouvertes et trois totaux sans horaires. La référence écarte une huitième fiche annulée. La sélection Rust porte sur les sept fiches ouvertes. Les tests supplémentaires vérifient le refus des droits et révisions obsolètes, la lecture après archivage, l’isolation entre périmètres et l’échappement HTML. Le contrôle de bureau parcourt le volet jusqu’à l’annulation de l’export et au refus d’un second marquage.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/FieldReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/field.json"
if ((Get-FileHash "$dir/field.json").Hash -ne (Get-FileHash rust/parity/field.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites

Le catalogue et les préparations ne sont pas encore partagés. Les versions concurrentes et leur résolution, les interventions récurrentes, les pics de charge par chevauchement, le rapprochement des suggestions et la parité visuelle restent à traiter. Pas d’essai d’impression physique ni de création d’un fichier d’intervention réel.
