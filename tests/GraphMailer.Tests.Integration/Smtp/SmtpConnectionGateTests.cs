using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using GraphMailer.Service.Infrastructure.Metrics;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using NSubstitute;

namespace GraphMailer.Tests.Integration.Smtp;

/// <summary>
/// The IP lists, the automatic block and the connection limits are applied the moment a client
/// connects: a refused client gets one line and no session. These tests talk to a real listener.
/// </summary>
[Collection("SmtpIntegration")]
public class SmtpConnectionGateTests
{
    // =========================================================================
    // IP lists at connect
    // =========================================================================

    [Fact]
    public async Task BlacklistedAddress_IsRefusedWithOneLineBeforeAnySession()
    {
        await using var host = await SmtpTestHost.StartAsync(ipBlacklist: ["127.0.0.1"]);

        using var raw = await Raw.ConnectAsync(host.Port);
        var first = await raw.ReadLineAsync();

        first.Should().StartWith("554 ", "a refused client is told so instead of being greeted");
        (await raw.ReadLineAsync()).Should().BeNull("the server closes the connection after the refusal");
        await host.Metrics.Received().RecordRejectionAsync(
            RejectionReasons.IpBlacklist, "127.0.0.1", host.Port, Arg.Any<CancellationToken>());
        host.Gate!.ActiveConnections.Should().Be(0);
    }

