using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Security;
using GraphMailer.Service.Infrastructure.Smtp;
using GraphMailer.Tests.Unit.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace GraphMailer.Tests.Unit.Infrastructure.Smtp;

/// <summary>
/// The gate decides at connect who gets an SMTP session. A wrong "no" keeps a legitimate device
/// from sending; a slot that is never given back shuts the listener for everyone.
/// </summary>
public sealed class ConnectionGateTests : IDisposable
{
    private readonly IpBlockingService _ipBlocking = new(
        new TestOptionsMonitor<IpBlockingProtectionOptions>(new IpBlockingProtectionOptions
        {
            Enabled = true, FailureThreshold = 2, TimeframeSeconds = 600, BlockDurationSeconds = 600,
        }),
        NullLogger<IpBlockingService>.Instance);

    public void Dispose() => _ipBlocking.Dispose();

    private ConnectionGate Gate(
        int maxConnections = 200, int maxPerIp = 50,
        string[]? whitelist = null, string[]? blacklist = null)
        => new(
            new TestOptionsMonitor<SmtpOptions>(new SmtpOptions { MaxConnections = maxConnections, MaxConnectionsPerIp = maxPerIp }),
            new TestOptionsMonitor<SmtpAccessOptions>(new SmtpAccessOptions
            {
                IpWhitelist = [.. whitelist ?? []],
                IpBlacklist = [.. blacklist ?? []],
            }),
            _ipBlocking);

    [Fact]
    public void TryAdmit_NoListsNoLimitReached_AdmitsAndCounts()
    {
        var gate = Gate();

        gate.TryAdmit("10.0.0.5", out var lease).Should().Be(ConnectionVerdict.Admitted);

        lease.Should().NotBeNull();
        gate.ActiveConnections.Should().Be(1);
        gate.ActiveConnectionsFrom("10.0.0.5").Should().Be(1);
    }

    [Fact]
    public void TryAdmit_AddressOnBlacklist_IsRefusedAndNotCounted()
    {
        var gate = Gate(blacklist: ["10.0.0.0/24"]);

        gate.TryAdmit("10.0.0.5", out var lease).Should().Be(ConnectionVerdict.IpBlacklisted);

        lease.Should().BeNull();
        gate.ActiveConnections.Should().Be(0);
    }

    [Fact]
    public void TryAdmit_AddressOutsideWhitelist_IsRefused()
        => Gate(whitelist: ["192.168.1.0/24"])
            .TryAdmit("10.0.0.5", out _).Should().Be(ConnectionVerdict.IpNotWhitelisted);

    [Fact]
    public void TryAdmit_AddressInsideWhitelist_IsAdmitted()
        => Gate(whitelist: ["192.168.1.0/24"])
            .TryAdmit("192.168.1.20", out _).Should().Be(ConnectionVerdict.Admitted);

    [Fact]
    public void TryAdmit_EmptyWhitelist_AdmitsAnyAddress()
        => Gate().TryAdmit("203.0.113.9", out _).Should().Be(ConnectionVerdict.Admitted);

    [Fact]
    public void TryAdmit_AddressBlockedAfterRepeatedFailures_IsRefused()
    {
        _ipBlocking.RecordFailure("10.0.0.5", "authFailure");
        _ipBlocking.RecordFailure("10.0.0.5", "authFailure");

        Gate().TryAdmit("10.0.0.5", out _).Should().Be(ConnectionVerdict.IpBlocked);
    }

    [Fact]
    public void TryAdmit_PerAddressLimitReached_RefusesThatAddressOnly()
    {
        var gate = Gate(maxPerIp: 2);
        gate.TryAdmit("10.0.0.5", out _);
        gate.TryAdmit("10.0.0.5", out _);

        gate.TryAdmit("10.0.0.5", out var third).Should().Be(ConnectionVerdict.TooManyConnectionsFromIp);
        gate.TryAdmit("10.0.0.6", out _).Should().Be(ConnectionVerdict.Admitted, "another device is not affected");

        third.Should().BeNull();
        gate.ActiveConnectionsFrom("10.0.0.5").Should().Be(2);
    }

    [Fact]
    public void TryAdmit_TotalLimitReached_RefusesEveryAddress()
    {
        var gate = Gate(maxConnections: 2);
        gate.TryAdmit("10.0.0.5", out _);
        gate.TryAdmit("10.0.0.6", out _);

        gate.TryAdmit("10.0.0.7", out _).Should().Be(ConnectionVerdict.TooManyConnections);
        gate.ActiveConnections.Should().Be(2);
        gate.ActiveConnectionsFrom("10.0.0.7").Should().Be(0, "a refused connection must not leave a count behind");
    }

