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
$layout=Read-Reference 'Core/DashboardLayoutSettings.cs' 'ec2f332ead84c7fc226dbf607acaa8d0181f88e1de7a7fe50601f61d0360e01c'
$policy=Read-Reference 'Core/DashboardLayout.SelectionWeather.cs' '2949895968ce8908cbd5e6fc0227b0ca0de62061ffd28c9328276e0d580d26ab'
$save=Read-Reference 'Runtime/PilotApplication.Analytics.SelectionWeather.cs' 'cb519c227b6affc23caa1624ac58be25bd3d24ba0651bbd4b17829dfed058372'
$core=Read-Reference 'Runtime/PilotApplication.cs' '4d1ef0a6c6a4025aa93b394cbbf65b94dc7279e7e11f66ceee8a8a998faa06d6'
$analytics=Read-Reference 'Runtime/PilotApplication.Analytics.cs' 'c2192ad0640554647422de52edd010ae2b32964283ce3eca9b161e01bf5fc1db'
$business=Read-Reference 'Runtime/PilotApplication.Analytics.Business.cs' 'ed5b57660eb099b7d079b164854f66ce444318d14cc550b12433594c1a70c11a'
$keys=Read-Reference 'Core/DashboardSettings.cs' '0155cc114f2cdd6970d11e0503911ddf02c4a32a6913836962976ea1c669a719'
$source=[IO.File]::ReadAllText("$PSScriptRoot\Saved.cs")
$source=$source.Replace('// TEXT',(Get-Block $core 'private static string Text(' 'private static int Number('))
$source=$source.Replace('// BOOL',(Get-Block $core 'private static bool Flag(' 'private void CheckRevision('))
$source=$source.Replace('// ARG',(Get-Block $analytics 'private static T AnalyticsArgument<' 'private static string AnalyticsClip('))
$source=$source.Replace('// KEYS',(Get-Block $keys 'public static readonly string[] ViewKeys' ([string][char]10)))
$source=$source.Replace('// GROUP',(Get-Block $business 'private static string AnalyticsBusinessKey' 'private DashboardLayoutSettings AnalyticsBusinessLayout'))
$source=$source.Replace('// GET',(Get-Block $save 'ct.ThrowIfCancellationRequested(); var (_, _, layout, board)' ([string][char]10+'        });')))
$source=$source.Replace('// LAYOUT',(Get-Block $save 'private (string Business, bool Personal,' 'private void AnalyticsStoreSelectionBoard'))
$source=$source.Replace('// SAVE',(Get-Block $save 'private Task<object?> AnalyticsRememberSelectionAsync' 'private Task<object?> AnalyticsSaveSelectionWeatherAsync'))
$source=$source.Replace('// FILTERS',(Get-Block $layout 'public sealed class DashboardScopeFilter' 'public sealed class DashboardFilterPreset'))
$source=$source.Replace('// POLICY',(Get-Block $policy 'public sealed class DashboardSavedSelection' 'public class DashboardWeatherThresholdPolicy'))
$dir=Join-Path $env:TEMP ('glpi-saved-'+[guid]::NewGuid().ToString('N'))
$null=New-Item $dir -ItemType Directory
try {
    [IO.File]::WriteAllText("$dir\Program.cs",$source,[Text.UTF8Encoding]::new($false))
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType><UseSharedCompilation>false</UseSharedCompilation></PropertyGroup></Project>'|Set-Content "$dir\probe.csproj" -Encoding ASCII
    dotnet run --project "$dir\probe.csproj" --disable-build-servers -- $out
    if($LASTEXITCODE -or !(Test-Path -LiteralPath $out)){throw 'C# selection probe'}
    Get-FileHash -LiteralPath $out -Algorithm SHA256
}finally{Remove-Item -Recurse -LiteralPath $dir -Force}
