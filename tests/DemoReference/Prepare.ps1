param([Parameter(Mandatory=$true)][string]$Reference)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Reference).Path
if(Test-Path (Join-Path $root '.git')){throw 'Use a temporary archive, not a working tree.'}
$source=Join-Path $root 'src\GlpiPilot\Runtime\PilotApplication.DemoData.cs'
if((Get-FileHash -LiteralPath $source).Hash -ne 'aea1d764482e61b07b4588123101ffe1a9dfc49ea306b5bca720c1740b37cf55'){throw 'Use the untouched 6.3.1 git archive.'}
$code=[IO.File]::ReadAllText($source)
$start=$code.IndexOf('    private static readonly string[] DemoTechnicians', [StringComparison]::Ordinal)
$end=$code.IndexOf('    private async Task SeedCompleteDemoAsync(', $start, [StringComparison]::Ordinal)
if($start -lt 0 -or $end -le $start){throw 'Missing demo data'}
$probe=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Probe.cs'))
$out=Join-Path $root 'tests\AssistantChecks\Probe.cs'
[IO.File]::WriteAllText($out,$probe.Replace('/* PINNED_DEMO */',$code.Substring($start,($end-$start)).Replace('DateTime.Today','day').Replace('CreateDemo()','CreateDemo(DateTime day)')))
