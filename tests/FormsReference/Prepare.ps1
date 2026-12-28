param([Parameter(Mandatory=$true)][string]$Reference)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Reference).Path
if(Test-Path (Join-Path $root '.git')){throw 'Use an archive, never a working tree.'}
$sim=Join-Path $root 'src\GlpiPilot\Runtime\PilotApplication.SimulationTickets.cs'
if((Get-FileHash $sim).Hash -ne '1f21ea6fa552911a4152922b74e1aa1ddf90b28c92a654b9cbd0c92483807ad4'){throw 'Use the untouched 6.3.1 git archive.'}
$source=[IO.File]::ReadAllText($sim)
function Read-MethodPart([string]$first,[string]$last) {
    $i=$source.IndexOf($first,[StringComparison]::Ordinal)
    $j=$source.IndexOf($last,$i,[StringComparison]::Ordinal)
    if($i -lt 0 -or $j -le $i){throw "Missing $first"}
    return $source.Substring($i,$j-$i)
}
$cell=Read-MethodPart '    private string SimulationCell(' '    private TicketDetailResult SimulationDetail('
$candidates=Read-MethodPart '    private TicketActionCandidate[] SimulationCandidates(' '    private Task<object?> SimulationPreviewActionAsync('
$save=Read-MethodPart 'if (_workplaceCandidateTicket != p.Key || !_workplaceCandidates.ContainsKey(key))' 'return Task.FromResult<object?>(SimulationActionsState(a));'
$remove=Read-MethodPart '_simulationSavedAdapters.Remove(' 'return Task.FromResult<object?>(SimulationActionsState(a));'
$state=Read-MethodPart 'adapters = candidates.Where(' 'receipts = WorkReceipts()'
$inspect=Read-MethodPart '_workplaceCandidates.Clear(); _workplaceCandidateTicket = p.Key;' 'return Task.FromResult<object?>(SimulationActionsState(a));'
$probe=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Probe.cs'))
$probe=$probe.Replace('/*CELL*/',$cell).Replace('/*CANDIDATES*/',$candidates).Replace('/*SAVE*/',$save).Replace('/*REMOVE*/',$remove).Replace('/*STATE*/',$state).Replace('/*INSPECT*/',$inspect)
[IO.File]::WriteAllText((Join-Path $root 'tests\AssistantChecks\Probe.cs'),$probe)
