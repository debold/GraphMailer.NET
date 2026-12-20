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
