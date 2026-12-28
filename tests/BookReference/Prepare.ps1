param([Parameter(Mandatory=$true)][string]$Reference)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Reference).Path
if(Test-Path (Join-Path $root '.git')){throw 'Use a temporary archive, not a working tree.'}
$constraints=Join-Path $root 'src\GlpiPilot\Core\InterventionCalendarConstraints.cs'
$mutations=Join-Path $root 'src\GlpiPilot\Runtime\PilotApplication.Calendar.Mutations.cs'
if((Get-FileHash $constraints).Hash -ne '80d2adad05d0e0d4e8218114e7dfedf357c0f678f3ef96c4c913933ee5b2e379' -or
   (Get-FileHash $mutations).Hash -ne '8c2d80fb3aa4a520d3f33651d66334fb13c1a3d614e5b615372e29e4f5281768'){throw 'Use the untouched 6.3.1 git archive.'}
$code=[IO.File]::ReadAllText($mutations)
$start=$code.IndexOf('    private static void CalendarCheckRevision(', [StringComparison]::Ordinal)
$end=$code.IndexOf('    private async Task<IReadOnlyList<CalendarMutation>> CalendarPrepareAsync(', [StringComparison]::Ordinal)
if($start -lt 0 -or $end -le $start){throw 'Missing methods'}
$probe=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Probe.cs'))
[IO.File]::WriteAllText((Join-Path $root 'tests\AssistantChecks\Probe.cs'),$probe.Replace('/*CHECK*/',$code.Substring($start,($end-$start))))
