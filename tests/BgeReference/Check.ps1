# Windows release smoke test. Use a disposable package with the two
# verified GGUF files already present in Relais\models.
param([Parameter(Mandatory)][string]$Client)
$ErrorActionPreference='Stop'
$Client=(Resolve-Path -LiteralPath $Client).Path
$ref=Get-Content "$PSScriptRoot\..\..\rust\parity\bge.json" -Raw -Encoding UTF8|ConvertFrom-Json
$work=Join-Path ([IO.Path]::GetTempPath()) ("pilot-bge-"+[guid]::NewGuid().ToString('N'))
function Invoke-Worker([string]$Json,[bool]$Valid) {
    $psi=[Diagnostics.ProcessStartInfo]::new($Client,'--bge-local')
    $psi.UseShellExecute=$false
    $psi.CreateNoWindow=$true
    $psi.RedirectStandardOutput=$true
    $psi.RedirectStandardInput=$true
    $psi.WorkingDirectory=$work
    $psi.EnvironmentVariables['LOCALAPPDATA']=$work
    $p=[Diagnostics.Process]::Start($psi)
    $out=[IO.MemoryStream]::new()
    try {
        $copy=$p.StandardOutput.BaseStream.CopyToAsync($out)
        $bytes=[Text.Encoding]::UTF8.GetBytes($Json)
        $p.StandardInput.BaseStream.Write($bytes,0,$bytes.Length)
        $p.StandardInput.BaseStream.Close()
        if(!$p.WaitForExit(180000)){throw 'timeout'}
        $copy.GetAwaiter().GetResult()|Out-Null
        if(($p.ExitCode -eq 0) -ne $Valid){throw "worker exit $($p.ExitCode)"}
        return ,$out.ToArray()
    } finally {
        if(!$p.HasExited){$p.Kill();$p.WaitForExit()}
        $out.Dispose()
        $p.Dispose()
    }
}
New-Item $work -ItemType Directory|Out-Null
try {
    $bad=Invoke-Worker '{"rank":true,"texts":["no"]}' $false
    if($bad.Length){throw 'unexpected output'}
    'Rejected invalid request without output'
    $rank=Invoke-Worker '{"rank":true,"texts":[]}' $true
    if($rank.Length -ne 8){throw 'invalid rank size'}
    foreach($i in 0,1){
        $n=[BitConverter]::ToSingle($rank,4*$i)
        if([float]::IsNaN($n) -or [Math]::Abs($n-$ref.scores[$i]) -ge 0.001){throw 'score'}
        "Score $i = $n"
    }
    $request=@{rank=$false;texts=@($ref.question)+@($ref.passages)}|ConvertTo-Json -Compress
    $vectors=Invoke-Worker $request $true
    if($vectors.Length -ne 3072){throw 'invalid vector size'}
    foreach($i in 0,1,2){
        if([Convert]::ToBase64String($vectors,1024*$i,1024) -cne $ref.vectors[$i]){throw "vector $i"}
    }
    'PASS 3 x 1024 identical bytes'
} finally {
    # Never recursively remove a populated directory.
    [IO.Directory]::Delete($work)
}
