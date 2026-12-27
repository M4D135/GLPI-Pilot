# Execute only the isolated checks, with synthetic fixtures and a test-only WebView host.
param([switch]$InteractiveDesktop, [switch]$WindowOnly, [switch]$PublicHttp)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location -LiteralPath $root
if (!(Test-Path -LiteralPath "$root\checks\RustWindowChecks.exe") -or
    !(Test-Path -LiteralPath "$root\workplace\WorkplaceBridgeChecks.exe") -or
    !(Test-Path -LiteralPath "$root\details\TicketDetailChecks.exe") -or
    !(Test-Path -LiteralPath "$root\live\RelaisLiveChecks.exe") -or
    !(Test-Path -LiteralPath "$root\automation\AutomationChecks.exe") -or
    !(Test-Path -LiteralPath "$root\reference.json")) {throw 'Incomplete test pack'}
$reports = Join-Path $root 'results'
if (!$WindowOnly) {
    $null = New-Item -ItemType Directory -Path $reports
    $env:TMP = (New-Item -ItemType Directory -Path "$root\scratch").FullName
    $env:TEMP = $env:TMP
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:GLPI_PILOT_TEST_MODE = '1'
    $env:GLPI_PILOT_TEST_ROOT = "$env:TEMP\GLPI-Pilot-Checks-Bureau"
    $null = New-Item -ItemType Directory -Path $env:GLPI_PILOT_TEST_ROOT
    $env:RUST_TEST_THREADS='4'
} else {
    $env:TMP = $env:TEMP = Join-Path $root 'scratch'
}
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
    $timeout = if ($Name -eq 'webview') { 165000 } elseif ($Name -eq 'connectors') { 900000 } else { 480000 }
    if (!$proc.WaitForExit($timeout)) {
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

if ($WindowOnly) {
    Invoke-PilotCheck 'webview' "$root\checks\RustWindowChecks.exe" @() $reports
    Set-Content "$reports\window.exit" -Value $failed -Encoding Ascii
    exit $failed
}
$tests = @(Get-ChildItem -LiteralPath $root -File -Filter 'test-*.exe')
if ($tests.Count -ne 10) { throw 'Unexpected Rust suite count' }
foreach ($test in $tests) { Invoke-PilotCheck $test.BaseName $test.FullName @() $root }
Invoke-PilotCheck 'parity' "$root\parity.exe" @('reference.json') $root
$edge = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft\Edge\Application\msedge.exe'
if (Test-Path $edge) { $env:GLPI_TEST_CHROMIUM = $edge }
else { $failed++; 'Edge unavailable, browser tests omitted' | Out-File "$reports\summary.log" -Append }
# Use only the synthetic fixtures intercepted by the browser. The document
# integration fixture opens a listener and is not included in the Actions group.
try {
    $env:GLPI_TEST_FILTER = 'SSO'
    Invoke-PilotCheck 'signin' "$root\automation\AutomationChecks.exe" @() $root
    $env:GLPI_TEST_FILTER = 'Actions :'
    Invoke-PilotCheck 'actions' "$root\details\TicketDetailChecks.exe" @() $root
} finally {
    Remove-Item Env:\GLPI_TEST_FILTER -ErrorAction SilentlyContinue
}
Invoke-PilotCheck 'documents' "$root\details\TicketDetailChecks.exe" @('--documents') $root
Invoke-PilotCheck 'ticket-lists' "$root\live\RelaisLiveChecks.exe" @('--only-ticket-reads') $root
Invoke-PilotCheck 'ticket-details' "$root\details\TicketDetailChecks.exe" @('--only-ticket-reads') $root
# Opt in only. A fixed, public search exercises WinHTTP without browser state.
if ($PublicHttp) { Invoke-PilotCheck 'public-http' "$root\workplace\WorkplaceBridgeChecks.exe" @('--public-http') $root }
Invoke-PilotCheck 'creation' "$root\workplace\WorkplaceBridgeChecks.exe" @('--creation') $root
Invoke-PilotCheck 'workplace' "$root\workplace\WorkplaceBridgeChecks.exe" @() $root
Invoke-PilotCheck 'connectors' "$root\workplace\WorkplaceBridgeChecks.exe" @('--connectors') $root
if ($InteractiveDesktop -and (Get-Process -Id $PID).SessionId -eq 0) {
    # Windows OpenSSH runs in session 0. Only use the existing desktop of the
    # same operator. No password, elevation, trigger or persistent task.
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    if ((Get-CimInstance Win32_ComputerSystem).UserName -ne $me) { throw 'No matching desktop' }
    $task = 'GLPI-Pilot-Check-' + [Guid]::NewGuid().ToString('N')
    $action = New-ScheduledTaskAction -Execute "$PSHOME\powershell.exe" -Argument ('-NoProfile -NonInteractive -WindowStyle Hidden -File "' + $PSCommandPath + '" -WindowOnly') -WorkingDirectory $root
    $principal = New-ScheduledTaskPrincipal -UserId $me -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 4)
    $null = Register-ScheduledTask -TaskName $task -Principal $principal -Action $action -Settings $settings
    try {
        Start-ScheduledTask -TaskName $task
        $limit = (Get-Date).AddSeconds(195)
        do {
            Start-Sleep -Milliseconds 500
            $running = (Get-ScheduledTask -TaskName $task).State -eq 'Running'
            if ((Get-Date) -gt $limit) { Stop-ScheduledTask -TaskName $task; throw 'Desktop check timeout' }
        } while ($running -or (!(Test-Path "$reports\window.exit") -and (Get-ScheduledTaskInfo -TaskName $task).LastRunTime.Year -lt 2000))
        if (!(Test-Path "$reports\window.exit")) {throw "Desktop check failed to start $((Get-ScheduledTaskInfo -TaskName $task).LastTaskResult)"}
        if ((Get-Content "$reports\window.exit" -Raw).Trim() -ne '0') { $script:failed++ }
    } finally {
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
        if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) {throw 'Temporary task still present'}
        'Temporary check removed' | Set-Content "$reports\desktop-cleanup.txt" -Encoding ASCII
    }
}
else {
    Invoke-PilotCheck 'webview' "$root\checks\RustWindowChecks.exe" @() $reports
}
if ($failed) {
    Get-ChildItem "$env:TEMP\GLPI-Pilot-Checks-Rust-*\Logs\demarrage-dernier.log" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime | Select-Object -Last 1 | Copy-Item -Destination "$reports\startup.log"
}
if (!(Test-Path "$reports\webview.log") -or !(Get-Item "$reports\webview.log").Length) {
    'WebView2 did not produce output. Inspect startup.log.' | Set-Content "$reports\webview.log" -Encoding ASCII
    $failed++
}
$os=Get-CimInstance Win32_OperatingSystem
$pc=Get-CimInstance Win32_ComputerSystem
[pscustomobject]@{computer=$pc.Model;windows=$os.Caption;build=$os.BuildNumber;date=(Get-Date -Format o);failures=$failed} |
    ConvertTo-Json | Set-Content "$reports\machine.json" -Encoding UTF8
foreach ($file in @('checks\pilot_desktop.dll','workplace\pilot_desktop.dll','automation\pilot_desktop.dll','details\pilot_desktop.dll','live\pilot_desktop.dll','reference.json')) {
    "$((Get-FileHash -LiteralPath $file).Hash)  $file" | Out-File "$reports\hashes.txt" -Append -Encoding ASCII
}
Compress-Archive -LiteralPath @(Get-ChildItem -LiteralPath $reports -File | Where-Object Length -gt 0 | ForEach-Object FullName) -DestinationPath "$root\reports.zip"
if ($failed) {exit 1}
exit 0
