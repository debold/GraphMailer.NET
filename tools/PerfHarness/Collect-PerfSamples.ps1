<#
.SYNOPSIS
    Collects performance figures of a running GraphMailer installation, read-only.

.DESCRIPTION
    Samples the GraphMailer service process (and the ConfigTool, when open) every
    -IntervalSeconds for -DurationHours: CPU, working set, private bytes, handles, threads,
    queue/failed length, free disk space, open SMTP connections and the machine's overall CPU
    and memory. Afterwards it reads aggregates from a COPY of data\metrics.db: the service's own
    minute-by-minute memory/CPU history, hourly mail volumes and delivery times, SMTP session
    counts and the database size per table.

    Nothing is changed: no service restart, no configuration change, no write into the data
    directory. Not collected: mail contents, subjects, addresses, display names, user names,
    IP addresses, host names, the computer name, secrets.

    Ctrl+C ends the sampling early; the ZIP is written anyway.
    Runs in Windows PowerShell 5.1 and PowerShell 7, as administrator.

.PARAMETER DurationHours
    Sampling period in hours (default 24; fractions allowed, e.g. 0.25).

.PARAMETER IntervalSeconds
    Seconds between two samples (default 30, minimum 5).

.PARAMETER OutputDirectory
    Where the ZIP goes (default: the desktop). Alias -OutDir.

.PARAMETER DataDir
    GraphMailer data directory (default %ProgramData%\GraphMailer).

.PARAMETER HistoryDays
    Days of metrics.db history to export (default 30, at most 365).

.EXAMPLE
    .\Collect-PerfSamples.ps1 -DurationHours 24 -IntervalSeconds 30
#>
[CmdletBinding()]
param(
    [ValidateRange(0.01, 168)] [double] $DurationHours = 24,
    [ValidateRange(5, 3600)] [int] $IntervalSeconds = 30,
    [Alias('OutDir')] [string] $OutputDirectory = [Environment]::GetFolderPath('Desktop'),
    [string] $DataDir = (Join-Path $env:ProgramData 'GraphMailer'),
    [ValidateRange(1, 365)] [int] $HistoryDays = 30
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$inv = [Globalization.CultureInfo]::InvariantCulture

# ── Preconditions ──────────────────────────────────────────────────────────────
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error 'Bitte in einer PowerShell "Als Administrator ausführen" starten.'
}
if (-not (Test-Path -LiteralPath $DataDir)) {
    Write-Error "Datenverzeichnis nicht gefunden: $DataDir (Parameter -DataDir angeben)."
}

$sha = [Security.Cryptography.SHA256]::Create()
$machineHash = (($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($env:COMPUTERNAME.ToUpperInvariant())) |
    ForEach-Object { $_.ToString('x2') }) -join '').Substring(0, 8)
$stamp = (Get-Date).ToString('yyyyMMdd')
$work = Join-Path ([IO.Path]::GetTempPath()) ("graphmailer-perf-{0}-{1}" -f $machineHash, [Guid]::NewGuid().ToString('N').Substring(0, 6))
New-Item -ItemType Directory -Path $work | Out-Null
$log = New-Object Collections.Generic.List[string]
function Note([string] $text) { $log.Add(('{0:u} {1}' -f (Get-Date).ToUniversalTime(), $text)); Write-Host $text }

