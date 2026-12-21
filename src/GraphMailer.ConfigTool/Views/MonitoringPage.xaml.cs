using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Services.Advisor;

namespace GraphMailer.ConfigTool.Views;

public partial class MonitoringPage : UserControl, ISettingsPage
{
    private readonly Action _markDirty;
    private readonly DispatcherTimer _telemetryStatusTimer;

    public MonitoringPage(Action markDirty)
    {
        _markDirty = markDirty;
        InitializeComponent();
        LogLevel.ItemsSource = LogLevels;

        // The "Last transmission" line mirrors a file the service rewrites on every
        // heartbeat — refresh it while the page is visible (StatusPage idiom), not
        // only on LoadFrom, so a send while the tool is open becomes visible.
        _telemetryStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _telemetryStatusTimer.Tick += (_, _) => TelemetryStatusText.Text = DescribeTelemetryStatus();
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue)
            {
                TelemetryStatusText.Text = DescribeTelemetryStatus();
                _telemetryStatusTimer.Start();
            }
            else
            {
                _telemetryStatusTimer.Stop();
            }
        };
    }

    private Action? _openRecommendations;

    /// <summary>Badges each card whose setting an open recommendation targets on this page; the
    /// badges link to the Recommendations page via <paramref name="openRecommendations"/>.</summary>
    internal void ApplyRecommendations(IReadOnlyList<Recommendation> open, Action openRecommendations)
    {
        _openRecommendations = openRecommendations;
        RecommendationBadgeStyle.ApplyLabel(UpdateCheckRecBadge, UpdateCheckRecBadgeText,
            [.. open.Where(r => r.Id == RecommendationIds.UpdateCheck)]);
        RecommendationBadgeStyle.ApplyLabel(LogLevelRecBadge, LogLevelRecBadgeText,
            [.. open.Where(r => r.Id == RecommendationIds.LogLevel)]);
        RecommendationBadgeStyle.ApplyLabel(TelemetryRecBadge, TelemetryRecBadgeText,
            [.. open.Where(r => r.Id == RecommendationIds.Telemetry)]);
    }

    private void RecommendationBadge_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => _openRecommendations?.Invoke();

    // All valid Serilog levels; sole source of the LogLevel ComboBox items.
    private static readonly string[] LogLevels = ["Verbose", "Debug", "Information", "Warning", "Error", "Fatal"];

    internal void LoadFrom(ConfigDocument doc)
    {
        CertMonitoringEnabled.IsChecked = doc.Monitoring.CertMonitoringEnabled;
        CertCheckInterval.Text = doc.Monitoring.CertCheckIntervalHours.ToString();
        CertWarnDays.Text = doc.Monitoring.CertWarnDays.ToString();
        DiskMonitoringEnabled.IsChecked = doc.Monitoring.DiskMonitoringEnabled;
        DiskCheckInterval.Text = doc.Monitoring.DiskCheckIntervalMinutes.ToString();
        DiskWarnPct.Text = doc.Monitoring.DiskWarnPct.ToString();
        PortMonitoringEnabled.IsChecked = doc.Monitoring.PortMonitoringEnabled;
        PortCheckInterval.Text = doc.Monitoring.PortCheckIntervalMinutes.ToString();
        PortOutageThreshold.Text = doc.Monitoring.PortOutageThresholdMinutes.ToString();
        QueueMonitoringEnabled.IsChecked = doc.Monitoring.QueueMonitoringEnabled;
        QueueCheckInterval.Text = doc.Monitoring.QueueCheckIntervalMinutes.ToString();
        QueueMaxMessageAge.Text = doc.Monitoring.QueueMaxMessageAgeMinutes.ToString();
        GraphMonitoringEnabled.IsChecked = doc.Monitoring.GraphMonitoringEnabled;
        GraphCheckInterval.Text = doc.Monitoring.GraphCheckIntervalMinutes.ToString();
        UpdateCheckEnabled.IsChecked = doc.Monitoring.UpdateCheckEnabled;
        TelemetryEnabled.IsChecked = doc.Monitoring.TelemetryEnabled;
        TelemetryStatusText.Text = DescribeTelemetryStatus();

        MetricsEnabled.IsChecked = doc.Metrics.Enabled;
        MetricsRetentionDays.Text = doc.Metrics.RetentionDays.ToString();
        MetricsCleanupIntervalHours.Text = doc.Metrics.CleanupIntervalHours.ToString();
        PerfMetricsEnabled.IsChecked = doc.Metrics.PerfMetricsEnabled;
        PerfMemoryInterval.Text = doc.Metrics.PerfMemoryIntervalSeconds.ToString();
        PerfCpuInterval.Text = doc.Metrics.PerfCpuIntervalSeconds.ToString();
        PerfDiskInterval.Text = doc.Metrics.PerfDiskIntervalSeconds.ToString();

        var idx = Array.FindIndex(LogLevels,
            l => l.Equals(doc.Logging.DefaultLevel, StringComparison.OrdinalIgnoreCase));
        LogLevel.SelectedIndex = idx >= 0 ? idx : 2;
        LogRetentionDays.Text = doc.Logging.RetentionDays.ToString();
        ErrorLogRetentionDays.Text = doc.Logging.ErrorRetentionDays.ToString();
        LogMessageDetails.IsChecked = doc.Logging.MessageDetails;
    }

    internal void CollectTo(ConfigDocument doc)
    {
        doc.Monitoring.CertMonitoringEnabled = CertMonitoringEnabled.IsChecked == true;
        doc.Monitoring.CertCheckIntervalHours = int.TryParse(CertCheckInterval.Text, out var cci) ? cci : 24;
        doc.Monitoring.CertWarnDays = int.TryParse(CertWarnDays.Text, out var cw) ? cw : 14;
        doc.Monitoring.DiskMonitoringEnabled = DiskMonitoringEnabled.IsChecked == true;
        doc.Monitoring.DiskCheckIntervalMinutes = int.TryParse(DiskCheckInterval.Text, out var di) ? di : 60;
        doc.Monitoring.DiskWarnPct = int.TryParse(DiskWarnPct.Text, out var dw) ? dw : 10;
        doc.Monitoring.PortMonitoringEnabled = PortMonitoringEnabled.IsChecked == true;
        doc.Monitoring.PortCheckIntervalMinutes = int.TryParse(PortCheckInterval.Text, out var pc) ? pc : 5;
        doc.Monitoring.PortOutageThresholdMinutes = int.TryParse(PortOutageThreshold.Text, out var po) ? po : 10;
        doc.Monitoring.QueueMonitoringEnabled = QueueMonitoringEnabled.IsChecked == true;
        doc.Monitoring.QueueCheckIntervalMinutes = int.TryParse(QueueCheckInterval.Text, out var qc) ? qc : 5;
        doc.Monitoring.QueueMaxMessageAgeMinutes = int.TryParse(QueueMaxMessageAge.Text, out var qa) ? qa : 60;
        doc.Monitoring.GraphMonitoringEnabled = GraphMonitoringEnabled.IsChecked == true;
        doc.Monitoring.GraphCheckIntervalMinutes = int.TryParse(GraphCheckInterval.Text, out var gc) ? gc : 15;
        doc.Monitoring.UpdateCheckEnabled = UpdateCheckEnabled.IsChecked == true;
        doc.Monitoring.TelemetryEnabled = TelemetryEnabled.IsChecked == true;

        doc.Metrics.Enabled = MetricsEnabled.IsChecked == true;
        doc.Metrics.RetentionDays = int.TryParse(MetricsRetentionDays.Text, out var rd) ? rd : 90;
        doc.Metrics.CleanupIntervalHours = int.TryParse(MetricsCleanupIntervalHours.Text, out var ci) ? ci : 24;
        doc.Metrics.PerfMetricsEnabled = PerfMetricsEnabled.IsChecked == true;
        doc.Metrics.PerfMemoryIntervalSeconds = int.TryParse(PerfMemoryInterval.Text, out var mem) ? mem : 60;
        doc.Metrics.PerfCpuIntervalSeconds = int.TryParse(PerfCpuInterval.Text, out var cpu) ? cpu : 60;
        doc.Metrics.PerfDiskIntervalSeconds = int.TryParse(PerfDiskInterval.Text, out var disk) ? disk : 300;

        if (LogLevel.SelectedIndex >= 0)
            doc.Logging.DefaultLevel = LogLevels[LogLevel.SelectedIndex];
        doc.Logging.RetentionDays = ParseRetention(LogRetentionDays.Text, LogFilesOptions.DefaultRetentionDays);
        doc.Logging.ErrorRetentionDays = ParseRetention(ErrorLogRetentionDays.Text, LogFilesOptions.DefaultErrorRetentionDays);
        doc.Logging.MessageDetails = LogMessageDetails.IsChecked == true;
    }

    // Unparsable input falls back to the default; out-of-range input is clamped, matching what
    // the service does with a hand-edited value.
    private static int ParseRetention(string text, int fallback)
        => int.TryParse(text, out var days) ? LogFilesOptions.Clamp(days) : fallback;

    /// <summary>Transparency line: install id + last heartbeat from the service-written status file.</summary>
    private static string DescribeTelemetryStatus()
    {
        var status = GraphMailer.Service.Services.Telemetry.TelemetryStatus.TryLoad(
            GraphMailer.Service.Services.Telemetry.TelemetryStatus.StatusFilePath);
        if (status?.LastHeartbeatUtc is not DateTime last)
            return "No telemetry sent yet.";

        var line = $"Installation ID {status.InstallId}, last sent {last.ToLocalTime():yyyy-MM-dd HH:mm}";
        return status.LastError is null ? line : $"{line} (failed: {status.LastError})";
    }

    private void AnyField_Changed(object sender, TextChangedEventArgs e) => _markDirty();
    private void AnyCheckBox_Changed(object sender, RoutedEventArgs e) => _markDirty();
    private void LogLevel_Changed(object sender, SelectionChangedEventArgs e) => _markDirty();

    // ── ISettingsPage ─────────────────────────────────────────────────────

    void ISettingsPage.LoadFrom(ConfigDocument doc) => LoadFrom(doc);
    void ISettingsPage.CollectTo(ConfigDocument doc) => CollectTo(doc);
}
