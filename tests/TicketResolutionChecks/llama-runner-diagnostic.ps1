param([Parameter(Mandatory)][string]$Pack, [string]$Model = 'qwen3.8-4b-distill')
$ErrorActionPreference = 'Stop'
$directory = (Resolve-Path (Join-Path $Pack 'bin')).Path
$os = Get-CimInstance Win32_OperatingSystem
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
Write-Host ("CPU {0}, {1} logical processors, free RAM {2:N0} / {3:N0} MiB, free virtual memory {4:N0} MiB" -f
    $cpu.Name, $cpu.NumberOfLogicalProcessors, ($os.FreePhysicalMemory/1024), ($os.TotalVisibleMemorySize/1024), ($os.FreeVirtualMemory/1024))

# The only input to this process is the fixed synthetic literal OK. Product streams stay private.
$stdout = Join-Path $env:RUNNER_TEMP 'relais-synthetic-probe.out'
$stderr = Join-Path $env:RUNNER_TEMP 'relais-synthetic-probe.err'
try {
    # The weights of the model under qualification: the first file of its name, in the order the catalogue gives its parts.
    $weights = Get-ChildItem -LiteralPath (Join-Path $Pack 'models') -Filter '*.gguf' -File | Where-Object { $_.Name -like "$Model*" } | Sort-Object Name | Select-Object -First 1
    if (-not $weights) { throw "Aucun poids $Model dans le pack de qualification." }
    $arguments = '-m "..\models\' + $weights.Name + '" --offline --no-conversation --simple-io --no-display-prompt --no-warmup -c 4096 -b 256 -ub 128 -n 2 -t 2 -ngl 0 -p OK'
    $probe = Start-Process -FilePath (Join-Path $directory 'llama-completion.exe') -WorkingDirectory $directory -ArgumentList $arguments -PassThru -NoNewWindow -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    try {
        if ($probe.WaitForExit(60000)) { Write-Host ('Synthetic llama exit 0x{0:X8}' -f $probe.ExitCode) }
        else { $probe.Kill(); $probe.WaitForExit(); Write-Host 'Synthetic llama timed out after 60s.' }
    } finally { $probe.Dispose() }
    Get-Content -LiteralPath $stderr | Where-Object { $_ -match 'load_backend|system_info|buffer size|error|failed|allocat|unsupported|illegal instruction|out of memory' } | Select-Object -Last 25 | ForEach-Object { Write-Host $_ }
} finally {
    Remove-Item -LiteralPath $stdout,$stderr -Force -ErrorAction SilentlyContinue
}

$events = Get-WinEvent -FilterHashtable @{LogName='Application'; Id=1000; StartTime=(Get-Date).AddMinutes(-10)} -ErrorAction SilentlyContinue
foreach ($event in $events) {
    $fields = @{}
    foreach ($data in ([xml]$event.ToXml()).Event.EventData.Data) { $fields[$data.Name] = $data.'#text' }
    if ($fields.AppName -eq 'llama-completion.exe') {
        Write-Host ("Application Error 1000, llama-completion.exe, module {0}, exception {1}" -f
            [IO.Path]::GetFileName($fields.ModuleName), $fields.ExceptionCode)
    }
}
