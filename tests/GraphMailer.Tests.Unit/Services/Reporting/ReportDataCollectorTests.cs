using System.Text.Json;
using FluentAssertions;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Services;
using GraphMailer.Service.Services.Advisor;
using GraphMailer.Service.Services.Reporting;
using GraphMailer.Service.Services.UpdateCheck;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace GraphMailer.Tests.Unit.Services.Reporting;

public sealed class ReportDataCollectorTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "gm-collector-" + Guid.NewGuid().ToString("N"));

    public ReportDataCollectorTests() => Directory.CreateDirectory(_temp);

    public void Dispose()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        try { Directory.Delete(_temp, recursive: true); } catch { /* SQLite handle */ }
    }

    private static IOptionsMonitor<T> Monitor<T>(T value)
    {
        var m = Substitute.For<IOptionsMonitor<T>>();
        m.CurrentValue.Returns(value);
        return m;
    }

    private MetricsService SeedMetrics()
    {
        var svc = new MetricsService(
            Monitor(new MetricsOptions { Enabled = true, BasePath = _temp }),
            NullLogger<MetricsService>.Instance);
        return svc;
    }

    /// <summary>
    /// Builds a collector whose configuration satisfies every recommendation rule except the ones
    /// a test deliberately switches off, so a test about (say) telemetry is not swamped by
    /// unrelated hints. <paramref name="dismissed"/> feeds the operator's hidden-tip list.
    /// </summary>
    private ReportDataCollector CreateCollector(
        bool updateCheckEnabled = true,
        bool telemetryEnabled = true,
        bool senderValidationEnabled = true,
        bool backupEnabled = true,
        bool ndrEnabled = true,
        string logLevel = "Information",
        IEnumerable<string>? dismissed = null,
        IGraphConnectivityProbe? probe = null)
        => new(
            Monitor(new MailQueueOptions { MailDir = Path.Combine(_temp, "mail") }),
            Monitor(new MetricsOptions { Enabled = true, BasePath = _temp }),
            Monitor(new CertificateOptions()),
            Monitor(new CertificateMonitoringOptions()),
            Monitor(new DiskSpaceMonitoringOptions()),
            Monitor(new List<SmtpServerEntry>()),
            Monitor(new UpdateCheckOptions { Enabled = updateCheckEnabled }),
            Monitor(new TelemetryOptions { Enabled = telemetryEnabled }),
            // No tenant/client id → the Graph-dependent rules stay silent unless a test sets them.
            Monitor(new GraphApiOptions()),
            Monitor(new SenderValidationOptions { Enabled = senderValidationEnabled }),
            // Off keeps the malware-scan rules out of these assertions: switching scanning off
            // is a deliberate choice the advisor deliberately stays quiet about.
            Monitor(new MalwareScanOptions { Mode = MalwareScanMode.Off }),
            Monitor(new BackupOptions { Enabled = backupEnabled }),
            Monitor(new NdrOptions { Enabled = ndrEnabled }),
            Monitor(new AdminNotificationsOptions { RecipientAddresses = ["ops@corp.com"] }),
            Monitor(new RecommendationOptions { Dismissed = [.. dismissed ?? []] }),
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Serilog:MinimumLevel:Default"] = logLevel })
                .Build(),
            new EphemeralDataProtectionProvider(),
            probe ?? Substitute.For<IGraphConnectivityProbe>(),
            NullLogger<ReportDataCollector>.Instance)
        {
            // Keep the test hermetic: never read the machine's real %ProgramData% status file.
            UpdateStatusPath = Path.Combine(_temp, "update-status.json"),
            FirewallRuleProbe = () => null,
            ServiceAccountProbe = () => GraphMailer.Service.Infrastructure.Security.ServiceAccountKind.Unknown,
        };

    private void WriteUpdateStatus(UpdateCheckStatus status)
        => status.Save(Path.Combine(_temp, "update-status.json"));

    private void WriteFailedMeta(MailMetadata meta)
    {
        var dir = Path.Combine(_temp, "mail", "failed");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{meta.MessageId}.meta.json"), JsonSerializer.Serialize(meta));
    }

    [Fact]
    public async Task Collect_AggregatesDeliveredFailedAndTopHosts()
    {
        var metrics = SeedMetrics();
        await metrics.RecordEmailReceivedAsync(new ReceivedEmailEvent
            { From = "a@corp.com", To = ["x@ext.com"], MessageId = "m1", ClientIp = "10.0.0.5" });
        await metrics.RecordEmailReceivedAsync(new ReceivedEmailEvent
            { From = "b@corp.com", To = ["y@ext.com"], MessageId = "m2", ClientIp = "10.0.0.5" });
        await metrics.RecordEmailSentAsync(new SentEmailEvent
            { From = "a@corp.com", To = ["x@ext.com"], MessageId = "m1" });
        await metrics.RecordEmailFailedAsync("m3", "550 rejected", "c@corp.com");

        var data = await CreateCollector().CollectAsync(new ScheduledReportOptions { Frequency = ReportFrequency.Weekly }, DateTimeOffset.Now);

        data.Delivered.Should().Be(1);
        data.Failed.Should().Be(1);
        data.TopHosts.Should().ContainSingle(h => h.Name == "10.0.0.5" && h.Count == 2);
        data.Title.Should().Be("Weekly Operations Report");
    }

    [Fact]
    public async Task Collect_ReadsFailedQueueFolder()
    {
        WriteFailedMeta(new MailMetadata
        {
            MessageId = "fail-1",
            From = "app@corp.com",
            To = ["dest@ext.com"],
            Subject = "Nightly export",
            LastError = "MailboxNotEnabledForRESTAPI",
            RetryCount = 10,
            Status = "failed",
            LastAttemptAt = DateTime.UtcNow,
        });

        var data = await CreateCollector().CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        data.FailedQueueCount.Should().Be(1);
        data.FailedQueueItems.Should().ContainSingle();
        data.FailedQueueItems[0].Subject.Should().Be("Nightly export");
        data.FailedQueueItems[0].LastError.Should().Be("MailboxNotEnabledForRESTAPI");
    }

    [Fact]
    public async Task Collect_SentWithDuration_ReportsAvgAndPeakDelivery()
    {
        // Regression: MAX(duration_ms) on the INT column comes back as long (SQLite keeps
        // column affinity), while AVG always yields double — the collector once dropped
        // the long and rendered "no data" next to a populated average.
        var metrics = SeedMetrics();
        await metrics.RecordEmailSentAsync(new SentEmailEvent
            { From = "a@corp.com", To = ["x@ext.com"], MessageId = "m1", DurationMs = 200 });
        await metrics.RecordEmailSentAsync(new SentEmailEvent
            { From = "a@corp.com", To = ["y@ext.com"], MessageId = "m2", DurationMs = 400 });

        var data = await CreateCollector().CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        data.AvgDeliveryMs.Should().Be(300);
        data.PeakDeliveryMs.Should().Be(400);
    }

    [Fact]
    public async Task Collect_UpdateAvailable_ReportsSoftwareUpdateWarning()
    {
        WriteUpdateStatus(new UpdateCheckStatus
        {
            CurrentVersion = "1.2.0.100",
            LatestVersion = "1.3.0.200",
            UpdateAvailable = true,
            LastCheckUtc = DateTime.UtcNow,
        });

        var data = await CreateCollector(updateCheckEnabled: true).CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        var row = data.Health.Should().ContainSingle(h => h.Component == "Software Update").Subject;
        row.Status.Should().Be(HealthStatus.Warning);
        row.Detail.Should().Contain("1.3.0.200").And.Contain("1.2.0.100");
    }

    [Fact]
    public async Task Collect_UpToDate_ReportsSoftwareUpdateOk()
    {
        WriteUpdateStatus(new UpdateCheckStatus
        {
            CurrentVersion = "1.3.0.200",
            LatestVersion = "1.3.0.200",
            UpdateAvailable = false,
            LastCheckUtc = new DateTime(2026, 7, 18, 6, 0, 0, DateTimeKind.Utc),
        });

        var data = await CreateCollector(updateCheckEnabled: true).CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        var row = data.Health.Should().ContainSingle(h => h.Component == "Software Update").Subject;
        row.Status.Should().Be(HealthStatus.Ok);
        row.Detail.Should().Contain("Up to date").And.Contain("2026-07-18");
    }

    [Fact]
    public async Task Collect_NoUpdateStatusFile_ReportsSoftwareUpdateUnknown()
    {
        var disabled = await CreateCollector(updateCheckEnabled: false).CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);
        disabled.Health.Should().ContainSingle(h => h.Component == "Software Update")
            .Which.Should().Match<HealthItem>(h => h.Status == HealthStatus.Unknown && h.Detail == "Update check disabled");

        var enabled = await CreateCollector(updateCheckEnabled: true).CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);
        enabled.Health.Should().ContainSingle(h => h.Component == "Software Update")
            .Which.Should().Match<HealthItem>(h => h.Status == HealthStatus.Unknown && h.Detail == "No check has run yet");
    }

    [Fact]
    public async Task Collect_UpdateCheckFailedWithoutResult_ReportsSoftwareUpdateUnknown()
    {
        WriteUpdateStatus(new UpdateCheckStatus
        {
            LastError = "GitHub unreachable",
            LastCheckUtc = DateTime.UtcNow,
        });

        var data = await CreateCollector(updateCheckEnabled: true).CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        var row = data.Health.Should().ContainSingle(h => h.Component == "Software Update").Subject;
        row.Status.Should().Be(HealthStatus.Unknown);
        row.Detail.Should().Contain("GitHub unreachable");
    }

    [Fact]
    public async Task Collect_BothOptInFeaturesDisabled_RecommendsUpdateCheckAndTelemetry()
    {
        var data = await CreateCollector(updateCheckEnabled: false, telemetryEnabled: false)
            .CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        data.Recommendations.Should().HaveCount(2);
        data.Recommendations.Should().Contain(r => r.Id == RecommendationIds.UpdateCheck);
        data.Recommendations.Should().Contain(r => r.Id == RecommendationIds.Telemetry);
    }

    [Fact]
    public async Task Collect_OnlyTelemetryDisabled_RecommendsTelemetryOnly()
    {
        var data = await CreateCollector(telemetryEnabled: false)
            .CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        data.Recommendations.Should().ContainSingle().Which.Id.Should().Be(RecommendationIds.Telemetry);
    }

    [Fact]
    public async Task Collect_EverythingRecommendedIsConfigured_RecommendsNothing()
    {
        var data = await CreateCollector().CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        data.Recommendations.Should().BeEmpty("an install with everything enabled must never be nagged");
    }

    [Fact]
    public async Task Collect_ServiceSideInputMatchesRules_SurfacesEachDisabledFeature()
    {
        // Guards the service-side RecommendationInput adapter: a monitor that is wired to the
        // wrong option would silently drop its hint from every report.
        var data = await CreateCollector(
                senderValidationEnabled: false, backupEnabled: false, ndrEnabled: false, logLevel: "Debug")
            .CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        // Sender validation needs a configured Graph app; this collector has none, so it stays silent.
        data.Recommendations.Select(r => r.Id).Should().BeEquivalentTo(
            [RecommendationIds.ConfigBackup, RecommendationIds.Ndr, RecommendationIds.LogLevel]);
    }

    [Fact]
    public async Task Collect_DismissedRecommendation_IsOmittedFromTheReport()
    {
        var data = await CreateCollector(telemetryEnabled: false, backupEnabled: false,
                                   dismissed: [RecommendationIds.Telemetry])
            .CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        data.Recommendations.Should().ContainSingle().Which.Id.Should().Be(RecommendationIds.ConfigBackup);
    }

    [Fact]
    public async Task Collect_DisabledOptInFeatures_DoNotAffectHealthSeverity()
    {
        // Recommendations are informational: they must not push the report into a
        // warning/error state, or the severity banner would cry wolf every single time.
        var data = await CreateCollector(updateCheckEnabled: false, telemetryEnabled: false,
                                   backupEnabled: false, ndrEnabled: false)
            .CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);
        var baseline = await CreateCollector().CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        // Compared against an otherwise identical install with nothing to recommend, so the
        // machine's own health (disk space, certificates) does not colour the assertion.
        data.Recommendations.Should().NotBeEmpty();
        baseline.Recommendations.Should().BeEmpty();
        data.WarningCount.Should().Be(baseline.WarningCount);
        data.ErrorCount.Should().Be(baseline.ErrorCount);
        data.Health.Should().NotContain(h => h.Component == "Telemetry");
        data.Health.Should().ContainSingle(h => h.Component == "Software Update")
            .Which.Status.Should().Be(HealthStatus.Unknown, "a disabled update check is a choice, not a warning");
    }

    // ── Graph permissions health item ────────────────────────────────────────

    private static IGraphConnectivityProbe ProbeReturning(params string[] roles)
    {
        var probe = Substitute.For<IGraphConnectivityProbe>();
        probe.ProbeAsync(Arg.Any<CancellationToken>()).Returns(new GraphProbeResult(roles));
        return probe;
    }

    private static IOptionsMonitor<GraphApiOptions> ConfiguredGraph()
        => Monitor(new GraphApiOptions
        {
            TenantId = "tenant-id",
            ClientId = "client-id",
            ClientSecret = "s3cr3t",
        });

    /// <summary>
    /// Builds a collector with Graph credentials in place, so the permission check actually runs.
    /// The shared factory deliberately leaves them empty.
    /// </summary>
    private ReportDataCollector CreateCollectorWithGraph(
        IGraphConnectivityProbe probe, bool senderValidationEnabled)
        => new(
            Monitor(new MailQueueOptions { MailDir = Path.Combine(_temp, "mail") }),
            Monitor(new MetricsOptions { Enabled = true, BasePath = _temp }),
            Monitor(new CertificateOptions()),
            Monitor(new CertificateMonitoringOptions()),
            Monitor(new DiskSpaceMonitoringOptions()),
            Monitor(new List<SmtpServerEntry>()),
            Monitor(new UpdateCheckOptions { Enabled = true }),
            Monitor(new TelemetryOptions { Enabled = true }),
            ConfiguredGraph(),
            Monitor(new SenderValidationOptions { Enabled = senderValidationEnabled }),
            Monitor(new MalwareScanOptions { Mode = MalwareScanMode.Off }),
            Monitor(new BackupOptions { Enabled = true }),
            Monitor(new NdrOptions { Enabled = true }),
            Monitor(new AdminNotificationsOptions { RecipientAddresses = ["ops@corp.com"] }),
            Monitor(new RecommendationOptions()),
            new ConfigurationBuilder().Build(),
            new EphemeralDataProtectionProvider(),
            probe,
            NullLogger<ReportDataCollector>.Instance)
        {
            UpdateStatusPath = Path.Combine(_temp, "update-status.json"),
            FirewallRuleProbe = () => null,
            ServiceAccountProbe = () => GraphMailer.Service.Infrastructure.Security.ServiceAccountKind.Unknown,
        };

    private static HealthItem GraphPermissionRow(ReportData data)
        => data.Health.Should().ContainSingle(h => h.Component == "Graph Permissions").Subject;

    [Fact]
    public async Task Collect_AllGraphPermissionsGranted_ReportsPermissionsOk()
    {
        var probe = ProbeReturning("Mail.Send", "Mail.ReadWrite", "User.Read.All", "Domain.Read.All");

        var data = await CreateCollectorWithGraph(probe, senderValidationEnabled: true)
            .CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        GraphPermissionRow(data).Status.Should().Be(HealthStatus.Ok);
    }

    /// <summary>The whole point of the row: the report must not read "all clear" in the same week
    /// the service mailed a critical permission alert.</summary>
    [Fact]
    public async Task Collect_GraphPermissionMissing_ReportsErrorNamingTheRole()
    {
        var probe = ProbeReturning("Mail.Send", "Mail.ReadWrite", "User.Read.All");

        var data = await CreateCollectorWithGraph(probe, senderValidationEnabled: true)
            .CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        var row = GraphPermissionRow(data);
        row.Status.Should().Be(HealthStatus.Error);
        row.Detail.Should().Contain("Domain.Read.All");
        data.ErrorCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Collect_SenderValidationOff_DirectoryPermissionsAreNotRequired()
    {
        var probe = ProbeReturning("Mail.Send", "Mail.ReadWrite");

        var data = await CreateCollectorWithGraph(probe, senderValidationEnabled: false)
            .CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        GraphPermissionRow(data).Status.Should().Be(HealthStatus.Ok);
    }

    /// <summary>An unreachable Graph is reported by its own health item; here it only means the
    /// permissions could not be read, which must not be rendered as a gap.</summary>
    [Fact]
    public async Task Collect_ProbeThrows_ReportsPermissionsUnknownNotError()
    {
        var probe = Substitute.For<IGraphConnectivityProbe>();
        probe.ProbeAsync(Arg.Any<CancellationToken>())
            .Returns<GraphProbeResult>(_ => throw new HttpRequestException("no route to host"));

        var data = await CreateCollectorWithGraph(probe, senderValidationEnabled: true)
            .CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        GraphPermissionRow(data).Status.Should().Be(HealthStatus.Unknown);
    }

    [Fact]
    public async Task Collect_GraphNotConfigured_ReportsPermissionsUnknownWithoutProbing()
    {
        var probe = ProbeReturning("Mail.Send");

        // The shared factory leaves tenant/client id empty.
        var data = await CreateCollector(probe: probe)
            .CollectAsync(new ScheduledReportOptions(), DateTimeOffset.Now);

        GraphPermissionRow(data).Status.Should().Be(HealthStatus.Unknown);
        await probe.DidNotReceiveWithAnyArgs().ProbeAsync(default);
    }

    [Fact]
    public async Task Collect_NoMetricsDb_ReturnsZeroedStatsWithoutThrowing()
    {
        var data = await CreateCollector().CollectAsync(new ScheduledReportOptions { Frequency = ReportFrequency.Monthly }, DateTimeOffset.Now);

        data.Delivered.Should().Be(0);
        data.Failed.Should().Be(0);
        data.Title.Should().Be("Monthly Operations Report");
        data.Health.Should().NotBeEmpty();
    }
}
