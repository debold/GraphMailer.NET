using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace GraphMailer.PerfHarness;

internal sealed record LoadSettings(
    string Host,
    int Port,
    bool StartTls,
    int Connections,
    int MessagesPerConnection,
    bool ReconnectPerMessage,
    int BodyBytes,
    int AttachmentBytes,
    int AttachmentCount,
    int Recipients,
    double RatePerSecond,
    int DurationSeconds,
    int Senders);

internal sealed record LoadResult(int Sent, int Failed, double Seconds, double[] LatenciesMs, Dictionary<string, int> Errors)
{
    public double Throughput => Sent / Seconds;
    public double Percentile(double p)
    {
        if (LatenciesMs.Length == 0) return 0;
        var idx = (int)Math.Ceiling(p / 100 * LatenciesMs.Length) - 1;
        return LatenciesMs[Math.Clamp(idx, 0, LatenciesMs.Length - 1)];
    }

    public string Summary()
    {
        var ci = CultureInfo.InvariantCulture;
        var errors = Errors.Count == 0 ? "none" : string.Join("; ", Errors.Select(e => $"{e.Value}× {e.Key}"));
        return string.Create(ci,
            $"sent={Sent} failed={Failed} time={Seconds:F1}s throughput={Throughput:F1} msg/s " +
            $"latency p50={Percentile(50):F0}ms p95={Percentile(95):F0}ms p99={Percentile(99):F0}ms max={(LatenciesMs.Length > 0 ? LatenciesMs[^1] : 0):F0}ms errors: {errors}");
    }
}

/// <summary>SMTP load generator built on MailKit, the same client library real devices' stacks resemble.</summary>
internal static class LoadClient
{
    private static byte[]? _attachment;
    public static bool NagleOn;

    public static async Task<LoadResult> RunAsync(LoadSettings s, CancellationToken ct)
    {
        _attachment = s.AttachmentBytes > 0 ? RandomBytes(s.AttachmentBytes) : null;
        var latencies = new ConcurrentBag<double>();
        var errors = new ConcurrentDictionary<string, int>();
        int sent = 0, failed = 0;
        var sw = Stopwatch.StartNew();

        if (s.RatePerSecond > 0)
        {
            // Open loop: one new connection per message at a fixed rate, like scanners and
            // line-of-business apps that connect, send and disconnect.
            var gate = new SemaphoreSlim(s.Connections);
            var tasks = new List<Task>();
            var interval = TimeSpan.FromSeconds(1 / s.RatePerSecond);
            var next = sw.Elapsed;
            var n = 0;
            while (sw.Elapsed.TotalSeconds < s.DurationSeconds && !ct.IsCancellationRequested)
            {
                var delay = next - sw.Elapsed;
                if (delay > TimeSpan.Zero) await Task.Delay(delay, ct).ConfigureAwait(false);
                next += interval;
                var index = n++;
                if (!await gate.WaitAsync(0, ct))
                {
                    errors.AddOrUpdate("client backlog (all connections busy)", 1, (_, v) => v + 1);
                    Interlocked.Increment(ref failed);
                    continue;
                }
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        using var client = await ConnectAsync(s, ct);
                        var t = Stopwatch.StartNew();
                        await client.SendAsync(new MailKit.SendRequest(BuildMessage(s, index)), ct);
                        latencies.Add(t.Elapsed.TotalMilliseconds);
                        Interlocked.Increment(ref sent);
                        await client.DisconnectAsync(true, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        errors.AddOrUpdate(Describe(ex), 1, (_, v) => v + 1);
                        Interlocked.Increment(ref failed);
                    }
                    finally { gate.Release(); }
                }, ct));
                if (tasks.Count > 2000) { tasks.RemoveAll(t => t.IsCompleted); }
            }
            await Task.WhenAll(tasks);
        }
        else
        {
            // Closed loop: N parallel connections, each sending M messages as fast as accepted.
            var tasks = Enumerable.Range(0, s.Connections).Select(c => Task.Run(async () =>
            {
                SmtpClient? client = null;
                try
                {
                    for (var m = 0; m < s.MessagesPerConnection && !ct.IsCancellationRequested; m++)
                    {
                        try
                        {
                            var t = Stopwatch.StartNew();
                            if (client is null || s.ReconnectPerMessage)
                            {
                                client?.Dispose();
                                client = await ConnectAsync(s, ct);
                            }
                            await client.SendAsync(new MailKit.SendRequest(BuildMessage(s, c * 100_000 + m)), ct);
                            if (s.ReconnectPerMessage) await client.DisconnectAsync(true, ct);
                            latencies.Add(t.Elapsed.TotalMilliseconds);
                            Interlocked.Increment(ref sent);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            errors.AddOrUpdate(Describe(ex), 1, (_, v) => v + 1);
                            Interlocked.Increment(ref failed);
                            client?.Dispose();
                            client = null;
                        }
                    }
                    if (client is { IsConnected: true }) await client.DisconnectAsync(true, ct);
                }
                finally { client?.Dispose(); }
            }, ct)).ToArray();
            await Task.WhenAll(tasks);
        }

        sw.Stop();
        var sorted = latencies.ToArray();
        Array.Sort(sorted);
        return new LoadResult(sent, failed, sw.Elapsed.TotalSeconds, sorted, new Dictionary<string, int>(errors));
    }

    private static async Task<SmtpClient> ConnectAsync(LoadSettings s, CancellationToken ct)
    {
        var client = new SmtpClient
        {
            ServerCertificateValidationCallback = (_, _, _, _) => true,
            Timeout = 120_000,
        };
        // Own socket with Nagle off: MailKit writes a message in several small segments, and with
        // Nagle on every message waits out the peer's delayed ACK (~40 ms) — a client artefact
        // that would otherwise dominate the latency figures.
        var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp)
        { NoDelay = !NagleOn };
        await socket.ConnectAsync(s.Host, s.Port, ct);
        await client.ConnectAsync(socket, s.Host, s.Port, s.StartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None, ct);
        return client;
    }

    private static MimeMessage BuildMessage(LoadSettings s, int index)
    {
        var msg = new MimeMessage();
        msg.From.Add(MailboxAddress.Parse($"sender{index % Math.Max(1, s.Senders)}@contoso.example"));
        for (var r = 0; r < Math.Max(1, s.Recipients); r++)
            msg.To.Add(MailboxAddress.Parse($"rcpt{r}@fabrikam.example"));
        msg.Subject = $"Perf {index}";
        var body = new TextPart("plain") { Text = new string('x', Math.Max(16, s.BodyBytes)) };
        if (_attachment is null)
        {
            msg.Body = body;
            return msg;
        }
        var multipart = new Multipart("mixed") { body };
        for (var a = 0; a < Math.Max(1, s.AttachmentCount); a++)
        {
            multipart.Add(new MimePart("application", "octet-stream")
            {
                Content = new MimeContent(new MemoryStream(_attachment, writable: false)),
                ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
                ContentTransferEncoding = ContentEncoding.Base64,
                FileName = $"file{a}.bin",
            });
        }
        msg.Body = multipart;
        return msg;
    }

    private static byte[] RandomBytes(int n)
    {
        var b = new byte[n];
        new Random(42).NextBytes(b);
        return b;
    }

    private static string Describe(Exception ex) => ex switch
    {
        SmtpCommandException sce => $"SMTP {(int)sce.StatusCode} {sce.Message.Split('\n')[0]}",
        SmtpProtocolException spe => $"protocol: {spe.Message.Split('\n')[0]}",
        _ => $"{ex.GetType().Name}: {ex.Message.Split('\n')[0]}",
    };
}
