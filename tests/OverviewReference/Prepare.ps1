param([Parameter(Mandatory=$true)][string]$Reference)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Reference).Path
if(Test-Path (Join-Path $root '.git')){throw 'Use a temporary archive, not a working tree.'}
$source=Join-Path $root 'src\GlpiPilot\Runtime\PilotApplication.WorkOverview.cs'
if((Get-FileHash -LiteralPath $source).Hash -ne '0e980504c8fe75592f27e5f2c4339a60bc9edc3a643bc704e464c3497d331bfa'){throw 'Use the untouched 6.3.1 git archive.'}
$code=[IO.File]::ReadAllText($source)
$start=$code.IndexOf('    private sealed record WorkOverviewSelection', [StringComparison]::Ordinal)
$end=$code.IndexOf('    private object WorkScopeChoices(', [StringComparison]::Ordinal)
$body=$code.IndexOf('    private object WorkOverview(', [StringComparison]::Ordinal)
if($start -lt 0 -or $end -le $start -or $body -le $end){throw 'Missing methods'}
$probe=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Probe.cs'))

function Range-Source([string]$text,[string]$first,[string]$next){
    $start=$text.IndexOf($first,[StringComparison]::Ordinal)
    $end=$text.IndexOf($next,$start,[StringComparison]::Ordinal)
    if($start -lt 0 -or $end -le $start){throw 'Source range missing'}
    return $text.Substring($start,($end-$start))
}
$personal=Join-Path $root 'src\GlpiPilot\Runtime\PilotApplication.Workplace.cs'
$runtime=Join-Path $root 'src\GlpiPilot\Runtime\PilotApplication.cs'
$store=Join-Path $root 'src\GlpiPilot\Core\WorkplaceStore.cs'
if((Get-FileHash $personal).Hash -ne '2ae7c06407f33f245b7d64e5527fa1f2a7822a4fa172f339ccd294ef41543ab0' -or
   (Get-FileHash $runtime).Hash -ne 'c45323053f0ce2a7485b5de268aaff712a484e9fe6a9c710ce7ec1a9a5469c5b' -or
   (Get-FileHash $store).Hash -ne '43a548515cd5719372a2b5534f89d0774b4b2139a6c8c174eeb7d8ae65338960'){throw 'Use the untouched 6.3.1 git archive.'}
$notes=[IO.File]::ReadAllText($personal)
$patch=Range-Source $notes '        var old = WorkPersonal(a); var doc = WorkDocument().Copy();' '        var validated = WorkplaceStore.Validate(doc);'
$helpers=Range-Source ([IO.File]::ReadAllText($runtime)) '    private static string Text(JsonElement args,' '    private void CheckRevision('
$offset=Range-Source $notes '    private static DateTimeOffset? WorkOffset(' '    private static DateTime WorkDate('
$probe=$probe.Replace('/* HELPERS */',$helpers+$offset).Replace('/* PATCH */',$patch)
$demo=Join-Path $root 'src\GlpiPilot\Runtime\PilotApplication.DemoData.cs'
$sim=Join-Path $root 'src\GlpiPilot\Runtime\PilotApplication.SimulationTickets.cs'
if((Get-FileHash $demo).Hash -ne 'aea1d764482e61b07b4588123101ffe1a9dfc49ea306b5bca720c1740b37cf55' -or
   (Get-FileHash $sim).Hash -ne '1f21ea6fa552911a4152922b74e1aa1ddf90b28c92a654b9cbd0c92483807ad4'){throw 'Use the untouched 6.3.1 git archive.'}
$fixture=[IO.File]::ReadAllText($demo)
$local=[IO.File]::ReadAllText($sim)
$data=Range-Source $fixture '    private static readonly string[] DemoTechnicians' '    private async Task SeedCompleteDemoAsync('
$seed=Range-Source $fixture '            var example = DemoCases[index' '            contents.Add('
$details=Range-Source $local '    private readonly Dictionary<string, List<string[]>> _simulationTimeline' '    private void RegisterSimulationTicketOperations'
$tab=Range-Source $local 'if (!detail.Tabs.Any(tab => tab.Key == Text(a, "tabKey", 2048)))' 'WorkAcceptDetail(detail);'
$probe=$probe.Replace('/* DATA */',$data.Replace('DateTime.Today','day').Replace('CreateDemo()','CreateDemo(DateTime day)')).Replace('/* SEED */',$seed).Replace('/* DETAIL */',$details).Replace('/* TAB */',$tab)
$agenda=Range-Source $fixture '        var firstDay = DateTime.Today' '        progress("Planning fictif'
$agenda=$agenda.Replace('DateTime.Today','today') -replace '(?m)^\s*progress\(.*$',''
foreach($v in "visit","absence"){
   $agenda=$agenda -replace ('await TeamWorkspace.SaveAsync.+?ForIntervention\('+$v+',.*;'),('entries.Add('+$v+');')
}
$probe=$probe.Replace('/* AGENDA */',$agenda)
$out=Join-Path $root 'tests\AssistantChecks\Probe.cs'
[IO.File]::WriteAllText($out,$probe.Replace('/* OVERVIEW */',$code.Substring($start,($end-$start))+$code.Substring($body,($code.LastIndexOf('}')-$body))))
