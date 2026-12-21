using FluentAssertions;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Tests.Unit.Infrastructure.Security;
using Microsoft.Extensions.Logging;

namespace GraphMailer.Tests.Unit.Infrastructure;

/// <summary>
/// The disk space reserve behind the 452 reply: new mail is refused before the disk is so full
/// that the queue itself can no longer write retry times, failed mail or notifications.
/// </summary>
public sealed class QueueStorageGuardTests
{
    private const long Mb = 1024 * 1024;

    private static (QueueStorageGuard Guard, FakeLogger<QueueStorageGuard> Logger, FakeTimeProvider Clock) Create(
        int reserveMb, Func<string, long?> freeBytes)
    {
        var logger = new FakeLogger<QueueStorageGuard>();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));
        var opts = new TestOptionsMonitor<MailQueueOptions>(
            new MailQueueOptions { MailDir = Path.GetTempPath(), MinFreeDiskSpaceMb = reserveMb });
        return (new QueueStorageGuard(opts, logger, freeBytes, clock), logger, clock);
    }

    [Fact]
    public void HasRoom_FreeSpaceAboveReserve_ReturnsTrue()
    {
        var (guard, _, _) = Create(1024, _ => 5000 * Mb);

        guard.HasRoom(out var freeMb).Should().BeTrue();
        freeMb.Should().Be(5000);
    }

    [Fact]
    public void HasRoom_FreeSpaceBelowReserve_ReturnsFalse()
    {
        var (guard, _, _) = Create(1024, _ => 900 * Mb);

        guard.HasRoom(out var freeMb).Should().BeFalse();
        freeMb.Should().Be(900);
    }

    [Fact]
    public void HasRoom_ReserveZero_NeverMeasuresAndReturnsTrue()
    {
        var measured = false;
        var (guard, _, _) = Create(0, _ => { measured = true; return 0; });

        guard.HasRoom(out _).Should().BeTrue();
        measured.Should().BeFalse();
    }

    [Fact]
    public void HasRoom_FreeSpaceUnknown_ReturnsTrue()
    {
        // A check that cannot measure must not stop mail.
        var (guard, _, _) = Create(1024, _ => null);

        guard.HasRoom(out _).Should().BeTrue();
    }

    [Fact]
    public void HasRoom_WithinCacheWindow_MeasuresOnlyOnce()
    {
        var calls = 0;
        var (guard, _, clock) = Create(1024, _ => { calls++; return 5000 * Mb; });

        guard.HasRoom(out _);
        guard.HasRoom(out _);
        calls.Should().Be(1);

        clock.Advance(QueueStorageGuard.CacheDuration);
        guard.HasRoom(out _);
        calls.Should().Be(2);
    }

    [Fact]
    public void HasRoom_RefusingStartsAndEnds_LogsErrorOnceThenInformation()
    {
        // The Error is the operator's signal that mail is being turned away.
        long free = 500 * Mb;
        var (guard, logger, clock) = Create(1024, _ => free);

        guard.HasRoom(out _);
        clock.Advance(QueueStorageGuard.CacheDuration);
        guard.HasRoom(out _);
        free = 5000 * Mb;
        clock.Advance(QueueStorageGuard.CacheDuration);
        guard.HasRoom(out _);

        logger.EntriesAt(LogLevel.Error).Should().ContainSingle()
            .Which.Message.Should().Contain("Refusing new mail with 452");
        logger.HasEntry(LogLevel.Information, "Accepting new mail again").Should().BeTrue();
    }
}
