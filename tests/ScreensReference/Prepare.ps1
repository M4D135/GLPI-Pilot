param([Parameter(Mandatory=$true)][string]$Reference)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Reference).Path
if(Test-Path (Join-Path $root '.git')){throw 'Use a temporary archive, not a working tree.'}
$source=Join-Path $root 'src\GlpiPilot\Desktop\MainForm.cs'
if((Get-FileHash -LiteralPath $source).Hash -ne '86E1978CC2D0E2FDFC29C0F5274EB3FDEE6FE9B36819CD388739EAF7731E6E1C'){throw 'Use the untouched 6.3.1 git archive.'}
$code=[IO.File]::ReadAllText($source)
$start=$code.IndexOf('    private static Rectangle Fit(', [StringComparison]::Ordinal)
$end=$code.IndexOf('    private void SessionChanged(', $start, [StringComparison]::Ordinal)
if($start -lt 0 -or $end -le $start){throw 'Missing Fit method'}
$probe=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Probe.cs'))
$out=Join-Path $root 'tests\AssistantChecks\Probe.cs'
[IO.File]::WriteAllText($out,$probe.Replace('/* PINNED_FIT */',$code.Substring($start,($end-$start))))
