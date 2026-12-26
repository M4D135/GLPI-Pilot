# Execute only the isolated checks, with synthetic fixtures and a test-only WebView host.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location -LiteralPath $root
if (!(Test-Path -LiteralPath "$root\checks\RustWindowChecks.exe") -or
    !(Test-Path -LiteralPath "$root\workplace\WorkplaceBridgeChecks.exe") -or
    !(Test-Path -LiteralPath "$root\reference.json")) {throw 'Incomplete test pack'}
$reports = (New-Item -ItemType Directory -Path "$root\results").FullName
$env:TMP = (New-Item -ItemType Directory -Path "$root\scratch").FullName
$env:TEMP = $env:TMP
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:GLPI_PILOT_TEST_MODE = '1'
$env:GLPI_PILOT_TEST_ROOT = "$env:TEMP\GLPI-Pilot-Checks-Bureau"
$null = New-Item -ItemType Directory -Path $env:GLPI_PILOT_TEST_ROOT
$env:RUST_TEST_THREADS='4'
$failed = 0

function Invoke-PilotCheck([string]$Name, [string]$Exe, [string[]]$Params, [string]$Folder) {
    $log = Join-Path $reports "$Name.log"
    $diagnostic = Join-Path $reports "$Name.err"
    $start = @{FilePath=$Exe;WorkingDirectory=$Folder;PassThru=$true;NoNewWindow=$true
        RedirectStandardOutput=$log;RedirectStandardError=$diagnostic}
    if ($Params.Count) { $start.ArgumentList=$Params }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $proc = Start-Process @start
    $null = $proc.Handle
    if (!$proc.WaitForExit(480000)) {
        # Only the test process started above and its descendants.
        taskkill.exe /PID $proc.Id /T /F | Out-Null
        $code = -1
    } else {
        $proc.WaitForExit()
        $code = $proc.ExitCode
    }
    $line = "$Name code=$code duration=$([math]::Round($watch.Elapsed.TotalSeconds,1))"
    $line | Tee-Object -FilePath "$reports\summary.log" -Append
    if ($code -ne 0) { $script:failed++ }
    $proc.Dispose()
}

$tests = @(Get-ChildItem -LiteralPath $root -File -Filter 'test-*.exe')
if ($tests.Count -ne 10) { throw 'Unexpected Rust suite count' }
foreach ($test in $tests) { Invoke-PilotCheck $test.BaseName $test.FullName @() $root }
Invoke-PilotCheck 'parity' "$root\parity.exe" @('reference.json') $root
$edge = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft\Edge\Application\msedge.exe'
if (Test-Path $edge) { $env:GLPI_TEST_CHROMIUM = $edge }
else { $failed++; 'Edge unavailable, browser tests omitted' | Out-File "$reports\summary.log" -Append }
Invoke-PilotCheck 'workplace' "$root\workplace\WorkplaceBridgeChecks.exe" @() $root
Invoke-PilotCheck 'webview' "$root\checks\RustWindowChecks.exe" @() $reports
$os=Get-CimInstance Win32_OperatingSystem
$pc=Get-CimInstance Win32_ComputerSystem
[pscustomobject]@{computer=$pc.Model;windows=$os.Caption;build=$os.BuildNumber;date=(Get-Date -Format o);failures=$failed} |
    ConvertTo-Json | Set-Content "$reports\machine.json" -Encoding UTF8
foreach ($file in @('checks\pilot_desktop.dll','workplace\pilot_desktop.dll','reference.json')) {
    "$((Get-FileHash -LiteralPath $file).Hash)  $file" | Out-File "$reports\hashes.txt" -Append -Encoding ASCII
}
Compress-Archive -LiteralPath @(Get-ChildItem -LiteralPath $reports -File | Where-Object Length -gt 0 | ForEach-Object FullName) -DestinationPath "$root\reports.zip"
if ($failed) {exit 1}
exit 0
