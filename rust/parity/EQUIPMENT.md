# Modèles du poste

Dans **Assistant**, les commandes **Moteur** permettent de consulter le catalogue local et la mémoire physique, d’examiner la taille d’un modèle par identifiant puis de choisir un modèle déjà installé. La quatrième commande rétablit le choix du pack. Aucune commande ne télécharge, n’installe ni ne supprime de fichiers du pack.

Le choix explicite prime sur la recommandation de mémoire. En l’absence de préférence privée, le moteur respecte la sélection du pack et conserve la sélection de secours d’un modèle isolé. Si le choix explicite devient indisponible, la génération est refusée. L’utilisateur peut choisir un autre modèle ou rétablir le choix du pack.

Le contrôle rapide porte sur les tailles et les en-têtes de tous les fichiers attendus. La vérification complète des empreintes reste obligatoire avant chaque démarrage du moteur. Le choix du modèle concerne les générations de l’assistant, les guides, les solutions et les suggestions sur les copies de fichiers. Le moteur fonctionne à la demande. Les commandes de changement sont réservées aux profils techniques et refusées pendant les essais de bureau. Un changement de profil, d’inventaire ou de préférence pendant la confirmation invalide l’opération.

## Vérification

```powershell
$pin = 'b8b521dc998dc695e1e393f50fa58309617747ce'
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir
git archive --format=tar --output="$dir/ref.tar" $pin src/GlpiPilot tests/AssistantChecks/AssistantChecks.csproj tests/Directory.Build.props tests/Directory.Build.targets tests/TicketResolutionChecks/RelaisInventedLibrary.cs tests/TicketResolutionChecks/fixtures/bibliotheque.json
tar.exe -xf "$dir/ref.tar" -C $dir
Copy-Item tests/EquipmentReference/Probe.cs "$dir/tests/AssistantChecks/"
dotnet build "$dir/tests/AssistantChecks/AssistantChecks.csproj" -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false
dotnet "$dir/tests/AssistantChecks/bin/Release/net10.0/AssistantChecks.dll" "$dir/equipment.json"
if ((Get-FileHash "$dir/equipment.json").Hash -ne (Get-FileHash rust/parity/equipment.json).Hash) { throw 'Référence différente' }
$env:GLPI_REFERENCE_631 = "$dir/src/GlpiPilot/Resources"
cargo test --locked --workspace --all-features --manifest-path rust/Cargo.toml -- --include-ignored --nocapture
```

Le banc C# 6.3.1 utilise uniquement les métadonnées intégrées et dix configurations fictives. Les tests comparent les identifiants, les types d’essai, les noms et tailles des fichiers, le volume total et la mémoire requise des onze modèles de dialogue de cette version. Ils comparent aussi les recommandations et les 110 décisions de capacité. Les deux entrées Granite propres à la branche de travail restent hors comparaison.

Les tests Windows exercent le refus des chemins, les profils, les révisions concurrentes, la corruption, la disparition du modèle choisi et la réouverture sous DPAPI dans un répertoire temporaire. Les contrôles de bureau consultent les tailles et l’inventaire et vérifient le blocage des modifications pendant les essais. L’essai avec le modèle réel utilise la sélection du pack de test. Il ne valide pas un changement entre deux poids réels.

## Périmètre restant

La préférence native chiffrée est privée au compte Windows et séparée du fichier de choix C# de production. Elle est enregistrée dans le dossier local des espaces. Les décisions de sélection et d’écriture ne sont pas comparées de bout en bout avec C#. Le plan de taille indique une copie intégrale, sans déduire les fichiers présents ni chiffrer une reprise de transfert. L’espace disque, les composants sémantiques, le classement, la couverture des index, la distribution et l’orchestration OpenCode restent à qualifier.
