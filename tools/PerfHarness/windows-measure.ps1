# Measures an installed GraphMailer (released MSI) on Windows: service start time, idle and
# loaded memory, SMTP round trips with and without pipelining, ConfigTool start time and memory.
# Written for a throwaway CI runner (admin, no Graph credentials: mail stays in the queue).
param([string] $Out = (Join-Path $env:RUNNER_TEMP 'perf-out'))

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$results = [ordered]@{}
$inv = [Globalization.CultureInfo]::InvariantCulture

Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
public static class SmtpProbe {
    static string ReadReply(StreamReader r) { string l; do { l = r.ReadLine(); } while (l != null && l.Length > 3 && l[3] == '-'); return l; }
    public static bool Banner(int port, int timeoutMs) {
        try {
            using (var c = new TcpClient()) {
                if (!c.ConnectAsync("127.0.0.1", port).Wait(timeoutMs)) return false;
                var r = new StreamReader(c.GetStream(), Encoding.ASCII);
                c.ReceiveTimeout = timeoutMs;
                var l = r.ReadLine();
                return l != null && l.StartsWith("220");
            }
        } catch { return false; }
    }
    // Returns per-message milliseconds; pipelined = MAIL/RCPT/DATA sent in one write.
    public static double[] Run(int port, int count, bool pipelined, int bodyBytes) {
        var times = new double[count];
        using (var c = new TcpClient()) {
            c.NoDelay = true;
            c.Connect("127.0.0.1", port);
            var s = c.GetStream();
            var r = new StreamReader(s, Encoding.ASCII);
            Func<string, string> cmd = x => { var b = Encoding.ASCII.GetBytes(x); s.Write(b, 0, b.Length); return ReadReply(r); };
            ReadReply(r); cmd("EHLO perf.test\r\n");
            var body = Encoding.ASCII.GetBytes("From: a@contoso.example\r\nTo: b@fabrikam.example\r\nSubject: perf\r\n\r\n" + new string('x', bodyBytes) + "\r\n.\r\n");
            for (int i = 0; i < count; i++) {
                var sw = Stopwatch.StartNew();
                if (pipelined) {
                    var b = Encoding.ASCII.GetBytes("MAIL FROM:<a@contoso.example>\r\nRCPT TO:<b@fabrikam.example>\r\nDATA\r\n");
                    s.Write(b, 0, b.Length); ReadReply(r); ReadReply(r); ReadReply(r);
                } else { cmd("MAIL FROM:<a@contoso.example>\r\n"); cmd("RCPT TO:<b@fabrikam.example>\r\n"); cmd("DATA\r\n"); }
                s.Write(body, 0, body.Length);
                var reply = ReadReply(r);
                if (reply == null || !reply.StartsWith("250")) throw new Exception("unexpected reply: " + reply);
                times[i] = sw.Elapsed.TotalMilliseconds;
            }
            cmd("QUIT\r\n");
        }
        Array.Sort(times);
        return times;
    }
    public static void RunParallel(int port, int connections, int count) {
        var tasks = new System.Threading.Tasks.Task[connections];
        for (int i = 0; i < connections; i++) tasks[i] = System.Threading.Tasks.Task.Run(() => Run(port, count, false, 2000));
        System.Threading.Tasks.Task.WaitAll(tasks);
    }
}
'@

function ProcStats([Diagnostics.Process] $p) {
    $p.Refresh()
    [ordered]@{
        workingSetMb = [math]::Round($p.WorkingSet64 / 1MB, 1)
        privateMb    = [math]::Round($p.PrivateMemorySize64 / 1MB, 1)
        handles      = $p.HandleCount
        threads      = $p.Threads.Count
        cpuSeconds   = [math]::Round($p.TotalProcessorTime.TotalSeconds, 2)
    }
}
function SvcProc { Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='GraphMailer'").ProcessId }
function Pct([double[]] $sorted, [double] $p) { $sorted[[math]::Min($sorted.Length - 1, [math]::Max(0, [math]::Ceiling($p / 100 * $sorted.Length) - 1))] }

# ── Service start time (warm: binaries already in the file cache) ──
$starts = @()
for ($i = 0; $i -lt 5; $i++) {
    Stop-Service GraphMailer -Force
    (Get-Service GraphMailer).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    Start-Sleep -Seconds 2
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Start-Service GraphMailer
    $scm = $sw.Elapsed.TotalMilliseconds
    while (-not [SmtpProbe]::Banner(25, 500)) { if ($sw.Elapsed.TotalSeconds -gt 60) { throw 'no SMTP banner after 60 s' }; Start-Sleep -Milliseconds 20 }
    $starts += [ordered]@{ scmRunningMs = [math]::Round($scm); smtpBannerMs = [math]::Round($sw.Elapsed.TotalMilliseconds) }
}
$results.serviceStarts = $starts
Start-Sleep -Seconds 60
$results.serviceIdleAfter60s = ProcStats (SvcProc)

# ── SMTP round trips on the real service ──
foreach ($mode in @($false, $true)) {
    [void][SmtpProbe]::Run(25, 20, $mode, 2000)   # warm-up
    $t = [SmtpProbe]::Run(25, 200, $mode, 2000)
    $results["smtp_" + ($(if ($mode) { 'pipelined' } else { 'lockstep' }))] = [ordered]@{
        p50 = [math]::Round((Pct $t 50), 1); p95 = [math]::Round((Pct $t 95), 1); max = [math]::Round($t[-1], 1); messages = $t.Length }
}
# 2,000 more messages on 10 connections; Graph is not configured, so they all stay queued.
[SmtpProbe]::RunParallel(25, 10, 200)
$results.serviceAfter2400Queued = ProcStats (SvcProc)
Start-Sleep -Seconds 30
$results.serviceAfter2400QueuedPlus30s = ProcStats (SvcProc)

# ── ConfigTool start ──
$installDir = Split-Path ((Get-CimInstance Win32_Service -Filter "Name='GraphMailer'").PathName -replace '^"([^"]+)".*$', '$1')
$gui = Join-Path $installDir 'GraphMailer.ConfigTool.exe'
$guiRuns = @()
for ($i = 0; $i -lt 3; $i++) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $gui -PassThru
    while ($p.MainWindowHandle -eq 0 -and $sw.Elapsed.TotalSeconds -lt 60) { Start-Sleep -Milliseconds 50; $p.Refresh() }
    $window = $sw.Elapsed.TotalMilliseconds
    try { [void]$p.WaitForInputIdle(60000) } catch { }
    $idle = $sw.Elapsed.TotalMilliseconds
    Start-Sleep -Seconds 15
    $stats = ProcStats $p
    $stats.mainWindowMs = [math]::Round($window)
    $stats.inputIdleMs = [math]::Round($idle)
    $stats.title = $p.MainWindowTitle
    $guiRuns += $stats
    Stop-Process -Id $p.Id -Force
    Start-Sleep -Seconds 3
}
$results.configTool = $guiRuns

$results | ConvertTo-Json -Depth 5 | Tee-Object -FilePath (Join-Path $Out 'windows-installed.json')
