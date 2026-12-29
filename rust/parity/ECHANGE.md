# Échanges et préparation d’actions sur Windows

Le client s’ouvre sur les ressources web d’origine. Ce lot ne modifie aucun fichier sous `web/`. Les écrans historiques encore incomplets conservent leur entrée dans la matrice. Une inscription du nom d’une commande ne garantit pas sa disponibilité pour un profil donné.

## Ce que l’on peut vérifier

- Dans les opérations, un administrateur peut installer séparément un composant hors ligne avec manifeste, inventaire et empreinte fournie. Trois archives fictives issues de la référence ne contiennent que des marqueurs inertes. Le client refuse un répertoire déjà présent, les chemins ambigus et les liens. Il conserve son moteur WebView2 actuel. L’installation ne lance aucun binaire du ZIP.

- Dans la bibliothèque, l’export Relais travaille sur les fiches locales admissibles. Les requêtes SQLite sont paramétrées. La bibliothèque système Windows est chargée depuis le répertoire système, sans moteur supplémentaire livré. Le client s’arrête si les fonctions requises manquent. Il vérifie la cohérence, les clés étrangères, les compteurs et l’empreinte. Une cible existante reste intacte. Deux tickets fictifs donnent quatorze extraits dont les trente-trois champs sont relus par la sonde de référence. Le manifeste indique la version du client producteur.
- Dans les réglages, un administrateur peut enregistrer la présentation dans un modèle de déploiement complet. Le modèle reste nécessaire. La mise à jour de la configuration par défaut revérifie l’empreinte avant écriture. Les sections assistant, bibliothèque, options et stratégie sont conservées.
- Le sélecteur de diffusion accepte les chemins absolus sur disque et les partages Windows. La validation des chemins de test n’interroge aucun serveur. La recherche d’une édition PROD et la copie temporaire nécessitent des choix explicites. Le contrôle des octets ne certifie pas l’éditeur. Seule la simulation propose l’installation et la restauration fictives. Aucun installateur réel n’est lancé.
- La copie simple MasterPack est limitée au client Windows, au moteur du paquet, à son modèle Qwen 3.5 2B et aux notices connues. Toute autre configuration est refusée. Le test avec le paquet complet recrée, relit puis retire uniquement sa sortie temporaire. L’index et les comptes de l’utilisateur restent exclus.
- Dans les outils Windows (`--outils`), la collecte terminée donne accès à la recherche par symptôme et dates. La rédaction locale exige une solution publique unique. La reprise retrouve les sources de la demande interrompue, sans rejouer un envoi. Les citations expirent. L’archivage des pièces observées conserve les fichiers modifiés et s’arrête à la première réponse invalide. La publication d’une tournée vérifie le site et la révision.
- Dans Actions, la préparation Relais requiert un numéro de ticket explicite correspondant à la fiche ouverte. Elle relit le formulaire. Le choix doit être unique. La confirmation native et le journal des écritures restent obligatoires. La référence implicite à « ce ticket » est reconnue et refusée. Dans les outils de l’assistant, l’ouverture de la licence NVIDIA utilise une adresse fixe et exige une confirmation. Le test intercepte le lancement du navigateur.
- Le mode demandeur, l’apprentissage manuel, les parcours OpenCode et les contrôles d’accès restent à qualifier sur toutes les configurations. Aucun service KBZA ni téléchargement CUDA n’intervient dans ces essais.

## Reproduire sur Windows

La référence est `b8b521dc998dc695e1e393f50fa58309617747ce` (6.3.1). Utiliser une extraction de test isolée suivant [la procédure des tournées](TOURNEES.md) avec son projet AssistantChecks restauré et le seul point d’entrée Probe.cs. Réserver un dossier de travail neuf, avec les sous-dossiers voisins `ref631`, `reports` et le code candidat. Lancer les commandes depuis la racine du candidat dans une nouvelle session PowerShell. Les deux sorties de chaque sonde doivent avoir l’empreinte du fichier versionné.

```powershell
$ErrorActionPreference = 'Stop'
$project = (Resolve-Path '..\ref631\tests\AssistantChecks').Path
$out = (New-Item -ItemType Directory '..\reports').FullName
$dll = "$project\bin\Release\net10.0\AssistantChecks.dll"
function Test-Client([string]$filter) {
    cargo test --locked --manifest-path rust\portal\Cargo.toml $filter -- --nocapture
    if ($LASTEXITCODE) {throw $filter}
}
$env:GLPI_TEST_TOUR_OUT = "$out\tour-wire.json"
Test-Client 'shared_tour_roundtrip'
$cases = [ordered]@{
  OfflineComponent='offline-component'
  Attachment='attachment'; SharedTour='shared-tour'; DeploymentExport='deployment-save'
  UpdateExercise='update-exercise'; RelaisExchange='relais-exchange'
  SharedFolder='shared-folder'; RelaisAction='relais-actions'; Licence='licence'
}
foreach ($name in $cases.Keys) {
  $vector = $cases[$name]
  Copy-Item "tests\${name}Reference\Probe.cs" "$project\Probe.cs"
  dotnet build "$project\AssistantChecks.csproj" --no-restore --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false -p:UseSharedCompilation=false
  if ($LASTEXITCODE) {throw $name}
  if ($name -eq 'DeploymentExport') {
    dotnet $dll "$out\seed.json"
    if ($LASTEXITCODE) {throw $name}
    $env:GLPI_TEST_EXPORT_DIR=$out
    Test-Client 'published_template_cross_read'
    Remove-Item Env:GLPI_TEST_EXPORT_DIR
  }
  foreach ($n in 1,2) {
    $file = "$out\$vector-$n.json"
    dotnet $dll $file
    if ($LASTEXITCODE -or (Get-FileHash $file).Hash -ne (Get-FileHash "rust\parity\$vector.json").Hash) {throw $name}
  }
  if ($name -eq 'RelaisExchange') {
    $env:GLPI_TEST_RELAIS_OUT="$out\exercise.relais"
    Test-Client 'actual_windows_sqlite'
    dotnet $dll $file $env:GLPI_TEST_RELAIS_OUT
    if ($LASTEXITCODE) {throw 'SQLite'}
    Remove-Item Env:GLPI_TEST_RELAIS_OUT
  }
}
Remove-Item Env:GLPI_TEST_TOUR_OUT
```

Pour l’essai complet de la copie, définir `GLPI_TEST_MASTER_APP` sur un dossier de client isolé contenant Relais, ses trois notices et le modèle vérifié. Lancer `Test-Client 'catalogue::master'` et exiger la trace `MASTER OK 31 verified files`. Sans cette variable, le scénario du paquet complet est omis. Les autres contrôles de copie restent actifs.

Pour la recette générale, suivre [la procédure du client et des quatre parcours](RELAIS.md), en incluant les tests ignorés sur Windows. Le rapport indépendant `tests/WindowsPortalReport` vérifie les quatre traces et rapproche les appels de la fenêtre des 537 lignes. Les captures n’établissent pas l’identité visuelle de tous les états.
