using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Validation;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GraphMailer.Tests.Unit.Infrastructure.Validation;

public sealed class SmtpOptionsValidatorTests
{
    // =========================================================================
    // Valid configurations
    // =========================================================================

    [Fact]
    public void Validate_DefaultMaxSizeBytes_Succeeds()
    {
        var sut = BuildSut();
        var result = sut.Validate(null, new SmtpOptions());

        result.Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(1)]                     // minimum
    [InlineData(1_024)]                 // 1 KB
    [InlineData(26_214_400)]            // default 25 MB
    [InlineData(36_700_160)]            // EXO default org receive limit ~35 MB
    [InlineData(157_286_400)]           // 150 MB – exactly at the Exchange Online hard limit
    public void Validate_ValidMaxSizeBytes_Succeeds(long maxSizeBytes)
    {
        var sut = BuildSut();
        var opts = new SmtpOptions { MaxSizeBytes = maxSizeBytes };

        sut.Validate(null, opts).Succeeded.Should().BeTrue(
            $"MaxSizeBytes = {maxSizeBytes} should be accepted");
    }

    // =========================================================================
    // Invalid configurations → Fail
    // =========================================================================

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    public void Validate_ZeroOrNegativeMaxSizeBytes_Fails(long maxSizeBytes)
    {
        var sut = BuildSut();
        var opts = new SmtpOptions { MaxSizeBytes = maxSizeBytes };

        var result = sut.Validate(null, opts);

        result.Failed.Should().BeTrue(
            $"MaxSizeBytes = {maxSizeBytes} must be rejected (must be positive)");
        result.FailureMessage.Should().Contain("MaxSizeBytes");
    }

    // =========================================================================
    // Warning-only: above Exchange Online hard limit
    // =========================================================================

    [Theory]
    [InlineData(157_286_401L)]       // 150 MB + 1 byte
    [InlineData(200L * 1024 * 1024)] // 200 MB
    public void Validate_AboveExchangeOnlineLimit_SucceedsWithWarning(long maxSizeBytes)
    {
        // The validator must NOT fail at startup – it only issues a warning.
        // Failing here would prevent the service from starting at all, which is worse
        // than accepting the misconfigured value and logging a warning.
        var sut = BuildSut();
        var opts = new SmtpOptions { MaxSizeBytes = maxSizeBytes };

        var result = sut.Validate(null, opts);

        result.Succeeded.Should().BeTrue(
            $"MaxSizeBytes = {maxSizeBytes} exceeds EXO limit but should only warn, not fail startup");
    }

    // =========================================================================
    // MaxRecipients — must stay inside Microsoft's per-mailbox range
    // =========================================================================

    [Theory]
    [InlineData(1)]      // Microsoft's minimum
    [InlineData(500)]    // Exchange Online default
    [InlineData(1000)]   // Microsoft's maximum
    public void Validate_ValidMaxRecipients_Succeeds(int maxRecipients)
    {
        var sut = BuildSut();
        var opts = new SmtpOptions { MaxRecipients = maxRecipients };

        sut.Validate(null, opts).Succeeded.Should().BeTrue(
            $"MaxRecipients = {maxRecipients} is within the range Exchange Online allows");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    [InlineData(int.MaxValue)]
    public void Validate_MaxRecipientsOutsideMicrosoftRange_Fails(int maxRecipients)
    {
        var sut = BuildSut();
        var opts = new SmtpOptions { MaxRecipients = maxRecipients };

        var result = sut.Validate(null, opts);

        result.Failed.Should().BeTrue(
            $"MaxRecipients = {maxRecipients} is outside the 1-1000 range Exchange Online allows");
        result.FailureMessage.Should().Contain("MaxRecipients");
    }

    [Fact]
    public void Validate_DefaultMaxRecipients_Is500()
    {
        // The default must match Exchange Online's own default, so an operator who never
        // touches the setting behaves exactly as before it was configurable.
        new SmtpOptions().MaxRecipients.Should().Be(500);
    }

    // =========================================================================
    // Timeouts
    // =========================================================================

    [Fact]
    public void Defaults_IdleTimeout300_SessionTimeout600()
    {
        // 300 s is what RFC 5321 asks a server to wait for a command and the SmtpServer
        // library's own default; 600 s replaces the library's 2-minute session limit.
        var opts = new SmtpOptions();
        opts.IdleTimeoutSeconds.Should().Be(300);
        opts.SessionTimeoutSeconds.Should().Be(600);
        BuildSut().Validate(null, opts).Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(30, 60)]
    [InlineData(300, 600)]
    [InlineData(600, 600)]      // equal is allowed
    [InlineData(3600, 7200)]
    public void Validate_TimeoutsInRange_Succeed(int idle, int session)
    {
        var opts = new SmtpOptions { IdleTimeoutSeconds = idle, SessionTimeoutSeconds = session };

        BuildSut().Validate(null, opts).Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(29)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3601)]
    public void Validate_IdleTimeoutOutOfRange_Fails(int idle)
    {
        var opts = new SmtpOptions { IdleTimeoutSeconds = idle, SessionTimeoutSeconds = 7200 };

        var result = BuildSut().Validate(null, opts);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("IdleTimeoutSeconds");
    }