    [Fact]
    public void TryAdmit_LimitsSetToZero_NeverRefuseForCount()
    {
        var gate = Gate(maxConnections: 0, maxPerIp: 0);

        for (var i = 0; i < 500; i++)
            gate.TryAdmit("10.0.0.5", out _).Should().Be(ConnectionVerdict.Admitted);
    }

    [Fact]
    public void LeaseDisposed_FreesTheSlotForTheNextConnection()
    {
        var gate = Gate(maxPerIp: 1);
        gate.TryAdmit("10.0.0.5", out var lease);

        lease!.Dispose();

        gate.ActiveConnections.Should().Be(0);
        gate.ActiveConnectionsFrom("10.0.0.5").Should().Be(0);
        gate.TryAdmit("10.0.0.5", out _).Should().Be(ConnectionVerdict.Admitted);
    }

    [Fact]
    public void LeaseDisposedTwice_FreesOnlyOneSlot()
    {
        // The session's pipe and the session-end event both release.
        var gate = Gate();
        gate.TryAdmit("10.0.0.5", out var first);
        gate.TryAdmit("10.0.0.5", out _);

        first!.Dispose();
        first.Dispose();

        gate.ActiveConnections.Should().Be(1);
        gate.ActiveConnectionsFrom("10.0.0.5").Should().Be(1);
    }

    [Fact]
    public void TryAdmit_UnknownAddress_IsAdmittedAndCountsTowardsTheTotalOnly()
    {
        var gate = Gate(maxConnections: 1, whitelist: ["192.168.1.0/24"]);

        gate.TryAdmit(null, out var lease).Should().Be(ConnectionVerdict.Admitted);
        gate.TryAdmit(null, out _).Should().Be(ConnectionVerdict.TooManyConnections);

        lease!.Dispose();
        gate.ActiveConnections.Should().Be(0);
    }

    [Fact]
    public void TryAdmit_ManyThreads_NeverExceedsTheLimitAndReleasesEverything()
    {
        var gate = Gate(maxConnections: 20, maxPerIp: 0);
        var leases = new System.Collections.Concurrent.ConcurrentBag<IDisposable>();

        Parallel.For(0, 500, i =>
        {
            if (gate.TryAdmit($"10.0.{i % 7}.1", out var lease) == ConnectionVerdict.Admitted)
                leases.Add(lease!);
        });

        leases.Should().HaveCount(20);
        gate.ActiveConnections.Should().Be(20);

        Parallel.ForEach(leases, l => l.Dispose());
        gate.ActiveConnections.Should().Be(0);
    }

    [Theory]
    [InlineData(nameof(ConnectionVerdict.TooManyConnections), "421 ")]
    [InlineData(nameof(ConnectionVerdict.TooManyConnectionsFromIp), "421 ")]
    [InlineData(nameof(ConnectionVerdict.IpBlacklisted), "554 ")]
    [InlineData(nameof(ConnectionVerdict.IpNotWhitelisted), "554 ")]
    [InlineData(nameof(ConnectionVerdict.IpBlocked), "554 ")]
    public void RefusalLine_LimitsAreTemporary_ListsArePermanent(string verdict, string expectedStart)
    {
        var line = GuardedEndpointListenerFactory.RefusalLine(Enum.Parse<ConnectionVerdict>(verdict));

        line.Should().StartWith(expectedStart);
        line.Should().EndWith("\r\n");
    }

    [Theory]
    [InlineData(nameof(ConnectionVerdict.IpBlacklisted), "ip_blacklist")]
    [InlineData(nameof(ConnectionVerdict.IpNotWhitelisted), "ip_not_whitelisted")]
    [InlineData(nameof(ConnectionVerdict.IpBlocked), "ip_blocked")]
    [InlineData(nameof(ConnectionVerdict.TooManyConnections), "connection_limit")]
    [InlineData(nameof(ConnectionVerdict.TooManyConnectionsFromIp), "connection_limit_per_ip")]
    public void RejectionReason_MatchesTheStatisticsKeys(string verdict, string expected)
        => GuardedEndpointListenerFactory.RejectionReason(Enum.Parse<ConnectionVerdict>(verdict)).Should().Be(expected);
}
