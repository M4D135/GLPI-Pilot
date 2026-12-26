# Windows PowerShell 5.1. Start a dedicated window, use only its controls and synthetic input.
param(
    [Parameter(Mandatory=$true)][string]$Executable,
    [Parameter(Mandatory=$true)][string]$Relais,
    [Parameter(Mandatory=$true)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath $Relais).FullName
if (Test-Path -LiteralPath $OutputDirectory) {throw 'Use a new report directory.'}
$out = (New-Item $OutputDirectory -ItemType Directory).FullName
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class RelaisTest {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent,IntPtr after,string cls,string title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    public static IntPtr Find(uint pid) {
        IntPtr h=IntPtr.Zero;
        while((h=FindWindowExW(IntPtr.Zero,h,"GlpiPilotRelaisRust",null))!=IntPtr.Zero) {
            uint owner;
            GetWindowThreadProcessId(h,out owner);
            if (owner==pid) return h;
        }
        return IntPtr.Zero;
    }
    [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr hwnd,int id);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr hwnd);

    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr SendMessageW(IntPtr hwnd,uint msg,IntPtr wp,IntPtr lp);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr SendMessageW(IntPtr hwnd,uint msg,IntPtr wp,string lp);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr SendMessageW(IntPtr hwnd,uint msg,IntPtr wp,StringBuilder lp);
}
'@
function Get-Control([int]$Id) {
    $child = [RelaisTest]::GetDlgItem($window,$Id)
    if ($child -eq [IntPtr]::Zero) {throw "Missing control $Id"}
    $child
}
function Read-Control([int]$Id) {
    $buffer = New-Object Text.StringBuilder 65537
    [void][RelaisTest]::SendMessageW((Get-Control $Id),13,[IntPtr]65537,$buffer)
    $buffer.ToString()
}
function Invoke-Click([int]$Id) {
    [void][RelaisTest]::SendMessageW((Get-Control $Id),245,[IntPtr]::Zero,[IntPtr]::Zero)
}
function Wait-Until([scriptblock]$Condition, [int]$Seconds=10) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (!(& $Condition)) {
        if ($app.HasExited -or $timer.Elapsed.TotalSeconds -gt $Seconds) {throw "Window stopped responding: $Condition"}
        Start-Sleep -Milliseconds 80
    }
}
function Start-Question([string]$Text) {
    [void][RelaisTest]::SendMessageW((Get-Control 13),12,[IntPtr]::Zero,$Text)
    if ((Read-Control 13) -ne $Text) {throw 'Input'}
    Invoke-Click 14
    Wait-Until { [RelaisTest]::IsWindowEnabled((Get-Control 15)) }
    if ([RelaisTest]::IsWindowEnabled((Get-Control 14))) {throw 'Button should be disabled while answering'}
}
$start = New-Object Diagnostics.ProcessStartInfo
$start.FileName = (Get-Item -LiteralPath $Executable).FullName
$start.Arguments = '"'+$root+'"'
$start.UseShellExecute = $false
$app = [Diagnostics.Process]::Start($start)
try {
    Wait-Until { [RelaisTest]::Find($app.Id) -ne [IntPtr]::Zero }
    $window = [RelaisTest]::Find($app.Id)
    $rows = foreach ($case in @(
        @('clavier','Mon clavier est en QWERTY, comment revenir en AZERTY ?','QWERTY','Espace'),
        @('redemarrage','Quelle est la difference entre arreter et redemarrer le poste ?','vraiment','marrer')
    )) {
        Start-Question $case[1]
        Wait-Until { [RelaisTest]::IsWindowEnabled((Get-Control 14)) } 185
        $text = Read-Control 17
        $source = Read-Control 18
        if ($source -notmatch $case[2] -or $text -notmatch $case[3] -or $text.Contains('[end of text]')) { throw "Invalid answer in $($case[0]): $text / $source" }
        Invoke-Click 19
        Wait-Until { (Read-Control 19) -eq 'Revoir la r' + [char]233 + 'ponse' }
        $original = Read-Control 17
        if ($original -notmatch $case[3]) {throw 'Wrong source'}
        Invoke-Click 19
        Wait-Until { (Read-Control 17) -eq $text }
        [pscustomobject]@{question=$case[1];answer=$text;source=$source;original=$original;state=(Read-Control 16)}
    }
    Start-Question 'Mon clavier est en QWERTY. Exemple de test PORTAGE2026'
    Wait-Until { (Read-Control 16) -like '*sur ce PC*' } 180
    $child = Get-CimInstance Win32_Process -Filter "ParentProcessId=$($app.Id) AND Name='llama-completion.exe'"
    if (!$child -or !$child.CommandLine -or $child.CommandLine.Contains('PORTAGE2026') -or !$child.CommandLine.Contains('--offline')) {throw 'Engine command line check failed'}
    [void][RelaisTest]::SendMessageW($window,16,[IntPtr]::Zero,[IntPtr]::Zero)
    if (!$app.WaitForExit(10000)) {throw 'Timed out waiting for close'}
    $app.WaitForExit()
    if ($app.ExitCode -ne 0) {throw "Exit code after close: $($app.ExitCode)"}
    if (Get-Process -Id $child.ProcessId -ErrorAction SilentlyContinue) {throw 'Orphaned child'}
    [pscustomobject]@{answers=$rows;closeDuringGeneration=$true;privatePrompt=$true;engineExited=$true} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $out 'window.json') -Encoding UTF8
} finally {
    if (!$app.HasExited) {
        $h = [RelaisTest]::Find($app.Id)
        if ($h -ne [IntPtr]::Zero) { [void][RelaisTest]::SendMessageW($h,16,[IntPtr]::Zero,[IntPtr]::Zero) }
        if (!$app.WaitForExit(10000)) { $app.Kill(); $app.WaitForExit() }
    }
    $app.Dispose()
}