    [Theory]
    [InlineData(59)]
    [InlineData(7201)]
    public void Validate_SessionTimeoutOutOfRange_Fails(int session)
    {
        var opts = new SmtpOptions { IdleTimeoutSeconds = 30, SessionTimeoutSeconds = session };

        var result = BuildSut().Validate(null, opts);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("SessionTimeoutSeconds");
    }

    [Fact]
    public void Validate_SessionTimeoutBelowIdleTimeout_Fails()
    {
        // Every waiting client would hit the session limit first, so the idle value would
        // silently mean nothing.
        var opts = new SmtpOptions { IdleTimeoutSeconds = 900, SessionTimeoutSeconds = 600 };

        var result = BuildSut().Validate(null, opts);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("must not be lower");
    }

    // =========================================================================
    // Range constants
    // =========================================================================

    [Fact]
    public void ExchangeOnlineMaxBytes_Is150Mb()
    {
        SmtpOptionsValidator.ExchangeOnlineMaxBytes.Should().Be(150L * 1024 * 1024);
    }

    [Fact]
    public void RecipientRange_MatchesMicrosoftLimits()
    {
        SmtpOptionsValidator.MinRecipients.Should().Be(1);
        SmtpOptionsValidator.MaxRecipients.Should().Be(1000);
    }

    // =========================================================================
    // Helper
    // =========================================================================

    private static SmtpOptionsValidator BuildSut() =>
        new(NullLogger<SmtpOptionsValidator>.Instance);

    // ── Connection limits (1.8.0) ────────────────────────────────────────────

    [Theory]
    [InlineData(0, 0)]
    [InlineData(200, 50)]
    [InlineData(10_000, 10_000)]
    [InlineData(1, 500)]
    public void Validate_ConnectionLimitsInRange_Succeed(int total, int perIp)
        => new SmtpOptionsValidator(NullLogger<SmtpOptionsValidator>.Instance)
            .Validate(null, new SmtpOptions { MaxConnections = total, MaxConnectionsPerIp = perIp })
            .Succeeded.Should().BeTrue();

    [Theory]
    [InlineData(-1, 50, "MaxConnections")]
    [InlineData(10_001, 50, "MaxConnections")]
    [InlineData(200, -1, "MaxConnectionsPerIp")]
    [InlineData(200, 10_001, "MaxConnectionsPerIp")]
    public void Validate_ConnectionLimitOutOfRange_FailsNamingTheSetting(int total, int perIp, string setting)
    {
        var result = new SmtpOptionsValidator(NullLogger<SmtpOptionsValidator>.Instance)
            .Validate(null, new SmtpOptions { MaxConnections = total, MaxConnectionsPerIp = perIp });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Smtp." + setting);
    }

    [Fact]
    public void Defaults_ConnectionLimits_Are200And50()
    {
        var options = new SmtpOptions();

        options.MaxConnections.Should().Be(200);
        options.MaxConnectionsPerIp.Should().Be(50);
    }
}
