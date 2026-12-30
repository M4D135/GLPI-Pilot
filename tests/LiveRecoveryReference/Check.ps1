param([Parameter(Mandatory=$true)][string]$OutFile)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $OutFile){throw 'Choose a new file'}
$out=[IO.Path]::GetFullPath($OutFile)
$source=Join-Path $PSScriptRoot '..\..\src\GlpiPilot\Runtime\PilotApplication.RelaisTurn.cs'
$methods=[IO.File]::ReadAllText($source).Replace("`r`n","`n")
$sha=[Security.Cryptography.SHA256]::Create()
try{$digest=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($methods))).Replace('-','')}finally{$sha.Dispose()}
if($digest -ne '95cc9e03c756f62fb0bddd77571b68282aae8be53df531bf31909f7d2800fa14'){throw 'Expected GLPI-Pilot 06d3832 (LF)'}
$temp=Join-Path $env:TEMP ('glpi-live-'+[guid]::NewGuid().ToString('N'))
$null=New-Item $temp -ItemType Directory
try{
    $start=$methods.IndexOf('    private sealed record InterruptedRelaisRead(')
    if($start -lt 0){throw 'Missing methods'}
    $probe=[IO.File]::ReadAllText("$PSScriptRoot\Probe.cs")+[Environment]::NewLine+$methods.Substring($start)
    [IO.File]::WriteAllText("$temp\Program.cs",$probe)
    '<configuration><packageSources><clear/></packageSources></configuration>'|Set-Content "$temp\NuGet.Config" -Encoding ASCII
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType><UseSharedCompilation>false</UseSharedCompilation></PropertyGroup></Project>'|Set-Content "$temp\probe.csproj" -Encoding ASCII
    dotnet run --project "$temp\probe.csproj" --disable-build-servers -- $out
    if($LASTEXITCODE -or !(Test-Path -LiteralPath $out)){throw 'C# recovery probe'}
    Get-FileHash -LiteralPath $out -Algorithm SHA256
}finally{Remove-Item -Recurse -LiteralPath $temp -Force}
