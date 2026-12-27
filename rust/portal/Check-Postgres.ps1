# Windows PowerShell 5.1. Uses an empty, private test cluster on loopback.
# Requires initdb and pg_ctl from an existing PostgreSQL distribution.
param([Parameter(Mandatory=$true)][string]$Bin)
$ErrorActionPreference='Stop'
$bin=(Resolve-Path -LiteralPath $Bin).Path
foreach ($file in 'initdb.exe','pg_ctl.exe') {
    if (!(Test-Path -LiteralPath (Join-Path $bin $file) -PathType Leaf)) { throw "Missing $file" }
}
foreach ($key in 'GLPI_TEST_PORT','GLPI_TEST_CLUSTER','GLPI_TEST_SECRET','GLPI_INTEROP_BRIDGE') {
    if (Test-Path "env:$key") {throw 'Use a fresh shell with no GLPI test environment'}
}
$root=Join-Path ([IO.Path]::GetTempPath()) ('glpi-pg-'+[guid]::NewGuid().ToString('N'))
$pgdir=Join-Path $root 'scratch\pg-test'
$null=New-Item -ItemType Directory -Path "$root\scratch"
$proc=$null
try{
$port=Get-Random -Minimum 49400 -Maximum 60990
if(Test-Path $pgdir){throw 'fresh PG directory required'}
$nonce=[guid]::NewGuid().ToString('N')
$name="pilot-init-"+[guid]::NewGuid().ToString('N')
$acl=[IO.Pipes.PipeSecurity]::new()
$acl.AddAccessRule([IO.Pipes.PipeAccessRule]::new([Security.Principal.WindowsIdentity]::GetCurrent().User,'FullControl','Allow'))
$pipe=[IO.Pipes.NamedPipeServerStream]::new($name,[IO.Pipes.PipeDirection]::Out,1,[IO.Pipes.PipeTransmissionMode]::Byte,[IO.Pipes.PipeOptions]::Asynchronous,4096,4096,$acl)
try{
 $wait=$pipe.BeginWaitForConnection($null,$null)
 $proc=Start-Process "$bin\initdb.exe" -ArgumentList "-D `"$pgdir`" -U pilot --pwfile=\\.\pipe\$name -A scram-sha-256 --no-locale -E UTF8" -PassThru -NoNewWindow -RedirectStandardOutput "$root\init.txt"
 if(!$wait.AsyncWaitHandle.WaitOne(12000)){throw 'initializer stopped before reading input'}
 $pipe.EndWaitForConnection($wait)
 $bytes=[Text.Encoding]::ASCII.GetBytes($nonce+[char]10)
 $pipe.Write($bytes,0,$bytes.Length)
 $pipe.Flush()
}finally{$pipe.Dispose()}
$proc.WaitForExit()
if($proc.ExitCode){throw 'initdb'}
try{
 & "$bin\pg_ctl.exe" -D $pgdir -l "$pgdir\postgres.log" -o "-h 127.0.0.1 -p $port -c cluster_name=glpi-pilot-isolated-test -c log_min_error_statement=panic -c log_statement=none" -w start
 if($LASTEXITCODE){throw 'startup'}
 $runtime=Get-Content "$pgdir\postmaster.pid"
 if($runtime[3] -ne "$port" -or $runtime[5] -ne '127.0.0.1'){throw 'unexpected endpoint'}
 $env:GLPI_TEST_PORT="$port"
 $env:GLPI_TEST_CLUSTER=$pgdir
 $env:GLPI_TEST_SECRET=$nonce
 $out=& cargo test --locked --manifest-path "$PSScriptRoot\Cargo.toml" postgres_roundtrip -- --nocapture
 $out | Write-Output
 if ($LASTEXITCODE -or !($out -match '^PG REAL PASS')) {throw 'PostgreSQL integration failed'}
}finally{
 $env:GLPI_TEST_PORT=$null
 $env:GLPI_TEST_CLUSTER=$null
 $env:GLPI_TEST_SECRET=$null
 $nonce=$null
 if(Test-Path "$pgdir\postmaster.pid"){
    & "$bin\pg_ctl.exe" -D $pgdir -m fast -w stop
    if($LASTEXITCODE -or (Test-Path "$pgdir\postmaster.pid")){throw 'PostgreSQL shutdown failed'}
 }
}
}finally{
 if ($proc -and !$proc.HasExited) { $proc.Kill(); $proc.WaitForExit() }
 if (!(Test-Path "$pgdir\postmaster.pid") -and (Test-Path -LiteralPath $root)) {
    Remove-Item -LiteralPath $root -Recurse -Force
 }
}
