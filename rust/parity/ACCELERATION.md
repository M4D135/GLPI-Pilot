# Recherche, carte et assistant sur Windows

Le client ouvre les ressources de la fenêtre d’origine. Ce lot conserve les fichiers `web/`, le code C# historique et la référence 6.3.1 à la révision `b8b521dc998dc695e1e393f50fa58309617747ce`. Chaque ligne de la [matrice](operations.tsv) précise son périmètre. Un résultat local ou un refus en simulation ne démontre pas la parité complète du parcours.

## Ce que l’on peut vérifier

- Dans la bibliothèque, le profil technique peut indexer les révisions reçues par pages de 128 fiches, reprendre après interruption, rechercher les titres et ouvrir une fiche confirmée sur le site configuré. Le remplacement d’un index demande confirmation. Le statut, les dates d’ouverture, le titre et la catégorie servent de filtres. Les critères non disponibles localement et le renouvellement automatique distant sont refusés. Les tests isolent deux pages de 129 fiches au total et les recherches paginées. Les suivis et les filtres par date de passage restent accessibles dans les outils locaux.
- « Préparer BGE » calcule sur processeur des vecteurs de 1 024 octets pour les titres et catégories du dernier index public confirmé. Le processus enfant lit un message borné sur l’entrée standard et renvoie des octets, sans port réseau. Les modèles et fichiers du moteur sont contrôlés avant le calcul. Les lots de huit restent chiffrés sur le poste. Une modification de ticket impose une nouvelle vérification de l’index. Un titre ne peut réutiliser son vecteur que pour la même source, le même compte, le même rôle, le même contenu et la même révision. La recherche par proximité des titres est accessible dans les outils. Les conversations ne sont pas vectorisées par ce parcours.
- Le diagnostic de classement utilise la question et les deux passages de la référence. La mesure sur processeur est distincte de la génération Qwen. Le test vérifie les scores à 0,001 près et les vecteurs par cosinus supérieur à 0,999. Le contrôle complémentaire du binaire de livraison exige également l’égalité octet par octet des trois vecteurs.
- Dans les outils de collecte, la lecture du cache fourni exige un fichier scellé et son empreinte. Seuls les titres déjà visibles à l’identique dans le relevé vérifié sont proposés pour la session. L’oubli des observations retire les citations temporaires de cette collecte. La migration des corps de tickets du cache et l’effacement d’observations persistantes de la version historique restent à qualifier.
- La fenêtre d’origine affiche la carte des sites hors ligne. Les images du fond de carte sont soumises à confirmation et à une autorisation limitée. La simulation vérifie quatre repères et le refus du fond distant. Les contrôles d’adresse et de coordonnées ne contactent aucun serveur de tuiles.
- L’assistant permet une revue manuelle et un rappel du vocabulaire local du site. Les corrections et les aperçus d’oubli sont attachés au profil et à la révision. Après cinq minutes ou un changement de sélection, un nouvel aperçu est nécessaire. Le rappel ne lit pas la mémoire du développeur. La capture générale et l’apprentissage automatique restent désactivés.
- Le composant CUDA est facultatif. Les tests vérifient six états de la référence sans pilote, l’annulation répétée, les archives miniatures, les fichiers inattendus, la détection de matériel et le retour au processeur. Le téléchargement complet, la reprise réseau, l’activation et le calcul sur un GPU NVIDIA réel restent à qualifier.

## Reproduire sur une machine de recette Windows x64

Préparer la copie de référence isolée indiquée dans [les essais de tournée](TOURNEES.md), avec le seul point d’entrée Probe.cs et le projet AssistantChecks restauré. Utiliser un dossier de sortie neuf. Les variables GLPI_BGE_BIN et GLPI_BGE_WEIGHTS désignent les dossiers locaux des binaires CPU b13077 et des poids BGE-M3 Q4_K_M et bge-reranker-v2-m3 Q8_0. Les empreintes attendues figurent dans [la sonde BGE](../../tests/BgeReference/Probe.cs). Aucun modèle n’est téléchargé par ces commandes.

```powershell
$ErrorActionPreference = 'Stop'
$project = (Resolve-Path '..\ref631\tests\AssistantChecks').Path
$out = (New-Item -ItemType Directory '..\controle-acceleration').FullName
$dll = "$project\bin\Release\net10.0\AssistantChecks.dll"
$cases = [ordered]@{
  CudaLifecycle='cuda-lifecycle'
  Tile='tiles'
  Observed='observed'
  HistoryCache='history-cache'
  LibraryLookup='library-lookup'
  Bge='bge'
}
foreach ($name in $cases.Keys) {
  $vector = $cases[$name]
  Copy-Item "tests\${name}Reference\Probe.cs" "$project\Probe.cs"
  dotnet build "$project\AssistantChecks.csproj" --no-restore --no-incremental -c Release -p:PlaywrightPlatform=none -p:NuGetAudit=false -p:UseSharedCompilation=false
  if ($LASTEXITCODE) {throw $name}
  foreach ($i in 1,2) {
    $file = "$out\$vector-$i.json"
    dotnet $dll $file
    if ($LASTEXITCODE -or (Get-FileHash $file).Hash -ne (Get-FileHash "rust\parity\$vector.json").Hash) {throw $vector}
  }
}
$env:GLPI_REFERENCE_631=(Resolve-Path '..\ref631\src\GlpiPilot\Resources').Path
$env:GLPI_TEST_CHROMIUM='C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
cargo fmt --all --manifest-path rust\Cargo.toml -- --check
if ($LASTEXITCODE) {throw 'format'}
cargo test --locked --workspace --all-features --manifest-path rust\Cargo.toml -- --include-ignored --nocapture
if ($LASTEXITCODE) {throw 'tests'}
cargo clippy --locked --workspace --all-targets --all-features --manifest-path rust\Cargo.toml -- -D warnings
if ($LASTEXITCODE) {throw 'clippy'}
```

Rejouer les quatre parcours de [la fenêtre Windows](../README.md) dans un profil de test. Vérifier la fin des journaux, les refus attendus en simulation, les processus et les captures. Pour tester le binaire avec BGE, placer les deux poids dans `Relais\models` du paquet de test à côté du dossier `Relais\bin`, puis lancer `tests\BgeReference\Check.ps1 -Client <chemin de pilot-portal.exe>`. Le test utilise un profil temporaire distinct et des textes fictifs. L’absence de CLR dans le client et de processus Playwright ne garantit pas la parité fonctionnelle. Le moteur natif llama.cpp et WebView2 restent des dépendances externes.
