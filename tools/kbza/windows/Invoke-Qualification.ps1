#requires -Version 7.4
<##
Run only on an administrator-owned disposable Windows runner. The component and
all inputs are local and pinned; this script downloads nothing and runs no chat
model. A temporary standard Windows account is created solely for the actual
NTFS denial check, then removed in finally. Logs contain synthetic test data.
##>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ComponentRoot,
    [Parameter(Mandatory)][string] $SourceRoot,
    [Parameter(Mandatory)][string] $InferenceRoot,
    [Parameter(Mandatory)][string] $OutputDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ApprovedManifest = '438707af86f4005750b410a4b3a9bb573e89c1f3878857ff34a76e5aa257ef33'
$ApprovedCommit = 'bf935df0529b652a433dbb0ce19b6c58f1072ed7'
$ApprovedBge = '6d39681b26c61279ac1f82db35a04a05009e94c415b51c858ff571489a82fc06'
$Repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$Utf8 = [Text.UTF8Encoding]::new($false)
$Steps = [ordered]@{}
$Report = [ordered]@{
    schema = 'glpi-kbza-windows-qualification/1'; platform = 'unverified'; manifestSha256 = $ApprovedManifest
    kbzaCommit = $ApprovedCommit; bridgeSha256 = ''; qualification = 'not_executed'; windowsQualified = $false
    capabilities = [ordered]@{ runtimePrimitives = $false; budgetPrimitives = $false; boundedKbzaSearch = $false }
    journalChecks = [ordered]@{
        captureRecallAfterRestart = $false; conversationScopes = $false; correctionAndConsolidation = $false
        forgetNoResurrection = $false; vectorProjection = $false; crossAccountAcl = $false
        dependenciesClosed = $false; cancellation = $false
    }
    steps = $Steps; containsUserData = $false; containsChatWeights = $false
    publicationLicense = 'not_granted_by_upstream'
    notQualified = @('upstream_bounded_search_budget', 'public_redistribution')
}
$ReportFile = $null
$Failure = $null

function Require([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw [IO.InvalidDataException]::new($Message) }
}

function Hash-File([string] $Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

function Write-Json([string] $Path, $Value) {
    $temporary = $Path + '.new-' + [guid]::NewGuid().ToString('N')
    try {
        [IO.File]::WriteAllText($temporary, ($Value | ConvertTo-Json -Depth 40) + "`n", $Utf8)
        [IO.File]::Move($temporary, $Path, $true)
    } finally { if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) } }
}

function Resolve-Directory([string] $Path) {
    $full = [IO.Path]::GetFullPath($Path)
    Require ([IO.Directory]::Exists($full)) 'A required local input directory is absent.'
    for ($item = [IO.DirectoryInfo]::new($full); $null -ne $item; $item = $item.Parent) {
        Require (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) 'Linked qualification directories are refused.'
    }
    $full
}

