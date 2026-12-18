# Contexte du runner, navigateur de test et profil isolé. Aucune donnée réelle, aucun secret.
param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Path $Evidence -Force | Out-Null
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$ram = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)
$drive = Get-PSDrive -Name (Split-Path -Qualifier $env:RUNNER_TEMP).TrimEnd(':')
@("Commit: $env:GITHUB_SHA", "Run: $env:GITHUB_RUN_ID / $env:GITHUB_RUN_ATTEMPT", "Runner: $($cpu.Name) · $($cpu.NumberOfLogicalProcessors) processeurs logiques · $ram Gio",
  "Disque libre: $([math]::Round($drive.Free / 1GB, 1)) Gio", 'Données fictives uniquement.') | Tee-Object "$Evidence/context.log"
$browser = @('C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe', 'C:\Program Files\Microsoft\Edge\Application\msedge.exe') | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $browser) { throw 'Aucun navigateur Chromium de test sur ce runner.' }
$root = Join-Path $env:RUNNER_TEMP 'GLPI-Pilot-Checks-K'
New-Item -ItemType Directory -Path $root -Force | Out-Null
"GLPI_TEST_CHROMIUM=$browser" >> $env:GITHUB_ENV
"TMP=$env:RUNNER_TEMP" >> $env:GITHUB_ENV
"TEMP=$env:RUNNER_TEMP" >> $env:GITHUB_ENV
"GLPI_PILOT_TEST_ROOT=$root" >> $env:GITHUB_ENV
