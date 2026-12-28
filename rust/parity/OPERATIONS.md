# Journal des collectes

Dans **Sources GLPI**, choisir « Journal des collectes • consulter » puis une page de 25 lignes, ou laisser vide pour voir la plus récente. Le journal correspond à l’adresse de la session connectée ou à la racine HTTPS choisie hors connexion. Un profil technique ou administrateur est requis. Pour acquitter une entrée, choisir « Marquer comme lu », saisir son identifiant complet puis valider. Un second acquittement ne modifie rien. Un identifiant absent est signalé, alors que le gestionnaire 6.3.1 répond avec succès sans modifier les données.

La fenêtre enregistre la collecte avant sa première navigation, y compris les titres seuls, les recettes et les répétitions planifiées. « Arrêter » pendant cette lecture ferme la session privée et inscrit l’annulation. Le journal distingue la fin de la lecture des réserves sur le résultat et des échecs. Une session interrompue sans état final est détectée à la réouverture. Si le journal est occupé, illisible ou endommagé, aucune entrée n’est écrasée et une nouvelle lecture attend la résolution du problème. Une erreur d’écriture finale est signalée et désarme la surveillance.

Le journal chiffré par DPAPI est isolé par poste, utilisateur Windows et empreinte du site. Il garde au plus 500 entrées et ne contient ni adresse en clair ni corps de ticket ni message provenant du portail. Les codes sont déterminés par le client. Le verrou est propre au journal et indépendant du journal d’écriture des tickets.

## Vérification

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/OperationsReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/operations.json"
if ((Get-FileHash "$dir/operations.json").Hash -ne (Get-FileHash rust/parity/operations.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Le scénario compare dix instantanés de la classe C# OperationJournal, l’ordre, les durées, les changements d’état, les acquittements, le redémarrage, six codes d’erreur et l’éviction après la 501e entrée. L’heure de reprise non déterministe est exclue de la comparaison. Les tests Windows vérifient aussi le verrou entre fenêtres, le refus du profil demandeur, une copie vers un autre site, la corruption et la persistance. Le contrôle de bureau demande une collecte, l’arrête avant sa première navigation, acquitte son entrée, se reconnecte et relit les états après de nouvelles collectes simulées.

## Reste à qualifier

Les traces globales et la santé des services, la migration de l’ancien fichier JSON, les autres familles d’opérations, la correspondance exhaustive des détails et des erreurs et l’annulation globale des appels en attente restent hors de ce périmètre. Aucun acquittement ne modifie ou ne relance une écriture GLPI.
