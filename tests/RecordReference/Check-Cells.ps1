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
$dash=Read-Reference 'Core/DashboardService.cs' '9291fe0222467d720fc341bb9b8143808f4dc843e8d1e51691583a49dbbcf165'
$source=[IO.File]::ReadAllText("$PSScriptRoot\Cells.cs")
$source=$source.Replace('// ARG',(Get-Block $core 'private static int Number(' 'public ValueTask DisposeAsync()'))
$source=$source.Replace('// CELL',(Get-Block $records 'private Task<object?> CellAsync(' 'private object MappingState()'))
$source=$source.Replace('// INTERPRET',(Get-Block $records 'private static string InterpretCell(' 'private async Task<object?> ConfigurationPreviewAsync('))
$source=$source.Replace('// STATE',(Get-Block $cache 'private object SourceCacheState()' 'private async Task RememberSourceAsync('))
$source=$source.Replace('// ROLES',(Get-Block $dash 'public static readonly IReadOnlyList<DashboardRole> Roles' 'private sealed class Record'))
$source=$source.Replace('// RESOLVE',(Get-Block $dash 'public static List<DashboardColumn> ResolveColumns' 'public static void ValidateSettings('))
$source=$source.Replace('// SPLIT',(Get-Block $dash 'public static IReadOnlyList<string> SplitTechnicianNames(' 'public static string NormalizeValue('))
$source=$source.Replace('// PARSE',(Get-Block $dash 'public static bool TrySourceNumber(' 'private static int DateFieldBit('))
$source=$source.Replace('// NORMAL',(Get-Block $dash 'public static string Normalize(' 'private static string NormalizeId('))
$source=$source.Replace('// DATE',(Get-Block $dash 'public static bool TryDate(' ([string][char]10+'}')))
$dir=Join-Path $env:TEMP ('glpi-cells-'+[guid]::NewGuid().ToString('N'))
$null=New-Item $dir -ItemType Directory
try {
    [IO.File]::WriteAllText("$dir\Program.cs",$source,[Text.UTF8Encoding]::new($false))
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType><UseSharedCompilation>false</UseSharedCompilation></PropertyGroup></Project>'|Set-Content "$dir\probe.csproj" -Encoding ASCII
    dotnet run --project "$dir\probe.csproj" --disable-build-servers -- $out
    if($LASTEXITCODE -or !(Test-Path -LiteralPath $out)){throw 'C# cells probe'}
    Get-FileHash -LiteralPath $out -Algorithm SHA256
}finally{Remove-Item -Recurse -LiteralPath $dir -Force}
