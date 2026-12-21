using System.Collections.Concurrent;
using GraphMailer.Service.Infrastructure.Metrics;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;
using NSubstitute;

namespace GraphMailer.Tests.Integration.Smtp;

/// <summary>
/// Verifies the SMTP session statistics introduced with metrics.db schema v2:
/// session outcome/stage aggregation (incl. clients that disconnect without QUIT —
/// the "monitoring probe" pattern), rejection counters, the reception context on
/// received-mail events, and the end-of-session summary log line.
/// </summary>
[Collection("SmtpIntegration")]
public class SmtpSessionTrackingTests
{
    // -------------------------------------------------------------------------
    // Session outcomes
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Session_ClientQuits_RecordsCleanOutcomeWithQuitStage()
    {
        await using var host = await SmtpTestHost.StartAsync();
        var sessions = CaptureSessions(host);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        await client.SendAsync(new SmtpSendRequest(BuildMessage()));
        await client.DisconnectAsync(quit: true);

        var session = await WaitForSessionAsync(sessions, s => s.Outcome == SessionOutcome.Clean);
        session.LastStage.Should().Be(SessionStages.Quit);
        session.ListenerPort.Should().Be(host.Port);
        session.ClientIp.Should().Be("127.0.0.1");
        session.Tls.Should().BeFalse();
    }

    [Fact]
    public async Task Session_ClientDropsAfterAuth_RecordsAbortedWithAuthStage()
    {
        // The customer-observed monitoring pattern: connect → EHLO → AUTH → hard drop.
        // In the plain log this is nearly invisible; the session statistics must make
        // it countable (outcome=aborted, last stage=auth, authenticated).
        await using var host = await SmtpTestHost.StartAsync(users: [("monitor", "check123")]);
        var sessions = CaptureSessions(host);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        await client.AuthenticateAsync("monitor", "check123");
        await client.DisconnectAsync(quit: false);   // drop without QUIT

        var session = await WaitForSessionAsync(sessions,
            s => s.Outcome == SessionOutcome.Aborted && s.LastStage == SessionStages.Auth);
        session.Authenticated.Should().BeTrue();
        session.ListenerPort.Should().Be(host.Port);
    }

    [Fact]
    public async Task Session_OverStartTls_RecordsTlsFlag()
    {
        await using var host = await SmtpTestHost.StartAsync(mode: "StartTls");
        var sessions = CaptureSessions(host);

        using var client = new SmtpClient();
        client.ServerCertificateValidationCallback = (_, _, _, _) => true;
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.StartTls);
        await client.SendAsync(new SmtpSendRequest(BuildMessage()));
        await client.DisconnectAsync(quit: true);

