using FluentAssertions;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Infrastructure.Config;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The restart badge compares two fingerprints of the configuration. A setting the service reads
/// only at start must change the fingerprint, or the badge stays silent after a change that has
/// no effect yet; a hot-reloaded one must not, or the badge asks for restarts nobody needs.
/// </summary>
public sealed class RestartSnapshotTests
{
    private static ConfigDocument Doc()
    {
        var doc = new ConfigDocument();
        doc.Servers.Add(new ConfigDocument.ServerEntry { Name = "Internal", Port = 25 });
        doc.Servers.Add(new ConfigDocument.ServerEntry { Name = "Submission", Port = 587, Mode = "StartTls" });
        return doc;
    }

    public static TheoryData<string> RestartSettings() =>
    [
        "Smtp.Banner", "Smtp.MaxSizeBytes", "Smtp.IdleTimeoutSeconds", "Smtp.SessionTimeoutSeconds",
        "Certificate.SubjectName", "Certificate.FailClosed", "MailQueue.MailDir",
        "MailQueue.PollingIntervalSeconds", "Logging.RetentionDays", "Logging.ErrorRetentionDays",
        "Servers.Port", "Servers.Enabled", "Servers.Added",
    ];

    private static void Change(ConfigDocument doc, string setting)
    {
        switch (setting)
        {
            case "Smtp.Banner": doc.Smtp.Banner += " changed"; break;
            case "Smtp.MaxSizeBytes": doc.Smtp.MaxSizeBytes += 1; break;
            case "Smtp.IdleTimeoutSeconds": doc.Smtp.IdleTimeoutSeconds += 1; break;
            case "Smtp.SessionTimeoutSeconds": doc.Smtp.SessionTimeoutSeconds += 1; break;
            case "Certificate.SubjectName": doc.Certificate.SubjectName = "relay.example.org"; break;
            case "Certificate.FailClosed": doc.Certificate.FailClosed = !doc.Certificate.FailClosed; break;
            case "MailQueue.MailDir": doc.MailQueue.MailDir = @"D:\Mail"; break;
            case "MailQueue.PollingIntervalSeconds": doc.MailQueue.PollingIntervalSeconds += 1; break;
            case "Logging.RetentionDays": doc.Logging.RetentionDays += 1; break;
            case "Logging.ErrorRetentionDays": doc.Logging.ErrorRetentionDays += 1; break;
            case "Servers.Port": doc.Servers[0].Port = 2525; break;
            case "Servers.Enabled": doc.Servers[0].Enabled = false; break;
            case "Servers.Added": doc.Servers.Add(new ConfigDocument.ServerEntry { Name = "Extra", Port = 2526 }); break;
            default: throw new ArgumentOutOfRangeException(nameof(setting), setting, null);
        }
    }

    [Fact]
    public void Of_SameSettings_ReturnsSameFingerprint()
    {
        RestartSnapshot.Of(Doc()).Should().Be(RestartSnapshot.Of(Doc()));
    }

    [Theory]
    [MemberData(nameof(RestartSettings))]
    public void Of_SettingReadAtStartChanged_ReturnsDifferentFingerprint(string setting)
    {
        var doc = Doc();
        Change(doc, setting);

        RestartSnapshot.Of(doc).Should().NotBe(RestartSnapshot.Of(Doc()));
    }

    [Fact]
    public void Of_LogLevelChanged_ReturnsSameFingerprint()
    {
        // Serilog picks the level up from the reloaded file; no restart needed.
        var doc = Doc();
        doc.Logging.DefaultLevel = "Debug";

        RestartSnapshot.Of(doc).Should().Be(RestartSnapshot.Of(Doc()));
    }

    [Fact]
    public void Of_ListenersInOtherOrder_ReturnsSameFingerprint()
    {
        var doc = Doc();
        doc.Servers.Reverse();

        RestartSnapshot.Of(doc).Should().Be(RestartSnapshot.Of(Doc()));
    }
}
