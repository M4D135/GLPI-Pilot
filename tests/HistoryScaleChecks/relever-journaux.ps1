# Journaux de l'application et tailles du profil de test. Retire les poids et le pack posés à côté de l'hôte.
param([Parameter(Mandatory)][string]$Bin, [Parameter(Mandatory)][string]$Evidence)
$root = $env:GLPI_PILOT_TEST_ROOT
if ($root -and (Test-Path $root)) {
  $files = Get-ChildItem $root -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch 'kbza-runtime|\\Browser\\' }
  $files | Where-Object { $_.Extension -in '.log', '.txt' -and $_.Length -lt 5MB } | Select-Object -First 40 |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $Evidence ('app-' + $_.Name)) -Force }
  $files | Sort-Object Length -Descending | Select-Object -First 30 FullName, Length | Format-Table -AutoSize | Out-String -Width 260 | Set-Content "$Evidence/profil-fichiers.txt"
}
foreach ($folder in 'wad', 'distribution') {
  $path = Join-Path $PWD "$Bin/$folder"
  if (Test-Path $path) { Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue }
}
