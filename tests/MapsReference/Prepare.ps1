param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
$rootPath = (Resolve-Path $Root).Path
$original = [IO.File]::ReadAllText("$rootPath\src\GlpiPilot\Runtime\PilotApplication.MapWorkspace.cs")
$a = $original.IndexOf('    private async Task<object?> MapWorkspaceCopyIdsAsync(', [StringComparison]::Ordinal)
$b = $original.IndexOf('    private object MapWorkspacePrepareTour(', [StringComparison]::Ordinal)
if ($a -lt 0 -or $b -le $a) { throw 'Expected map operation not found' }
$source = [IO.File]::ReadAllText("$PSScriptRoot\Probe.cs")
[IO.File]::WriteAllText("$rootPath\tests\AssistantChecks\Probe.cs", $source.Replace('// INSERT_ORIGINAL_OPERATION', $original.Substring($a, $b - $a)))
