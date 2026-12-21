using FluentAssertions;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Config;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace GraphMailer.Tests.Unit.Infrastructure.Config;

/// <summary>
/// Contract tests that verify ConfigService writes the correct JSON keys for every
/// setting that the service reads via IConfiguration / Options binding.
///
/// Each test follows the same pattern:
///   1. Build a ConfigDocument with non-default values for the section under test.
///   2. Save it via ConfigService.
///   3. Load the resulting JSON file using Microsoft.Extensions.Configuration.Json
///      (the same mechanism the service uses at runtime).
///   4. Bind the relevant Options class and assert every field matches.
///
/// A failing test here means either ConfigService writes a wrong key or a wrong
/// section name, and the service would silently fall back to its defaults at runtime.
/// </summary>
public sealed class ConfigSchemaBindingTests : IDisposable
{
    private readonly string _dir;
    private readonly string _filePath;
    private readonly ConfigService _sut;

    public ConfigSchemaBindingTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"gm-binding-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _filePath = Path.Combine(_dir, "graphmailer.json");
        var protector = new EphemeralDataProtectionProvider().CreateProtector("GraphMailer.Config");
        _sut = new ConfigService(_filePath, protector);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort */ }
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private IConfigurationRoot LoadServiceConfig()
        => new ConfigurationBuilder()
            .AddJsonFile(_filePath, optional: false, reloadOnChange: false)
            .Build();

    private static T Bind<T>(IConfiguration config, string sectionName) where T : new()
    {
        var instance = new T();
        config.GetSection(sectionName).Bind(instance);
        return instance;
    }

    // =========================================================================
    // Certificate
    // =========================================================================

    [Fact]
    public void Save_MinFreeDiskSpaceMb_BindsToMailQueueMinFreeDiskSpaceMb()
    {
        _sut.Save(new ConfigDocument { MailQueue = new() { MinFreeDiskSpaceMb = 0 } });

        Bind<MailQueueOptions>(LoadServiceConfig(), MailQueueOptions.SectionName)
            .MinFreeDiskSpaceMb.Should().Be(0);
    }

    [Fact]
    public void Save_FailedEmailRetentionDays_BindsToMailQueueFailedEmailRetentionDays()
    {
        _sut.Save(new ConfigDocument { MailQueue = new() { FailedEmailRetentionDays = 14 } });

        var opts = Bind<MailQueueOptions>(LoadServiceConfig(), MailQueueOptions.SectionName);

        opts.FailedEmailRetentionDays.Should().Be(14);
    }

    [Fact]
    public void Save_CertificateFailClosed_BindsToCertificateFailClosed()
    {
        _sut.Save(new ConfigDocument { Certificate = new() { FailClosed = true } });

        var opts = Bind<CertificateOptions>(LoadServiceConfig(), CertificateOptions.SectionName);

        opts.FailClosed.Should().BeTrue();
    }

    // =========================================================================
    // CertificateMonitoring
    // =========================================================================

    [Fact]
    public void Save_CertWarnDays_BindsToCertificateMonitoringWarningThresholdDays()
    {
        _sut.Save(new ConfigDocument { Monitoring = new() { CertWarnDays = 21 } });

        var opts = Bind<CertificateMonitoringOptions>(
            LoadServiceConfig(), CertificateMonitoringOptions.SectionName);

        opts.WarningThresholdDays.Should().Be(21);
    }

    [Fact]
    public void Save_CertMonitoringEnabledAndInterval_BindToCertificateMonitoringOptions()
    {
        _sut.Save(new ConfigDocument
        {
            Monitoring = new() { CertMonitoringEnabled = false, CertCheckIntervalHours = 6 }
        });

        var opts = Bind<CertificateMonitoringOptions>(
            LoadServiceConfig(), CertificateMonitoringOptions.SectionName);

        opts.Enabled.Should().BeFalse();
        opts.CheckIntervalHours.Should().Be(6);
    }

    // =========================================================================
    // DiskSpaceMonitoring
    // =========================================================================

    [Fact]
    public void Save_DiskWarnPct_BindsToDiskSpaceMonitoringThresholdPercent()
    {
        _sut.Save(new ConfigDocument { Monitoring = new() { DiskWarnPct = 20 } });

        var opts = Bind<DiskSpaceMonitoringOptions>(
            LoadServiceConfig(), DiskSpaceMonitoringOptions.SectionName);

        opts.ThresholdPercent.Should().Be(20);
    }

    [Fact]
    public void Save_DiskMonitoringEnabledAndInterval_BindToDiskSpaceMonitoringOptions()
    {
        _sut.Save(new ConfigDocument
        {
            Monitoring = new() { DiskMonitoringEnabled = false, DiskCheckIntervalMinutes = 15 }
        });

        var opts = Bind<DiskSpaceMonitoringOptions>(
            LoadServiceConfig(), DiskSpaceMonitoringOptions.SectionName);

        opts.Enabled.Should().BeFalse();
        opts.CheckIntervalMinutes.Should().Be(15);
    }

    // =========================================================================
    // PortMonitoring
    // =========================================================================

    [Fact]
    public void Save_PortCheckIntervalMinutes_BindsToPortMonitoringCheckIntervalMinutes()
    {
        _sut.Save(new ConfigDocument { Monitoring = new() { PortCheckIntervalMinutes = 3 } });

        var opts = Bind<PortMonitoringOptions>(
            LoadServiceConfig(), PortMonitoringOptions.SectionName);

        opts.CheckIntervalMinutes.Should().Be(3);
    }

    [Fact]
    public void Save_QueueMonitoring_BindsToQueueMonitoringOptions()
    {
        _sut.Save(new ConfigDocument
        {
            Monitoring = new() { QueueMonitoringEnabled = false, QueueCheckIntervalMinutes = 7, QueueMaxMessageAgeMinutes = 120 }
        });

        var opts = Bind<QueueMonitoringOptions>(LoadServiceConfig(), QueueMonitoringOptions.SectionName);

        opts.Enabled.Should().BeFalse();
        opts.CheckIntervalMinutes.Should().Be(7);
        opts.MaxMessageAgeMinutes.Should().Be(120);
    }

    [Fact]
    public void Save_PortMonitoringEnabledAndOutageThreshold_BindToPortMonitoringOptions()
    {
        _sut.Save(new ConfigDocument
        {
            Monitoring = new() { PortMonitoringEnabled = false, PortOutageThresholdMinutes = 30 }
        });

        var opts = Bind<PortMonitoringOptions>(
            LoadServiceConfig(), PortMonitoringOptions.SectionName);

        opts.Enabled.Should().BeFalse();
        opts.OutageAlertThresholdMinutes.Should().Be(30);
    }

    // =========================================================================
    // GraphApiMonitoring
    // =========================================================================

    [Fact]
    public void Save_GraphCheckIntervalMinutes_BindsToGraphApiMonitoringCheckIntervalMinutes()
    {
        _sut.Save(new ConfigDocument { Monitoring = new() { GraphCheckIntervalMinutes = 30 } });

        var opts = Bind<GraphApiMonitoringOptions>(
            LoadServiceConfig(), GraphApiMonitoringOptions.SectionName);

        opts.CheckIntervalMinutes.Should().Be(30);
    }

    [Fact]
    public void Save_GraphMonitoringEnabled_BindsToGraphApiMonitoringEnabled()
    {
        _sut.Save(new ConfigDocument { Monitoring = new() { GraphMonitoringEnabled = false } });

        var opts = Bind<GraphApiMonitoringOptions>(
            LoadServiceConfig(), GraphApiMonitoringOptions.SectionName);

        opts.Enabled.Should().BeFalse();
    }

    // =========================================================================
    // AdminNotifications – address fields
    // =========================================================================

    [Fact]
    public void Save_RecipientAddresses_BindToAdminNotificationsRecipientAddresses()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new()
            {
                NotifEnabled = true,
                RecipientAddresses = ["admin@corp.com"],
                NotifFrom = "relay@corp.com",
            }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.RecipientAddresses.Should().ContainSingle("admin@corp.com");
        opts.SenderAddress.Should().Be("relay@corp.com");
        opts.Enabled.Should().BeTrue();
    }

    [Fact]
    public void Save_RepeatAndRecovery_BindToAdminNotificationsOptions()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new() { RenotifyMinutes = 60, SendRecoveryNotification = false }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.RenotifyMinutes.Should().Be(60);
        opts.SendRecoveryNotification.Should().BeFalse();
    }

    [Fact]
    public void Save_RenotifyZero_BindsAsReportOnce()
    {
        _sut.Save(new ConfigDocument { Notification = new() { RenotifyMinutes = 0 } });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.RenotifyMinutes.Should().Be(0, "0 means 'report once until it clears', not 'unset'");
    }

    [Fact]
    public void Save_MasterSwitchOff_DisablesAdminNotificationsButKeepsTheRecipients()
    {
        // Since schema v6 Enabled is authoritative rather than derived from the recipient count:
        // switching everything off must not require emptying the recipient list.
        _sut.Save(new ConfigDocument
        {
            Notification = new()
            {
                NotifEnabled = false,
                RecipientAddresses = ["admin@corp.com"],
                NotifFrom = "relay@corp.com",
            }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.Enabled.Should().BeFalse();
        opts.RecipientAddresses.Should().ContainSingle("admin@corp.com");
    }

    [Fact]
    public void Save_RecipientAddressesEmpty_DisablesAdminNotifications()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new() { RecipientAddresses = [], NotifFrom = null }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.Enabled.Should().BeFalse();
        opts.RecipientAddresses.Should().BeEmpty();
    }

    [Fact]
    public void Save_NotifGraphCertExpiring_False_BindsToGraphCertificateExpiringWarningEnabled_False()
    {
        _sut.Save(new ConfigDocument { Notification = new() { NotifGraphCertExpiring = false } });

        var notif = Bind<AdminNotificationsOptions>(LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        notif.NotificationTypes.GraphCertificateExpiringWarning.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Save_Servers_AuthModeBindsToSmtpServerEntry()
    {
        // AuthMode used to live only in the ConfigDocument; the recommendation engine needs the
        // service side to see it too, to tell "accepts credentials" from "no authentication".
        _sut.Save(new ConfigDocument
        {
            Servers =
            [
                new() { Enabled = true, Name = "SMTP", Port = 25, Mode = "Plain", AuthMode = "None" },
                new() { Enabled = true, Name = "Submission", Port = 587, Mode = "StartTls", AuthMode = "Required" },
            ],
        });

        var servers = LoadServiceConfig().GetSection("Servers").Get<List<SmtpServerEntry>>()!;

        servers[0].AuthMode.Should().Be("None");
        servers[0].AcceptsCredentials.Should().BeFalse();
        servers[0].IsPlaintext.Should().BeTrue();
        servers[1].AuthMode.Should().Be("Required");
        servers[1].AcceptsCredentials.Should().BeTrue();
        servers[1].IsPlaintext.Should().BeFalse();
    }

    [Fact]
    public void Save_SubjectPrefix_BindsToAdminNotificationsSubjectPrefix()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new() { SubjectPrefix = "[TEST]" }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.SubjectPrefix.Should().Be("[TEST]");
    }

    [Fact]
    public void Save_ScheduledReport_BindsToAdminNotificationsScheduledReport()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new()
            {
                ReportEnabled = true,
                ReportFrequency = "Monthly",
                ReportTimeOfDay = "08:30",
                ReportDayOfWeek = "Friday",
                ReportDayOfMonth = 5,
            }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.ScheduledReport.Enabled.Should().BeTrue();
        opts.ScheduledReport.Frequency.Should().Be(ReportFrequency.Monthly);
        opts.ScheduledReport.TimeOfDay.Should().Be("08:30");
        opts.ScheduledReport.DayOfWeek.Should().Be(DayOfWeek.Friday);
        opts.ScheduledReport.DayOfMonth.Should().Be(5);
    }

    // =========================================================================
    // AdminNotifications – NotificationTypes toggles
    // =========================================================================

    [Fact]
    public void Save_NotifIpBlocked_False_BindsToIpBlockedAlertEnabled_False()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new() { NotifIpBlocked = false }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.NotificationTypes.IpBlockedAlert.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Save_NotifDeliveryFailed_False_BindsToEmailDeliveryFailedEnabled_False()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new() { NotifDeliveryFailed = false }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.NotificationTypes.EmailDeliveryFailed.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Save_NotifCertExpiring_False_BindsToCertificateExpiringWarningEnabled_False()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new() { NotifCertExpiring = false }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.NotificationTypes.CertificateExpiringWarning.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Save_NotifCertExpired_False_BindsToCertificateExpiredEnabled_False()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new() { NotifCertExpired = false }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.NotificationTypes.CertificateExpired.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Save_NotifDiskSpace_False_BindsToLowDiskSpaceWarningEnabled_False()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new() { NotifDiskSpace = false }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.NotificationTypes.LowDiskSpaceWarning.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Save_NotifGraphDown_False_BindsToGraphApiConnectionErrorEnabled_False()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new() { NotifGraphDown = false }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.NotificationTypes.GraphApiConnectionError.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Save_NotifPortDown_False_BindsToPortMonitoringAlertEnabled_False()
    {
        _sut.Save(new ConfigDocument
        {
            Notification = new() { NotifPortDown = false }
        });

        var opts = Bind<AdminNotificationsOptions>(
            LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        opts.NotificationTypes.PortMonitoringAlert.Enabled.Should().BeFalse();
    }

    // =========================================================================
    // SmtpOptions – limits
    // =========================================================================

    [Fact]
    public void Save_SmtpLimits_BindToSmtpOptions()
    {
        _sut.Save(new ConfigDocument
        {
            Smtp = new()
            {
                MaxSizeBytes = 52_428_800, MaxRecipients = 800, Banner = "Relay",
                IdleTimeoutSeconds = 900, SessionTimeoutSeconds = 1800,
            }
        });

        var opts = Bind<SmtpOptions>(LoadServiceConfig(), SmtpOptions.SectionName);

        opts.MaxSizeBytes.Should().Be(52_428_800);
        opts.MaxRecipients.Should().Be(800,
            "a tenant that raised RecipientLimits must reach the service, not just the ConfigTool");
        opts.Banner.Should().Be("Relay");
        opts.IdleTimeoutSeconds.Should().Be(900);
        opts.SessionTimeoutSeconds.Should().Be(1800);
    }

    // =========================================================================
    // SmtpOptions – AuthMode backward compatibility
    // =========================================================================

    [Fact]
    public void Save_AuthModeRequired_BindsToSmtpServerEntryAuthRequired_True()
    {
        _sut.Save(new ConfigDocument
        {
            Servers = [new() { Port = 587, Mode = "StartTls", AuthMode = "Required" }]
        });

        var config = LoadServiceConfig();
        var servers = config.GetSection("Servers").Get<List<SmtpServerEntry>>() ?? [];

        servers.Should().ContainSingle()
            .Which.AuthRequired.Should().BeTrue();
    }

    [Fact]
    public void Save_AuthModeNone_BindsToSmtpServerEntryAuthRequired_False()
    {
        _sut.Save(new ConfigDocument
        {
            Servers = [new() { Port = 2525, Mode = "Plain", AuthMode = "None" }]
        });

        var config = LoadServiceConfig();
        var servers = config.GetSection("Servers").Get<List<SmtpServerEntry>>() ?? [];

        servers.Should().ContainSingle()
            .Which.AuthRequired.Should().BeFalse();
    }

    // =========================================================================
    // Round-trip: ConfigDocument → Save → IConfiguration → Bind → matches back
    // (meta-test: verifies all sections together)
    // =========================================================================

    [Fact]
    public void Save_AllMonitoringAndNotificationFields_BindCorrectlyAsServiceOptions()
    {
        var doc = new ConfigDocument
        {
            Monitoring = new()
            {
                CertWarnDays = 7,
                DiskWarnPct = 15,
                PortCheckIntervalMinutes = 10,
                GraphCheckIntervalMinutes = 20,
            },
            Notification = new()
            {
                RecipientAddresses = ["ops@corp.com"],
                NotifFrom = "noreply@corp.com",
                SubjectPrefix = "[ALERT]",
                NotifIpBlocked = false,
                NotifDeliveryFailed = false,
                NotifCertExpiring = false,
                NotifCertExpired = false,
                NotifDiskSpace = false,
                NotifGraphDown = false,
                NotifPortDown = false,
            }
        };
        _sut.Save(doc);

        var config = LoadServiceConfig();

        Bind<CertificateMonitoringOptions>(config, CertificateMonitoringOptions.SectionName)
            .WarningThresholdDays.Should().Be(7);
        Bind<DiskSpaceMonitoringOptions>(config, DiskSpaceMonitoringOptions.SectionName)
            .ThresholdPercent.Should().Be(15);
        Bind<PortMonitoringOptions>(config, PortMonitoringOptions.SectionName)
            .CheckIntervalMinutes.Should().Be(10);
        Bind<GraphApiMonitoringOptions>(config, GraphApiMonitoringOptions.SectionName)
            .CheckIntervalMinutes.Should().Be(20);

        var notif = Bind<AdminNotificationsOptions>(config, AdminNotificationsOptions.SectionName);
        notif.RecipientAddresses.Should().ContainSingle("ops@corp.com");
        notif.SenderAddress.Should().Be("noreply@corp.com");
        notif.SubjectPrefix.Should().Be("[ALERT]");
        notif.NotificationTypes.IpBlockedAlert.Enabled.Should().BeFalse();
        notif.NotificationTypes.EmailDeliveryFailed.Enabled.Should().BeFalse();
        notif.NotificationTypes.CertificateExpiringWarning.Enabled.Should().BeFalse();
        notif.NotificationTypes.CertificateExpired.Enabled.Should().BeFalse();
        notif.NotificationTypes.LowDiskSpaceWarning.Enabled.Should().BeFalse();
        notif.NotificationTypes.GraphApiConnectionError.Enabled.Should().BeFalse();
        notif.NotificationTypes.PortMonitoringAlert.Enabled.Should().BeFalse();
    }

    // =========================================================================
    // MailQueue
    // =========================================================================

    [Fact]
    public void Save_MailQueueMailDir_BindsToMailQueueOptionsMailDir()
    {
        _sut.Save(new ConfigDocument
        {
            MailQueue = new() { MailDir = "D:\\MailStorage" }
        });

        var opts = Bind<MailQueueOptions>(LoadServiceConfig(), MailQueueOptions.SectionName);

        opts.MailDir.Should().Be("D:\\MailStorage");
    }

    [Fact]
    public void Save_MailQueueRetryPolicy_BindsToMailQueueOptions()
    {
        _sut.Save(new ConfigDocument
        {
            MailQueue = new()
            {
                TransientRetryCount = 4,
                TransientRetryIntervalSeconds = 120,
                RetryIntervalSeconds = 600,
                MessageExpirationHours = 48,
            }
        });

        var opts = Bind<MailQueueOptions>(LoadServiceConfig(), MailQueueOptions.SectionName);

        opts.TransientRetryCount.Should().Be(4);
        opts.TransientRetryIntervalSeconds.Should().Be(120);
        opts.RetryIntervalSeconds.Should().Be(600);
        opts.MessageExpirationHours.Should().Be(48);
    }

    // =========================================================================
    // Metrics  (SectionName = "Metrics")
    // =========================================================================

    [Fact]
    public void Save_MetricsEnabled_False_BindsToMetricsOptionsEnabled_False()
    {
        _sut.Save(new ConfigDocument { Metrics = new() { Enabled = false } });

        var opts = Bind<MetricsOptions>(LoadServiceConfig(), MetricsOptions.SectionName);

        opts.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Save_LoggingRetentionDays_BindsToLogFilesOptions()
    {
        _sut.Save(new ConfigDocument { Logging = new() { RetentionDays = 21, ErrorRetentionDays = 120 } });

        var opts = Bind<LogFilesOptions>(LoadServiceConfig(), LogFilesOptions.SectionName);

        opts.RetentionDays.Should().Be(21);
        opts.ErrorRetentionDays.Should().Be(120);
    }

    [Fact]
    public void Save_LoggingMessageDetails_BindsToLogFilesOptions()
    {
        _sut.Save(new ConfigDocument { Logging = new() { MessageDetails = true } });

        Bind<LogFilesOptions>(LoadServiceConfig(), LogFilesOptions.SectionName).MessageDetails.Should().BeTrue();
    }

    [Fact]
    public void Save_MetricsRetentionDays_BindsToMetricsOptionsRetentionDays()
    {
        _sut.Save(new ConfigDocument { Metrics = new() { RetentionDays = 30 } });

        var opts = Bind<MetricsOptions>(LoadServiceConfig(), MetricsOptions.SectionName);

        opts.RetentionDays.Should().Be(30);
    }

    [Fact]
    public void Save_MetricsCleanupIntervalHours_BindsToMetricsOptionsCleanupIntervalHours()
    {
        _sut.Save(new ConfigDocument { Metrics = new() { CleanupIntervalHours = 12 } });

        var opts = Bind<MetricsOptions>(LoadServiceConfig(), MetricsOptions.SectionName);

        opts.CleanupIntervalHours.Should().Be(12);
    }

    [Fact]
    public void Save_MetricsPerfEnabled_False_BindsToPerformanceMetricsOptionsEnabled_False()
    {
        _sut.Save(new ConfigDocument { Metrics = new() { PerfMetricsEnabled = false } });

        var opts = Bind<MetricsOptions>(LoadServiceConfig(), MetricsOptions.SectionName);

        opts.PerformanceMetrics.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Save_MetricsPerfMemoryIntervalSeconds_BindsToPerformanceMetricsOptionsMemoryIntervalSeconds()
    {
        _sut.Save(new ConfigDocument { Metrics = new() { PerfMemoryIntervalSeconds = 120 } });

        var opts = Bind<MetricsOptions>(LoadServiceConfig(), MetricsOptions.SectionName);

        opts.PerformanceMetrics.MemoryIntervalSeconds.Should().Be(120);
    }

    [Fact]
    public void Save_MetricsPerfCpuIntervalSeconds_BindsToPerformanceMetricsOptionsCpuIntervalSeconds()
    {
        _sut.Save(new ConfigDocument { Metrics = new() { PerfCpuIntervalSeconds = 30 } });

        var opts = Bind<MetricsOptions>(LoadServiceConfig(), MetricsOptions.SectionName);

        opts.PerformanceMetrics.CpuIntervalSeconds.Should().Be(30);
    }

    [Fact]
    public void Save_MetricsPerfDiskIntervalSeconds_BindsToPerformanceMetricsOptionsDiskIntervalSeconds()
    {
        _sut.Save(new ConfigDocument { Metrics = new() { PerfDiskIntervalSeconds = 600 } });

        var opts = Bind<MetricsOptions>(LoadServiceConfig(), MetricsOptions.SectionName);

        opts.PerformanceMetrics.DiskIntervalSeconds.Should().Be(600);
    }

    // =========================================================================
    // Users (SmtpAccessOptions binds at the config root)
    // =========================================================================

    [Fact]
    public void Save_DisabledUser_BindsToUserEntryEnabledFalse()
    {
        // Regression: the runtime UserEntry was missing the Enabled property,
        // so users disabled in the ConfigTool could still authenticate.
        _sut.Save(new ConfigDocument
        {
            Access = new()
            {
                Users = [new ConfigDocument.UserEntry { Username = "alice", Password = "pw", Enabled = false }],
            },
        });

        var opts = new SmtpAccessOptions();
        LoadServiceConfig().Bind(opts);

        opts.Users.Should().ContainSingle();
        opts.Users[0].Username.Should().Be("alice");
        opts.Users[0].Enabled.Should().BeFalse();
    }

    // =========================================================================
    // UpdateCheck
    // =========================================================================

    [Fact]
    public void Save_UpdateCheckEnabled_BindsToUpdateCheckEnabled()
    {
        _sut.Save(new ConfigDocument { Monitoring = new() { UpdateCheckEnabled = true } });

        var opts = Bind<UpdateCheckOptions>(LoadServiceConfig(), UpdateCheckOptions.SectionName);

        opts.Enabled.Should().BeTrue();
    }

    // =========================================================================
    // Telemetry
    // =========================================================================

    [Fact]
    public void Save_TelemetryEnabled_BindsToTelemetryOptionsEnabled()
    {
        _sut.Save(new ConfigDocument { Monitoring = new() { TelemetryEnabled = true } });

        var opts = Bind<TelemetryOptions>(LoadServiceConfig(), TelemetryOptions.SectionName);

        opts.Enabled.Should().BeTrue();
    }

    [Fact]
    public void Save_TelemetryDisabled_BindsToTelemetryOptionsDisabled()
    {
        _sut.Save(new ConfigDocument { Monitoring = new() { TelemetryEnabled = false } });

        var opts = Bind<TelemetryOptions>(LoadServiceConfig(), TelemetryOptions.SectionName);

        opts.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Save_NotifUpdateAvailable_True_BindsToUpdateAvailableEnabled_True()
    {
        _sut.Save(new ConfigDocument { Notification = new() { NotifUpdateAvailable = true } });

        var notif = Bind<AdminNotificationsOptions>(LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        notif.NotificationTypes.UpdateAvailable.Enabled.Should().BeTrue();
    }

    // =========================================================================
    // Backup
    // =========================================================================

    [Fact]
    public void Save_NotifBackup_False_BindsToBackupResultEnabled_False()
    {
        _sut.Save(new ConfigDocument { Notification = new() { NotifBackup = false } });

        var notif = Bind<AdminNotificationsOptions>(LoadServiceConfig(), AdminNotificationsOptions.SectionName);

        notif.NotificationTypes.BackupResult.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Backup_AllFields_BindToBackupOptions()
    {
        _sut.Save(new ConfigDocument
        {
            Backup = new ConfigDocument.BackupSection
            {
                BackupEnabled = true,
                Frequency = "Weekly",
                TimeOfDay = "04:15",
                DayOfWeek = "Wednesday",
                MaxBackups = 7,
                Directory = @"D:\backups",
                Password = "backup-secret",
                EmailEnabled = true,
                EmailRecipients = ["ops@corp.com", "admin@corp.com"],
            },
        });

        var opts = Bind<BackupOptions>(LoadServiceConfig(), BackupOptions.SectionName);

        opts.Enabled.Should().BeTrue();
        opts.Frequency.Should().Be(BackupFrequency.Weekly);
        opts.TimeOfDay.Should().Be("04:15");
        opts.DayOfWeek.Should().Be(DayOfWeek.Wednesday);
        opts.MaxBackups.Should().Be(7);
        opts.Directory.Should().Be(@"D:\backups");
        opts.Email.Enabled.Should().BeTrue();
        opts.Email.Recipients.Should().BeEquivalentTo("ops@corp.com", "admin@corp.com");
    }

    [Fact]
    public void Backup_Password_IsWrittenEncrypted()
    {
        _sut.Save(new ConfigDocument
        {
            Backup = new ConfigDocument.BackupSection { Password = "backup-secret" },
        });

        var raw = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(_filePath))!;
        raw["Backup"]!["Password"]!.GetValue<string>().Should().StartWith("ENC[").And.EndWith("]");
    }

    [Fact]
    public void Recommendations_Dismissed_BindsToRecommendationOptions()
    {
        _sut.Save(new ConfigDocument
        {
            Recommendations = new ConfigDocument.RecommendationsSection
            {
                Dismissed = ["telemetry", "log-level"],
            },
        });

        var opts = Bind<RecommendationOptions>(LoadServiceConfig(), RecommendationOptions.SectionName);

        opts.Dismissed.Should().Equal("telemetry", "log-level");
    }

    [Fact]
    public void Recommendations_NothingDismissed_BindsToAnEmptyList()
    {
        _sut.Save(new ConfigDocument());

        var opts = Bind<RecommendationOptions>(LoadServiceConfig(), RecommendationOptions.SectionName);

        opts.Dismissed.Should().BeEmpty();
    }

    // =========================================================================
    // MalwareScan
    // =========================================================================

    [Fact]
    public void MalwareScan_Scalars_BindToMalwareScanOptions()
    {
        _sut.Save(new ConfigDocument
        {
            MalwareScan = new()
            {
                Mode = "Enforce",
                TimeoutSeconds = 45,
                MaxScanBytes = 1_048_576,
                BlockedRecordRetentionDays = 90,
            },
        });

        var opts = Bind<MalwareScanOptions>(LoadServiceConfig(), MalwareScanOptions.SectionName);

        opts.Mode.Should().Be(MalwareScanMode.Enforce, "the string must bind onto the enum");
        opts.TimeoutSeconds.Should().Be(45);
        opts.MaxScanBytes.Should().Be(1_048_576);
        opts.BlockedRecordRetentionDays.Should().Be(90);
    }

    [Fact]
    public void MalwareScan_DefaultDocument_BindsToAuditMode()
    {
        _sut.Save(new ConfigDocument());

        var opts = Bind<MalwareScanOptions>(LoadServiceConfig(), MalwareScanOptions.SectionName);

        opts.Mode.Should().Be(MalwareScanMode.Audit,
            "a freshly written config observes rather than rejects until the operator opts in");
    }

    [Fact]
    public void MalwareScan_AllowedContentHashes_BindToMalwareScanOptions()
    {
        _sut.Save(new ConfigDocument
        {
            MalwareScan = new()
            {
                AllowedContentHashes =
                [
                    new() { Sha256 = "aabbcc", Note = "vendor macro sheet", AddedAt = new DateTime(2026, 8, 1) },
                    new() { Sha256 = "ddeeff" },
                ],
            },
        });

        var opts = Bind<MalwareScanOptions>(LoadServiceConfig(), MalwareScanOptions.SectionName);

        opts.AllowedContentHashes.Should().HaveCount(2);
        opts.AllowedContentHashes[0].Sha256.Should().Be("aabbcc");
        opts.AllowedContentHashes[0].Note.Should().Be("vendor macro sheet");
        opts.AllowedContentHashes[1].Sha256.Should().Be("ddeeff");
    }

    [Fact]
    public void MalwareScan_BypassLists_BindToMalwareScanOptions()
    {
        _sut.Save(new ConfigDocument
        {
            MalwareScan = new()
            {
                BypassAuthenticatedUsers = ["legacyapp"],
                BypassIpAddresses = ["10.1.0.0/16", "192.168.0.5"],
            },
        });

        var opts = Bind<MalwareScanOptions>(LoadServiceConfig(), MalwareScanOptions.SectionName);

        opts.BypassAuthenticatedUsers.Should().Equal("legacyapp");
        opts.BypassIpAddresses.Should().Equal("10.1.0.0/16", "192.168.0.5");
    }

    [Fact]
    public void MalwareScan_BypassIpComment_SurvivesASaveLoadRoundTrip()
    {
        // The reported defect: the dialog offered a comment, nothing persisted it, and editing
        // showed an empty field again.
        _sut.Save(new ConfigDocument
        {
            MalwareScan = new()
            {
                BypassIpAddresses = ["10.1.0.0/16"],
                BypassIpComments = new() { ["10.1.0.0/16"] = "ERP host" },
            },
        });

        _sut.Load().MalwareScan.BypassIpComments["10.1.0.0/16"].Should().Be("ERP host");
    }

    [Fact]
    public void MalwareScan_CommentForARemovedAddress_IsNotPersisted()
    {
        // Otherwise an orphaned note would reappear the next time the same address is added.
        _sut.Save(new ConfigDocument
        {
            MalwareScan = new()
            {
                BypassIpAddresses = ["10.1.0.0/16"],
                BypassIpComments = new()
                {
                    ["10.1.0.0/16"] = "kept",
                    ["192.168.0.1"] = "address is gone",
                },
            },
        });

        var comments = _sut.Load().MalwareScan.BypassIpComments;

        comments.Should().ContainKey("10.1.0.0/16");
        comments.Should().NotContainKey("192.168.0.1");
    }

    [Fact]
    public void MalwareScan_BypassIpComments_DoNotReachTheRuntimeOptions()
    {
        // The service matches on addresses only; the notes must not disturb that binding.
        _sut.Save(new ConfigDocument
        {
            MalwareScan = new()
            {
                BypassIpAddresses = ["10.1.0.0/16"],
                BypassIpComments = new() { ["10.1.0.0/16"] = "ERP host" },
            },
        });

        var opts = Bind<MalwareScanOptions>(LoadServiceConfig(), MalwareScanOptions.SectionName);

        opts.BypassIpAddresses.Should().Equal("10.1.0.0/16");
    }

    [Fact]
    public void MalwareScan_EmptyBypassLists_BindToEmptyLists()
    {
        // Array-merge guard: these lists must stay empty in appsettings.json, or a shorter
        // user list would inherit trailing default entries by index.
        _sut.Save(new ConfigDocument());

        var opts = Bind<MalwareScanOptions>(LoadServiceConfig(), MalwareScanOptions.SectionName);

        opts.BypassAuthenticatedUsers.Should().BeEmpty();
        opts.BypassIpAddresses.Should().BeEmpty();
        opts.AllowedContentHashes.Should().BeEmpty();
    }

    [Fact]
    public void Save_NotifMalwareDetected_False_BindsToMalwareDetectedEnabled_False()
    {
        _sut.Save(new ConfigDocument { Notification = new() { NotifMalwareDetected = false } });

        LoadServiceConfig()["AdminNotifications:NotificationTypes:MalwareDetected:Enabled"]
            .Should().Be("False");
    }

    [Fact]
    public void Save_NotifMalwareScanFailure_False_BindsToMalwareScanFailureEnabled_False()
    {
        _sut.Save(new ConfigDocument { Notification = new() { NotifMalwareScanFailure = false } });

        LoadServiceConfig()["AdminNotifications:NotificationTypes:MalwareScanFailure:Enabled"]
            .Should().Be("False");
    }

    [Fact]
    public void Save_NotifQueueStalled_False_BindsToQueueStalledEnabled_False()
    {
        _sut.Save(new ConfigDocument { Notification = new() { NotifQueueStalled = false } });

        Bind<AdminNotificationsOptions>(LoadServiceConfig(), AdminNotificationsOptions.SectionName)
            .NotificationTypes.QueueStalled.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Save_NotifConfigDecryption_False_BindsToConfigDecryptionErrorEnabled_False()
    {
        _sut.Save(new ConfigDocument { Notification = new() { NotifConfigDecryption = false } });

        LoadServiceConfig()["AdminNotifications:NotificationTypes:ConfigDecryptionError:Enabled"]
            .Should().Be("False");
    }

    // =========================================================================
    // MessageRules
    // =========================================================================

    [Fact]
    public void Save_MessageRules_ScalarsBindToMessageRulesOptions()
    {
        _sut.Save(new ConfigDocument
        {
            MessageRules = new()
            {
                Enabled = true,
                MaxBodyScanBytes = 2048,
                RegexTimeoutMs = 250,
                StoreDiscardedMessages = true,
                DiscardRecordRetentionDays = 30,
            },
        });

        var opts = Bind<MessageRulesOptions>(LoadServiceConfig(), MessageRulesOptions.SectionName);

        opts.Enabled.Should().BeTrue();
        opts.MaxBodyScanBytes.Should().Be(2048);
        opts.RegexTimeoutMs.Should().Be(250);
        opts.StoreDiscardedMessages.Should().BeTrue();
        opts.DiscardRecordRetentionDays.Should().Be(30);
    }

    [Fact]
    public void Save_MessageRules_RuleBindsWithConditionsAndActions()
    {
        _sut.Save(new ConfigDocument
        {
            MessageRules = new()
            {
                Enabled = true,
                Rules =
                [
                    new ConfigDocument.MessageRuleEntry
                    {
                        Name = "External disclaimer",
                        Mode = "Enforce",
                        Match = "Any",
                        StopProcessing = true,
                        Conditions =
                        [
                            new() { Field = "EnvelopeRecipient", Operator = "DomainIs", Value = "@partner.test", Negate = true },
                            new() { Field = "Header", Operator = "Exists", HeaderName = "X-Internal" },
                        ],
                        Actions =
                        [
                            new() { Type = "PrependBody", Value = "EXTERNAL", Html = "<b>EXTERNAL</b>" },
                            new() { Type = "AddRecipient", Recipient = "Bcc", Value = "archive@example.com" },
                            new() { Type = "Reject", SmtpCode = 554, Value = "no" },
                        ],
                    },
                ],
            },
        });

        var rule = Bind<MessageRulesOptions>(LoadServiceConfig(), MessageRulesOptions.SectionName)
            .Rules.Should().ContainSingle().Subject;

        rule.Name.Should().Be("External disclaimer");
        rule.Mode.Should().Be(MessageRuleMode.Enforce);
        rule.Match.Should().Be(ConditionMatch.Any);
        rule.StopProcessing.Should().BeTrue();

        rule.Conditions.Should().HaveCount(2);
        rule.Conditions[0].Field.Should().Be(RuleConditionField.EnvelopeRecipient);
        rule.Conditions[0].Operator.Should().Be(RuleConditionOperator.DomainIs);
        rule.Conditions[0].Negate.Should().BeTrue();
        rule.Conditions[1].HeaderName.Should().Be("X-Internal");

        rule.Actions.Should().HaveCount(3);
        rule.Actions[0].Type.Should().Be(RuleActionType.PrependBody);
        rule.Actions[0].Html.Should().Be("<b>EXTERNAL</b>");
        rule.Actions[1].Recipient.Should().Be(RecipientKind.Bcc);
        rule.Actions[2].SmtpCode.Should().Be(554);
    }

    [Fact]
    public void Save_MessageRules_PreservesRuleOrderThroughBinding()
    {
        _sut.Save(new ConfigDocument
        {
            MessageRules = new()
            {
                Rules =
                [
                    new() { Name = "zeta", Actions = [new() { Type = "Discard" }] },
                    new() { Name = "alpha", Actions = [new() { Type = "Discard" }] },
                    new() { Name = "mid", Actions = [new() { Type = "Discard" }] },
                ],
            },
        });

        Bind<MessageRulesOptions>(LoadServiceConfig(), MessageRulesOptions.SectionName)
            .Rules.Select(r => r.Name).Should().Equal("zeta", "alpha", "mid");
    }

    [Fact]
    public void Save_MessageRules_EmptyRuleList_BindsToAnEmptyList()
    {
        // The array-merge guard: a default rule in appsettings.json would leak into a shorter
        // user list by index, because IConfiguration merges arrays element by element.
        _sut.Save(new ConfigDocument { MessageRules = new() { Enabled = true } });

        Bind<MessageRulesOptions>(LoadServiceConfig(), MessageRulesOptions.SectionName)
            .Rules.Should().BeEmpty();
    }

    [Fact]
    public void Save_MessageRules_WritesOnlyThePropertiesAnActionUses()
    {
        // RuleAction is one wide class; writing every null would make the file unreadable and
        // would suggest an action carries values it never looks at.
        _sut.Save(new ConfigDocument
        {
            MessageRules = new()
            {
                Rules =
                [
                    new()
                    {
                        Name = "r",
                        Actions =
                        [
                            new() { Type = "PrefixSubject", Value = "[TAG] ", HeaderName = "X-Ignored", SmtpCode = 550 },
                        ],
                    },
                ],
            },
        });

        var config = LoadServiceConfig();
        config["MessageRules:Rules:0:Actions:0:Value"].Should().Be("[TAG] ");
        config["MessageRules:Rules:0:Actions:0:HeaderName"].Should().BeNull("PrefixSubject has no header name");
        config["MessageRules:Rules:0:Actions:0:SmtpCode"].Should().BeNull("PrefixSubject has no reply code");
    }

    [Fact]
    public void Save_MessageRules_SubjectPrefixKeepsItsTrailingSpace()
    {
        // The reported defect: a prefix of "[EXTERNAL] " trimmed on the way to disk produces
        // "[EXTERNAL]Quarterly report" at the recipient. The space is part of the text.
        _sut.Save(new ConfigDocument
        {
            MessageRules = new()
            {
                Rules =
                [
                    new()
                    {
                        Name = "tag",
                        Actions = [new() { Type = "PrefixSubject", Value = "[EXTERNAL] " }],
                    },
                ],
            },
        });

        LoadServiceConfig()["MessageRules:Rules:0:Actions:0:Value"].Should().Be("[EXTERNAL] ");

        _sut.Load().MessageRules.Rules[0].Actions[0].Value.Should().Be("[EXTERNAL] ");

        Bind<MessageRulesOptions>(LoadServiceConfig(), MessageRulesOptions.SectionName)
            .Rules[0].Actions[0].Value.Should().Be("[EXTERNAL] ");
    }

    [Fact]
    public void Save_MessageRules_BodyTextKeepsItsWhitespace()
    {
        _sut.Save(new ConfigDocument
        {
            MessageRules = new()
            {
                Rules =
                [
                    new()
                    {
                        Name = "disclaimer",
                        Actions = [new() { Type = "AppendBody", Value = "\n\n  -- sent via the relay\n" }],
                    },
                ],
            },
        });

        _sut.Load().MessageRules.Rules[0].Actions[0].Value
            .Should().Be("\n\n  -- sent via the relay\n", "indentation and blank lines carry the layout");
    }

    [Fact]
    public void Save_MessageRules_RoundTripsThroughLoad()
    {
        var original = new ConfigDocument
        {
            MessageRules = new()
            {
                Enabled = true,
                Rules =
                [
                    new()
                    {
                        Name = "round trip",
                        Mode = "Enforce",
                        Match = "Any",
                        Description = "keeps its shape",
                        Conditions = [new() { Field = "Subject", Operator = "Contains", Value = "x", Negate = true }],
                        Actions = [new() { Type = "SetHeader", HeaderName = "X-Tag", Value = "y" }],
                    },
                ],
            },
        };

        _sut.Save(original);
        var reloaded = _sut.Load().MessageRules;

        reloaded.Enabled.Should().BeTrue();
        var rule = reloaded.Rules.Should().ContainSingle().Subject;
        rule.Name.Should().Be("round trip");
        rule.Mode.Should().Be("Enforce");
        rule.Match.Should().Be("Any");
        rule.Description.Should().Be("keeps its shape");
        rule.Conditions.Should().ContainSingle().Which.Negate.Should().BeTrue();
        rule.Actions.Should().ContainSingle().Which.HeaderName.Should().Be("X-Tag");
    }

    // =========================================================================
    // SenderRouting
    // =========================================================================

    [Fact]
    public void Save_SenderRouting_BindsToSenderRoutingOptions()
    {
        var doc = new ConfigDocument();
        doc.SenderRouting.SrEnabled = true;
        doc.SenderRouting.SrRelayMailbox = "relay@corp.com";
        doc.SenderRouting.SrRelayCacheMinutes = 15;

        _sut.Save(doc);
        var opts = Bind<SenderRoutingOptions>(LoadServiceConfig(), SenderRoutingOptions.SectionName);

        opts.Enabled.Should().BeTrue();
        opts.RelayMailbox.Should().Be("relay@corp.com");
        opts.RelayCacheMinutes.Should().Be(15);
    }

    [Fact]
    public void Save_SenderRoutingRoutes_BindToSenderRouteOptions()
    {
        var doc = new ConfigDocument();
        doc.SenderRouting.SrEnabled = true;
        doc.SenderRouting.SrRoutes =
        [
            new ConfigDocument.SenderRouteEntry { Sender = "pf@corp.com", Mailbox = "relay@corp.com" },
            new ConfigDocument.SenderRouteEntry { Sender = "@lists.corp.com", Mailbox = "listrelay@corp.com" },
        ];

        _sut.Save(doc);
        var opts = Bind<SenderRoutingOptions>(LoadServiceConfig(), SenderRoutingOptions.SectionName);

        opts.Routes.Should().HaveCount(2);
        opts.Routes[0].Sender.Should().Be("pf@corp.com");
        opts.Routes[0].Mailbox.Should().Be("relay@corp.com");
        opts.Routes[1].Sender.Should().Be("@lists.corp.com");
        opts.Routes[1].Mailbox.Should().Be("listrelay@corp.com");
    }

    [Fact]
    public void Save_SenderRoutingWithoutRoutes_WritesAnEmptyArray()
    {
        // Array defaults must never live in appsettings.json: IConfiguration merges arrays by
        // index, so a shorter user list would inherit trailing default entries.
        var doc = new ConfigDocument();
        doc.SenderRouting.SrEnabled = true;

        _sut.Save(doc);
        var opts = Bind<SenderRoutingOptions>(LoadServiceConfig(), SenderRoutingOptions.SectionName);

        opts.Routes.Should().BeEmpty();
    }

    [Fact]
    public void Save_SenderValidationGroupAndDomainFlags_BindToSenderValidationOptions()
    {
        var doc = new ConfigDocument();
        doc.SenderValidation.SvEnabled = true;
        doc.SenderValidation.SvAcceptMailboxless = true;

        _sut.Save(doc);
        var opts = Bind<SenderValidationOptions>(LoadServiceConfig(), SenderValidationOptions.SectionName);

        opts.AcceptMailboxlessSenders.Should().BeTrue();
    }
}
