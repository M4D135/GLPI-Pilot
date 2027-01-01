# Windows x64 only. Run from a Rust developer shell. The GNU target uses
# LLVM-MinGW clang as linker with the CRT supplied by Rust.
param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $Destination){throw 'Choose a new package directory'}
$manifest=Join-Path $PSScriptRoot 'Cargo.toml'
$repo=(Resolve-Path "$PSScriptRoot\..\..").Path
$hostLine=rustc -vV|Where-Object {$_ -like 'host:*'}
if($hostLine -notin @('host: x86_64-pc-windows-gnu','host: x86_64-pc-windows-msvc')){throw 'Use a Windows x64 Rust toolchain'}
$gnu=$hostLine -like '*-gnu'
$oldLinker=$env:CARGO_TARGET_X86_64_PC_WINDOWS_GNU_LINKER
$oldFlags=$env:RUSTFLAGS
try{
    if($gnu){
        $env:CARGO_TARGET_X86_64_PC_WINDOWS_GNU_LINKER=(Get-Command x86_64-w64-mingw32-clang.exe).Source
        if($env:RUSTFLAGS -notmatch 'link-self-contained=yes'){$env:RUSTFLAGS=("$oldFlags -Clink-self-contained=yes").Trim()}
    }
    $messages=cargo build --locked --release -p pilot-portal -p glpi-pilot --bin pilot-portal --bin glpi-pilot --manifest-path $manifest --message-format=json-render-diagnostics
    if($LASTEXITCODE){throw 'Build failed'}
    $items=$messages|ForEach-Object {$_|ConvertFrom-Json}
    $exe=@($items|Where-Object {$_.reason -eq 'compiler-artifact' -and $_.target.name -eq 'pilot-portal' -and $_.executable}|ForEach-Object {$_.executable})
    if($exe.Count -ne 1){throw 'No unique executable'}
    $out=(New-Item -ItemType Directory -Path $Destination).FullName
    Copy-Item -LiteralPath $exe[0] -Destination $out
    $cli=@($items|Where-Object {$_.reason -eq 'compiler-artifact' -and $_.target.name -eq 'glpi-pilot' -and $_.executable}|ForEach-Object {$_.executable})
    if($cli.Count -ne 1){throw 'No unique command line executable'}
    Copy-Item -LiteralPath $cli[0] -Destination $out
    if($gnu){
        $loader=@($items|Where-Object {$_.reason -eq 'build-script-executed' -and $_.package_id -match 'webview2-com-sys'}|ForEach-Object {Join-Path $_.out_dir 'x64\WebView2Loader.dll'})
        if($loader.Count -ne 1){throw 'Missing WebView2 loader'}
        $sign=Get-AuthenticodeSignature -LiteralPath $loader[0]
        if($sign.Status -ne 'Valid' -or $sign.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation,'){throw 'Invalid Microsoft signature'}
        Copy-Item -LiteralPath $loader[0] -Destination $out
    }
    $notice=Join-Path $out 'NOTICE.txt'
    $notices = [System.Collections.Generic.List[string]]::new()
    $notices.AddRange([string[]]@('GLPI-Pilot 6.4 - Windows x64 / WebView2','Native host: pilot-portal. Requires Microsoft Edge WebView2 Runtime.',
      'glpi-pilot.exe is the command line client. Run glpi-pilot help for instructions.',
      'Optional Relais pack: keep Relais/bin, Relais/models and third-party notices together.',
      'GLPI DOM adapters: bridge.js, ticket-details.js, portal/src/inspect.js, portal/src/submit.js.',''))
    $notices.Add((Get-Content "$repo\licenses\WebView2-SDK-LICENSE.txt" -Raw -Encoding UTF8))
    $notices.Add((Get-Content "$repo\licenses\NaturalEarth-PUBLIC-DOMAIN.txt" -Raw -Encoding UTF8))
    $info=cargo metadata --locked --offline --format-version 1 --manifest-path $manifest --filter-platform ($hostLine -replace '^host: ','') | ConvertFrom-Json
    if($LASTEXITCODE){throw 'Dependency metadata failed'}
    $ids=@{}
    $tree=cargo tree --locked --offline --manifest-path $manifest --prefix none --no-dedupe -e normal -f '{p}'
    if($LASTEXITCODE){throw 'Dependency inventory failed'}
    foreach($line in $tree){if($line -match '^(\S+) v(\S+)'){$ids[$matches[1]+' '+$matches[2]]=$true}}
    $seen=@{}
    foreach($pkg in $info.packages){
        $key=$pkg.name+' '+$pkg.version
        if(!$ids.ContainsKey($key) -or !$pkg.source){continue}
        $notices.Add("`r`n$key  $($pkg.license)  $($pkg.repository)")
        Get-ChildItem (Split-Path $pkg.manifest_path) -File | Where-Object {$_.Name -match '^(LICENSE|LICENCE|COPYING|NOTICE)([-.].*)?$'} | ForEach-Object {
            $hash=(Get-FileHash $_.FullName).Hash
            if(!$seen.ContainsKey($hash)){
                $seen[$hash]=$key
                $notices.Add((Get-Content $_.FullName -Raw -Encoding UTF8))
            }else{
                $notices.Add("See "+$seen[$hash]+" ("+$_.Name+")")
            }
        }
    }
    # Publish only a complete inventory. Do not reopen NOTICE for every crate.
    $notices | Set-Content -LiteralPath $notice -Encoding UTF8
    Get-ChildItem $out|Select-Object Name,Length
}finally{
    $env:CARGO_TARGET_X86_64_PC_WINDOWS_GNU_LINKER=$oldLinker
    $env:RUSTFLAGS=$oldFlags
}