function Invoke-Recorded {
    param([string] $Name, [string] $File, [string[]] $Arguments, [int] $Seconds = 600,
        [string] $WorkingDirectory = $Repository, [hashtable] $Environment = @{}, [PSCredential] $Credential = $null)
    Require (-not $Steps.Contains($Name)) 'A qualification step cannot silently replace a previous result.'
    $entry = [ordered]@{ executed = $false; exitCode = $null; timedOut = $false; startedUtc = [DateTimeOffset]::UtcNow.ToString('O') }
    $Steps[$Name] = $entry
    $outPath = Join-Path $OutputDirectory ($Name + '.stdout.log')
    $errPath = Join-Path $OutputDirectory ($Name + '.stderr.log')
    $start = [Diagnostics.ProcessStartInfo]::new($File)
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true; $start.WorkingDirectory = $WorkingDirectory
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $Utf8; $start.StandardErrorEncoding = $Utf8
    foreach ($argument in $Arguments) { [void] $start.ArgumentList.Add($argument) }
    foreach ($nameToRemove in @($start.Environment.Keys | Where-Object { $_ -match '^(PYTHON|KBZA)' -or $_ -eq 'GLPI_KBZA_PYTHON' })) {
        [void] $start.Environment.Remove($nameToRemove)
    }
    foreach ($nameToSet in $Environment.Keys) { $start.Environment[$nameToSet] = [string] $Environment[$nameToSet] }
    if ($null -ne $Credential) {
        $start.UserName = $Credential.UserName; $start.Domain = $env:COMPUTERNAME
        $start.Password = $Credential.Password; $start.LoadUserProfile = $false
    }
    $process = [Diagnostics.Process]::new(); $process.StartInfo = $start
    $watch = [Diagnostics.Stopwatch]::StartNew()
    Write-Host ('[KBZA qualification] ' + $Name)
    try {
        try { $started = $process.Start() }
        catch {
            # Process.Start may wrap Win32Exception in a PowerShell exception.
            # Keep only the numeric OS code/type, never argv, paths or credentials.
            $failure = $_.Exception
            while ($null -ne $failure -and $failure -isnot [ComponentModel.Win32Exception]) { $failure = $failure.InnerException }
            if ($null -ne $failure) { $entry.nativeErrorCode = [int] $failure.NativeErrorCode }
            $entry.startFailureType = $_.Exception.GetBaseException().GetType().FullName
            throw [InvalidOperationException]::new('A qualification process could not start; inspect its recorded numeric diagnostics.')
        }
        Require ($started) 'A qualification process did not start.'
        $entry.executed = $true
        $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($Seconds * 1000)) {
            $entry.timedOut = $true
            try { $process.Kill($true) } catch { }
            [void] $process.WaitForExit(10000)
        }
        Require ([Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]] @($stdout, $stderr), 10000)) 'A child kept an output pipe open after its deadline.'
        [IO.File]::WriteAllText($outPath, $stdout.GetAwaiter().GetResult(), $Utf8)
        [IO.File]::WriteAllText($errPath, $stderr.GetAwaiter().GetResult(), $Utf8)
        $entry.exitCode = $process.ExitCode
        $entry.stdout = [IO.Path]::GetFileName($outPath); $entry.stderr = [IO.Path]::GetFileName($errPath)
        $entry.stdoutSha256 = Hash-File $outPath; $entry.stderrSha256 = Hash-File $errPath
        Require (-not $entry.timedOut -and $entry.exitCode -eq 0) ('Qualification command failed: ' + $Name + '. Inspect its recorded logs.')
        return [pscustomobject]@{ Stdout = [IO.File]::ReadAllText($outPath); Stderr = [IO.File]::ReadAllText($errPath) }
    } finally {
        if ($entry.executed -and -not $process.HasExited) { try { $process.Kill($true) } catch { } }
        $entry.durationMs = [Math]::Round($watch.Elapsed.TotalMilliseconds, 1)
        $process.Dispose()
    }
}

function Read-SingleJson([string] $Text) {
    try {
        $whole = $Text | ConvertFrom-Json -AsHashtable
        if ($whole -is [Collections.IDictionary]) { return $whole }
    } catch { }
    $candidates = @($Text -split '\r?\n' | Where-Object { $_.TrimStart().StartsWith('{') })
    Require ($candidates.Count -eq 1) 'The command did not return one unambiguous JSON receipt.'
    $candidates[0] | ConvertFrom-Json -AsHashtable
}

