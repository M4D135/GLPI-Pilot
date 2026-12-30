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
$copy=Read-Reference 'Runtime/PilotApplication.Analytics.Stock.cs' '8c096bfed5e899a7eecbfdadcde137e013729d02550971db4cebae4b3cef6f8c'
$source=[IO.File]::ReadAllText("$PSScriptRoot\Selection.cs")
$source=$source.Replace('// SAVE',(Get-Block $save 'private Task<object?> AnalyticsSaveSelectionWeatherAsync' 'private static string WeatherDigest'))
$source=$source.Replace('// COPY',(Get-Block $copy 'private async Task<object?> AnalyticsCopyIdsAsync' ([string][char]10+'}')))
$source=$source.Replace('// VALIDATE',(Get-Block $layout 'public void ValidateThresholds()' 'internal void Normalize()'))
$source=$source.Replace('// POLICY',$policy.Substring($policy.IndexOf('public sealed class DashboardWeatherSelectionScope',[StringComparison]::Ordinal)))
$dir=Join-Path $env:TEMP ('glpi-weather-'+[guid]::NewGuid().ToString('N'))
$null=New-Item $dir -ItemType Directory
try {
    [IO.File]::WriteAllText("$dir\Program.cs",$source,[Text.UTF8Encoding]::new($false))
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType><UseSharedCompilation>false</UseSharedCompilation></PropertyGroup></Project>'|Set-Content "$dir\probe.csproj" -Encoding ASCII
    dotnet run --project "$dir\probe.csproj" --disable-build-servers -- $out
    if($LASTEXITCODE -or !(Test-Path -LiteralPath $out)){throw 'C# threshold probe'}
    Get-FileHash -LiteralPath $out -Algorithm SHA256
}finally{Remove-Item -Recurse -LiteralPath $dir -Force}
