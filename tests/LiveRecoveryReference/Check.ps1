param([Parameter(Mandatory=$true)][string]$OutFile,[switch]$Guides,[switch]$Journal)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $OutFile){throw 'Choose a new file'}
$out=[IO.Path]::GetFullPath($OutFile)
$source=Join-Path $PSScriptRoot '..\..\src\GlpiPilot\Runtime\PilotApplication.RelaisTurn.cs'
$expected='95cc9e03c756f62fb0bddd77571b68282aae8be53df531bf31909f7d2800fa14'
if($Journal){
    if($Guides){throw 'Select a single probe'}
    $source=Join-Path $PSScriptRoot '..\..\src\GlpiPilot\Runtime\PilotApplication.RelaisJournal.cs'
    $expected='671620a87ba1ccadfe8b96ba53ab3044d9a6d8bb838e53aed46765c2c5c303f9'
}elseif($Guides){
    $source=Join-Path $PSScriptRoot '..\..\src\GlpiPilot\Runtime\PilotApplication.RelaisDocuments.cs'
    $expected='babd33f4a6b95663aad4e426e0d322b33f65e7187f8732a6b20b8eb9af126cb8'
}
$methods=[IO.File]::ReadAllText($source).Replace("`r`n","`n")
$sha=[Security.Cryptography.SHA256]::Create()
try{$digest=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($methods))).Replace('-','')}finally{$sha.Dispose()}
if($digest -ne $expected){throw 'Expected GLPI-Pilot 06d3832 (LF)'}
$temp=Join-Path $env:TEMP ('glpi-live-'+[guid]::NewGuid().ToString('N'))
$null=New-Item $temp -ItemType Directory
try{
    if($Guides -or $Journal){
        function Get-SourceBlock([string]$From,[string]$Until){
            $i=$methods.IndexOf($From,[StringComparison]::Ordinal)
            $j=$methods.IndexOf($Until,$i,[StringComparison]::Ordinal)
            if($i -lt 0 -or $j -le $i){throw 'Missing guide methods'}
            return $methods.Substring($i,$j-$i)
        }
        $runtime=[IO.File]::ReadAllText("$PSScriptRoot\..\..\src\GlpiPilot\Runtime\PilotApplication.cs").Replace("`r`n","`n")
        $sha=[Security.Cryptography.SHA256]::Create()
        try{$hash=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($runtime))).Replace('-','')}finally{$sha.Dispose()}
        if($hash -ne '4d1ef0a6c6a4025aa93b394cbbf65b94dc7279e7e11f66ceee8a8a998faa06d6'){throw 'Expected GLPI-Pilot 06d3832 text helper (LF)'}
        $first=$runtime.IndexOf('private static string Text(JsonElement')
        if($Journal){
            $writer=[IO.File]::ReadAllText("$PSScriptRoot\..\..\src\GlpiPilot\Core\RelaisJournal.cs").Replace("`r`n","`n")
            $sha=[Security.Cryptography.SHA256]::Create()
            try{$hash=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($writer))).Replace('-','')}finally{$sha.Dispose()}
            if($hash -ne 'f26993186186dc63f90ec328ae1651fefa1fdad14b0bb99509c333d63223a574'){throw 'Expected GLPI-Pilot 06d3832 journal writer'}
            $writer=$writer.Substring($writer.IndexOf('internal sealed class RelaisJournalRun('))
            $last=$runtime.IndexOf('private static bool Flag(JsonElement',$first)
            $definitions=$runtime.Substring($first,$last-$first)
            $definitions+=Get-SourceBlock 'private const string RelaisJournalNotice' 'private volatile RelaisJournalRun?'
            $definitions+=Get-SourceBlock 'private object RelaisJournalView(' 'private void RegisterRelaisJournalOperations('
            $registrations=Get-SourceBlock 'Register("relais.journal.status"' 'Register("relais.journal.review"'
            $delete=Get-SourceBlock 'Register("relais.journal.delete"' 'private static async Task<object?> ReviewRelaisJournalAsync('
            $registrations+=$delete.Substring(0,$delete.LastIndexOf('});',[StringComparison]::Ordinal)+3)
            $probe=[IO.File]::ReadAllText("$PSScriptRoot\JournalProbe.cs").Replace('// REGISTRATIONS',$registrations).Replace('// METHODS',$definitions).Replace('// WRITER',$writer)
        }else{
            $registrations=Get-SourceBlock 'Register("relais.documents.priority"' 'Register("relais.documents.describe"'
            $registrations+=Get-SourceBlock 'Register("relais.documents.process"' 'Register("relais.documents.enable"'
            $read=Get-SourceBlock 'Register("relais.documents.read"' 'private async Task TrackAnswerGuidesAsync('
            $registrations+=$read.Substring(0,$read.LastIndexOf('});',[StringComparison]::Ordinal)+3)
            $last=$runtime.IndexOf('private static int Number(JsonElement',$first)
            $definitions=$runtime.Substring($first,$last-$first)
            $definitions+=Get-SourceBlock 'private void EnsureNoDocumentJob()' 'private void StartDocumentJob('
            $definitions+=Get-SourceBlock 'private async Task StopDocumentJobAsync()' 'private async Task MarkDocumentInterruptedAsync('
            $probe=[IO.File]::ReadAllText("$PSScriptRoot\GuideProbe.cs").Replace('// REGISTRATIONS',$registrations).Replace('// METHODS',$definitions)
        }
    }else{
        $start=$methods.IndexOf('    private sealed record InterruptedRelaisRead(')
        if($start -lt 0){throw 'Missing methods'}
        $probe=[IO.File]::ReadAllText("$PSScriptRoot\Probe.cs")+[Environment]::NewLine+$methods.Substring($start)
    }
    [IO.File]::WriteAllText("$temp\Program.cs",$probe)
    '<configuration><packageSources><clear/></packageSources></configuration>'|Set-Content "$temp\NuGet.Config" -Encoding ASCII
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType><UseSharedCompilation>false</UseSharedCompilation></PropertyGroup></Project>'|Set-Content "$temp\probe.csproj" -Encoding ASCII
    dotnet run --project "$temp\probe.csproj" --disable-build-servers -- $out
    if($LASTEXITCODE -or !(Test-Path -LiteralPath $out)){throw 'C# recovery probe'}
    Get-FileHash -LiteralPath $out -Algorithm SHA256
}finally{Remove-Item -Recurse -LiteralPath $temp -Force}
