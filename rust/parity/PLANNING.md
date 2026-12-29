# Répartition, lieux, collecte et composants du poste

La fenêtre par défaut reste celle des ressources web embarquées. Les scénarios du présent lot utilisent la démonstration isolée. Les outils Rust complémentaires sont accessibles par le menu système de la fenêtre. Aucune opération de recette ne doit publier de données sur GLPI ou se connecter au partage du service.

## Ce que vérifient les sondes

| Référence | Observations sur données fictives | Limites |
|---|---|---|
| PlanningReference → planning.json | 60 lignes, 40 tickets actifs, six intervenants, quatre sites. Charges, recommandations et explications, bornes de durée, deux affectations, dates, CSV, répartition partagée et corrections de lieux | Comparaison ciblée. Le scénario, la passation et la contribution de démonstration restent locaux. Aucun changement de technicien dans GLPI. |
| StartupReference → startup.json | Douze décisions d’admission, dont source incompatible, session indisponible et interruption | Aucune collecte automatique sur un portail réel. Les repères et la campagne relisent le jeu de simulation. |
| ReplicaSettingsReference → replica-settings.json | Huit cas de réglages de bibliothèque, ordre des dates, mode, fuseau et TLS | L’exercice copie les modifications locales dans une seconde structure en mémoire. Aucun accès à un serveur, pas de réconciliation distante complète. |
| OperatorReference → operator.json | Choix selon le plafond du profil Windows | Aucune modification du registre sur le banc. Le changement de profil dans le client rouvre la fenêtre. L’affectation du poste exige élévation et confirmation. |
| DistributionReference → distribution.json | Sept décisions de lecture, dont le schéma, la version, les doublons, les sections obligatoires et la protection des mises à jour. La sonde conserve seulement la présentation et les résultats déterministes. | Aucune application complète du pack. Les requêtes générées par le profil de référence ne sont pas incluses dans les valeurs comparées. |
| AccelerationReference → acceleration.json | Cinq états du dossier, identifiant d’installation, préférence CUDA0 et choix graphique | Le marqueur enabled de la référence est comparé à preferenceOn. Un choix n’atteste pas une exécution GPU. La préférence Rust se range à part. L’inférence reste sur processeur. |

Dans Réglages, l’aperçu d’un fichier de déploiement ne présente que les options d’affichage transférables. Les sources, la collecte, les moniteurs, la bibliothèque, l’assistant et la politique de mise à jour restent locaux. Un consentement est valable une fois pendant dix minutes. Le client relit le fichier et le profil, conserve une sauvegarde chiffrée, puis enregistre la présentation. Le même sélecteur permet de relire la sauvegarde .bin sous le même compte. Un refus est lié à une empreinte et à la version du client. L’export complet et l’écriture du pack par défaut restent à réaliser.

La demande d’assistance locale est réservée à la console interactive avec un profil technique. Le code relit session, profil, origine et premier plan après le dialogue. Le diagnostic de version et de mémoire est testé. Les ouvertures des paramètres du poste et de la licence NVIDIA ne sont pas déclenchées par la recette. La référence 6.3.1 ne contient pas la commande d’assistance locale. Aucune comparaison 6.3.1 ne lui est attribuée.

Les essais OpenCode vérifient l’import local et le retrait sur des fichiers de test. L’import reste désactivé jusqu’au choix de l’opérateur. Ne pas en déduire une installation en ligne ou une conversation avec OpenCode.

## Reproduire sur Windows

Référence C# figée au commit `b8b521dc998dc695e1e393f50fa58309617747ce`. Préparer une extraction isolée `..\ref631` avec les chemins de [la recette des tournées](TOURNEES.md), sans autre programme de test dans AssistantChecks. Les seuls ajouts C# de ce lot sont des sondes. Après restauration des dépendances de test, depuis la racine du candidat, utiliser un répertoire neuf pour les sorties et comparer les empreintes des deux passages à celles du dépôt.

```powershell
$ErrorActionPreference = 'Stop'
$ref = (Resolve-Path '..\ref631').Path
$project = "$ref\tests\AssistantChecks"
$out = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString('N')))
$probes = @{Planning='planning'; Startup='startup'; ReplicaSettings='replica-settings'; Operator='operator'; Acceleration='acceleration'; Distribution='distribution'}
foreach ($name in $probes.Keys) {
  $vector = $probes[$name]
  Copy-Item "tests\${name}Reference\Probe.cs" "$project\Probe.cs"
  foreach ($n in 1,2) {
    dotnet build "$project\AssistantChecks.csproj" --no-restore --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw 'Échec de compilation' }
    $file = "$out\$vector-$n.json"
    dotnet "$project\bin\Release\net10.0\AssistantChecks.dll" $file
    if ($LASTEXITCODE -or (Get-FileHash $file).Hash -ne (Get-FileHash "rust\parity\$vector.json").Hash) { throw $vector }
  }
}
$env:GLPI_REFERENCE_631 = "$ref\src\GlpiPilot\Resources"
$env:GLPI_TEST_CHROMIUM = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
cargo fmt --all --manifest-path rust\Cargo.toml -- --check
cargo clippy --locked --workspace --all-targets --all-features --manifest-path rust\Cargo.toml -- -D warnings
cargo test --locked --workspace --all-features --manifest-path rust\Cargo.toml -- --include-ignored --nocapture
```

Pour la recette graphique, générer un client isolé avec `rust\portal\Package.ps1`. Utiliser `rust\portal\Check.ps1 -InteractiveDesktop -Client <exe> -Reports <dossier neuf> -Original`, puis sans `-Original` pour les outils. Refaire les deux passages avec le dossier Relais local vérifié et `-WithAssistant`. Contrôler le dernier mot PASS dans chaque portal-check.txt et la suppression de la tâche de test. Les captures documentent les écrans parcourus sans certifier une identité au pixel près.

## Inventaire de la fenêtre

Sur le HP, les tests du module `ui::original::registration` produisent une ligne ROUTE par opération quand la sortie est activée avec `--nocapture`. Les cinq indicateurs après le nom donnent, dans l’ordre, l’inscription dans la fenêtre, le caractère interne, l’exposition aux profils demandeur, technicien et administrateur. Le test vérifie les valeurs rendues au démarrage pour chaque profil, indépendamment du rôle réel de la personne qui exécute la recette. L’autre test relit la liste des opérations autorisées du code C# épinglé, après contrôle de l’empreinte du fichier. Conserver le répertoire Runtime à côté de Resources dans l’extraction.

Un nom inscrit ne prouve ni le fonctionnement métier ni la disponibilité sur données réelles. Comparer les lignes ROUTE aux appels `gui … ok` des deux journaux de la fenêtre et à la portée déclarée dans la matrice. Une opération autorisée au demandeur peut être absente du client. L’ouverture des réglages protégés reste soumise au contrôle Windows à l’exécution.
