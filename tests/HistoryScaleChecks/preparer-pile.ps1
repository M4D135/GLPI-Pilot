# Pile réelle du pack public 5.9.20, reçue par HTTPS et vérifiée par empreinte : KBZA, BGE, reclasseur, OpenCode, llama-server et modèle local.
# Elle est posée à côté de l'hôte de test, comme dans une installation. Rien n'est téléversé.
param([Parameter(Mandatory)][string]$Bin, [Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference = 'Stop'
$work = New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP 'pack-5920')
$zip = Join-Path $work.FullName 'pack.zip'
$base = 'https://github.com/M4D135/GLPI-Pilot/releases/download/v5.9.20/GLPI-Pilot_5.9.20_Windows-x64.zip'
$parts = [ordered]@{
  '001' = @(2080374784, 'de3661840cdf5560736f25b0550e4820fc37c7a7daf47e7523ba6cf8136adf1d')
  '002' = @(2080374784, '6fa93ddb4c3548587c1a6a2c1c4747de2482cd6042f03c715b38c3e5f955ae85')
  '003' = @(1882785165, 'c2d6409a8e5ba0570f5b819323e5302098ed45ba3c7f2269473c652cbe339c18')
}
$watch = [Diagnostics.Stopwatch]::StartNew()
$target = [IO.File]::Open($zip, [IO.FileMode]::CreateNew)
try {
  foreach ($number in $parts.Keys) {
    $part = "$zip.$number"
    curl.exe --fail --location --silent --show-error --proto '=https' --proto-redir '=https' --retry 3 --output $part "$base.$number"
    if ($LASTEXITCODE) { throw "Partie $number non reçue." }
    if ((Get-Item -LiteralPath $part).Length -ne $parts[$number][0] -or (Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash.ToLowerInvariant() -ne $parts[$number][1]) { throw "Partie $number invalide." }
    $source = [IO.File]::OpenRead($part)
    try { $source.CopyTo($target, 4MB) } finally { $source.Dispose() }
    Remove-Item -LiteralPath $part -Force
  }
} finally { $target.Dispose() }
if ((Get-Item -LiteralPath $zip).Length -ne 6043534733) { throw 'ZIP 5.9.20 de taille inattendue.' }
"Pack reçu et vérifié en $([math]::Round($watch.Elapsed.TotalSeconds)) s." | Tee-Object "$Evidence/pack.log"
# bsdtar de Windows lit les ZIP volumineux ; le navigateur, l'interface et la documentation du pack ne servent pas ici.
$tar = Join-Path $env:SystemRoot 'System32\tar.exe'
& $tar -xf $zip -C $work.FullName --exclude 'wad/.playwright' --exclude 'wad/.local-browsers' --exclude 'wad/runtime' --exclude 'wad/docs' --exclude 'wad/web' --exclude 'wad/offline/cuda-b13077' wad 'models/qwen3.8-4b-distill-q4_k_m.gguf'
if ($LASTEXITCODE) { throw 'Extraction incomplète.' }
Remove-Item -LiteralPath $zip -Force
$place = Join-Path $PWD $Bin
Move-Item -LiteralPath (Join-Path $work.FullName 'wad') -Destination (Join-Path $place 'wad')
$models = New-Item -ItemType Directory -Path (Join-Path $place 'wad/relais/models') -Force
Move-Item -LiteralPath (Join-Path $work.FullName 'models/qwen3.8-4b-distill-q4_k_m.gguf') -Destination $models.FullName
"Pile extraite en $([math]::Round($watch.Elapsed.TotalSeconds)) s au total." | Tee-Object "$Evidence/pack.log" -Append
Get-ChildItem (Join-Path $place 'wad/relais/bin'), (Join-Path $place 'wad/components/opencode-2.4.2'), (Join-Path $place 'wad/knowledge/embeddings'), (Join-Path $place 'wad/offline/reranker'), $models.FullName |
  Select-Object Name, Length | Format-Table -AutoSize | Out-String -Width 200 | Tee-Object "$Evidence/pack.log" -Append
foreach ($needed in 'wad/components/kbza/glpi_bridge.py', 'wad/components/kbza/runtime.json', 'wad/components/kbza/upstream/upstream.json', 'wad/components/opencode-2.4.2/opencode.exe', 'wad/relais/bin/llama-server.exe') {
  if (-not (Test-Path (Join-Path $place $needed))) { throw "Composant absent du pack : $needed" }
}
