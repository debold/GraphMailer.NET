namespace GraphMailer.Service.Configuration;

public sealed class CertificateMonitoringOptions
{
    public const string SectionName = "CertificateMonitoring";

    public bool Enabled { get; init; } = true;
    public int WarningThresholdDays { get; init; } = 14;
    public int CheckIntervalHours { get; init; } = 24;
}

public sealed class DiskSpaceMonitoringOptions
{
    public const string SectionName = "DiskSpaceMonitoring";

    public bool Enabled { get; init; } = true;
    public int CheckIntervalMinutes { get; init; } = 60;
    public int ThresholdPercent { get; init; } = 10;
}

public sealed class PortMonitoringOptions
{
    public const string SectionName = "PortMonitoring";

    public bool Enabled { get; init; } = true;
    public int CheckIntervalMinutes { get; init; } = 5;
    public int OutageAlertThresholdMinutes { get; init; } = 10;
}

/// <summary>
/// Watches the mail queue itself: queue processing that has stopped, and mail that has waited
/// longer than <see cref="MaxMessageAgeMinutes"/>. Both mean mail is not leaving although the
/// service runs.
/// </summary>
public sealed class QueueMonitoringOptions
{
    public const string SectionName = "QueueMonitoring";

    public bool Enabled { get; init; } = true;
    public int CheckIntervalMinutes { get; init; } = 5;

    /// <summary>Report when the oldest message in the queue has waited longer than this.</summary>
    public int MaxMessageAgeMinutes { get; init; } = 60;
}

public sealed class GraphApiMonitoringOptions
{
    public const string SectionName = "GraphApiMonitoring";

    public bool Enabled { get; init; } = true;
    public int CheckIntervalMinutes { get; init; } = 15;
}
