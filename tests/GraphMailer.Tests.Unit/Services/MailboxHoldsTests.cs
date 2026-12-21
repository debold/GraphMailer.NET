using FluentAssertions;
using GraphMailer.Service.Services;
using Microsoft.Extensions.Logging;

namespace GraphMailer.Tests.Unit.Services;

/// <summary>
/// The per-mailbox hold after Exchange Online throttled or could not serve a mailbox. The queue
/// tests cover the hold through whole deliveries; these check the bookkeeping and its warnings.
/// </summary>
public sealed class MailboxHoldsTests
{
    private readonly FakeLogger<QueueProcessor> _logger = new();
    private readonly MailboxHolds _sut;

    public MailboxHoldsTests() => _sut = new MailboxHolds(_logger);

    private static GraphDeliveryException Throttled(bool rateLimited = true) =>
        new("throttled", isPermanent: false, errorCode: rateLimited ? "ApplicationThrottled" : "MailboxConcurrency",
            isThrottled: true, isRateLimited: rateLimited);

    [Fact]
    public void IsHeld_NoHold_ReturnsFalse()
    {
        _sut.IsHeld("a@example.org", out var until).Should().BeFalse();
        until.Should().Be(default);
    }

    [Fact]
    public void IsHeld_HoldInTheFuture_ReturnsTrueWithEnd()
    {
        var now = DateTime.UtcNow;
        _sut.Hold("a@example.org", Throttled(), now.AddMinutes(5), now);

        _sut.IsHeld("A@EXAMPLE.ORG", out var until).Should().BeTrue();
        until.Should().Be(now.AddMinutes(5));
    }

    [Fact]
    public void IsHeld_HoldElapsed_ReturnsFalseSoTheNextMessageProbes()
    {
        var now = DateTime.UtcNow;
        _sut.Hold("a@example.org", Throttled(), now.AddSeconds(-1), now.AddMinutes(-1));

        _sut.IsHeld("a@example.org", out _).Should().BeFalse();
    }

    [Fact]
    public void End_AfterHold_RemovesItAndReturnsTheStart()
    {
        var now = DateTime.UtcNow;
        _sut.Hold("a@example.org", Throttled(), now.AddMinutes(5), now);

        _sut.End("a@example.org")!.Value.Since.Should().Be(now);
        _sut.End("a@example.org").Should().BeNull();
        _sut.IsHeld("a@example.org", out _).Should().BeFalse();
    }

    [Fact]
    public void NextEnd_SeveralHolds_ReturnsTheEarliestFutureEnd()
    {
        var now = DateTime.UtcNow;
        _sut.Hold("a@example.org", Throttled(), now.AddMinutes(10), now);
        _sut.Hold("b@example.org", Throttled(), now.AddMinutes(3), now);
        _sut.Hold("c@example.org", Throttled(), now.AddMinutes(-1), now);

        _sut.NextEnd(now).Should().Be(now.AddMinutes(3));
    }

    [Fact]
    public void NextEnd_NoHolds_ReturnsNull()
    {
        _sut.NextEnd(DateTime.UtcNow).Should().BeNull();
    }

    [Fact]
    public void Hold_FirstHold_LogsOneWarningNamingTheCause()
    {
        var now = DateTime.UtcNow;
        _sut.Hold("a@example.org", Throttled(rateLimited: true), now.AddMinutes(5), now);
        _sut.Hold("b@example.org", Throttled(rateLimited: false), now.AddMinutes(5), now);

        var warnings = _logger.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToList();
        warnings.Should().HaveCount(2);
        warnings[0].Should().Contain("throttled");
        warnings[1].Should().Contain("temporarily unavailable");
    }

    [Fact]
    public void Hold_RenewedPastThreshold_WarnsOnceAboutPersistence()
    {
        var start = DateTime.UtcNow;
        _sut.Hold("a@example.org", Throttled(), start.AddMinutes(1), start);
        _sut.Hold("a@example.org", Throttled(), start.AddMinutes(2), start.AddMinutes(1));
        var late = start + MailboxHolds.PersistentHoldThreshold;
        _sut.Hold("a@example.org", Throttled(), late.AddMinutes(1), late);
        _sut.Hold("a@example.org", Throttled(), late.AddMinutes(2), late.AddMinutes(1));

        _logger.Entries.Where(e => e.Level == LogLevel.Warning).Should().HaveCount(2);
        _logger.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("has not accepted mail")).Should().Be(1);
        _sut.End("a@example.org")!.Value.Since.Should().Be(start);
    }
}
