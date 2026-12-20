# Harness scenarios on Windows; same meaning as the Linux runs in README.md.
param([string] $Out = (Join-Path $env:TEMP 'perf-harness'))
$ErrorActionPreference = 'Stop'
$h = Join-Path $PSScriptRoot 'bin\Release\net10.0\GraphMailer.PerfHarness.exe'
New-Item -ItemType Directory -Force -Path $Out | Out-Null

function Scenario([string] $name, [string[]] $serve, [string[]] $load, [int] $settle = 1) {
    $dir = Join-Path $Out $name
    $port = Get-Random -Minimum 30000 -Maximum 40000
    $log = Join-Path $Out "$name-serve.log"
    $p = Start-Process -FilePath $h -ArgumentList (@('serve', '--dir', $dir, '--port', $port) + $serve) -RedirectStandardOutput $log -PassThru -NoNewWindow
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while (-not ((Test-Path $log) -and (Select-String -Path $log -Pattern 'READY' -Quiet))) { Start-Sleep -Milliseconds 200; if ($sw.Elapsed.TotalSeconds -gt 60) { throw "$name not ready" } }
    $loadOut = ''
    if ($load) { $loadOut = & $h (@('load', '--port', $port) + $load) | Out-String }
    Start-Sleep -Seconds $settle
    if (-not $p.HasExited) {
        # No console signal from here: the serve process stops itself via --duration where set,
        # otherwise it is killed (summary line then missing; samples.csv still has the figures).
        Stop-Process -Id $p.Id -Force
    }
    $p.WaitForExit()
    "== $name"
    Select-String -Path $log -Pattern 'READY|PREFILL|DRAINED|SUMMARY' | ForEach-Object { $_.Line }
    $loadOut.Trim()
}

& {
    Scenario 'W-A1-1conn' @('--no-delivery') @('--connections', '1', '--messages', '300')
    Scenario 'W-A1-1conn-nodelay' @('--no-delivery', '--nodelay') @('--connections', '1', '--messages', '300')
    Scenario 'W-A2-10conn' @('--no-delivery') @('--connections', '10', '--messages', '300')
    Scenario 'W-A2-10conn-nodelay' @('--no-delivery', '--nodelay') @('--connections', '10', '--messages', '300')
    Scenario 'W-A5-starttls-reconnect' @('--no-delivery', '--starttls') @('--connections', '10', '--messages', '100', '--reconnect', '--starttls')
    Scenario 'W-C2-18MB' @('--sample', '1', '--duration', '110') @('--connections', '5', '--messages', '4', '--attach', '18000000') 115
    Scenario 'W-E1-20k-held' @('--prefill', '20000', '--prefill-senders', '1', '--throttle', '1', '--retry-after', '60', '--duration', '120') $null 125
    Scenario 'W-E2-20k-normal' @('--prefill', '20000', '--prefill-senders', '10', '--duration', '120') $null 125
} | Tee-Object -FilePath (Join-Path $Out 'summary.txt')

Get-ChildItem $Out -Recurse -Filter samples.csv | ForEach-Object {
    $rows = Import-Csv $_.FullName
    $cpu = ($rows | Select-Object -Skip 3 | Measure-Object -Property cpu_pct_one_core -Average).Average
    "{0}: avg cpu (one core) {1:N1} %, max ws {2} MB" -f $_.Directory.Name, $cpu, (($rows | Measure-Object -Property working_set_mb -Maximum).Maximum)
} | Tee-Object -FilePath (Join-Path $Out 'summary.txt') -Append
