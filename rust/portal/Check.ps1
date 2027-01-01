# Run against a standalone native client, without launching a .NET test host.
param([Parameter(Mandatory=$true)][string]$Client,
      [Parameter(Mandatory=$true)][string]$Reports,
      [switch]$InteractiveDesktop,[switch]$WithAssistant,[switch]$Original,[switch]$Live,[switch]$Tabs,[switch]$RequireForeground,[switch]$RequireTwoScreens,[switch]$WaitForUnplug,
      [switch]$SaveWindows,[string]$RestoreWindowsFrom)
if(($SaveWindows -or $RestoreWindowsFrom) -and (!$Tabs -or $WaitForUnplug -or ($SaveWindows -and $RestoreWindowsFrom))){throw "Choose one restart stage with -Tabs"}
if($RestoreWindowsFrom -and ($RequireForeground -or $RequireTwoScreens)){throw "Use activation and placement checks at the save stage"}
if($WaitForUnplug -and !$RequireTwoScreens){throw "Use -RequireTwoScreens with -WaitForUnplug"}
if(($RequireForeground -or $RequireTwoScreens) -and !$Tabs){throw "Use -Tabs for foreground and display checks"}
if($Tabs -and ($Original -or $WithAssistant -or $Live)){throw "Use -Tabs alone for detached tabs"}
if($Live -and ($Original -or $WithAssistant)){throw "Use -Live alone for the synthetic GLPI connection"}
$flag=if($Tabs){"--check-tabs"}elseif($Live){"--check-live"}elseif($Original -and $WithAssistant){"--check-gui-ai"}elseif($Original){"--check-gui"}elseif($WithAssistant){"--check-ai"}else{"--check"}
$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath $Client).Path
$dir=Split-Path -Parent $exe
if (Test-Path -LiteralPath $Reports) {throw 'Choose a new reports directory.'}
$reportsDir=(New-Item -ItemType Directory -Path $Reports).FullName
if($WaitForUnplug){New-Item -ItemType File -Path "$reportsDir\check-unplug.flag"|Out-Null}
if($SaveWindows){New-Item -ItemType File -Path "$reportsDir\check-save.flag"|Out-Null}
if($RestoreWindowsFrom){
    $previous=(Resolve-Path -LiteralPath $RestoreWindowsFrom).Path
    $trace=Get-Content -LiteralPath "$previous\portal-check.txt" -Encoding UTF8
    if($trace[-1] -ne 'PASS' -or $trace -notcontains 'native saved six at close'){throw 'Use a completed -SaveWindows fixture.'}
    $layout=@(Get-ChildItem -LiteralPath "$previous\test-workspace" -Filter 'fenetres-*.v1' -File)
    if($layout.Count -ne 1 -or $layout[0].Length -gt 131072 -or ($layout[0].Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid test layout.'}
    New-Item -ItemType Directory -Path "$reportsDir\test-workspace"|Out-Null
    Copy-Item -LiteralPath $layout[0].FullName -Destination "$reportsDir\test-workspace"
    New-Item -ItemType File -Path "$reportsDir\check-restore.flag"|Out-Null
}
if($WithAssistant -and !$Original){
    Add-Type -AssemblyName System.Drawing
    $bmp=New-Object System.Drawing.Bitmap 880,150
    $graphics=[System.Drawing.Graphics]::FromImage($bmp)
    $font=New-Object System.Drawing.Font 'Arial',48
    try {
        $graphics.Clear([System.Drawing.Color]::White)
        $graphics.DrawString("Ticket 4257",$font,[System.Drawing.Brushes]::Black,40,20)
        $bmp.Save((Join-Path $reportsDir 'test-ocr.png'),[System.Drawing.Imaging.ImageFormat]::Png)
    }finally{$font.Dispose();$graphics.Dispose();$bmp.Dispose()}
}
$log=Join-Path $reportsDir 'portal-check.txt'
$allowedFiles=@('pilot-portal.exe','glpi-pilot.exe','WebView2Loader.dll','NOTICE.txt')
if (Get-ChildItem $dir -Force | Where-Object {
    if ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) { return $true }
    if ($_.PSIsContainer) { return !($WithAssistant -and $_.Name -eq 'Relais') }
    $_.Name -notin $allowedFiles
}) {
    throw 'Test the isolated package only.'
}
if (Test-Path "$dir\WebView2Loader.dll") {
    $sign=Get-AuthenticodeSignature "$dir\WebView2Loader.dll"
    if ($sign.Status -ne 'Valid' -or $sign.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation,') {throw 'Unexpected loader'}
}
if ($InteractiveDesktop -and (Get-Process -Id $PID).SessionId -eq 0) {
    $me=[Security.Principal.WindowsIdentity]::GetCurrent().Name
    if ((Get-CimInstance Win32_ComputerSystem).UserName -ne $me) {throw 'No matching desktop'}
    $task='GLPI-Pilot-Check-'+[Guid]::NewGuid().ToString('N')
    $action=New-ScheduledTaskAction -Execute $exe -Argument $flag -WorkingDirectory $reportsDir
    $principal=New-ScheduledTaskPrincipal -UserId $me -LogonType Interactive -RunLevel Limited
    $settings=New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 5)
    $null=Register-ScheduledTask -TaskName $task -Principal $principal -Action $action -Settings $settings
    try {
        Start-ScheduledTask -TaskName $task
        $limit=(Get-Date).AddSeconds(345)
        $children=@()
        do {
            Start-Sleep -Milliseconds 400
            $process=Get-Process -Name pilot-portal -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
            foreach ($one in $process) {
                $children+=@(Get-CimInstance Win32_Process -Filter "ParentProcessId=$([int]$one.Id)" | Select-Object -ExpandProperty Name)
            }
            $running=(Get-ScheduledTask -TaskName $task).State -eq 'Running'
            if ((Get-Date) -gt $limit) { Stop-ScheduledTask -TaskName $task;throw 'Desktop check timeout' }
        }while ($running -or (!(Test-Path $log) -and (Get-ScheduledTaskInfo -TaskName $task).LastRunTime.Year -lt 2000))
        $result=(Get-ScheduledTaskInfo -TaskName $task).LastTaskResult
        $children|Sort-Object -Unique|Set-Content "$reportsDir\children.txt" -Encoding ASCII
        if ($children -match '^(dotnet|node|playwright)\.exe$') {throw 'Unexpected child process'}
    }finally{
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
        if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) {throw 'Temporary task still present'}
        'Temporary check removed'|Set-Content "$reportsDir\desktop-cleanup.txt" -Encoding ASCII
    }
}else{
    $result=(Start-Process -FilePath $exe -ArgumentList $flag -WorkingDirectory $reportsDir -Wait -PassThru).ExitCode
}
if (!(Test-Path $log)) {throw "No result. Exit $result"}
Get-Content $log -Encoding UTF8
if ($result -ne 0 -or (Get-Content $log -Tail 1) -ne 'PASS'){throw "Check failed. Exit $result"}

