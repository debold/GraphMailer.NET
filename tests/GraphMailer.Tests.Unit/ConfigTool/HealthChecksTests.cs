using FluentAssertions;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Config;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The Status page checks use the saved configuration: the moved mail folder and the warning
/// thresholds the service alerts on, not fixed values.
/// </summary>
public sealed class HealthChecksTests
{
    [Theory]
    [InlineData(50.0, 10, "OK")]
    [InlineData(10.0, 10, "OK")]
    [InlineData(9.9, 10, "Warning")]
    [InlineData(5.0, 10, "Warning")]
    [InlineData(4.9, 10, "Error")]
    [InlineData(19.0, 20, "Warning")]
    [InlineData(9.0, 20, "Error")]
    public void DiskStatus_FollowsConfiguredThreshold(double freePercent, int warnPercent, string expected)
        => HealthChecks.DiskStatus(freePercent, warnPercent).Should().Be(expected);

    [Theory]
    [InlineData(100.0, 14, "OK")]
    [InlineData(14.0, 14, "OK")]
    [InlineData(13.9, 14, "Warning")]
    [InlineData(25.0, 30, "Warning")]
    [InlineData(0.5, 14, "Warning")]
    [InlineData(-0.1, 14, "Error")]
    public void CertificateStatus_FollowsConfiguredWarningDays(double daysLeft, int warnDays, string expected)
        => HealthChecks.CertificateStatus(daysLeft, warnDays).Should().Be(expected);

    [Theory]
    [InlineData(2000L, 1024, false)]
    [InlineData(1024L, 1024, false)]
    [InlineData(1023L, 1024, true)]
    [InlineData(10L, 0, false)]
    public void BelowReserve_FollowsConfiguredDiskSpaceReserve(long freeMb, int reserveMb, bool expected)
        => HealthChecks.BelowReserve(freeMb, reserveMb).Should().Be(expected);

    [Theory]
    [InlineData(0, 10.0, 60, "OK")]
    [InlineData(0, 61.0, 60, "Warning")]
    [InlineData(0, 600.0, 0, "OK")]
    [InlineData(2, 0.0, 60, "Warning")]
    public void QueueStatus_FailedMailOrLongWait_IsAWarning(int failed, double oldestMinutes, int maxWait, string expected)
        => HealthChecks.QueueStatus(failed, oldestMinutes, maxWait).Should().Be(expected);

    [Fact]
    public void Settings_FromConfig_QueueCheckOff_DoesNotLimitTheWait()
    {
        var doc = new ConfigDocument();
        doc.Monitoring.QueueMonitoringEnabled = false;
        doc.MailQueue.MinFreeDiskSpaceMb = 2048;

        var s = HealthCheckSettings.From(doc);

        s.QueueMaxMessageAgeMinutes.Should().Be(0);
        s.MinFreeDiskSpaceMb.Should().Be(2048);
    }

    [Fact]
    public void Settings_FromConfig_UseConfiguredFolderAndThresholds()
    {
        var doc = new ConfigDocument();
        doc.MailQueue.MailDir = @"D:\Relay\mail";
        doc.Monitoring.DiskWarnPct = 20;
        doc.Monitoring.CertWarnDays = 30;
        doc.Certificate.SubjectName = "smtp.contoso.com";
        doc.Certificate.Issuer = "Contoso CA";
        doc.Certificate.StoreLocation = "CurrentUser";

        var s = HealthCheckSettings.From(doc);

        s.MailDir.Should().Be(@"D:\Relay\mail");
        s.DiskWarnPercent.Should().Be(20);
        s.CertWarnDays.Should().Be(30);
        s.CertSubjectName.Should().Be("smtp.contoso.com");
        s.CertIssuer.Should().Be("Contoso CA");
        s.CertStoreLocation.Should().Be("CurrentUser");
        s.CertStoreName.Should().Be("My");
    }

    [Fact]
    public void Settings_FromConfig_NoMailFolder_UsesDefault()
        => HealthCheckSettings.From(new ConfigDocument()).MailDir.Should().Be(AppPaths.MailDir);
}
