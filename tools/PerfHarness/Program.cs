using System.Diagnostics;
using System.Globalization;
using System.Text;
using GraphMailer.PerfHarness;
using GraphMailer.Service.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var processClock = Stopwatch.StartNew();
var ci = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentCulture = ci;

if (args.Length == 0)
{
    Console.WriteLine("""
        GraphMailer.PerfHarness serve [options]   host the mail path with a fake Graph endpoint
          --dir <path>             work directory (default: temp)
          --port <n>               SMTP port (default 2525)
          --starttls               StartTLS listener with a self-signed certificate
          --graph-latency <ms>     per-request latency of the fake Graph (default 250)
          --graph-mbit <n>         simulated upload bandwidth in Mbit/s, 0 = unlimited (default 100)
          --throttle <0..1>        share of deliveries answered with 429 (default 0)
          --retry-after <s>        Retry-After on those 429 (default 30)
          --batch <n> --polling <s> MailQueue BatchSize / PollingIntervalSeconds (defaults 10 / 5)
          --archive                ArchiveSentEmails = true
          --log-level <lvl>        Serilog minimum level (default Information)
          --max-conn <n> --max-conn-ip <n>   Smtp:MaxConnections / MaxConnectionsPerIp (default 200 / 50)
          --max-size <bytes>       Smtp:MaxSizeBytes (default 26214400)
          --no-delivery            do not start the QueueProcessor (receive only)
          --nodelay                experiment: Nagle off on the SMTP listener socket
          --prefill <n>            queue n messages before start (backlog test)
          --prefill-size <bytes>   size of the prefilled messages (default 20000)
          --prefill-senders <n>    distinct senders among them (default 10)
          --exit-when-drained      stop as soon as the queue is empty
          --duration <s>           stop after s seconds (default: until Ctrl+C)
          --sample <s>             sampling interval (default 5) → samples.csv in --dir

        GraphMailer.PerfHarness load [options]    SMTP load generator
          --host <h> --port <n> --starttls
          --connections <n>        parallel connections (default 10)
          --messages <n>           messages per connection (closed loop, default 100)
          --reconnect              new connection per message
          --rate <msg/s> --duration <s>   open loop: fixed arrival rate instead
          --body <bytes>           text body size (default 2000)
          --attach <bytes>         attachment size (default 0 = none)
          --attachments <n>        attachments per message (default 1)
          --recipients <n>         recipients per message (default 1)
          --senders <n>            distinct sender addresses (default 10)
          --nagle                  leave Nagle on (MailKit then waits ~40 ms per message for delayed ACKs)
        """);
    return 1;
}

var opts = ParseOptions(args.Skip(1));
string Opt(string name, string fallback) => opts.TryGetValue(name, out var v) ? v : fallback;
bool Flag(string name) => opts.ContainsKey(name);

switch (args[0])
{
    case "serve": return await ServeAsync();
    case "load": return await LoadAsync();
    default:
        Console.Error.WriteLine($"unknown mode {args[0]}");
        return 1;
}