    [Fact]
    public async Task AddressOutsideTheWhitelist_IsRefusedAtConnect()
    {
        await using var host = await SmtpTestHost.StartAsync(ipWhitelist: ["10.99.0.0/16"]);

        using var raw = await Raw.ConnectAsync(host.Port);

        (await raw.ReadLineAsync()).Should().StartWith("554 ");
        await host.Metrics.Received().RecordRejectionAsync(
            RejectionReasons.IpNotWhitelisted, "127.0.0.1", host.Port, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhitelistedAddress_IsGreetedAndCanSend()
    {
        await using var host = await SmtpTestHost.StartAsync(ipWhitelist: ["127.0.0.0/8"]);

        using (var raw = await Raw.ConnectAsync(host.Port))
            (await raw.ReadLineAsync()).Should().StartWith("220 ");

        await SendAsync(host.Port);
        Directory.GetFiles(host.QueueDirectory, "*.eml").Should().ContainSingle();
    }

    [Fact]
    public async Task AddressBlockedAfterFailedSignIns_IsRefusedAtTheNextConnect()
    {
        await using var host = await SmtpTestHost.StartAsync(
            users: [("testuser", "testpass")],
            ipBlockingEnabled: true, ipBlockingThreshold: 3,
            ipBlockingTimeframeSeconds: 60, ipBlockingDurationSeconds: 60);

        // A client may try more than one mechanism per connection, so the block can arrive before
        // the third connection. From then on the connect itself is refused, which is the point.
        for (var i = 0; i < 3 && !host.IpBlocking.IsBlocked("127.0.0.1"); i++)
        {
            using var probe = new SmtpClient();
            await probe.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
            await Assert.ThrowsAnyAsync<Exception>(() => probe.AuthenticateAsync("testuser", "wrongpass"));
        }

        host.IpBlocking.IsBlocked("127.0.0.1").Should().BeTrue();

        using var raw = await Raw.ConnectAsync(host.Port);

        (await raw.ReadLineAsync()).Should().StartWith("554 ");
        await host.Metrics.Received().RecordRejectionAsync(
            RejectionReasons.IpBlocked, "127.0.0.1", host.Port, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ImplicitTlsListener_RefusedAddress_IsClosedWithoutPlainText()
    {
        // Nothing readable can be sent before the TLS handshake, so the connection is only closed.
        await using var host = await SmtpTestHost.StartAsync(mode: "Tls", ipBlacklist: ["127.0.0.1"]);

        using var raw = await Raw.ConnectAsync(host.Port);

        (await raw.ReadLineAsync()).Should().BeNull();
    }

    // =========================================================================
    // Connection limits
    // =========================================================================

    [Fact]
    public async Task PerAddressLimit_FurtherConnectionIsAskedToRetry_AndASlotFreedIsUsableAgain()
    {
        await using var host = await SmtpTestHost.StartAsync(maxConnectionsPerIp: 2);

        var first = await Raw.ConnectAsync(host.Port);
        using var second = await Raw.ConnectAsync(host.Port);
        (await first.ReadLineAsync()).Should().StartWith("220 ");
        (await second.ReadLineAsync()).Should().StartWith("220 ");

        using (var third = await Raw.ConnectAsync(host.Port))
        {
            (await third.ReadLineAsync()).Should().StartWith("421 ", "421 tells a mail client to try again later");
            (await third.ReadLineAsync()).Should().BeNull();
        }
        await host.Metrics.Received().RecordRejectionAsync(
            RejectionReasons.ConnectionLimitPerIp, "127.0.0.1", host.Port, Arg.Any<CancellationToken>());

        // The first client leaves without QUIT — the way a crashed device would.
        first.Dispose();
        await WaitUntilAsync(() => host.Gate!.ActiveConnections == 1);

        using var fourth = await Raw.ConnectAsync(host.Port);
        (await fourth.ReadLineAsync()).Should().StartWith("220 ");
    }

    [Fact]
    public async Task TotalLimit_FurtherConnectionIsAskedToRetry()
    {
        await using var host = await SmtpTestHost.StartAsync(maxConnections: 1, maxConnectionsPerIp: 0);

        using var first = await Raw.ConnectAsync(host.Port);
        (await first.ReadLineAsync()).Should().StartWith("220 ");

        using var second = await Raw.ConnectAsync(host.Port);
        (await second.ReadLineAsync()).Should().StartWith("421 ");
        await host.Metrics.Received().RecordRejectionAsync(
            RejectionReasons.ConnectionLimit, "127.0.0.1", host.Port, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LimitsSwitchedOff_ManyConnectionsAtOnce_AreAllGreeted()
    {
        await using var host = await SmtpTestHost.StartAsync(maxConnections: 0, maxConnectionsPerIp: 0);
        var clients = new List<Raw>();
        try
        {
            for (var i = 0; i < 60; i++)
                clients.Add(await Raw.ConnectAsync(host.Port));

            foreach (var client in clients)
                (await client.ReadLineAsync()).Should().StartWith("220 ");
        }
        finally
        {
            clients.ForEach(c => c.Dispose());
        }
    }

    [Fact]
    public async Task ManySessionsOneAfterAnother_NeverRunIntoTheLimit_AndLeaveNoSlotBehind()
    {
        // Every way a session ends has to give its slot back; otherwise a limit of 2 would be
        // used up after two messages and the listener would refuse everyone.
        await using var host = await SmtpTestHost.StartAsync(maxConnections: 2, maxConnectionsPerIp: 2);

        for (var i = 0; i < 12; i++)
            await SendAsync(host.Port);

        Directory.GetFiles(host.QueueDirectory, "*.eml").Should().HaveCount(12);
        await WaitUntilAsync(() => host.Gate!.ActiveConnections == 0);
    }

    [Fact]
    public async Task SessionEndedByTheIdleTimeout_GivesItsSlotBack()
    {
        await using var host = await SmtpTestHost.StartAsync(maxConnectionsPerIp: 1, idleTimeoutSeconds: 1);

        using var idle = await Raw.ConnectAsync(host.Port);
        (await idle.ReadLineAsync()).Should().StartWith("220 ");

        await WaitUntilAsync(() => host.Gate!.ActiveConnections == 0, seconds: 15);

        using var next = await Raw.ConnectAsync(host.Port);
        (await next.ReadLineAsync()).Should().StartWith("220 ");
    }

    // =========================================================================
    // STARTTLS required
    // =========================================================================

    [Fact]
    public async Task StartTlsRequired_MailWithoutStartTls_IsRefusedWith530()
    {
        await using var host = await SmtpTestHost.StartAsync(mode: "StartTls", requireTls: true);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        var act = () => client.SendAsync(new SmtpSendRequest(BuildMessage()));

        // MailKit reports a 530 reply as "not authenticated"; the text is the server's.
        var refused = (await act.Should().ThrowAsync<MailKit.ServiceNotAuthenticatedException>()).Which;
        refused.Message.Should().Contain("5.7.0").And.Contain("STARTTLS");
        QueuedMails(host).Should().BeEmpty();
        await host.Metrics.Received(1).RecordRejectionAsync(
            RejectionReasons.TlsRequired, "127.0.0.1", host.Port, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartTlsRequired_MailAfterStartTls_IsAccepted()
    {
        await using var host = await SmtpTestHost.StartAsync(mode: "StartTls", requireTls: true);

        using var client = new SmtpClient { ServerCertificateValidationCallback = (_, _, _, _) => true };
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.StartTls);
        await client.SendAsync(new SmtpSendRequest(BuildMessage()));
        await client.DisconnectAsync(quit: true);

        Directory.GetFiles(host.QueueDirectory, "*.eml").Should().ContainSingle();
    }

    [Fact]
    public async Task StartTlsOptional_MailWithoutStartTls_IsStillAccepted()
    {
        // The setting an upgraded installation keeps for every listener that was optional.
        await using var host = await SmtpTestHost.StartAsync(mode: "StartTls", requireTls: false);

        await SendAsync(host.Port);

        Directory.GetFiles(host.QueueDirectory, "*.eml").Should().ContainSingle();
    }

    [Fact]
    public async Task StartTlsRequired_ButNoCertificate_NeverAcceptsMailInTheClear()
    {
        // Without a certificate the listener cannot offer STARTTLS. "Required" must then refuse
        // mail rather than quietly take it unencrypted.
        await using var host = await SmtpTestHost.StartAsync(mode: "StartTls", requireTls: true, withCertificate: false);

        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", host.Port, SecureSocketOptions.None);
        var act = () => client.SendAsync(new SmtpSendRequest(BuildMessage()));

        (await act.Should().ThrowAsync<MailKit.ServiceNotAuthenticatedException>())
            .Which.Message.Should().Contain("STARTTLS");
        QueuedMails(host).Should().BeEmpty();
    }

    [Fact]
    public async Task RequireTlsOnAPlainListener_HasNoEffect()
    {
        // The flag belongs to STARTTLS listeners; left over on a plain one it must not block mail.
        await using var host = await SmtpTestHost.StartAsync(mode: "Plain", requireTls: true);

        await SendAsync(host.Port);

        Directory.GetFiles(host.QueueDirectory, "*.eml").Should().ContainSingle();
    }

    // -------------------------------------------------------------------------

    // The queue folder only appears with the first accepted mail.
    private static string[] QueuedMails(SmtpTestHost host) =>
        Directory.Exists(host.QueueDirectory) ? Directory.GetFiles(host.QueueDirectory, "*.eml") : [];

    private static async Task SendAsync(int port)
    {
        using var client = new SmtpClient();
        await client.ConnectAsync("127.0.0.1", port, SecureSocketOptions.None);
        await client.SendAsync(new SmtpSendRequest(BuildMessage()));
        await client.DisconnectAsync(quit: true);
    }

    private static MimeMessage BuildMessage() => new()
    {
        From = { new MailboxAddress("Sender", "sender@example.com") },
        To = { new MailboxAddress("Recipient", "recipient@example.com") },
        Subject = "Connection gate test",
        Body = new TextPart("plain") { Text = "Body." },
    };

    private static async Task WaitUntilAsync(Func<bool> condition, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        condition().Should().BeTrue("the condition should have been reached within {0} s", seconds);
    }

    /// <summary>A bare TCP client: reads what the server sends, line by line.</summary>
    private sealed class Raw : IDisposable
    {
        private readonly TcpClient _tcp;
        private readonly StreamReader _reader;

        private Raw(TcpClient tcp)
        {
            _tcp = tcp;
            _reader = new StreamReader(tcp.GetStream(), Encoding.ASCII);
        }

        public static async Task<Raw> ConnectAsync(int port)
        {
            var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", port);
            return new Raw(tcp);
        }

        /// <summary>The next line, or null when the server closed (or reset) the connection.</summary>
        public async Task<string?> ReadLineAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                return await _reader.ReadLineAsync(timeout.Token);
            }
            catch (IOException)
            {
                return null;
            }
        }

        public void Dispose()
        {
            _reader.Dispose();
            _tcp.Dispose();
        }
    }
}