# ── Configuration: a fixed list of numbers and switches, never values like users or IPs ──
$configPath = Join-Path $DataDir 'config\graphmailer.json'
$cfg = $null
try { $cfg = Get-Content -LiteralPath $configPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { Note "Konfiguration nicht lesbar: $($_.Exception.GetType().Name)" }
function CfgVal([string[]] $path) {
    $o = $cfg
    foreach ($p in $path) {
        if ($null -eq $o) { return $null }
        $prop = $o.PSObject.Properties[$p]
        if ($null -eq $prop) { return $null }
        $o = $prop.Value
    }
    if ($o -is [string] -or $o -is [ValueType] -or $null -eq $o) { return $o }
    return $null
}
$mailDir = CfgVal @('MailQueue', 'MailDir')
if ([string]::IsNullOrWhiteSpace($mailDir)) { $mailDir = Join-Path $DataDir 'mail' }
$queueDir = Join-Path $mailDir 'queue'
$failedDir = Join-Path $mailDir 'failed'

$smtpPorts = @()
$servers = @()
if ($null -ne $cfg -and $cfg.PSObject.Properties['Servers']) { $servers = @($cfg.Servers) }
foreach ($s in $servers) {
    $enabled = $true
    if ($s.PSObject.Properties['Enabled']) { $enabled = [bool]$s.Enabled }
    if ($enabled -and $s.PSObject.Properties['Port']) { $smtpPorts += [int]$s.Port }
}

$rules = @()
if ($null -ne $cfg -and $cfg.PSObject.Properties['MessageRules'] -and $cfg.MessageRules.PSObject.Properties['Rules']) { $rules = @($cfg.MessageRules.Rules) }

$service = Get-CimInstance Win32_Service -Filter "Name='GraphMailer'" -ErrorAction SilentlyContinue
$exePath = $null
if ($service -and $service.PathName) { $exePath = ($service.PathName -replace '^"([^"]+)".*$', '$1') -replace '^(\S+\.exe).*$', '$1' }
$version = $null
if ($exePath -and (Test-Path -LiteralPath $exePath)) { $version = (Get-Item -LiteralPath $exePath).VersionInfo.FileVersion }

$os = Get-CimInstance Win32_OperatingSystem
$cs = Get-CimInstance Win32_ComputerSystem
$cpu = @(Get-CimInstance Win32_Processor)
$mailDrive = $null
try { $mailDrive = New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($mailDir)) } catch { }

$environment = [ordered]@{
    machine                = $machineHash
    collectedUtc           = (Get-Date).ToUniversalTime().ToString('o')
    graphMailerVersion     = $version
    serviceState           = if ($service) { $service.State } else { 'not installed' }
    serviceStartMode       = if ($service) { $service.StartMode } else { $null }
    serviceAccountKind     = if ($service) { if ($service.StartName -like 'NT SERVICE\*') { 'virtual account' } elseif ($service.StartName -eq 'LocalSystem') { 'LocalSystem' } else { 'other' } } else { $null }
    os                     = $os.Caption
    osVersion              = $os.Version
    osUptimeHours          = [math]::Round(((Get-Date) - $os.LastBootUpTime).TotalHours, 1)
    logicalProcessors      = $cs.NumberOfLogicalProcessors
    cpuModel               = ($cpu | Select-Object -First 1).Name
    ramTotalGb             = [math]::Round($cs.TotalPhysicalMemory / 1GB, 1)
    virtualMachine         = ($cs.Model -match 'Virtual|VMware|KVM|HVM|Xen')
    mailDriveTotalGb       = if ($mailDrive) { [math]::Round($mailDrive.TotalSize / 1GB, 1) } else { $null }
    mailDirIsDefault       = ([string]::IsNullOrWhiteSpace((CfgVal @('MailQueue', 'MailDir'))))
    config = [ordered]@{
        schemaVersion                 = CfgVal @('SchemaVersion')
        serilogMinimumLevel           = CfgVal @('Serilog', 'MinimumLevel', 'Default')
        listenerCount                 = $servers.Count
        listenerModes                 = (@($servers | ForEach-Object { if ($_.PSObject.Properties['Mode']) { $_.Mode } else { 'Plain' } }) -join ',')
        smtpMaxConnections            = CfgVal @('Smtp', 'MaxConnections')
        smtpMaxConnectionsPerIp       = CfgVal @('Smtp', 'MaxConnectionsPerIp')
        smtpMaxSizeBytes              = CfgVal @('Smtp', 'MaxSizeBytes')
        smtpIdleTimeoutSeconds        = CfgVal @('Smtp', 'IdleTimeoutSeconds')
        queueBatchSize                = CfgVal @('MailQueue', 'BatchSize')
        queuePollingIntervalSeconds   = CfgVal @('MailQueue', 'PollingIntervalSeconds')
        queueArchiveSentEmails        = CfgVal @('MailQueue', 'ArchiveSentEmails')
        queueSentEmailRetentionDays   = CfgVal @('MailQueue', 'SentEmailRetentionDays')
        queueMessageExpirationHours   = CfgVal @('MailQueue', 'MessageExpirationHours')
        metricsRetentionDays          = CfgVal @('Metrics', 'RetentionDays')
        logRetentionDays              = CfgVal @('LogFiles', 'RetentionDays')
        malwareScanMode               = CfgVal @('MalwareScan', 'Mode')
        messageRulesEnabled           = CfgVal @('MessageRules', 'Enabled')
        messageRuleCount              = $rules.Count
        senderValidationEnabled       = CfgVal @('SenderValidation', 'Enabled')
        adminNotificationsEnabled     = CfgVal @('AdminNotifications', 'Enabled')
        graphAuth                     = if (CfgVal @('GraphApi', 'ClientCertificateThumbprint')) { 'certificate' } elseif (CfgVal @('GraphApi', 'ClientCertificateSubjectName')) { 'certificate' } elseif (CfgVal @('GraphApi', 'ClientSecret')) { 'secret' } else { 'none' }
    }
    sampling = [ordered]@{ durationHours = $DurationHours; intervalSeconds = $IntervalSeconds; historyDays = $HistoryDays }
}

