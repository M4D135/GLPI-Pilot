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
$core=Read-Reference 'Runtime/PilotApplication.cs' '4d1ef0a6c6a4025aa93b394cbbf65b94dc7279e7e11f66ceee8a8a998faa06d6'
$file=Read-Reference 'Runtime/PilotApplication.FileSource.cs' 'dccb9da617f70ce404cbec0a5066fd21b1cae271da19815a5045d221da42f0eb'
$cache=Read-Reference 'Runtime/PilotApplication.SourceCache.cs' '73e3337e736a9d3d60ddb550418169dee829ae634f04b706ba62f9a262de9c46'
$records=Read-Reference 'Runtime/PilotApplication.Records.cs' '389e56094f25e1da4da6f85b28302dcdce900e9d541c4dd2923b15b32d10e8d4'
$source=[IO.File]::ReadAllText("$PSScriptRoot\Access.cs")
$source=$source.Replace('// COMMON',(Get-Block $core 'private static bool Flag(' 'public ValueTask DisposeAsync()'))
$source=$source.Replace('// REASON',(Get-Block $file 'private const string FileSourceDetailReason' 'private sealed record FileSourceContext'))
$source=$source.Replace('// FILE',(Get-Block $file 'private object FileRecordBasket(' ([string][char]10+'}')))
$source=$source.Replace('// CACHE',(Get-Block $cache 'private void EnsureCachedSourceOperationAllowed(' ([string][char]10+'}')))
$source=$source.Replace('// TEST',(Get-Block $records 'private object TestRecordBasket(' 'private Task<object?> ImportTestRecordsAsync'))
$ops=[IO.Path]::GetFullPath("$PSScriptRoot\..\..\rust\parity\operations.txt")
$dir=Join-Path $env:TEMP ('glpi-access-'+[guid]::NewGuid().ToString('N'))
$null=New-Item $dir -ItemType Directory
try {
    [IO.File]::WriteAllText("$dir\Program.cs",$source,[Text.UTF8Encoding]::new($false))
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType><UseSharedCompilation>false</UseSharedCompilation></PropertyGroup></Project>'|Set-Content "$dir\probe.csproj" -Encoding ASCII
    dotnet run --project "$dir\probe.csproj" --disable-build-servers -- $ops $out
    if($LASTEXITCODE -or !(Test-Path -LiteralPath $out)){throw 'C# access probe'}
    Get-FileHash -LiteralPath $out -Algorithm SHA256
}finally{Remove-Item -Recurse -LiteralPath $dir -Force}
