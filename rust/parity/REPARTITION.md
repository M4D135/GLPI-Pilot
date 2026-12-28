# Répartition locale et disponibilités

Dans le client Windows, choisir un profil technicien ou administrateur. Terminer un relevé vérifié avec la colonne « Attribué à - Technicien ». Inclure aussi Statut, Lieu et Catégorie pour calculer les charges par activité. Ouvrir « Techniciens • répartition » et afficher l’état. Le numéro de révision protège les saisies. Après un enregistrement, actualiser l’état.

1. Ouvrir une fiche par sa clé affichée et modifier le formulaire JSON. Les jours de la fiche technicien vont du dimanche (0) au samedi (6). Le calendrier d’équipe emploie les jours ISO du lundi (1) au dimanche (7).
2. Donner un nom et une date au scénario, par exemple `0;2026-10-26;Lundi`. Sur les données du test, essayer `41;Réseau` pour voir les candidats. Une proposition `1;41;BRUNO;90` remplace les affectations existantes dans le calcul.
3. Simuler la relève puis vérifier les lignes et confirmer pour conserver la simulation. Une relève conserve les propositions explicites. Elle écarte les coaffectataires, les secteurs inconnus et les capacités insuffisantes ou inconnues. L’affectation manuelle affiche un avertissement si la charge est incertaine ou dépasse la capacité. Les exports CSV sont en clair, avec protection des cellules interprétables comme formules. Le scénario peut contenir des notes.

Les fiches et le scénario sont chiffrés par Windows sur le poste, par site, rôle et périmètre. Ils ne sont jamais publiés. Les lignes du relevé restent en mémoire. La simulation vérifie l’empreinte de chaque ligne utilisée. Après dérive, retirer les propositions périmées avant export. La clé du technicien reste un libellé normalisé du relevé. Deux personnes portant exactement le même libellé dans un même périmètre ne sont pas distinguables sans identifiant dans la colonne.

## Vérification

`dispatch.json` décrit six tickets synthétiques. Le test compare la séparation des noms, les indices, les actifs dont la valeur inconnue, les objectifs, 20 journées de capacité, 16 cellules de couverture, les charges et les classements de trois scénarios. Le décompte global reste distinct du total des vues individuelles. Les essais Rust ajoutent les écritures chiffrées, les révisions, la confidentialité, l’annulation, les CSV et la relève cumulée.

`availability.json` compare sept cas du calendrier sur une journée UTC avec un déplacement. Le plafond de 95 minutes accepte une intervention de 60 minutes après 35 minutes engagées, celui de 94 la refuse. Le calcul du calendrier accepte des plages adjacentes et respecte les exceptions sans proratiser une capacité sur deux demi-journées. Il lit le registre de ressources local, indépendant des fiches de répartition.

Les commandes ci-dessous se lancent depuis la racine du dépôt sur Windows avec .NET 10 et la chaîne Rust. Répéter dans un dossier temporaire distinct pour `AvailabilityReference` et `availability.json` en remplaçant les deux noms correspondants. Chaque sonde utilise une copie isolée de la référence et écrit uniquement sa sortie de test.

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/DispatchReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/dispatch.json"
if ((Get-FileHash "$dir/dispatch.json").Hash -ne (Get-FileHash rust/parity/dispatch.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

## Limites de comparaison

La référence de calcul n’atteste ni la parité des écrans d’origine ni les écritures historiques. Le client gère un scénario courant par périmètre. Les préférences, la relève et les exports ont des contrats locaux plus étroits. Le classement peut différer en cas d’égalité pour les noms accentués. Les suggestions du calendrier recherchent les huit premiers créneaux espacés de 30 minutes pour une seule ressource dans son fuseau. Elles ne couvrent pas encore le classement autour d’un horaire souhaité, la proximité d’un site, les conflits multiressources ou la confirmation de compétences. Aucune réservation automatique.