# ── Live sampling ──────────────────────────────────────────────────────────────
$samplesPath = Join-Path $work 'samples.csv'
$header = 'time_utc,process,pid,cpu_pct_total,cpu_pct_one_core,working_set_mb,private_mb,handles,threads,queue_files,failed_files,smtp_established,disk_free_pct,system_cpu_pct,system_free_mem_mb'
$writer = New-Object IO.StreamWriter($samplesPath, $false, (New-Object Text.UTF8Encoding($false)))
$writer.WriteLine($header)
$cores = [Environment]::ProcessorCount
$last = @{}   # pid -> @{ cpu = TimeSpan; wall = DateTime }

function Count-Files([string] $dir, [string] $pattern) {
    if (-not (Test-Path -LiteralPath $dir)) { return '' }
    try { return @([IO.Directory]::EnumerateFiles($dir, $pattern)).Count } catch { return '' }
}

function Take-Sample {
    $now = [DateTime]::UtcNow
    $queue = Count-Files $queueDir '*.meta.json'
    $failed = Count-Files $failedDir '*.meta.json'
    $diskPct = ''
    if ($mailDrive) { try { $diskPct = [math]::Round(100.0 * $mailDrive.AvailableFreeSpace / $mailDrive.TotalSize, 2).ToString($inv) } catch { } }
    $sysCpu = ''
    try { $sysCpu = (Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor -Filter "Name='_Total'").PercentProcessorTime } catch { }
    $freeMem = ''
    try { $freeMem = [math]::Round((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1024) } catch { }

    $procs = @()
    $svcPid = (Get-CimInstance Win32_Service -Filter "Name='GraphMailer'" -ErrorAction SilentlyContinue).ProcessId
    if ($svcPid) { $procs += @(Get-Process -Id $svcPid -ErrorAction SilentlyContinue | ForEach-Object { @{ name = 'service'; p = $_ } }) }
    $procs += @(Get-Process -Name 'GraphMailer.ConfigTool' -ErrorAction SilentlyContinue | ForEach-Object { @{ name = 'configtool'; p = $_ } })
    if ($procs.Count -eq 0) {
        $writer.WriteLine(('{0},none,,,,,,,,{1},{2},,{3},{4},{5}' -f $now.ToString('o'), $queue, $failed, $diskPct, $sysCpu, $freeMem))
        return 'kein Dienstprozess'
    }
    $summary = ''
    foreach ($entry in $procs) {
        $p = $entry.p
        $cpuPct = ''; $cpuOne = ''
        try {
            $cpuNow = $p.TotalProcessorTime
            if ($last.ContainsKey($p.Id)) {
                $wallMs = ($now - $last[$p.Id].wall).TotalMilliseconds
                if ($wallMs -gt 0) {
                    $one = ($cpuNow - $last[$p.Id].cpu).TotalMilliseconds / $wallMs * 100
                    $cpuOne = [math]::Round($one, 2).ToString($inv)
                    $cpuPct = [math]::Round($one / $cores, 2).ToString($inv)
                }
            }
            $last[$p.Id] = @{ cpu = $cpuNow; wall = $now }
        } catch { }
        $est = ''
        if ($entry.name -eq 'service' -and $smtpPorts.Count -gt 0) {
            try { $est = @(Get-NetTCPConnection -OwningProcess $p.Id -State Established -ErrorAction SilentlyContinue | Where-Object { $smtpPorts -contains $_.LocalPort }).Count } catch { }
        }
        $ws = [math]::Round($p.WorkingSet64 / 1MB, 1).ToString($inv)
        $priv = [math]::Round($p.PrivateMemorySize64 / 1MB, 1).ToString($inv)
        $writer.WriteLine(('{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},{13},{14}' -f
            $now.ToString('o'), $entry.name, $p.Id, $cpuPct, $cpuOne, $ws, $priv, $p.HandleCount, $p.Threads.Count,
            $queue, $failed, $est, $diskPct, $sysCpu, $freeMem))
        if ($entry.name -eq 'service') { $summary = "Dienst: CPU $cpuPct %, $ws MB, $($p.HandleCount) Handles, Queue $queue" }
    }
    $writer.Flush()
    return $summary
}

# ── metrics.db through Windows' own SQLite (winsqlite3.dll), on a copy ─────────
$sqliteSource = @'
using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
public static class GmPerfSqlite {
    [DllImport("winsqlite3.dll", CharSet = CharSet.Unicode)] static extern int sqlite3_open16(string filename, out IntPtr db);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);
    [DllImport("winsqlite3.dll", CharSet = CharSet.Unicode)] static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int nByte, out IntPtr stmt, IntPtr tail);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_step(IntPtr stmt);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_column_count(IntPtr stmt);
    [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_column_name16(IntPtr stmt, int i);
    [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_column_text16(IntPtr stmt, int i);
    [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_errmsg16(IntPtr db);
    const int SQLITE_ROW = 100, SQLITE_DONE = 101;

    static string Csv(string v) {
        if (v == null) return "";
        if (v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return v;
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }

    public static int ExportCsv(string dbPath, string sql, string csvPath) {
        IntPtr db;
        if (sqlite3_open16(dbPath, out db) != 0) throw new Exception("open failed: " + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
        try {
            IntPtr stmt;
            if (sqlite3_prepare16_v2(db, sql, -1, out stmt, IntPtr.Zero) != 0)
                throw new Exception("prepare failed: " + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
            int rows = 0;
            try {
                using (var w = new StreamWriter(csvPath, false, new UTF8Encoding(false))) {
                    int n = sqlite3_column_count(stmt);
                    var sb = new StringBuilder();
                    for (int i = 0; i < n; i++) { if (i > 0) sb.Append(','); sb.Append(Csv(Marshal.PtrToStringUni(sqlite3_column_name16(stmt, i)))); }
                    w.WriteLine(sb.ToString());
                    int rc;
                    while ((rc = sqlite3_step(stmt)) == SQLITE_ROW) {
                        sb.Clear();
                        for (int i = 0; i < n; i++) {
                            if (i > 0) sb.Append(',');
                            IntPtr t = sqlite3_column_text16(stmt, i);
                            sb.Append(t == IntPtr.Zero ? "" : Csv(Marshal.PtrToStringUni(t)));
                        }
                        w.WriteLine(sb.ToString());
                        rows++;
                    }
                    if (rc != SQLITE_DONE) throw new Exception("step failed: " + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
                }
            } finally { sqlite3_finalize(stmt); }
            return rows;
        } finally { sqlite3_close(db); }
    }
}
'@

function Export-MetricsDb {
    $db = Join-Path $DataDir 'data\metrics.db'
    if (-not (Test-Path -LiteralPath $db)) { Note 'metrics.db nicht gefunden – Verlauf übersprungen'; return }
    $sizes = [ordered]@{}
    foreach ($suffix in '', '-wal', '-shm') {
        $f = $db + $suffix
        if (Test-Path -LiteralPath $f) { $sizes["metrics.db$suffix"] = (Get-Item -LiteralPath $f).Length }
    }
    $environment['metricsDbBytes'] = $sizes

    if (-not (Test-Path (Join-Path $env:windir 'System32\winsqlite3.dll'))) { Note 'winsqlite3.dll fehlt (vor Windows 10/Server 2016) – Verlauf übersprungen'; return }
    try { Add-Type -TypeDefinition $sqliteSource -Language CSharp } catch { if (-not ('GmPerfSqlite' -as [type])) { Note "SQLite-Hilfe nicht ladbar: $($_.Exception.Message)"; return } }

    # Copy first: the live database is never opened. The -wal file carries the newest rows.
    $copyDir = Join-Path $work 'dbcopy'
    New-Item -ItemType Directory -Path $copyDir | Out-Null
    $copy = Join-Path $copyDir 'metrics.db'
    foreach ($suffix in '', '-wal') {
        $f = $db + $suffix
        if (Test-Path -LiteralPath $f) {
            $src = New-Object IO.FileStream($f, ([IO.FileMode]::Open), ([IO.FileAccess]::Read), ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
            try { $dst = [IO.File]::Create($copy + $suffix); try { $src.CopyTo($dst) } finally { $dst.Dispose() } } finally { $src.Dispose() }
        }
    }

    $since = (Get-Date).ToUniversalTime().AddDays(-$HistoryDays).ToString('yyyy-MM-ddTHH:mm:ss')
    $queries = [ordered]@{
        # The service's own samples (every 60 s by default), condensed to hours.
        'history-perf-hourly.csv' = "SELECT substr(recorded_at,1,13) AS hour_utc, metric_type, COUNT(*) AS samples, ROUND(AVG(value),2) AS avg, ROUND(MIN(value),2) AS min, ROUND(MAX(value),2) AS max FROM perf_metrics WHERE recorded_at >= '$since' GROUP BY 1,2 ORDER BY 1,2"
        # Full-resolution memory samples of the last 7 days, for leak/trend analysis.
        'history-memory-7d.csv'   = "SELECT recorded_at AS time_utc, ROUND(value,1) AS memory_mb FROM perf_metrics WHERE metric_type='memory_mb' AND recorded_at >= '" + (Get-Date).ToUniversalTime().AddDays(-7).ToString('yyyy-MM-ddTHH:mm:ss') + "' ORDER BY 1"
        # Mail volume and timing per hour. No addresses, subjects or IPs.
        'history-mail-hourly.csv' = "SELECT substr(occurred_at,1,13) AS hour_utc, event_type, COUNT(*) AS count, SUM(size_bytes) AS bytes, MAX(size_bytes) AS max_bytes, ROUND(AVG(duration_ms)) AS avg_duration_ms, MAX(duration_ms) AS max_duration_ms, ROUND(AVG(queue_latency_ms)) AS avg_queue_latency_ms, MAX(queue_latency_ms) AS max_queue_latency_ms, SUM(attachment_count) AS attachments, SUM(retry_count) AS retries, SUM(to_count + cc_count + bcc_count) AS recipients FROM email_events WHERE occurred_at >= '$since' GROUP BY 1,2 ORDER BY 1,2"
        # One numeric row per mail event of the last 14 days, for percentiles and size classes.
        'history-mail-events.csv' = "SELECT occurred_at AS time_utc, event_type, size_bytes, duration_ms, queue_latency_ms, retry_count, attachment_count, attachment_bytes, to_count + cc_count + bcc_count AS recipients, delivery_variant, tls, authenticated, permanent FROM email_events WHERE occurred_at >= '" + (Get-Date).ToUniversalTime().AddDays(-14).ToString('yyyy-MM-ddTHH:mm:ss') + "' ORDER BY 1"
        # SMTP sessions per hour by outcome (client IP left out).
        'history-sessions-hourly.csv' = "SELECT bucket_hour AS hour_utc, listener_port, outcome, last_stage, tls, authenticated, SUM(count) AS sessions, SUM(total_duration_ms) AS total_duration_ms FROM smtp_session_stats WHERE bucket_hour >= '" + $since.Substring(0, 13) + "' GROUP BY 1,2,3,4,5,6 ORDER BY 1"
        'history-rejections-hourly.csv' = "SELECT bucket_hour AS hour_utc, listener_port, reason, SUM(count) AS count FROM smtp_rejection_stats WHERE bucket_hour >= '" + $since.Substring(0, 13) + "' GROUP BY 1,2,3 ORDER BY 1"
        # How big each table is, and how far back it reaches.
        'metrics-db-tables.csv'   = "SELECT 'email_events' AS tbl, COUNT(*) AS rows, MIN(occurred_at) AS oldest FROM email_events UNION ALL SELECT 'message_traces', COUNT(*), NULL FROM message_traces UNION ALL SELECT 'message_trace_events', COUNT(*), NULL FROM message_trace_events UNION ALL SELECT 'perf_metrics', COUNT(*), MIN(recorded_at) FROM perf_metrics UNION ALL SELECT 'smtp_session_stats', COUNT(*), MIN(bucket_hour) FROM smtp_session_stats"
    }
    foreach ($name in $queries.Keys) {
        try {
            $rows = [GmPerfSqlite]::ExportCsv($copy, $queries[$name], (Join-Path $work $name))
            Note ("{0}: {1} Zeilen" -f $name, $rows)
        } catch { Note ("{0}: übersprungen ({1})" -f $name, $_.Exception.Message) }
    }
    Remove-Item -LiteralPath $copyDir -Recurse -Force -ErrorAction SilentlyContinue
}

# ── Run ────────────────────────────────────────────────────────────────────────
$end = (Get-Date).AddHours($DurationHours)
$count = 0
Note ("Messung läuft bis {0:dd.MM.yyyy HH:mm} (alle {1} s). Strg+C beendet vorzeitig, das ZIP wird trotzdem geschrieben." -f $end, $IntervalSeconds)
try {
    while ((Get-Date) -lt $end) {
        $tick = Get-Date
        $status = Take-Sample
        $count++
        Write-Progress -Activity 'GraphMailer Performance-Messung' -Status ("{0} Messungen – {1}" -f $count, $status) `
            -PercentComplete ([math]::Min(100, 100 * (1 - (($end - (Get-Date)).TotalSeconds / ($DurationHours * 3600)))))
        $sleep = $IntervalSeconds - ((Get-Date) - $tick).TotalSeconds
        if ($sleep -gt 0) { Start-Sleep -Milliseconds ([int]($sleep * 1000)) }
    }
}
finally {
    Write-Progress -Activity 'GraphMailer Performance-Messung' -Completed
    try { [void](Take-Sample) } catch { }
    $writer.Dispose()
    $environment['samplesTaken'] = $count
    $environment['sampledUntilUtc'] = (Get-Date).ToUniversalTime().ToString('o')
    Note "Messung beendet nach $count Messungen. Lese Verlauf aus metrics.db …"
    try { Export-MetricsDb } catch { Note "Verlauf übersprungen: $($_.Exception.Message)" }
    $environment | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $work 'environment.json') -Encoding UTF8
    $log | Set-Content -LiteralPath (Join-Path $work 'collector.log') -Encoding UTF8
    if (-not (Test-Path -LiteralPath $OutputDirectory)) { New-Item -ItemType Directory -Path $OutputDirectory | Out-Null }
    $zip = Join-Path $OutputDirectory ("graphmailer-perf-{0}-{1}.zip" -f $machineHash, $stamp)
    if (Test-Path -LiteralPath $zip) { $zip = Join-Path $OutputDirectory ("graphmailer-perf-{0}-{1}-{2}.zip" -f $machineHash, $stamp, (Get-Date).ToString('HHmmss')) }
    Compress-Archive -Path (Join-Path $work '*') -DestinationPath $zip
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host ''
    Write-Host "Fertig: $zip" -ForegroundColor Green
}
