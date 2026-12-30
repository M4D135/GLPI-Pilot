# Windows PowerShell 5.1 and PowerShell 7. Only the temporary fixture is built.
param([Parameter(Mandatory=$true)][string]$OutFile)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $OutFile){throw 'Choose a new file'}
$out=[IO.Path]::GetFullPath($OutFile)
function Read-Reference([string]$File, [string]$Expected) {
    $text=[IO.File]::ReadAllText("$PSScriptRoot\..\..\src\GlpiPilot\$File").Replace([string][char]13,"")
    $hash=[Security.Cryptography.SHA256]::Create()
    try{$actual=[BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-','')}finally{$hash.Dispose()}
    if($actual -ne $Expected){throw "Expected GLPI-Pilot 06d3832 (LF) $File"}
    return $text
}
function Get-Block([string]$Text,[string]$Start,[string]$End) {
    $i=$Text.IndexOf($Start,[StringComparison]::Ordinal)
    if($i -lt 0){throw "Missing $Start"}
    $j=$Text.IndexOf($End,$i,[StringComparison]::Ordinal)
    if($j -le $i){throw "Missing $End"}
    return $Text.Substring($i,$j-$i)
}
$hostCode=Read-Reference 'Runtime\PilotApplication.RelaisMemory.cs' '236bd6345b79360db790bb23731ebae4e6260c5f487443f7d0daa670b3c79cbb'
$core=Read-Reference 'Core\RelaisMemory.cs' '1c42ed4feb7153d383f5c8419e768efa3b061da8d96471dfd5c63759813406a1'
$storage=Read-Reference 'Core\RelaisMemoryStore.cs' '989c0f6d0184bc1a376687147902eec48a494e138a476a16d8db442fbff4290d'
$runtime=Read-Reference 'Runtime\PilotApplication.cs' '4d1ef0a6c6a4025aa93b394cbbf65b94dc7279e7e11f66ceee8a8a998faa06d6'
$methods=Get-Block $runtime 'private static string Text(JsonElement' 'private static T Read<T>'
$methods+=Get-Block $hostCode 'private void RequireRelaisMemory(' 'private bool RelaisPublic'
$methods+=Get-Block $hostCode 'private sealed record RelaisErasure(' '/// <summary>What one question'
$methods+=Get-Block $hostCode 'private object PreviewView(' 'private async Task<object?> RelaisMemoryExportAsync('
$source=[IO.File]::ReadAllText("$PSScriptRoot\MemoryProbe.cs").Replace('// METHODS',$methods)
$source=$source.Replace('// LABEL',(Get-Block $core 'internal static string Label(' 'internal static string Day('))
$source=$source.Replace('// LIMITS',(Get-Block $core 'internal static class RelaisMemoryThresholds' '/// <summary>The rules of the memory'))
$preview=Get-Block $storage 'internal sealed record RelaisMemoryPreview(' 'internal sealed class RelaisMemoryStore'
$source=$source.Replace('// PREVIEW',$preview.Substring(0,$preview.IndexOf(([string][char]10+'}'),[StringComparison]::Ordinal)+2))
$dir=Join-Path $env:TEMP ('glpi-memory-'+[guid]::NewGuid().ToString('N'))
$null=New-Item $dir -ItemType Directory
try {
    [IO.File]::WriteAllText("$dir\Program.cs",$source,[Text.UTF8Encoding]::new($false))
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType><UseSharedCompilation>false</UseSharedCompilation></PropertyGroup></Project>'|Set-Content "$dir\probe.csproj" -Encoding ASCII
    dotnet run --project "$dir\probe.csproj" --disable-build-servers -- $out
    if($LASTEXITCODE -or !(Test-Path -LiteralPath $out)){throw 'C# preview probe'}
    Get-FileHash -LiteralPath $out -Algorithm SHA256
}finally{Remove-Item -Recurse -LiteralPath $dir -Force}
