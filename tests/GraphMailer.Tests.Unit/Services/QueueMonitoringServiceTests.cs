using FluentAssertions;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Services;
using GraphMailer.Tests.Unit.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace GraphMailer.Tests.Unit.Services;

/// <summary>
/// The queue monitor reports a stopped queue loop and mail that waits too long. How often that
/// becomes an email is owned by <see cref="IAlertStateStore"/>.
/// </summary>
public sealed class QueueMonitoringServiceTests : IDisposable
{
    private readonly string _mailDir = Path.Combine(Path.GetTempPath(), "gm-qmon-" + Guid.NewGuid().ToString("N"));
    private readonly IAdminNotificationService _notify = Substitute.For<IAdminNotificationService>();
    private readonly QueueActivity _activity = new();
    private readonly FakeLogger<QueueMonitoringService> _logger = new();
    private readonly QueueMonitoringService _sut;

    public QueueMonitoringServiceTests()
    {
        Directory.CreateDirectory(Path.Combine(_mailDir, "queue"));
        _sut = new QueueMonitoringService(
            _notify,
            new TestOptionsMonitor<QueueMonitoringOptions>(new QueueMonitoringOptions()),
            new TestOptionsMonitor<MailQueueOptions>(new MailQueueOptions { MailDir = _mailDir }),
            _activity,
            _logger);
    }

    public void Dispose()
    {
        _sut.Dispose();
        Directory.Delete(_mailDir, recursive: true);
    }

    private void QueueMail(string id, DateTime receivedUtc)
    {
        var eml = Path.Combine(_mailDir, "queue", id + ".eml");
        File.WriteAllText(eml, "Subject: t\r\n\r\nbody");
        File.SetCreationTimeUtc(eml, receivedUtc);
    }

    [Fact]
    public async Task Check_RecentActivityAndNoOldMail_ReportsRecovered()
    {
        var now = DateTime.UtcNow;
        _activity.Beat(now.AddMinutes(-1));
        QueueMail("fresh", now.AddMinutes(-5));

        await _sut.CheckAsync(new QueueMonitoringOptions(), now, CancellationToken.None);

        await _notify.Received(1).NotifyQueueRecoveredAsync(Arg.Any<CancellationToken>());
        await _notify.DidNotReceiveWithAnyArgs().NotifyQueueStalledAsync(default, default!, default);
    }

    [Fact]
    public async Task Check_NoActivityForStallThreshold_ReportsProcessingStoppedWithError()
    {
        var now = DateTime.UtcNow;
        _activity.Beat(now - QueueMonitoringService.StallThreshold - TimeSpan.FromMinutes(1));

        await _sut.CheckAsync(new QueueMonitoringOptions(), now, CancellationToken.None);

        await _notify.Received(1).NotifyQueueStalledAsync(QueueProblem.ProcessingStopped, Arg.Any<string>(), Arg.Any<CancellationToken>());
        _logger.HasEntry(LogLevel.Error, "processing has stopped").Should().BeTrue("the log is the signal when notifications are off");
    }

    [Fact]
    public async Task Check_MailOlderThanLimit_ReportsMailWaiting()
    {
        var now = DateTime.UtcNow;
        _activity.Beat(now);
        QueueMail("old", now.AddMinutes(-90));
        QueueMail("fresh", now.AddMinutes(-5));

        await _sut.CheckAsync(new QueueMonitoringOptions { MaxMessageAgeMinutes = 60 }, now, CancellationToken.None);

        await _notify.Received(1).NotifyQueueStalledAsync(
            QueueProblem.MailWaiting, Arg.Is<string>(d => d.StartsWith("1 message(s)")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Check_MaxAgeZero_DoesNotCheckMailAge()
    {
        var now = DateTime.UtcNow;
        _activity.Beat(now);
        QueueMail("old", now.AddDays(-2));

        await _sut.CheckAsync(new QueueMonitoringOptions { MaxMessageAgeMinutes = 0 }, now, CancellationToken.None);

        await _notify.DidNotReceiveWithAnyArgs().NotifyQueueStalledAsync(default, default!, default);
    }

    [Fact]
    public async Task Check_SameProblemTwice_LogsErrorOnce()
    {
        var now = DateTime.UtcNow;
        _activity.Beat(now);
        QueueMail("old", now.AddHours(-3));

        await _sut.CheckAsync(new QueueMonitoringOptions(), now, CancellationToken.None);
        await _sut.CheckAsync(new QueueMonitoringOptions(), now.AddMinutes(5), CancellationToken.None);

        _logger.EntriesAt(LogLevel.Error).Should().ContainSingle();
        await _notify.Received(2).NotifyQueueStalledAsync(QueueProblem.MailWaiting, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
