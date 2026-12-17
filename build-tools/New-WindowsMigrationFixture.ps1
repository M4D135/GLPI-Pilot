#requires -Version 7.2
# Rebuild the two real v4 launchers from a pinned Git tree. No release or tag is required.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows -or $env:GITHUB_ACTIONS -ne 'true' -or -not $env:RUNNER_TEMP) {
    throw 'La préparation du pack de migration est réservée au runner Windows.'
}
$commit = '1fccdf99977924f39853cdf9216826e58fbcfcd1'
$tree = '9c987a47dd568c8f989068e47bd15cca21409c02'
$area = Join-Path $env:RUNNER_TEMP ('migration-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$source = Join-Path $area 'src'
$output = Join-Path $area 'pack'
$zip = 'GLPI-Pilot_4.0.19_PROD-LIGHT_Windows-x64.zip'
$fixture = Join-Path $env:RUNNER_TEMP ('migration-' + [guid]::NewGuid().ToString('N') + '.zip')
New-Item -ItemType Directory -Path $area | Out-Null
try {
    git init --quiet $source
    if ($LASTEXITCODE) { throw 'Initialisation Git impossible.' }
    git -C $source fetch --quiet --depth=1 --no-tags https://github.com/M4D135/GLPI-Pilot.git $commit
    if ($LASTEXITCODE) { throw 'Sources historiques indisponibles.' }
    git -C $source -c core.autocrlf=false checkout --quiet --detach $commit
    if ($LASTEXITCODE -or (git -C $source rev-parse HEAD) -cne $commit -or (git -C $source rev-parse 'HEAD^{tree}') -cne $tree) {
        throw 'Provenance du pack de migration incorrecte.'
    }
    $runtime = & (Join-Path $PSScriptRoot 'Get-WebView2Runtime.ps1') -CacheDirectory (Join-Path $env:RUNNER_TEMP 'GLPI-WebView2-Cache') -Offline
    $current = $env:GITHUB_SHA
    Push-Location $source
    try {
        # The historical build script verifies its own checkout against this variable.
        $env:GITHUB_SHA = $commit
        & pwsh -NoProfile -NonInteractive -File ./build.ps1 -OutputDirectory $output -RuntimePath $runtime -AllowOnlineRestore
        if ($LASTEXITCODE) { throw 'Échec de la construction du témoin de migration.' }
    } finally { $env:GITHUB_SHA = $current; Pop-Location }
    $path = Join-Path $output $zip
    $digest = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    $manifest = Get-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt')
    if ($manifest -cnotcontains "$digest  $zip") { throw 'Empreinte du témoin de migration incohérente.' }
    Move-Item -LiteralPath $path -Destination $fixture
    "GLPI_TEST_V4_PACK=$fixture" >> $env:GITHUB_ENV
    "GLPI_CI_V4_SHA256=$digest" >> $env:GITHUB_ENV
    Write-Host "Migration v4.0.19 · sources $commit · SHA-256 $digest"
} finally {
    # Only the temporary directory created by this invocation.
    Remove-Item -LiteralPath $area -Recurse -Force
}