function Assert-FixturesReleased([string] $Root) {
    $Root = Resolve-Directory $Root
    $expected = [IO.Path]::GetFullPath((Join-Path $OutputDirectory 'dotnet-fixtures'))
    Require ($Root.Equals($expected, [StringComparison]::OrdinalIgnoreCase)) 'Fixture cleanup gate received a different temporary directory.'
    # dotnet run may leave NuGetScratch or MSBuild temporary entries here.
    # Only SessionFixture owns this exact prefix; SDK work is not our cleanup
    # target and cannot invalidate a correctly released KBZA fixture.
    $prefix = 'GLPI-Pilot-Checks-Session-'
    $remaining = @([IO.Directory]::EnumerateFileSystemEntries($Root) | Where-Object {
        [IO.Path]::GetFileName($_).StartsWith($prefix, [StringComparison]::Ordinal)
    })
    if ($remaining.Count) {
        $diagnostic = [ordered]@{ schema = 'glpi-kbza-fixture-residue/1'; state = 'residue'; entries = $remaining.Count
            paths = @($remaining | Select-Object -First 100 | ForEach-Object {
                $attributes = [IO.File]::GetAttributes($_)
                [ordered]@{ name = [IO.Path]::GetFileName($_); directory = (($attributes -band [IO.FileAttributes]::Directory) -ne 0)
                    reparsePoint = (($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) }
            }); listingTruncated = $remaining.Count -gt 100 }
        Write-Json (Join-Path $OutputDirectory 'fixture-residue.json') $diagnostic
        $Report.fixtureCleanup = [ordered]@{ state = 'residue'; entries = $remaining.Count; diagnostic = 'fixture-residue.json' }
        Require $false 'The five KBZA checks left temporary fixture data or runtime copies behind. Inspect fixture-residue.json before building; no remaining directory was silently deleted.'
    }
    $Report.fixtureCleanup = [ordered]@{ state = 'owned_fixtures_removed'; entries = 0; checked = $true; ownedPrefix = $prefix }
}

function Remove-PreparedRuntime([string] $Runtime) {
    $Runtime = Resolve-Directory $Runtime
    $parent = [IO.Path]::GetFullPath((Join-Path $OutputDirectory 'private-data-runtime'))
    $expected = [IO.Path]::GetFullPath((Join-Path $parent $ApprovedManifest))
    Require ($Runtime.Equals($expected, [StringComparison]::OrdinalIgnoreCase)) 'Runtime cleanup is restricted to the exact prepared copy under the qualification output.'
    [void] (Resolve-Directory $parent)
    $owner = [Security.Principal.WindowsIdentity]::GetCurrent().User
    foreach ($directory in @($parent, $Runtime)) {
        $acl = Get-Acl -LiteralPath $directory
        Require ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -eq $owner.Value) 'Runtime cleanup requires the current account to own both private runtime directories.'
    }
    $stamp = Join-Path $Runtime '.glpi-private-runtime.json'
    Require ([IO.File]::Exists($stamp) -and (([IO.File]::GetAttributes($stamp) -band [IO.FileAttributes]::ReparsePoint) -eq 0) -and
        (Get-Item -LiteralPath $stamp).Length -le 4096) 'The private runtime bootstrap receipt is absent or unsafe for cleanup.'
    $receipt = Get-Content -LiteralPath $stamp -Raw | ConvertFrom-Json -AsHashtable
    Require ($receipt.schema -eq 1 -and $receipt.manifestSha256 -eq $ApprovedManifest -and $receipt.userSid -eq $owner.Value) 'The private runtime receipt does not establish this account and inventory.'
    # Inspect each level without following a junction, then remove only this
    # regenerable copy. Source/component inputs, reports and synthetic journals
    # are siblings and are never cleanup targets.
    $pending = [Collections.Generic.Stack[string]]::new(); $pending.Push($Runtime)
    while ($pending.Count) {
        foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($pending.Pop())) {
            $attributes = [IO.File]::GetAttributes($entry)
            Require (($attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) 'A linked entry prevents private runtime cleanup.'
            if (($attributes -band [IO.FileAttributes]::Directory) -ne 0) { $pending.Push($entry) }
        }
    }
    [IO.Directory]::Delete($Runtime, $true)
    Require (-not [IO.Directory]::Exists($Runtime) -and -not [IO.File]::Exists($Runtime)) 'The prepared runtime copy was not fully released.'
    $Report.runtimeCleanup = [ordered]@{ state = 'removed'; relativeRoot = 'private-data-runtime/' + $ApprovedManifest
        ownerVerified = $true; manifestSha256 = $ApprovedManifest; syntheticJournalPreserved = $true; reportsPreserved = $true }
}

