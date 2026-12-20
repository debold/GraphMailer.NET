// THROWAWAY: protocol-level fuzzing of the SMTP listener (SmtpServer library + GraphMailer filters/store).
using System.Net.Sockets;
using System.Text;
using GraphMailer.Tests.Integration.Smtp;
using Xunit.Abstractions;

namespace GraphMailer.Tests.Integration.Experiments;

[Collection("SmtpIntegration")]
public sealed class SmtpFuzzExperiments(ITestOutputHelper output)
{
    private static readonly string[] Cmds =
    [
        "EHLO x", "HELO x", "MAIL FROM:<a@x.test>", "RCPT TO:<b@y.test>", "DATA", "RSET", "NOOP", "QUIT", "STARTTLS", "AUTH PLAIN",
        "AUTH LOGIN", "VRFY a", "EXPN a", "HELP", "BDAT 10 LAST", "MAIL FROM:<>", "RCPT TO:<>", "MAIL FROM:<a@x.test> SIZE=99999999999999999999",
        "MAIL FROM:<a@x.test> BODY=8BITMIME SMTPUTF8", "RCPT TO:<\"q\\\"x\"@[IPv6:::1]>", "RCPT TO:<@route,@r2:b@y.test>", "MAIL FROM:a@x.test",
        "RCPT TO:<" + new string('a', 3000) + "@y.test>", "EHLO " + new string('x', 70000), ".", "..", "\0\0\0", "\u00ff\u00fe", "MAIL FROM:<ä@ü.test>",
        "AUTH PLAIN AGFhYQBi", "AUTH PLAIN ====", "AUTH LOGIN %%%", "RCPT TO:<b@y.test> NOTIFY=SUCCESS,FAILURE ORCPT=rfc822;x", "DATA\r\n.\r\n",
    ];

    [Fact]
    public async Task Fuzz()
    {
        await using var host = await SmtpTestHost.StartAsync();
        var rnd = new Random(1220);
        var sessions = int.TryParse(Environment.GetEnvironmentVariable("SMTPFUZZ_N"), out var n) ? n : 1500;
        var replies = new Dictionary<string, int>();
        var errors = new Dictionary<string, int>();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        async Task OneSession(int seed)
        {
            var r = new Random(seed);
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync("127.0.0.1", host.Port);
                using var s = tcp.GetStream();
                s.ReadTimeout = 3000;
                var buf = new byte[8192];
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await s.ReadAsync(buf, cts.Token);
                var steps = r.Next(1, 15);
                for (var i = 0; i < steps; i++)
                {
                    var line = r.Next(10) switch
                    {
                        0 => Convert.ToBase64String(Enumerable.Range(0, r.Next(1, 200)).Select(_ => (byte)r.Next(256)).ToArray()),
                        1 => Encoding.Latin1.GetString(Enumerable.Range(0, r.Next(1, 300)).Select(_ => (byte)r.Next(256)).ToArray()),
                        _ => Cmds[r.Next(Cmds.Length)],
                    };
                    var term = r.Next(8) switch { 0 => "\n", 1 => "\r", 2 => "", _ => "\r\n" };
                    await s.WriteAsync(Encoding.Latin1.GetBytes(line + term), cts.Token);
                    if (r.Next(3) == 0) continue; // pipelined, do not wait
                    var read = await s.ReadAsync(buf, cts.Token);
                    if (read == 0) break;
                    var code = Encoding.ASCII.GetString(buf, 0, Math.Min(3, read));
                    lock (replies) replies[code] = replies.GetValueOrDefault(code) + 1;
                }
            }
            catch (Exception ex)
            {
                var key = ex.GetType().Name + (ex is SocketException se ? ":" + se.SocketErrorCode : ex is IOException io && io.InnerException is SocketException se2 ? ":" + se2.SocketErrorCode : "");
                lock (errors) errors[key] = errors.GetValueOrDefault(key) + 1;
            }
        }

        for (var batch = 0; batch < sessions; batch += 25)
            await Task.WhenAll(Enumerable.Range(batch, 25).Select(OneSession));

        // Liveness: after the abuse a well-behaved client must still get a 250.
        using var ok = new MailKit.Net.Smtp.SmtpClient();
        await ok.ConnectAsync("127.0.0.1", host.Port, MailKit.Security.SecureSocketOptions.None);
        var msg = new MimeKit.MimeMessage();
        msg.From.Add(MimeKit.MailboxAddress.Parse("a@x.test")); msg.To.Add(MimeKit.MailboxAddress.Parse("b@y.test")); msg.Body = new MimeKit.TextPart("plain") { Text = "alive" };
        await ok.SendAsync(new MailKit.Net.Smtp.SmtpSendRequest(msg));
        await ok.DisconnectAsync(true);

        output.WriteLine($"{sessions} sessions in {sw.Elapsed.TotalSeconds:0.0}s; queue now holds {Directory.GetFiles(host.QueueDirectory, "*.eml").Length} eml / {Directory.GetFiles(host.QueueDirectory, "*.meta.json").Length} meta / {Directory.GetFiles(host.QueueDirectory, "*.tmp").Length} tmp");
        output.WriteLine("reply codes: " + string.Join(", ", replies.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}")));
        output.WriteLine("client-side errors: " + string.Join(", ", errors.Select(k => $"{k.Key}={k.Value}")));
        output.WriteLine($"process: {System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1048576} MB working set, {System.Diagnostics.Process.GetCurrentProcess().Threads.Count} threads");
    }
}