if($Tabs){
    $trace=Get-Content -LiteralPath $log -Encoding UTF8
    if($SaveWindows -and $trace -notcontains 'native saved six at close'){throw 'Missing layout snapshot'}
    if($RestoreWindowsFrom -and $trace -notcontains 'native restored six on restart'){throw 'Incomplete layout recovery'}
    if($RequireForeground -and ($trace -notcontains 'native foreground stable 6/6' -or
      @($trace | Where-Object {$_ -match '^native [a-z]+ active foreground true$'}).Count -ne 6)){
        throw 'Foreground not confirmed for all six tabs. Use an unlocked, interactive desktop.'
    }
    if($WaitForUnplug -and $trace -notcontains 'native recovered six on one monitor'){
        throw 'Six windows did not return to the remaining monitor.'
    }
    if($RequireTwoScreens){
        foreach($display in 1,2){
            if(@($trace | Where-Object {$_ -match "^native tile [a-z]+ screen $display rect "}).Count -ne 3){
                throw 'Expected three separate windows on each of two extended displays.'
            }
        }
        if(@($trace | Where-Object {$_ -match '^native [a-z]+ monitors ([2-9]|[1-9][0-9]+)$'}).Count -ne 6){
            throw 'Not all tabs moved between displays.'
        }
    }
}
