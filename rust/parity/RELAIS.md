# Modèles, bibliothèque locale et contrôle des archives

La fenêtre par défaut reprend les ressources web existantes. Ce lot met en œuvre 25 opérations supplémentaires et approfondit 19 opérations partielles. Les outils complémentaires restent dans le menu système de la fenêtre. La matrice distingue la portée fonctionnelle, la présence d’un gestionnaire et les comparaisons avec la référence.

## Vérifications reproductibles

| Sonde 6.3.1 | Données et observation | Limite |
|---|---|---|
| ModelLibraryReference | 11 modèles actuels, 6 anciens et 2 composants BGE. Comparaison avec les noms, tailles et empreintes des fichiers du catalogue Rust pour la génération. | Les deux essais Granite de 6.4 sont conservés à part. Les URL et les libellés de 6.3.1 sont des entrées du client. Leur seule présence ne valide aucun téléchargement. |
| ArchiveLibraryReference | Un document fictif vérifié, confirmé, sans envoi en attente. Lecture de son ZIP par Rust, puis relecture du ZIP Rust par le code 6.3.1. Contrôle de la clé, des révisions et de l’empreinte métier. | Le ZIP de sortie contient la date réelle. Comparer les documents et les compteurs. Le fichier de référence contient une date fixe. |
| CollectionWindowReference | 36 cas, deux tailles d’inventaire, six délais et trois zones au changement d’heure, puis huit états de suspension. | La fenêtre enregistre les réglages locaux. Elle refuse d’armer une collecte automatique sans collecteur qualifié. |
| AssistantStatusReference | 85 descriptions de génération sur 17 modèles, vérification des trois fichiers requis pour KBZA et de la version de référence. | Contrôle du contenu du pack uniquement. Le client ne lance pas de passerelle. |
| PilotNavigationReference | 48 scores de libellés, cinq choix d’archives, taille maximale et huit décisions sur le certificat éditeur. | La suggestion locale exige une vue unique. Elle ne sollicite aucun service. Le contrôle d’intégrité ne garantit ni la signature ni la compatibilité du pack. |

## Utilisation et limites

- Dans les réglages de l’assistant, l’inventaire distingue les fichiers du pack des installations privées du compte. Les modèles absents ne sont pas démarrés. Le plan calcule les octets et la capacité du disque. Le transfert vérifie les parties avant publication. Le retrait d’un modèle géré exige un aperçu unique de moins de cinq minutes, puis une confirmation et un nouveau contrôle. Les téléchargements interrompus ne sont pas repris.
- Un GGUF en plusieurs parties est choisi dans un seul dossier. L’import ZIP reconnaît la racine et le répertoire publié `wad/relais/models`. La paire Qwen4 peut aussi être déposée sous ses noms du navigateur dans le dossier privé `modeles`. Le client en vérifie les deux empreintes et en fait une copie gérée. Aucun renommage des originaux. Les essais utilisent des poids factices. Le contrôle visuel de génération utilise séparément le modèle fourni sur le banc.
- Le téléchargement du composant OpenCode 2.4.2 x64 vérifie l’archive et le programme. Une installation reste désactivée. Les tests ne téléchargent ni n’exécutent ce composant. Aucun démarrage de serveur.
- Dans Données, enregistrer une racine GLPI HTTPS sans paramètres ne fait qu’associer une source locale. Pour les échanges, seuls les ZIP internes de la source active sont acceptés. L’écran demande une habilitation et une confirmation. La relecture vérifie le document complet, y compris les suivis, avant validation transactionnelle. Le curseur de la réplique, les envois en attente et les données distantes restent séparés. Les exports sont en clair.
- Les réglages de génération affichent l’effort, la température et le budget par modèle. L’inventaire KBZA se limite aux fichiers distribués avec le produit. Les guides du poste sont consultables par pages et peuvent être désactivés pour la recherche. Le vocabulaire technique reste privé à la source configurée. Le profil demandeur n’accède jamais à ces définitions. Les guides et mots sont fermés pendant la recette graphique et en simulation.
- La recherche locale inclut les titres et les passages visibles. La reprise de l’historique avance de 128 fiches à la fois, quand la fenêtre est disponible. La pause conserve la dernière page validée. Un changement de révision ou d’import invalide la présélection. Une fiche absente de l’index reste recherchée. La couverture indiquée concerne les copies de ce poste. Aucune découverte de nouveaux tickets sur le serveur.
- Les outils de relevé permettent de comparer deux modifications locales de la même fiche et de garder explicitement une version. Un changement après comparaison exige une nouvelle lecture.
- La vérification des mises à jour prend un ZIP complet classique et son empreinte. Elle vérifie les chemins, l’inventaire et les octets sans extraction. Aucun jeton d’installation n’est émis. Le bouton d’installation reste indisponible. Les différentiels, Authenticode, les sauvegardes et le retour arrière restent à qualifier.

## Reproduire sur Windows

Référence C# figée au commit `b8b521dc998dc695e1e393f50fa58309617747ce`. Préparer une extraction isolée `..\ref631` avec les chemins de [la recette des tournées](TOURNEES.md), sans autre programme de test dans AssistantChecks. Les seuls ajouts C# de ce lot sont des sondes. Après restauration des dépendances de test, depuis la racine du candidat, utiliser un répertoire neuf pour les sorties et comparer les empreintes des deux passages à celles du dépôt.

```powershell
$ErrorActionPreference = 'Stop'
$ref = (Resolve-Path '..\ref631').Path
$project = "$ref\tests\AssistantChecks"
$out = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString('N')))
$probes = @{ModelLibrary='model-library'; ArchiveLibrary='library-archive'; CollectionWindow='collection-window'; PilotNavigation='navigation-updates'; AssistantStatus='assistant-status'}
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
  if ($name -eq 'ArchiveLibrary') {
    $env:GLPI_RUST_ARCHIVE_PROOF = $out.FullName
    try {
      cargo test --locked --manifest-path rust\portal\Cargo.toml published_archive_preview_and_merge_round_trip
      if ($LASTEXITCODE) { throw 'Échec de création du ZIP' }
      dotnet "$project\bin\Release\net10.0\AssistantChecks.dll" --inspect-rust "$out\fixture-rust.glpilibrary.zip"
      if ($LASTEXITCODE) { throw 'Échec de relecture 6.3.1' }
    } finally { Remove-Item Env:GLPI_RUST_ARCHIVE_PROOF }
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