        var session = await WaitForSessionAsync(sessions, s => s.Outcome == SessionOutcome.Clean);
        session.Tls.Should().BeTrue("the session upgraded to TLS via STARTTLS");
    }

    // -------------------------------------------------------------------------
    // Rejection counters
    // -------------------------------------------------------------------------

    [Fact]
    public async Task BlacklistedIp_RecordsIpBlacklistRejection()
    {
        await using var host = await SmtpTestHost.StartAsync(ipBlacklist: ["127.0.0.1"], connectionGate: false);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        var act = () => client.SendAsync(new SmtpSendRequest(BuildMessage()));
        await act.Should().ThrowAsync<SmtpCommandException>();

        await host.Metrics.Received(1).RecordRejectionAsync(
            RejectionReasons.IpBlacklist, "127.0.0.1", host.Port, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NotWhitelistedIp_RecordsIpNotWhitelistedRejection()
    {
        await using var host = await SmtpTestHost.StartAsync(ipWhitelist: ["10.99.0.0/16"], connectionGate: false);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        var act = () => client.SendAsync(new SmtpSendRequest(BuildMessage()));
        await act.Should().ThrowAsync<SmtpCommandException>();

        await host.Metrics.Received(1).RecordRejectionAsync(
            RejectionReasons.IpNotWhitelisted, "127.0.0.1", host.Port, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FailedAuth_RecordsAuthFailedRejection()
    {
        await using var host = await SmtpTestHost.StartAsync(users: [("testuser", "testpass")]);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        await Assert.ThrowsAnyAsync<Exception>(
            () => client.AuthenticateAsync("testuser", "wrongpass"));

        await host.Metrics.Received().RecordRejectionAsync(
            RejectionReasons.AuthFailed, "127.0.0.1", host.Port, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BlockedRecipient_RecordsBlockedRecipientRejection()
    {
        await using var host = await SmtpTestHost.StartAsync(blockedRecipients: ["recipient@example.com"]);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        var act = () => client.SendAsync(new SmtpSendRequest(BuildMessage(to: "recipient@example.com")));
        await act.Should().ThrowAsync<SmtpCommandException>();

        await host.Metrics.Received(1).RecordRejectionAsync(
            RejectionReasons.BlockedRecipient, "127.0.0.1", host.Port, Arg.Any<CancellationToken>());
    }

    // -------------------------------------------------------------------------
    // Reception context on received-mail events
    // -------------------------------------------------------------------------

    [Fact]
    public async Task ReceivedMail_RecordsListenerAuthAndTlsContext()
    {
        await using var host = await SmtpTestHost.StartAsync(users: [("relayuser", "secret1")]);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        await client.AuthenticateAsync("relayuser", "secret1");
        await client.SendAsync(new SmtpSendRequest(BuildMessage()));
        await client.DisconnectAsync(quit: true);

        await host.Metrics.Received(1).RecordEmailReceivedAsync(
            Arg.Is<ReceivedEmailEvent>(e =>
                e != null &&
                e.ListenerPort == host.Port &&
                e.ClientIp == "127.0.0.1" &&
                e.Authenticated &&
                e.AuthUser == "relayuser" &&
                !e.Tls),
            Arg.Any<CancellationToken>());
    }

    // -------------------------------------------------------------------------
    // Session summary log line
    // -------------------------------------------------------------------------

    [Fact]
    public async Task AbortedSession_LogsSummaryWithOutcomeAndStage()
    {
        // The summary line is the operator's only in-log signal that a client
        // disconnected without QUIT (monitoring probes) — level + key facts only.
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(
            users: [("monitor", "check123")], loggerProvider: logs);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        await client.AuthenticateAsync("monitor", "check123");
        await client.DisconnectAsync(quit: false);

        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Level == LogLevel.Information &&
            e.Message.Contains("Session ended") &&
            e.Message.Contains("outcome=aborted") &&
            e.Message.Contains("last stage=auth")));
    }

    [Fact]
    public async Task Session_EveryLineCarriesTheSessionIdAndTheSummaryListsTheQueuedMessage()
    {
        // Several connections from one program interleave in the log; the session id keeps them
        // apart, and the summary's messages= ties the session to the Queued/Delivered lines.
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(loggerProvider: logs);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        await client.SendAsync(new SmtpSendRequest(BuildMessage()));
        await client.DisconnectAsync(quit: true);

        // The host's readiness check opens a session of its own: find this one by its message.
        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Message.Contains("Session ended") && !e.Message.Contains("messages=none")));

        var queued = logs.Entries.Single(e => e.Message.StartsWith("[MailQueue] Queued ", StringComparison.Ordinal));
        var queueId = queued.Message["[MailQueue] Queued ".Length..].Split(' ')[0];
        var summary = logs.Entries.Single(e => e.Message.Contains("Session ended") && e.Session == queued.Session);

        queued.Session.Should().MatchRegex("^ \\(session [0-9a-f]{8}\\)$");
        logs.Entries.Where(e => e.Message.StartsWith("[SmtpRelay] Connection accepted", StringComparison.Ordinal)
                                && e.Session == queued.Session)
            .Should().ContainSingle();
        summary.Message.Should().Contain($"messages={queueId},");
    }

    [Fact]
    public async Task Session_NothingQueued_SummarySaysMessagesNone()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(loggerProvider: logs);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        await client.DisconnectAsync(quit: true);

        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Message.Contains("Session ended") && e.Message.Contains("messages=none,")));
    }

    [Fact]
    public async Task Session_LogsSummaryWithClientAnnouncedHeloName()
    {
        // The HELO/EHLO name is often the only way to tell apart several clients
        // behind the same source IP (NAT, load balancer, app server).
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(loggerProvider: logs);

        using var client = new SmtpClient { LocalDomain = "legacy-app.example.local" };
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        await client.SendAsync(new SmtpSendRequest(BuildMessage()));
        await client.DisconnectAsync(quit: true);

        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Level == LogLevel.Information &&
            e.Message.Contains("Session ended") &&
            e.Message.Contains("helo=legacy-app.example.local")));
    }

    [Fact]
    public async Task Session_ClientNeverGreets_LogsSummaryWithHeloNone()
    {
        // A client that quits without ever greeting — the summary must stay readable
        // instead of showing an empty helo= field.
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(loggerProvider: logs);

        using (var tcp = new System.Net.Sockets.TcpClient())
        {
            await tcp.ConnectAsync("127.0.0.1", host.Port);
            await using var stream = tcp.GetStream();
            using var reader = new StreamReader(stream);
            await reader.ReadLineAsync();                       // 220 banner
            var quit = "QUIT\r\n"u8.ToArray();
            await stream.WriteAsync(quit);
            await reader.ReadLineAsync();                       // 221 bye
        }

        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Level == LogLevel.Information &&
            e.Message.Contains("Session ended") &&
            e.Message.Contains("helo=(none)")));
    }

    // -------------------------------------------------------------------------
    // Several messages per session, timeouts
    // -------------------------------------------------------------------------

    [Fact]
    public async Task OneSession_TwoMessagesToDifferentRecipients_BothQueued()
    {
        // A client may hand over several messages on one connection (MAIL, RCPT…, DATA,
        // MAIL, RCPT…, DATA). Each transaction must be queued on its own.
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(loggerProvider: logs);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        await client.SendAsync(new SmtpSendRequest(BuildMessage(to: "first@example.com")));
        var second = BuildMessage(to: "second@example.com");
        second.To.Add(MailboxAddress.Parse("third@example.com"));
        await client.SendAsync(new SmtpSendRequest(second));
        await client.DisconnectAsync(quit: true);

        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Message.Contains("Session ended") &&
            e.Message.Contains("MAIL,RCPT,DATA,MAIL,RCPT,RCPT,DATA,QUIT")));
        Directory.GetFiles(host.QueueDirectory, "*.eml").Should().HaveCount(2);
    }

    [Fact]
    public async Task OneSession_RsetBetweenTransactions_NextMessageQueued()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(loggerProvider: logs);

        await using (var smtp = await RawSmtp.ConnectAsync(host.Port))
        {
            await smtp.SendAsync("HELO client.example", "250");
            await smtp.SendAsync("MAIL FROM:<sender@example.com>", "250");
            await smtp.SendAsync("RSET", "250");
            await smtp.SendAsync("MAIL FROM:<sender@example.com>", "250");
            await smtp.SendAsync("RCPT TO:<rcpt@example.com>", "250");
            await smtp.SendAsync("DATA", "354");
            await smtp.SendAsync("Subject: after RSET\r\n\r\nbody\r\n.", "250");
            await smtp.SendAsync("QUIT", "221");
        }

        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Message.Contains("Session ended") && e.Message.Contains("outcome=clean")));
        Directory.GetFiles(host.QueueDirectory, "*.eml").Should().HaveCount(1);
    }

    [Fact]
    public async Task IdleClient_IsClosedAfterIdleTimeout_AndLoggedWithReason()
    {
        // The pattern seen at a customer: the client opens the connection for its next message,
        // sends HELO and MAIL FROM, and then waits. The server must close it after the idle
        // timeout and say so in the Information log.
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(
            loggerProvider: logs, idleTimeoutSeconds: 2, sessionTimeoutSeconds: 30);

        await using (var smtp = await RawSmtp.ConnectAsync(host.Port))
        {
            await smtp.SendAsync("HELO client.example", "250");
            await smtp.SendAsync("MAIL FROM:<sender@example.com>", "250");
            var reply = await smtp.ReadLineAsync(TimeSpan.FromSeconds(10));
            reply.Should().Be("421 4.4.2 test.local Timeout: no command for 2 seconds, closing connection",
                "a server that closes on its own answers 421 (RFC 5321), so the client retries");
            (await smtp.ReadLineAsync(TimeSpan.FromSeconds(5))).Should().BeEmpty("the server closed the connection");
        }

        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Level == LogLevel.Information &&
            e.Message.Contains("Session ended") &&
            e.Message.Contains("outcome=cancelled") &&
            e.Message.Contains("commands=HELO,MAIL,") &&
            e.Message.Contains("reason=idle timeout") &&
            e.Message.Contains("2 s")));
    }

    [Fact]
    public async Task LongSession_IsEndedAtSessionTimeout_AndLoggedWithReason()
    {
        // Before 1.6.1 every session ended after the library's fixed two minutes, and the
        // cancellation was logged at Debug only — invisible in a normal log.
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(
            loggerProvider: logs, idleTimeoutSeconds: 30, sessionTimeoutSeconds: 2);

        await using (var smtp = await RawSmtp.ConnectAsync(host.Port))
        {
            await smtp.SendAsync("HELO client.example", "250");
            await smtp.SendAsync("MAIL FROM:<sender@example.com>", "250");
            (await smtp.ReadLineAsync(TimeSpan.FromSeconds(10))).Should().Be(
                "421 4.4.2 test.local Session time limit of 2 seconds reached, closing connection",
                "before 1.6.1 the library closed without any reply");

            await WaitUntilAsync(() => logs.Entries.Any(e =>
                e.Level == LogLevel.Information &&
                e.Message.Contains("Session ended") &&
                e.Message.Contains("outcome=cancelled") &&
                e.Message.Contains("commands=HELO,MAIL,") &&
                e.Message.Contains("reason=session time limit of 2 s")), timeoutMs: 10_000);
        }
    }

    [Fact]
    public async Task UnparsableRcpt_ThenTimeout_SummaryNamesTheErrorReply()
    {
        // A RCPT TO the library cannot parse is refused with 501 before any filter sees it, so it
        // left no trace in the log. A client that ignores the 501 and waits looks exactly like
        // the customer case — the summary must show both the timeout and the refused command.
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(
            loggerProvider: logs, idleTimeoutSeconds: 2, sessionTimeoutSeconds: 30);

        await using (var smtp = await RawSmtp.ConnectAsync(host.Port))
        {
            await smtp.SendAsync("HELO client.example", "250");
            await smtp.SendAsync("MAIL FROM:<sender@example.com>", "250");
            await smtp.SendAsync("RCPT TO:<a@example.com; b@example.com>", "5");
            await smtp.ReadLineAsync(TimeSpan.FromSeconds(10));   // the idle timeout closes it
        }

        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Level == LogLevel.Information &&
            e.Message.Contains("Session ended") &&
            e.Message.Contains("reason=idle timeout") &&
            e.Message.Contains("last error sent: 5")));
    }


    [Fact]
    public async Task SessionLimitDuringUpload_ClosesConnection_NoMessageQueued()
    {
        // A client still sending the message when the session limit is reached cannot read a
        // reply, so the connection is closed without one — and the half-received message must
        // not be queued.
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(
            loggerProvider: logs, idleTimeoutSeconds: 30, sessionTimeoutSeconds: 2);

        await using (var smtp = await RawSmtp.ConnectAsync(host.Port))
        {
            await smtp.SendAsync("HELO client.example", "250");
            await smtp.SendAsync("MAIL FROM:<sender@example.com>", "250");
            await smtp.SendAsync("RCPT TO:<rcpt@example.com>", "250");
            await smtp.SendAsync("DATA", "354");
            await smtp.WriteLineAsync("Subject: slow upload");

            (await smtp.ReadLineAsync(TimeSpan.FromSeconds(10))).Should().BeEmpty(
                "the server closes the connection at the limit");
        }

        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Level == LogLevel.Information &&
            e.Message.Contains("Session ended") &&
            e.Message.Contains("outcome=cancelled") &&
            e.Message.Contains("reason=session time limit of 2 s")), timeoutMs: 10_000);
        (Directory.Exists(host.QueueDirectory) ? Directory.GetFiles(host.QueueDirectory, "*.eml") : [])
            .Should().BeEmpty();
    }

    [Fact]
    public async Task IdleAfterStartTls_ClientGets421OverTls()
    {
        // After STARTTLS the reply has to go through the TLS layer. A client that reads it as
        // 421 (not as a broken connection) is what makes it retry the message.
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(
            mode: "StartTls", loggerProvider: logs, idleTimeoutSeconds: 2, sessionTimeoutSeconds: 30);

        // Read without sending: a client that writes into the closed connection may get a reset
        // instead (Windows drops the received reply then), which is not what is tested here.
        await using (var tls = await TlsLines.StartTlsAsync(host.Port))
        {
            (await tls.ReadLineAsync(TimeSpan.FromSeconds(10))).Should().Be(
                "421 4.4.2 test.local Timeout: no command for 2 seconds, closing connection");
        }

        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Level == LogLevel.Information &&
            e.Message.Contains("Session ended") &&
            e.Message.Contains("outcome=cancelled") &&
            e.Message.Contains("tls=yes") &&
            e.Message.Contains("reason=idle timeout")), timeoutMs: 10_000);
    }

    [Fact]
    public async Task ImplicitTls_IdleAfterHandshake_ClientGets421()
    {
        // On an implicit-TLS listener the idle clock starts with the first command, after the
        // handshake; from then on the 421 reply is sent encrypted like on any other listener.
        await using var host = await SmtpTestHost.StartAsync(
            mode: "Tls", idleTimeoutSeconds: 2, sessionTimeoutSeconds: 30);

        await using var tls = await TlsLines.ImplicitAsync(host.Port);
        (await tls.ReadLineAsync(TimeSpan.FromSeconds(10))).Should().Be(
            "421 4.4.2 test.local Timeout: no command for 2 seconds, closing connection");
    }

    [Fact]
    public async Task ImplicitTls_NoHandshake_ClosedAtSessionLimitWithoutPlainText()
    {
        // Before the handshake nothing readable can be sent: the idle limit does not apply, the
        // session limit closes the connection without a reply.
        var logs = new CapturingLoggerProvider();
        await using var host = await SmtpTestHost.StartAsync(
            mode: "Tls", loggerProvider: logs, idleTimeoutSeconds: 30, sessionTimeoutSeconds: 2);

        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync("127.0.0.1", host.Port);
        var stream = tcp.GetStream();
        var buffer = new byte[256];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var read = await stream.ReadAsync(buffer, cts.Token);

        read.Should().Be(0, "the server closes the connection without sending plain text");
        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.Message.Contains("Session") &&
            e.Message.Contains("session time limit of 2 s")), timeoutMs: 10_000);
    }

    [Fact]
    public async Task ActiveSession_WithinSessionTimeout_StaysOpen()
    {
        // Counterpart of the test above: with a 4 s limit, a session still in use after 3 s
        // keeps working — the limit is the configured one, not shorter.
        await using var host = await SmtpTestHost.StartAsync(idleTimeoutSeconds: 30, sessionTimeoutSeconds: 4);

        await using var smtp = await RawSmtp.ConnectAsync(host.Port);
        await smtp.SendAsync("HELO client.example", "250");
        await Task.Delay(TimeSpan.FromSeconds(3));
        await smtp.SendAsync("NOOP", "250");
        await smtp.SendAsync("QUIT", "221");
    }

    [Fact]
    public async Task Data_ContentThatIsNoMailMessage_IsRejectedWith554AndNotQueued()
    {
        // Content MimeKit cannot load can never be delivered through Graph. Accepting it with 250
        // would only produce a non-delivery report a day later; 554 tells the sending program now.
        await using var host = await SmtpTestHost.StartAsync();

        await using var smtp = await RawSmtp.ConnectAsync(host.Port);
        await smtp.SendAsync("HELO client.example", "250");
        await smtp.SendAsync("MAIL FROM:<sender@example.com>", "250");
        await smtp.SendAsync("RCPT TO:<rcpt@example.com>", "250");
        await smtp.SendAsync("DATA", "354");
        await smtp.WriteLineAsync("This is not a mail message");
        await smtp.WriteLineAsync("");
        await smtp.WriteLineAsync("body");
        await smtp.SendAsync(".", "554");
        await smtp.SendAsync("QUIT", "221");

        Directory.GetFiles(host.QueueDirectory).Should().BeEmpty("a refused message must leave nothing in the queue");
    }

    [Fact]
    public async Task MailFrom_LessFreeDiskSpaceThanTheReserve_IsRefusedWith452AndClientCanRetry()
    {
        // A reserve no build disk can meet. 452 is temporary: the client keeps the message and
        // tries again later, instead of the queue filling the disk until nothing can be written.
        await using var host = await SmtpTestHost.StartAsync(minFreeDiskSpaceMb: int.MaxValue);

        await using var smtp = await RawSmtp.ConnectAsync(host.Port);
        await smtp.SendAsync("HELO client.example", "250");
        await smtp.SendAsync("MAIL FROM:<sender@example.com>", "452");
        await smtp.SendAsync("QUIT", "221");

        (Directory.Exists(host.QueueDirectory) ? Directory.GetFiles(host.QueueDirectory) : [])
            .Should().BeEmpty();
    }

    /// <summary>Minimal line-based SMTP client for sessions MailKit cannot produce (stalls, RSET).</summary>
    /// <summary>A line-based SMTP client over TLS (STARTTLS or implicit), for reading the server's
    /// own replies without sending a command first.</summary>
    private sealed class TlsLines : IAsyncDisposable
    {
        private readonly System.Net.Sockets.TcpClient _tcp;
        private readonly System.Net.Security.SslStream _ssl;
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;

        private TlsLines(System.Net.Sockets.TcpClient tcp, System.Net.Security.SslStream ssl)
        {
            _tcp = tcp;
            _ssl = ssl;
            _reader = new StreamReader(ssl, System.Text.Encoding.ASCII);
            _writer = new StreamWriter(ssl, System.Text.Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        }

        private static async Task<System.Net.Security.SslStream> HandshakeAsync(Stream inner)
        {
            var ssl = new System.Net.Security.SslStream(inner, leaveInnerStreamOpen: false, (_, _, _, _) => true);
            await ssl.AuthenticateAsClientAsync("localhost");
            return ssl;
        }

        /// <summary>Connects in plain text, takes STARTTLS, and sends EHLO over TLS.</summary>
        public static async Task<TlsLines> StartTlsAsync(int port)
        {
            var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync("127.0.0.1", port);
            var plain = tcp.GetStream();
            using var reader = new StreamReader(plain, System.Text.Encoding.ASCII, false, 1, leaveOpen: true);
            await ReadReplyAsync(reader, "220");
            await plain.WriteAsync(System.Text.Encoding.ASCII.GetBytes("EHLO client.example\r\nSTARTTLS\r\n"));
            await ReadReplyAsync(reader, "250");
            await ReadReplyAsync(reader, "220");
            var lines = new TlsLines(tcp, await HandshakeAsync(plain));
            await lines._writer.WriteLineAsync("EHLO client.example");
            await ReadReplyAsync(lines._reader, "250");
            return lines;
        }

        /// <summary>Connects with TLS from the start, reads the greeting and sends EHLO.</summary>
        public static async Task<TlsLines> ImplicitAsync(int port)
        {
            var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync("127.0.0.1", port);
            var lines = new TlsLines(tcp, await HandshakeAsync(tcp.GetStream()));
            await ReadReplyAsync(lines._reader, "220");
            await lines._writer.WriteLineAsync("EHLO client.example");
            await ReadReplyAsync(lines._reader, "250");
            return lines;
        }

        /// <summary>Reads a (possibly multi-line) reply and checks its code.</summary>
        private static async Task ReadReplyAsync(StreamReader reader, string code)
        {
            while (true)
            {
                var line = await reader.ReadLineAsync() ?? throw new IOException("connection closed");
                line.Should().StartWith(code);
                if (line.Length < 4 || line[3] != '-')
                    return;
            }
        }

        public async Task<string?> ReadLineAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            return await _reader.ReadLineAsync(cts.Token);
        }

        public ValueTask DisposeAsync()
        {
            try { _writer.Dispose(); } catch (IOException) { /* connection already closed */ }
            _reader.Dispose();
            _ssl.Dispose();
            _tcp.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RawSmtp : IAsyncDisposable
    {
        private readonly System.Net.Sockets.TcpClient _tcp;
        private readonly Stream _stream;
        private readonly StreamReader _reader;

        private RawSmtp(System.Net.Sockets.TcpClient tcp)
        {
            _tcp = tcp;
            _stream = tcp.GetStream();
            _reader = new StreamReader(_stream);
        }

        public static async Task<RawSmtp> ConnectAsync(int port)
        {
            var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync("127.0.0.1", port);
            var smtp = new RawSmtp(tcp);
            (await smtp.ReadReplyAsync(TimeSpan.FromSeconds(5))).Should().StartWith("220");
            return smtp;
        }

        /// <summary>Sends one line and asserts the reply code.</summary>
        public async Task SendAsync(string line, string expectedCode)
        {
            await _stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(line + "\r\n"));
            var reply = await ReadReplyAsync(TimeSpan.FromSeconds(5));
            reply.Should().StartWith(expectedCode, $"reply to '{line.Split('\r')[0]}'");
        }

        /// <summary>Sends one line without waiting for a reply (message content).</summary>
        public async Task WriteLineAsync(string line) =>
            await _stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(line + "\r\n"));

        /// <summary>Reads the next reply; empty when the server closed the connection.</summary>
        public async Task<string> ReadLineAsync(TimeSpan timeout)
        {
            try { return await ReadReplyAsync(timeout); }
            catch (IOException) { return ""; }   // reset by the server counts as closed
        }

        /// <summary>Reads a full (possibly multi-line) reply and returns its last line.</summary>
        private async Task<string> ReadReplyAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            while (true)
            {
                var line = await _reader.ReadLineAsync(cts.Token) ?? "";
                if (line.Length < 4 || line[3] != '-')
                    return line;
            }
        }

        public async ValueTask DisposeAsync()
        {
            _reader.Dispose();
            await _stream.DisposeAsync();
            _tcp.Dispose();
        }
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static MimeMessage BuildMessage(string from = "sender@example.com", string to = "rcpt@example.com")
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(from));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = "Session tracking test";
        message.Body = new TextPart("plain") { Text = "Hello" };
        return message;
    }

    /// <summary>
    /// Collects every SmtpSessionRecord the host reports. The host's startup
    /// readiness probe (TcpClient connect + drop) also produces a session — tests
    /// must filter by outcome/stage instead of asserting counts.
    /// </summary>
    private static ConcurrentQueue<SmtpSessionRecord> CaptureSessions(SmtpTestHost host)
    {
        var sessions = new ConcurrentQueue<SmtpSessionRecord>();
        host.Metrics
            .When(m => m.RecordSmtpSessionAsync(Arg.Any<SmtpSessionRecord>(), Arg.Any<CancellationToken>()))
            // NSubstitute 6 annotates CallInfo.Arg<T>() as possibly null; the parameter it
            // stands for is non-nullable, so the record is always there.
            .Do(ci => sessions.Enqueue(ci.Arg<SmtpSessionRecord>()!));
        return sessions;
    }

    /// <summary>Session records are written when the server observes the disconnect — poll briefly.</summary>
    private static async Task<SmtpSessionRecord> WaitForSessionAsync(
        ConcurrentQueue<SmtpSessionRecord> sessions,
        Func<SmtpSessionRecord, bool> match,
        int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var found = sessions.FirstOrDefault(match);
            if (found is not null) return found;
            await Task.Delay(50);
        }
        throw new TimeoutException(
            $"Expected session record did not arrive within {timeoutMs} ms. " +
            $"Captured: [{string.Join("; ", sessions.Select(s => $"{s.Outcome}/{s.LastStage}"))}]");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        condition().Should().BeTrue($"expected condition within {timeoutMs} ms");
    }

    /// <summary>Captures all host log output for asserting the session summary line.</summary>
    private sealed class CapturingLoggerProvider : ILoggerProvider, ISupportExternalScope
    {
        /// <param name="Session">The SMTP session suffix from the logging scope, or null.</param>
        public record Entry(LogLevel Level, string Message, string? Session = null);

        private readonly ConcurrentQueue<Entry> _entries = new();
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public IReadOnlyCollection<Entry> Entries => _entries;

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(_entries, () => _scopes);

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

        public void Dispose() { }

        private sealed class CapturingLogger(ConcurrentQueue<Entry> entries, Func<IExternalScopeProvider> scopes) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => scopes().Push(state);
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter)
            {
                string? session = null;
                scopes().ForEachScope((scope, _) =>
                {
                    if (scope is IEnumerable<KeyValuePair<string, object>> pairs)
                        foreach (var (key, value) in pairs)
                            if (key == GraphMailer.Service.Infrastructure.Smtp.SmtpSessionLog.Property)
                                session = value as string;
                }, (object?)null);
                entries.Enqueue(new Entry(logLevel, formatter(state, exception), session));
            }
        }
    }
}