async Task<int> ServeAsync()
{
    var dir = Opt("dir", Path.Combine(Path.GetTempPath(), $"gm-perf-{DateTime.Now:yyyyMMdd-HHmmss}"));
    var settings = new ServeSettings(
        WorkDir: dir,
        Port: int.Parse(Opt("port", "2525"), ci),
        StartTls: Flag("starttls"),
        GraphLatencyMs: int.Parse(Opt("graph-latency", "250"), ci),
        GraphBandwidthMbit: double.Parse(Opt("graph-mbit", "100"), ci),
        ThrottleRate: double.Parse(Opt("throttle", "0"), ci),
        RetryAfterSeconds: int.Parse(Opt("retry-after", "30"), ci),
        BatchSize: int.Parse(Opt("batch", "10"), ci),
        PollingSeconds: int.Parse(Opt("polling", "5"), ci),
        ArchiveSent: Flag("archive"),
        LogLevel: Opt("log-level", "Information"),
        MaxConnections: int.Parse(Opt("max-conn", "200"), ci),
        MaxConnectionsPerIp: int.Parse(Opt("max-conn-ip", "50"), ci),
        MaxSizeBytes: long.Parse(Opt("max-size", "26214400"), ci),
        QueueProcessor: !Flag("no-delivery"),
        NoDelay: Flag("nodelay"));

    var (host, graph, cert) = ServiceUnderTest.Build(settings);
    var queueDir = Path.Combine(dir, "mail", "queue");
    var buildMs = processClock.Elapsed.TotalMilliseconds;

    var prefill = int.Parse(Opt("prefill", "0"), ci);
    if (prefill > 0)
    {
        var writer = host.Services.GetRequiredService<MailQueueWriter>();
        var size = int.Parse(Opt("prefill-size", "20000"), ci);
        var senders = int.Parse(Opt("prefill-senders", "10"), ci);
        var pw = Stopwatch.StartNew();
        for (var i = 0; i < prefill; i++)
        {
            var from = $"sender{i % senders}@contoso.example";
            var eml = Encoding.ASCII.GetBytes(
                $"From: {from}\r\nTo: rcpt@fabrikam.example\r\nSubject: backlog {i}\r\nMessage-ID: <{Guid.NewGuid():N}@perf>\r\n" +
                $"MIME-Version: 1.0\r\nContent-Type: text/plain\r\n\r\n{new string('x', size)}\r\n");
            await writer.WriteAsync(from, ["rcpt@fabrikam.example"], "127.0.0.1", eml);
        }
        Console.WriteLine($"PREFILL {prefill} messages in {pw.Elapsed.TotalSeconds:F1}s");
    }

    await using var sampler = new Sampler(Path.Combine(dir, "samples.csv"), queueDir, graph,
        TimeSpan.FromSeconds(double.Parse(Opt("sample", "5"), ci)));
    sampler.Start();

    var startClock = Stopwatch.StartNew();
    await host.StartAsync();
    await WaitForPortAsync(settings.Port);
    var readyMs = startClock.Elapsed.TotalMilliseconds;
    using (var p = Process.GetCurrentProcess())
        Console.WriteLine($"READY port={settings.Port} build={buildMs:F0}ms start={readyMs:F0}ms sinceProcessStart={processClock.Elapsed.TotalMilliseconds:F0}ms ws={p.WorkingSet64 / 1048576.0:F1}MB dir={dir}");

    var duration = int.Parse(Opt("duration", "0"), ci);
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { stop.Cancel(); } catch (ObjectDisposedException) { } };
    if (duration > 0) stop.CancelAfter(TimeSpan.FromSeconds(duration));
    // SIGTERM/SIGINT reach the host's console lifetime, which only signals ApplicationStopping.
    host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping
        .Register(() => { try { stop.Cancel(); } catch (ObjectDisposedException) { } });

    var drainClock = Stopwatch.StartNew();
    try
    {
        while (!stop.IsCancellationRequested)
        {
            await Task.Delay(500, stop.Token);
            if (Flag("exit-when-drained") && !Directory.EnumerateFiles(queueDir, "*.meta.json").Any())
            {
                Console.WriteLine($"DRAINED after {drainClock.Elapsed.TotalSeconds:F1}s, delivered={graph.Delivered} → {graph.Delivered / drainClock.Elapsed.TotalSeconds:F2} msg/s");
                break;
            }
        }
    }
    catch (OperationCanceledException) { }

    var stopClock = Stopwatch.StartNew();
    await host.StopAsync();
    host.Dispose();
    cert?.Dispose();
    Console.WriteLine($"STOPPED in {stopClock.Elapsed.TotalMilliseconds:F0}ms");
    sampler.Sample();
    Console.WriteLine(string.Create(ci,
        $"SUMMARY delivered={graph.Delivered} sendMail={graph.SendMailCalls} drafts={graph.DraftCreates} uploadSessions={graph.UploadSessions} slices={graph.UploadSlices} " +
        $"uploadMB={graph.UploadBytes / 1048576.0:F1} requestMB={graph.RequestBytes / 1048576.0:F1} throttled={graph.Throttled} " +
        $"peakWS={sampler.PeakWorkingSetMb:F1}MB peakPrivate={sampler.PeakPrivateMb:F1}MB peakHeap={sampler.PeakGcHeapMb:F1}MB " +
        $"peakHandles={sampler.PeakHandles} peakThreads={sampler.PeakThreads} peakQueue={sampler.PeakQueue} " +
        $"cpuTotal={Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds:F1}s gen2={GC.CollectionCount(2)} allocatedMB={GC.GetTotalAllocatedBytes() / 1048576.0:F0}"));
    return 0;
}

async Task<int> LoadAsync()
{
    var s = new LoadSettings(
        Host: Opt("host", "127.0.0.1"),
        Port: int.Parse(Opt("port", "2525"), ci),
        StartTls: Flag("starttls"),
        Connections: int.Parse(Opt("connections", "10"), ci),
        MessagesPerConnection: int.Parse(Opt("messages", "100"), ci),
        ReconnectPerMessage: Flag("reconnect"),
        BodyBytes: int.Parse(Opt("body", "2000"), ci),
        AttachmentBytes: int.Parse(Opt("attach", "0"), ci),
        AttachmentCount: int.Parse(Opt("attachments", "1"), ci),
        Recipients: int.Parse(Opt("recipients", "1"), ci),
        RatePerSecond: double.Parse(Opt("rate", "0"), ci),
        DurationSeconds: int.Parse(Opt("duration", "60"), ci),
        Senders: int.Parse(Opt("senders", "10"), ci));
    LoadClient.NagleOn = Flag("nagle");
    var result = await LoadClient.RunAsync(s, CancellationToken.None);
    Console.WriteLine("LOAD " + result.Summary());
    return result.Failed > 0 ? 2 : 0;
}

static Dictionary<string, string> ParseOptions(IEnumerable<string> raw)
{
    var list = raw.ToList();
    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < list.Count; i++)
    {
        if (!list[i].StartsWith("--", StringComparison.Ordinal)) continue;
        var key = list[i][2..];
        if (i + 1 < list.Count && !list[i + 1].StartsWith("--", StringComparison.Ordinal)) d[key] = list[++i];
        else d[key] = "true";
    }
    return d;
}

static async Task WaitForPortAsync(int port)
{
    var deadline = DateTime.UtcNow.AddSeconds(30);
    while (DateTime.UtcNow < deadline)
    {
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync(System.Net.IPAddress.Loopback, port);
            return;
        }
        catch { await Task.Delay(20); }
    }
    throw new TimeoutException($"port {port} not listening after 30 s");
}
