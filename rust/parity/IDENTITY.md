# Identité du calendrier sur Windows

Dans Équipe, lire son identité ne parcourt aucun ticket. Le catalogue peut fonctionner sans relevé. Avec un relevé vérifié, il réunit les noms de la colonne des techniciens, les ressources de l’agenda, les préférences et les étapes des tournées chargées pour ce contexte. Une affectation répétée sur une ligne ne compte qu’une fois. La recherche ignore les accents. La sélection exige la clé exacte. La création normalise le nom en NFC, refuse les homonymes ambigus, les ressources retirées et les entrées multiples.

La confirmation mentionne toute création locale. Le programme contrôle à nouveau le site, le rôle, la sélection, la génération du relevé et la révision avant enregistrement chiffré. Le rôle demandeur ne lit ni ne modifie les choix. Sans registre associé, un agenda personnel du site est utilisé. Le choix sert aussi à la vue du jour si aucune préférence explicite ne la remplace. L’effacement ne retire ni ressource ni ticket et n’alimente pas la file de publication. Les rappels liés à un registre utilisent son propre choix.

## Vérification

Sur le HP, quatre tests Rust vérifient les clés, la pagination, les doublons, les refus et la persistance avec et sans registre. Les 18 entrées fictives et 144 recherches de la sonde 6.3.1 comparent les trois primitives de détection. La fenêtre teste le catalogue sur un relevé vérifié et l’annulation des trois mutations. Aucun envoi à GLPI.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/IdentityReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/identity.json"
if ((Get-FileHash "$dir/identity.json").Hash -ne (Get-FileHash rust/parity/identity.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites

Les tests croisés ne couvrent ni les événements de la page historique ni ses mutations du registre. Pas de synchronisation des ressources, de migration automatique ni de copie des horaires du technicien. Les nouvelles ressources prennent Europe/Paris. Les séparateurs sont ceux du catalogue Rust et la virgule reste interdite pour la saisie. Le tri est déterministe sans reproduire toutes les cultures Windows. Le plafond de 2 000 ressources s’applique à cet agenda local. Sans relevé, les préférences et tournées de collectes antérieures ne sont pas parcourues.