function Test-SecondAccountAcl([string] $Data, [string] $Python, [string] $Journal) {
    $accountName = 'gkbza' + [guid]::NewGuid().ToString('N').Substring(0, 12)
    $account = $null; $password = [Security.SecureString]::new(); $result = $null
    $controlRoot = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) ('GLPI-KBZA-ACL-' + [guid]::NewGuid().ToString('N'))
    $privateFile = Join-Path $Data 'qualification-acl-marker.txt'
    $marker = 'synthetic-acl-' + [guid]::NewGuid().ToString('N')
    $cleanup = $false
    try {
        $random = 'Qb9!' + [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
        foreach ($character in $random.ToCharArray()) { $password.AppendChar($character) }
        $random = $null; $password.MakeReadOnly()
        $account = New-LocalUser -Name $accountName -Password $password -AccountExpires ([DateTime]::UtcNow.AddHours(2)) -UserMayNotChangePassword -Description 'Disposable GLPI KBZA ACL qualification account'
        $users = Get-LocalGroup -SID ([Security.Principal.SecurityIdentifier]::new('S-1-5-32-545'))
        if (-not (Get-LocalGroupMember -Group $users | Where-Object { $_.SID -eq $account.SID })) { Add-LocalGroupMember -Group $users -Member $account }
        [void] [IO.Directory]::CreateDirectory($controlRoot)
        $owner = [Security.Principal.WindowsIdentity]::GetCurrent().User
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetAccessRuleProtection($true, $false); $acl.SetOwner($owner)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($owner, [Security.AccessControl.FileSystemRights]::FullControl,
            [Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit', [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow))
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($account.SID, [Security.AccessControl.FileSystemRights]::ReadAndExecute,
            [Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit', [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow))
        Set-Acl -LiteralPath $controlRoot -AclObject $acl
        # The child can write only inside this positive-control directory. It
        # cannot replace its script, payload or the read-control marker above it.
        $writeRoot = Join-Path $controlRoot 'writable'
        [void] [IO.Directory]::CreateDirectory($writeRoot)
        $writeAcl = [Security.AccessControl.DirectorySecurity]::new()
        $writeAcl.SetAccessRuleProtection($true, $false); $writeAcl.SetOwner($owner)
        $writeAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($owner, [Security.AccessControl.FileSystemRights]::FullControl,
            [Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit', [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow))
        $writeAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($account.SID, [Security.AccessControl.FileSystemRights]::Modify,
            [Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit', [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow))
        Set-Acl -LiteralPath $writeRoot -AclObject $writeAcl
        $controlFile = Join-Path $controlRoot 'control.txt'
        [IO.File]::WriteAllText($controlFile, $marker, $Utf8)
        # This file inherits the real prepared data directory ACL; that ACL is never relaxed for the test.
        [IO.File]::WriteAllText($privateFile, $marker, $Utf8)
        Require ([IO.File]::Exists($Journal)) 'The actual BGE/KBZA test did not create a journal for the account-isolation check.'
        $payload = @{ expectedSid = $account.SID.Value; ownerSid = $owner.Value; control = $controlFile; marker = $marker;
            controlWrite = (Join-Path $writeRoot 'written-by-second-account.txt'); data = $Data; private = $privateFile;
            privateWrite = (Join-Path $Data 'must-not-be-created-by-second-account.txt'); journal = $Journal; python = $Python }
        $payloadFile = Join-Path $controlRoot 'payload.json'
        $scriptFile = Join-Path $controlRoot 'check.ps1'
        [IO.File]::WriteAllText($payloadFile, ($payload | ConvertTo-Json -Compress), $Utf8)
        $childScript = @'
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$payloadFile = Join-Path $PSScriptRoot 'payload.json'
$p = [IO.File]::ReadAllText($payloadFile, [Text.Encoding]::UTF8) | ConvertFrom-Json
function Denied([scriptblock] $Attempt) {
    try { & $Attempt; return $false } catch {
        $failure = $_.Exception
        while ($null -ne $failure.InnerException) { $failure = $failure.InnerException }
        return ($failure -is [UnauthorizedAccessException] -or ($failure.HResult -band 65535) -eq 5)
    }
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
$result = [ordered]@{ schema = 'glpi-kbza-windows-acl/1'; platform = 'windows';
    differentAccount = ($identity.User.Value -eq $p.expectedSid -and $identity.User.Value -ne $p.ownerSid)
    standardAccount = (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))
    controlRead = ([IO.File]::ReadAllText($p.control) -eq $p.marker)
    controlWrite = $false; privateListDenied = $false; privateReadDenied = $false; privateWriteDenied = $false
    journalReadDenied = $false; runtimeReadDenied = $false; scriptWriteDenied = $false; payloadWriteDenied = $false }
[IO.File]::WriteAllText($p.controlWrite, 'synthetic positive control'); $result.controlWrite = [IO.File]::Exists($p.controlWrite)
$result.scriptWriteDenied = Denied { $stream = [IO.File]::Open($PSCommandPath, [IO.FileMode]::Open, [IO.FileAccess]::Write, [IO.FileShare]'ReadWrite,Delete'); $stream.Dispose() }
$result.payloadWriteDenied = Denied { $stream = [IO.File]::Open($payloadFile, [IO.FileMode]::Open, [IO.FileAccess]::Write, [IO.FileShare]'ReadWrite,Delete'); $stream.Dispose() }
$result.privateListDenied = Denied { $iterator = [IO.Directory]::EnumerateFileSystemEntries($p.data).GetEnumerator(); try { [void] $iterator.MoveNext() } finally { $iterator.Dispose() } }
$result.privateReadDenied = Denied { $stream = [IO.File]::OpenRead($p.private); $stream.Dispose() }
$result.privateWriteDenied = Denied { $stream = [IO.File]::Open($p.privateWrite, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write); $stream.Dispose() }
$result.journalReadDenied = Denied { $stream = [IO.File]::OpenRead($p.journal); $stream.Dispose() }
$result.runtimeReadDenied = Denied { $stream = [IO.File]::OpenRead($p.python); $stream.Dispose() }
$result | ConvertTo-Json -Compress
if (@($result.Keys | Where-Object { $_ -notin @('schema','platform') -and $result[$_] -ne $true }).Count) { exit 1 }
'@
        [IO.File]::WriteAllText($scriptFile, $childScript, $Utf8)
        $system32 = [Environment]::GetFolderPath('System')
        $windowsPowerShell = Join-Path $system32 'WindowsPowerShell/v1.0/powershell.exe'
        $call = Invoke-Recorded -Name 'second-account-acl' -File $windowsPowerShell -Arguments @('-NoLogo', '-NoProfile', '-NonInteractive', '-File', $scriptFile) -Seconds 60 -WorkingDirectory $system32 -Credential ([PSCredential]::new($accountName, $password))
        $result = Read-SingleJson $call.Stdout
        foreach ($key in @('differentAccount','standardAccount','controlRead','controlWrite','privateListDenied','privateReadDenied','privateWriteDenied','journalReadDenied','runtimeReadDenied','scriptWriteDenied','payloadWriteDenied')) {
            Require ($result[$key] -ceq $true) ('The second-account ACL test did not observe ' + $key + '.')
        }
    } finally {
        if ($null -ne $account) {
            Remove-LocalUser -SID $account.SID
            $cleanup = $null -eq (Get-LocalUser -Name $accountName -ErrorAction SilentlyContinue)
        }
        $password.Dispose()
        if ([IO.Directory]::Exists($controlRoot)) { [IO.Directory]::Delete($controlRoot, $true) }
        if ([IO.File]::Exists($privateFile)) { [IO.File]::Delete($privateFile) }
    }
    Require ($cleanup) 'The temporary ACL test account was not removed.'
    $result.accountRemoved = $cleanup
    Write-Json (Join-Path $OutputDirectory 'acl.json') $result
    return $result
}

try {
    Require ([OperatingSystem]::IsWindows()) 'This qualification must run on Windows with the actual packaged executables.'
    Require ([Environment]::Is64BitProcess) 'Use 64-bit PowerShell on the Windows runner.'
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    Require ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 'A disposable administrator runner is required for the second-account ACL test.'
    $ComponentRoot = Resolve-Directory $ComponentRoot; $SourceRoot = Resolve-Directory $SourceRoot; $InferenceRoot = Resolve-Directory $InferenceRoot
    $OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
    foreach ($inputDirectory in @($ComponentRoot, $SourceRoot, $InferenceRoot)) {
        Require (-not $OutputDirectory.StartsWith($inputDirectory.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) 'Qualification output must be outside the component and source inputs.'
    }
    Require (-not [IO.Directory]::Exists($OutputDirectory) -and -not [IO.File]::Exists($OutputDirectory)) 'Use a new output directory; qualification never reuses old PASS reports.'
    [void] [IO.Directory]::CreateDirectory($OutputDirectory)
    [void] (Resolve-Directory $OutputDirectory)
    $ReportFile = Join-Path $OutputDirectory 'qualification.json'
    $Report.qualification = 'running'; $Report.orchestratorSha256 = Hash-File $PSCommandPath
    $Report.bridgeSha256 = Hash-File (Join-Path $ComponentRoot 'glpi_bridge.py')
    Require ($Report.bridgeSha256 -eq (Hash-File (Join-Path $Repository 'tools/kbza/glpi_bridge.py'))) 'The component bridge differs from the code being qualified.'
    Require ((Hash-File (Join-Path $ComponentRoot 'qualification-manifest.json')) -eq $ApprovedManifest) 'The runtime manifest does not match the independently approved pin.'
    $metadata = Get-Content -LiteralPath (Join-Path $ComponentRoot 'component.json') -Raw | ConvertFrom-Json -AsHashtable
    Require ($metadata.upstreamCommit -eq $ApprovedCommit -and $metadata.sourceFiles -eq 135) 'The component source receipt is not the pinned 135-file source pack.'
    $bgePath = Join-Path (Split-Path -Parent $InferenceRoot) 'knowledge/embeddings/bge-m3-q4_k_m.gguf'
    Require ([IO.File]::Exists($bgePath) -and (Get-Item -LiteralPath $bgePath).Length -eq 437778496 -and (Hash-File $bgePath) -eq $ApprovedBge) 'The inference pack must have the pinned BGE model in its sibling knowledge directory.'
    $Report.bgeSha256 = $ApprovedBge
    Write-Json $ReportFile $Report
    $dotnet = (Get-Command dotnet -CommandType Application).Source
    $runtimeProject = Join-Path $Repository 'tests/RuntimeSessionChecks/RuntimeSessionChecks.csproj'
    $data = Join-Path $OutputDirectory 'private-data'
    $prepared = Invoke-Recorded -Name 'prepare' -File $dotnet -Arguments @('run','--project',$runtimeProject,'-c','Release','-p:PlaywrightPlatform=win','--','--kbza-windows-prepare',$ComponentRoot,$data) -Seconds 600
    $bootstrap = Read-SingleJson $prepared.Stdout
    Require ($bootstrap.manifestSha256 -eq $ApprovedManifest -and $bootstrap.home -eq '/kbza-home' -and $bootstrap.dataRoot -eq $data) 'The production bootstrap returned a different data scope or runtime pin.'
    $runtime = Resolve-Directory $bootstrap.runtimeRoot
    $python = [IO.Path]::GetFullPath($bootstrap.python); $cygpath = [IO.Path]::GetFullPath($bootstrap.cygpath)
    Require ($python -eq (Join-Path $runtime 'bin/python3.12.exe') -and $cygpath -eq (Join-Path $runtime 'bin/cygpath.exe')) 'The bootstrap did not select the pinned private runtime executables.'
    $system32 = [Environment]::GetFolderPath('System')
    $cygEnvironment = @{ PATH = ((Join-Path $runtime 'bin') + ';' + $system32); TMPDIR = '/kbza-home/tmp';
        GIT_CONFIG_NOSYSTEM = '1'; GIT_CONFIG_SYSTEM = '/dev/null'; GIT_CONFIG_GLOBAL = '/dev/null'; GIT_TERMINAL_PROMPT = '0' }
    $paths = @((Join-Path $PSScriptRoot 'probe_runtime.py'), (Join-Path $ComponentRoot 'qualification-manifest.json'), $SourceRoot,
        (Join-Path $Repository 'tools/kbza'), (Join-Path $PSScriptRoot 'check_dependencies.py'), $system32,
        (Join-Path $Repository 'tools/kbza/stage.py'), $ComponentRoot, $ReportFile)
    $converted = Invoke-Recorded -Name 'convert-paths' -File $cygpath -Arguments (@('-a','-u','--') + $paths) -Seconds 30 -WorkingDirectory $runtime -Environment $cygEnvironment
    $posix = @($converted.Stdout.TrimEnd() -split '\r?\n')
    Require ($posix.Count -eq $paths.Count -and @($posix | Where-Object { -not $_.StartsWith('/') }).Count -eq 0) 'Cygpath did not return one absolute POSIX path per input.'
    $probeRun = Invoke-Recorded -Name 'runtime-probe' -File $python -Arguments @('-I','-B',$posix[0],'--manifest',$posix[1],'--manifest-sha256',$ApprovedManifest,'--runtime-root','/','--data-root','/kbza-home') -Seconds 300 -WorkingDirectory $runtime -Environment $cygEnvironment
    $probe = Read-SingleJson $probeRun.Stdout
    Require ($probe.platform -eq 'cygwin' -and $probe.manifestSha256 -eq $ApprovedManifest -and $probe.capabilities.runtimePrimitives -ceq $true) 'The actual Cygwin runtime primitives did not pass.'
    $Report.platform = $probe.platform; $Report.runtimeProbe = $probe
    $Report.capabilities.runtimePrimitives = $true; $Report.capabilities.budgetPrimitives = $probe.capabilities.budgetPrimitives -ceq $true
    $Report.probeSha256 = Hash-File $paths[0]
    Write-Json (Join-Path $OutputDirectory 'probe.json') $probe
    $dependencyRun = Invoke-Recorded -Name 'dependency-closure' -File $python -Arguments @('-I','-B',$posix[4],'--runtime-root','/','--manifest',$posix[1],'--manifest-sha256',$ApprovedManifest,'--system32',$posix[5]) -Seconds 600 -WorkingDirectory $runtime -Environment $cygEnvironment
    $dependencies = Read-SingleJson $dependencyRun.Stdout
    Require ($dependencies.schema -eq 'glpi-kbza-dependencies/1' -and $dependencies.platform -eq 'cygwin' -and $dependencies.manifestSha256 -eq $ApprovedManifest -and $dependencies.dependenciesClosed -ceq $true) 'The pinned package, source and PE dependency closure did not pass on Windows.'
    $Report.journalChecks.dependenciesClosed = $true
    Write-Json (Join-Path $OutputDirectory 'dependencies.json') $dependencies
    $cygEnvironment.GLPI_KBZA_SOURCE = $posix[2]
    $bridgeRun = Invoke-Recorded -Name 'bridge-conformance' -File $python -Arguments @('-I','-B','-m','unittest','discover','-s',$posix[3],'-p','test_bridge.py','-v') -Seconds 1200 -WorkingDirectory $runtime -Environment $cygEnvironment
    $bridgeLog = $bridgeRun.Stdout + "`n" + $bridgeRun.Stderr
    $bridgePassed = @([regex]::Matches($bridgeLog, '(?m)^(test_[a-z0-9_]+) \([^\r\n]+\) \.\.\. ok\r?$') | ForEach-Object { $_.Groups[1].Value })
    $bridgeSummary = [regex]::Match($bridgeLog, '(?m)^Ran (\d+) tests? in [^\r\n]+\r?$')
    Require ($bridgeSummary.Success -and [int] $bridgeSummary.Groups[1].Value -ge 24 -and $bridgePassed.Count -eq [int] $bridgeSummary.Groups[1].Value -and $bridgeLog -match '(?m)^OK\r?$') 'The Python suite did not execute and pass every expected test; skipped tests are not accepted.'
    $Report.bridgeTests = $bridgePassed
    $nativeTemp = Join-Path $OutputDirectory 'dotnet-fixtures'; [void] [IO.Directory]::CreateDirectory($nativeTemp)
    $runtimeRun = Invoke-Recorded -Name 'runtime-integration' -File $dotnet -Arguments @('run','--project',$runtimeProject,'-c','Release','-p:PlaywrightPlatform=win','--','--kbza-only') -Seconds 1500 -Environment @{ GLPI_KBZA_PACK = $ComponentRoot; GLPI_TEST_CHROMIUM = ''; TEMP = $nativeTemp; TMP = $nativeTemp }
    $runtimeLog = $runtimeRun.Stdout + "`n" + $runtimeRun.Stderr
    $runtimePassed = @([regex]::Matches($runtimeLog, '(?m)^PASS (KBZA:[^\r\n]+)\r?$') | ForEach-Object { $_.Groups[1].Value })
    # Five since 10 December 2026: the reranker check of KbzaRuntimeChecks joined the four of 5.8.
    Require ($runtimePassed.Count -eq 5 -and $runtimeLog -match '(?m)^5/5 Runtime session isolation and shutdown checks passed\.\r?$') 'The actual Windows runtime suite did not execute all five KBZA checks.'
    $Report.runtimeTests = $runtimePassed
    Assert-FixturesReleased $nativeTemp
    $expected = @{
        captureRecallAfterRestart = @('test_exact_conversation_and_topic_survive_reopening_without_llm')
        conversationScopes = @('test_technical_user_identity_and_installation_spaces_are_disjoint','test_host_revocation_withholds_both_event_and_derived_proposal','test_history_read_masks_revoked_sources')
        correctionAndConsolidation = @('test_correction_keeps_original_and_links_exact_replacement','test_consolidation_real_plan_apply_is_source_bound_and_idempotent','test_consolidation_refuses_false_quote_assistant_fact_and_stale_plan','test_correction_invalidates_existing_derived_copies_and_source_revalidation')
        forgetNoResurrection = @('test_forget_removes_original_title_learning_and_native_vectors','test_whole_conversation_delete_forgets_derivatives_and_cannot_reopen_capture','test_forget_purges_managed_backups_before_claiming_complete','test_forget_cascades_into_later_conversation_copies_without_resurrection','test_long_conversation_delete_is_one_verified_plan_not_fifty_message_truncation',
            'test_consolidated_source_is_not_silently_deleted_through_history','test_explicit_space_erasure_clears_consolidations_vectors_backups_without_other_scope_or_resurrection','test_interrupted_space_erasure_stays_fenced_until_explicit_resumption')
    }
    foreach ($check in $expected.Keys) {
        Require (@($expected[$check] | Where-Object { $_ -notin $bridgePassed }).Count -eq 0) ('No executed proof for journal check: ' + $check)
        $Report.journalChecks[$check] = $true
    }
    $bgeReport = Join-Path $OutputDirectory 'bge.json'
    [void] (Invoke-Recorded -Name 'real-bge-and-cancellation' -File $dotnet -Arguments @('run','--project',(Join-Path $Repository 'tests/KbzaWindowsChecks/KbzaWindowsChecks.csproj'),'-c','Release','-p:PlaywrightPlatform=win','--',$ComponentRoot,$data,$InferenceRoot,$bgeReport) -Seconds 900)
    $bge = Get-Content -LiteralPath $bgeReport -Raw | ConvertFrom-Json -AsHashtable
    Require ($bge.schema -eq 'glpi-kbza-real-windows/1' -and $bge.platform -eq 'windows' -and $bge.vectorProjection -ceq $true -and $bge.cancellation -ceq $true -and $bge.embeddingCalls -ge 2 -and $bge.encodedTexts -ge 3 -and $bge.returnAfterCancelMs -lt 5000) 'Real BGE projection, durable retrieval or cancellation did not pass.'
    $Report.journalChecks.vectorProjection = $true; $Report.journalChecks.cancellation = $true
    $journals = @(Get-ChildItem -LiteralPath $data -Filter 'journal.sqlite3' -Recurse -File -Force)
    Require ($journals.Count -gt 0) 'No durable journal exists for the cross-account check.'
    $acl = Test-SecondAccountAcl -Data $data -Python $python -Journal $journals[0].FullName
    $Report.journalChecks.crossAccountAcl = $acl.accountRemoved -ceq $true
    Require (@($Report.journalChecks.Values | Where-Object { $_ -cne $true }).Count -eq 0) 'At least one required journal qualification remains unproved.'
    $Report.qualification = 'pending_final_component_verification'
    Write-Json $ReportFile $Report
    $finalCheck = Invoke-Recorded -Name 'final-component-verification' -File $python -Arguments @('-I','-B',$posix[6],'--component',$posix[7],'--runtime-manifest-sha256',$ApprovedManifest,'--qualification',$posix[8],'--require-windows-qualified') -Seconds 300 -WorkingDirectory $runtime -Environment $cygEnvironment
    $verified = Read-SingleJson $finalCheck.Stdout
    Require ($verified.windowsQualified -ceq $true -and $verified.bridgeSha256 -eq $Report.bridgeSha256 -and $verified.runtimeManifestSha256 -eq $ApprovedManifest) 'The final exact component verifier did not admit the observed qualification.'
    Remove-PreparedRuntime $runtime
    $Report.windowsQualified = $true; $Report.qualification = 'passed'
} catch {
    $Failure = $_
    $Report.qualification = 'failed'; $Report.windowsQualified = $false
    # Keep the raw observed probe beside this report, but never leave an aggregate
    # admission capability true when orchestration/final verification failed.
    $Report.capabilities.runtimePrimitives = $false
    $Report.failure = $_.Exception.GetType().FullName
} finally {
    $Report.completedUtc = [DateTimeOffset]::UtcNow.ToString('O')
    if ($null -ne $ReportFile) { Write-Json $ReportFile $Report }
}

if ($null -ne $Failure) {
    Write-Error -ErrorRecord $Failure -ErrorAction Continue
    exit 1
}
Write-Host 'PASS Windows KBZA: pinned primitives, original journal, scopes, corrections, forgetting, real BGE, cancellation and second-account ACL.'
Write-Host ('Qualification report: ' + $ReportFile)
exit 0
