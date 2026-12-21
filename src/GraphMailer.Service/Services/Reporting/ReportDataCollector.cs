using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Certificates;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Encryption;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Infrastructure.Security;
using GraphMailer.Service.Infrastructure.Security.Amsi;
using GraphMailer.Service.Services.Advisor;
using GraphMailer.Service.Services.UpdateCheck;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GraphMailer.Service.Services.Reporting;

/// <summary>
/// Assembles a <see cref="ReportData"/> snapshot for the periodic operations report from
/// the SQLite metrics database (read-only), the mail queue folders and live health checks.
/// Every section degrades gracefully: a failure in one area yields empty/"Unknown" values
/// rather than aborting the whole report.
/// </summary>
internal sealed class ReportDataCollector
{
    private readonly IOptionsMonitor<MailQueueOptions> _mailQueue;
    private readonly IOptionsMonitor<MetricsOptions> _metrics;
    private readonly IOptionsMonitor<CertificateOptions> _cert;
    private readonly IOptionsMonitor<CertificateMonitoringOptions> _certMon;
    private readonly IOptionsMonitor<DiskSpaceMonitoringOptions> _diskMon;
    private readonly IOptionsMonitor<List<SmtpServerEntry>> _servers;
    private readonly IOptionsMonitor<UpdateCheckOptions> _updateCheck;
    private readonly IOptionsMonitor<TelemetryOptions> _telemetry;
    private readonly IOptionsMonitor<GraphApiOptions> _graphApi;
    private readonly IOptionsMonitor<SenderValidationOptions> _senderValidation;
    private readonly IOptionsMonitor<MalwareScanOptions> _malwareScan;
    private readonly IOptionsMonitor<BackupOptions> _backup;
    private readonly IOptionsMonitor<NdrOptions> _ndr;
    private readonly IOptionsMonitor<AdminNotificationsOptions> _adminNotifications;
    private readonly IOptionsMonitor<RecommendationOptions> _recommendations;
    private readonly IConfiguration _configuration;
    private readonly IDataProtector _configProtector;
    private readonly IGraphConnectivityProbe _probe;
    private readonly ILogger<ReportDataCollector> _logger;

    /// <summary>Path of the persisted update-check result; overridable in tests.</summary>
    internal string UpdateStatusPath { get; set; } = UpdateCheckStatus.StatusFilePath;

    public ReportDataCollector(
        IOptionsMonitor<MailQueueOptions> mailQueue,
        IOptionsMonitor<MetricsOptions> metrics,
        IOptionsMonitor<CertificateOptions> cert,
        IOptionsMonitor<CertificateMonitoringOptions> certMon,
        IOptionsMonitor<DiskSpaceMonitoringOptions> diskMon,
        IOptionsMonitor<List<SmtpServerEntry>> servers,
        IOptionsMonitor<UpdateCheckOptions> updateCheck,
        IOptionsMonitor<TelemetryOptions> telemetry,
        IOptionsMonitor<GraphApiOptions> graphApi,
        IOptionsMonitor<SenderValidationOptions> senderValidation,
        IOptionsMonitor<MalwareScanOptions> malwareScan,
        IOptionsMonitor<BackupOptions> backup,
        IOptionsMonitor<NdrOptions> ndr,
        IOptionsMonitor<AdminNotificationsOptions> adminNotifications,
        IOptionsMonitor<RecommendationOptions> recommendations,
        IConfiguration configuration,
        IDataProtectionProvider dpProvider,
        IGraphConnectivityProbe probe,
        ILogger<ReportDataCollector> logger)
    {
        _mailQueue = mailQueue;
        _metrics = metrics;
        _cert = cert;
        _certMon = certMon;
        _diskMon = diskMon;
        _servers = servers;
        _updateCheck = updateCheck;
        _telemetry = telemetry;
        _graphApi = graphApi;
        _senderValidation = senderValidation;
        _malwareScan = malwareScan;
        _backup = backup;
        _ndr = ndr;
        _adminNotifications = adminNotifications;
        _recommendations = recommendations;
        _configuration = configuration;
        _configProtector = dpProvider.CreateProtector(DataProtectionExtensions.ConfigPurpose);
        _probe = probe;
        _logger = logger;
    }

    // Mirror MetricsService: empty BasePath → AppPaths.BaseDir, else the override.
    private string DbPath
    {
        get
        {
            var baseDir = string.IsNullOrEmpty(_metrics.CurrentValue.BasePath)
                ? AppPaths.BaseDir
                : _metrics.CurrentValue.BasePath;
            return Path.Combine(baseDir, "data", "metrics.db");
        }
    }

    private string MailDir => AppPaths.ResolveMailDir(_mailQueue.CurrentValue.MailDir);

    /// <summary>Builds the full report snapshot for the period ending at <paramref name="now"/>.</summary>
    /// <remarks>Asynchronous for one reason: the Graph permission health check asks Entra ID for a
    /// token. Everything else answers from disk or SQLite.</remarks>
    public async Task<ReportData> CollectAsync(
        ScheduledReportOptions opts, DateTimeOffset now, CancellationToken ct = default)
    {
        var monthly = opts.Frequency == ReportFrequency.Monthly;
        var span = TimeSpan.FromDays(monthly ? 30 : 7);
        var end = now;
        var start = end - span;
        var prevStart = start - span;

        var data = new ReportData
        {
            Host = Environment.MachineName,
            Version = BuildInfo.FileVersion,
            GeneratedAt = now,
            PeriodStart = DateOnly.FromDateTime(start.UtcDateTime),
            PeriodEnd = DateOnly.FromDateTime(end.UtcDateTime),
            Title = monthly ? "Monthly operations report" : "Weekly operations report",
            PeriodLabel = monthly ? "last 30 days" : "last 7 days",
            Uptime = GetUptime(),
            DiskFreePct = TryDiskFreePercent(),
        };

        var (queuedNow, failedCount, failedItems) = ReadQueueFolders();
        var (malwareBlocked, malwareAudited) = CountMalwareDetections(data.PeriodStart, data.PeriodEnd);
        data = data with
        {
            QueuedNow = queuedNow,
            FailedQueueCount = failedCount,
            FailedQueueItems = failedItems,
            MalwareBlocked = malwareBlocked,
            MalwareAuditOnly = malwareAudited,
            Health = await BuildHealthAsync(queuedNow, failedCount, now, ct),
            Recommendations = BuildRecommendations(),
        };

        if (!File.Exists(DbPath))
            return data;

        try
        {
            using var conn = new SqliteConnection(MetricsDatabase.ConnectionString(DbPath, readOnly: true));
            conn.Open();

            var period = new MetricsWindow(start.UtcDateTime, end.UtcDateTime);
            var previous = new MetricsWindow(prevStart.UtcDateTime, start.UtcDateTime);
            var summary = MetricsQueries.ReadSummary(conn, period);
            var memory = MetricsQueries.PerfStats(conn, "memory_mb", period);
            var cpu = MetricsQueries.PerfStats(conn, "cpu_percent", period);

            data = data with
            {
                Delivered = summary.Sent,
                Failed = summary.Failed,
                PrevDelivered = MetricsQueries.CountEvents(conn, MetricsQueries.Sent, previous),
                PrevFailed = MetricsQueries.CountEvents(conn, MetricsQueries.Failed, previous),
                SuccessRatePercent = summary.SuccessRatePercent,
                AvgDeliveryMs = summary.AvgDurationMs,
                PeakDeliveryMs = summary.MaxDurationMs,
                DistinctSenders = (int)summary.DistinctSenders,
                VolumeBytes = summary.VolumeBytes,
                Daily = ReadDaily(conn, start, end),
                TopSenders = ToNamed(MetricsQueries.TopSenders(conn, period, 5)),
                TopHosts = ToNamed(MetricsQueries.TopClientIps(conn, period, 5)),
                MemAvgMb = memory.Avg,
                MemPeakMb = memory.Max,
                CpuAvgPct = cpu.Avg,
                CpuPeakPct = cpu.Max,
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Report] Could not read metrics database — statistics omitted");
        }

        return data;
    }

    // ── Metrics queries ──────────────────────────────────────────────────────

    private static List<DailyPoint> ReadDaily(SqliteConnection conn, DateTimeOffset start, DateTimeOffset end)
    {
        // One bucket per calendar day (UTC) across the period; missing days stay at zero.
        var counts = MetricsQueries.CountsPerBucket(conn, new MetricsWindow(start.UtcDateTime, end.UtcDateTime), hourly: false);

        var points = new List<DailyPoint>();
        for (var day = DateOnly.FromDateTime(start.UtcDateTime); day <= DateOnly.FromDateTime(end.UtcDateTime); day = day.AddDays(1))
        {
            var c = counts.GetValueOrDefault(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            points.Add(new DailyPoint(day, c.Sent, c.Failed));
        }
        return points;
    }

    private static List<NamedCount> ToNamed(IReadOnlyList<(string Name, long Count)> rows)
        => rows.Select(r => new NamedCount(r.Name, r.Count)).ToList();

    // ── Mail queue folders ───────────────────────────────────────────────────

    /// <summary>
    /// Counts the malware findings of the period, split by whether they actually blocked
    /// anything. Read from the metrics database rather than from <c>mail\blocked\</c>: the
    /// records there follow their own retention and can be switched off entirely, whereas the
    /// counters follow the metrics retention like every other figure in this report.
    /// Best-effort — a report is worth sending even without this section.
    /// </summary>
    private (int Blocked, int AuditOnly) CountMalwareDetections(DateOnly periodStart, DateOnly periodEnd)
    {
        if (!File.Exists(DbPath)) return (0, 0);

        try
        {
            using var conn = new SqliteConnection(MetricsDatabase.ConnectionString(DbPath, readOnly: true));
            conn.Open();
            var counts = MetricsQueries.MalwareDetections(conn, new MetricsWindow(
                periodStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                periodEnd.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)));
            return ((int)counts.Blocked, (int)counts.Audited);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Report] Could not read the malware detection counters");
            return (0, 0);
        }
    }

    private (int Queued, int Failed, List<FailedQueueItem> Items) ReadQueueFolders()
    {
        var queueDir = Path.Combine(MailDir, "queue");
        var failedDir = Path.Combine(MailDir, "failed");

        int queued = CountMeta(queueDir);
        var items = new List<FailedQueueItem>();

        if (Directory.Exists(failedDir))
        {
            foreach (var path in Directory.EnumerateFiles(failedDir, "*.meta.json"))
            {
                try
                {
                    var meta = JsonSerializer.Deserialize<MailMetadata>(File.ReadAllText(path));
                    if (meta is null) continue;
                    items.Add(new FailedQueueItem(
                        FailedAt: (meta.LastAttemptAt ?? meta.ReceivedAt),
                        From: meta.From,
                        To: meta.To.Count > 0 ? string.Join(", ", meta.To) : "(unknown)",
                        Subject: string.IsNullOrEmpty(meta.Subject) ? "(no subject)" : meta.Subject,
                        LastError: meta.LastError ?? "(no error recorded)",
                        RetryCount: meta.RetryCount));
                }
                catch
                {
                    // corrupt or mid-write — skip
                }
            }
        }

        var failedCount = items.Count;
        var top = items.OrderByDescending(i => i.FailedAt).Take(10).ToList();
        return (queued, failedCount, top);
    }

    private static int CountMeta(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.meta.json").Length : 0; }
        catch { return 0; }
    }

    // ── Health checks ────────────────────────────────────────────────────────

    private async Task<List<HealthItem>> BuildHealthAsync(
        int queuedNow, int failedCount, DateTimeOffset now, CancellationToken ct)
    {
        return
        [
            new HealthItem("SMTP Service", HealthStatus.Ok, "Running"),
            CheckSecrets(),
            CheckCertificate(),
            CheckGraphCertificate(),
            CheckPorts(),
            CheckDisk(),
            CheckQueue(queuedNow, failedCount),
            CheckGraphApi(now),
            await CheckGraphPermissionsAsync(ct),
            CheckSoftwareUpdate(),
        ];
    }

    /// <summary>
    /// Reports whether the app registration still grants every Graph permission this configuration
    /// needs. Sits next to <see cref="CheckGraphApi"/> deliberately: that one reports when mail last
    /// went out and stays green while a directory permission is missing, so without this item the
    /// report would claim a clean bill of health in the same week the service mailed a critical
    /// permission alert.
    /// </summary>
    private async Task<HealthItem> CheckGraphPermissionsAsync(CancellationToken ct)
    {
        const string component = "Graph Permissions";
        try
        {
            if (!_graphApi.CurrentValue.IsConfigured)
                return new HealthItem(component, HealthStatus.Unknown, "Graph API not configured");

            var probe = await _probe.ProbeAsync(ct);
            var missing = GraphPermissions.Missing(
                probe.GrantedRoles, _senderValidation.CurrentValue, _graphApi.CurrentValue.MailAccessScopedInExchange);

            return missing.Count == 0
                ? new HealthItem(component, HealthStatus.Ok, "All required permissions granted")
                : new HealthItem(component, HealthStatus.Error,
                    $"Missing: {GraphPermissions.DetailList(missing)} . Run the automatic setup again on the Graph API page.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // An unreachable Graph is already its own health item; here it only means the
            // permissions could not be read, which is not the same as a gap.
            return new HealthItem(component, HealthStatus.Unknown, ex.Message);
        }
    }

    // ── Recommendations ──────────────────────────────────────────────────────

    /// <summary>
    /// Asks the shared <see cref="RecommendationEngine"/> which hints apply to this installation
    /// and drops the ones the operator dismissed in the ConfigTool. Every hint describes a
    /// deliberate choice, not a defect — they are surfaced as friendly advice and never as a
    /// health warning, and the box disappears entirely once nothing applies.
    /// </summary>
    /// <remarks>
    /// Only the open suggestions are emailed. The already-satisfied ones are useful context on the
    /// ConfigTool's page, but in a recurring email they would be a growing block of "nothing to do
    /// here" that trains the reader to skip the box.
    /// </remarks>
    /// <summary>Reads the installer's firewall rule. Replaceable so tests do not depend on the machine.</summary>
    internal Func<FirewallRuleState?> FirewallRuleProbe { get; init; } = InstallerFirewallRule.Read;

    /// <summary>Reads the account the service is registered under. Replaceable for the same reason.</summary>
    internal Func<ServiceAccountKind> ServiceAccountProbe { get; init; } = ServiceAccount.Read;

    private IReadOnlyList<Recommendation> BuildRecommendations()
        => RecommendationEngine.Evaluate(BuildRecommendationInput(),
                                         _recommendations.CurrentValue.Dismissed).Open;

    /// <summary>
    /// Service-side counterpart of <see cref="RecommendationInput.FromConfigDocument"/>: the same
    /// snapshot, read from the live options instead of the ConfigTool's document. Both must stay
    /// in sync when a rule gains an input.
    /// </summary>
    private RecommendationInput BuildRecommendationInput()
    {
        var graph = _graphApi.CurrentValue;
        var enabledServers = _servers.CurrentValue.Where(s => s.Enabled).ToList();

        return new RecommendationInput
        {
            GraphConfigured = !string.IsNullOrWhiteSpace(graph.TenantId)
                           && !string.IsNullOrWhiteSpace(graph.ClientId),
            GraphUsesClientSecret = graph.HasClientSecret,
            GraphUsesCertificate = graph.HasClientCertificate,
            EnabledListenerCount = enabledServers.Count,
            HasTlsListener = enabledServers.Any(s => !s.IsPlaintext),
            PlaintextAuthListeners =
                [.. enabledServers.Where(s => s.IsPlaintext && s.AcceptsCredentials)
                                  .Select(s => $"{s.Name} (port {s.Port})")],
            OptionalStartTlsListeners =
                [.. enabledServers.Where(s => s.Mode.Equals("StartTls", StringComparison.OrdinalIgnoreCase) && !s.RequireTls)
                                  .Select(s => $"{s.Name} (port {s.Port})")],
            FirewallRuleCoversPublic = FirewallRuleProbe()?.CoversPublic,
            ServiceAccount = ServiceAccountProbe(),
            SenderValidationEnabled = _senderValidation.CurrentValue.Enabled,
            MalwareScanMode = _malwareScan.CurrentValue.Mode.ToString(),
            MalwareScanProviderPresent = AmsiProviderRegistry.Enumerate().Count > 0,
            BackupEnabled = _backup.CurrentValue.Enabled,
            NdrEnabled = _ndr.CurrentValue.Enabled,
            UpdateCheckEnabled = _updateCheck.CurrentValue.Enabled,
            TelemetryEnabled = _telemetry.CurrentValue.Enabled,
            LogLevel = ReadSerilogLevel(),
            HasAdminNotificationRecipients = _adminNotifications.CurrentValue.RecipientAddresses.Count > 0,
            AdminNotificationsEnabled = _adminNotifications.CurrentValue.Enabled,
            DisabledCriticalNotifications = CollectDisabledCriticalNotifications(graph),
        };
    }

    private IReadOnlyList<string> CollectDisabledCriticalNotifications(GraphApiOptions graph)
    {
        var types = _adminNotifications.CurrentValue.NotificationTypes;
        return RecommendationInput.CollectDisabledCriticalNotifications(
            graphUsesCertificate: graph.HasClientCertificate,
            graphCertExpiringEnabled: types.GraphCertificateExpiringWarning.Enabled,
            deliveryFailedEnabled: types.EmailDeliveryFailed.Enabled,
            graphDownEnabled: types.GraphApiConnectionError.Enabled,
            tlsCertExpiringEnabled: types.CertificateExpiringWarning.Enabled,
            diskSpaceEnabled: types.LowDiskSpaceWarning.Enabled,
            portDownEnabled: types.PortMonitoringAlert.Enabled);
    }

    /// <summary>
    /// Reads the effective Serilog minimum level. Serilog accepts both
    /// <c>"MinimumLevel": "Debug"</c> and <c>"MinimumLevel": { "Default": "Debug" }</c> — same
    /// tolerance as <c>ConfigService.ReadLogging</c>. Falls back to the framework default.
    /// </summary>
    private string ReadSerilogLevel()
        => _configuration["Serilog:MinimumLevel:Default"]
        ?? _configuration["Serilog:MinimumLevel"]
        ?? RecommendationInput.RecommendedLogLevel;

    private HealthItem CheckSoftwareUpdate()
    {
        try
        {
            var status = UpdateCheckStatus.TryLoad(UpdateStatusPath);
            if (status?.LatestVersion is null)
            {
                if (status?.LastError is { } err)
                    return new HealthItem("Software Update", HealthStatus.Unknown, $"Last check failed: {err}");
                return new HealthItem("Software Update", HealthStatus.Unknown,
                    _updateCheck.CurrentValue.Enabled ? "No check has run yet" : "Update check disabled");
            }

            var installed = status.CurrentVersion ?? BuildInfo.FileVersion;
            var stale = status.LastError is null ? "" : ", last check failed, previous result shown";
            if (status.UpdateAvailable)
                return new HealthItem("Software Update", HealthStatus.Warning,
                    $"Update available: {status.LatestVersion} (installed: {installed}){stale}");

            var checkedAt = status.LastCheckUtc is { } t ? $", checked {t:yyyy-MM-dd}" : "";
            return new HealthItem("Software Update", HealthStatus.Ok,
                $"Up to date ({installed}{checkedAt}){stale}");
        }
        catch (Exception ex)
        {
            return new HealthItem("Software Update", HealthStatus.Unknown, ex.Message);
        }
    }

    private HealthItem CheckSecrets()
    {
        try
        {
            if (!File.Exists(AppPaths.ConfigFilePath))
                return new HealthItem("Config Secrets", HealthStatus.Unknown, "No configuration file");

            var scan = SecretIntegrityChecker.Scan(File.ReadAllText(AppPaths.ConfigFilePath), _configProtector);
            if (scan.TotalEncrypted == 0)
                return new HealthItem("Config Secrets", HealthStatus.Unknown, "No encrypted secrets configured");
            if (scan.Undecryptable.Count == 0)
                return new HealthItem("Config Secrets", HealthStatus.Ok, $"{scan.TotalEncrypted} encrypted secret(s) decryptable");
            return new HealthItem("Config Secrets", HealthStatus.Error, "Cannot decrypt: " + string.Join(", ", scan.Undecryptable));
        }
        catch (Exception ex)
        {
            return new HealthItem("Config Secrets", HealthStatus.Unknown, ex.Message);
        }
    }

    private HealthItem CheckCertificate()
    {
        try
        {
            var options = _cert.CurrentValue;
            var subject = options.SubjectName;
            if (string.IsNullOrEmpty(subject))
                return new HealthItem("TLS Certificate", HealthStatus.Unknown, "SubjectName not configured");

            // Same store and the same exact name match as the SMTP listener's certificate
            // selection (CertificateStoreService), so the report describes the certificate in use.
            var location = Enum.TryParse<StoreLocation>(options.StoreLocation, true, out var l) ? l : StoreLocation.LocalMachine;
            var name = Enum.TryParse<StoreName>(options.StoreName, true, out var n) ? n : StoreName.My;
            using var store = new X509Store(name, location);
            store.Open(OpenFlags.ReadOnly);
            var cert = store.Certificates
                .Cast<X509Certificate2>()
                .Where(c => CertificateStoreService.SubjectMatches(c, subject)
                         && (string.IsNullOrWhiteSpace(options.Issuer) || CertificateStoreService.IssuerMatches(c, options.Issuer)))
                .OrderByDescending(c => c.NotAfter)
                .FirstOrDefault();

            if (cert is null)
                return new HealthItem("TLS Certificate", HealthStatus.Error, $"No cert found for '{subject}'");

            var daysLeft = (int)(cert.NotAfter.ToUniversalTime() - DateTime.UtcNow).TotalDays;
            var detail = $"{subject}, expires {cert.NotAfter:yyyy-MM-dd} ({daysLeft}d)";
            return daysLeft < 0 ? new HealthItem("TLS Certificate", HealthStatus.Error, "EXPIRED: " + detail)
                 : daysLeft < _certMon.CurrentValue.WarningThresholdDays ? new HealthItem("TLS Certificate", HealthStatus.Warning, detail)
                 : new HealthItem("TLS Certificate", HealthStatus.Ok, detail);
        }
        catch (Exception ex)
        {
            return new HealthItem("TLS Certificate", HealthStatus.Unknown, ex.Message);
        }
    }

    /// <summary>
    /// Expiry of the Graph client certificate. This row is the only channel left once that
    /// certificate lapses: without it there is no Graph token, so no email — including this
    /// report — can be sent. It is here so the state is at least visible in the last report that
    /// did go out, and on the Status page.
    /// </summary>
    private HealthItem CheckGraphCertificate()
    {
        try
        {
            var graph = _graphApi.CurrentValue;
            if (!graph.HasClientCertificate)
                return new HealthItem("Graph Certificate", HealthStatus.Unknown, "Not using certificate authentication");

            using var cert = GraphClientProvider.TryGetClientCertificate(graph);
            if (cert is null)
                return new HealthItem("Graph Certificate", HealthStatus.Error,
                    "The configured certificate is not in the certificate store. Sign-in to Microsoft 365 will fail.");

            var daysLeft = (int)(cert.NotAfter.ToUniversalTime() - DateTime.UtcNow).TotalDays;
            var detail = $"{cert.Subject}, expires {cert.NotAfter:yyyy-MM-dd} ({daysLeft}d)";
            return daysLeft < 0 ? new HealthItem("Graph Certificate", HealthStatus.Error, "EXPIRED: " + detail)
                 : daysLeft < _certMon.CurrentValue.WarningThresholdDays ? new HealthItem("Graph Certificate", HealthStatus.Warning, detail)
                 : new HealthItem("Graph Certificate", HealthStatus.Ok, detail);
        }
        catch (Exception ex)
        {
            return new HealthItem("Graph Certificate", HealthStatus.Unknown, ex.Message);
        }
    }

    private HealthItem CheckPorts()
    {
        try
        {
            var servers = _servers.CurrentValue;
            if (servers.Count == 0)
                return new HealthItem("SMTP Ports", HealthStatus.Unknown, "No SMTP servers configured");

            var listening = IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Select(e => e.Port)
                .ToHashSet();

            var results = new List<string>();
            var anyDown = false;
            foreach (var s in servers)
            {
                if (listening.Contains(s.Port)) results.Add($"{s.Name}:{s.Port} OK");
                else { results.Add($"{s.Name}:{s.Port} not listening"); anyDown = true; }
            }

            return new HealthItem("SMTP Ports", anyDown ? HealthStatus.Error : HealthStatus.Ok, string.Join(", ", results));
        }
        catch (Exception ex)
        {
            return new HealthItem("SMTP Ports", HealthStatus.Unknown, ex.Message);
        }
    }

    private HealthItem CheckDisk()
    {
        try
        {
            var dir = Directory.Exists(MailDir) ? MailDir : AppPaths.BaseDir;
            var root = Path.GetPathRoot(Path.GetFullPath(dir)) ?? dir;
            var drive = new DriveInfo(root);
            if (!drive.IsReady)
                return new HealthItem("Disk Space", HealthStatus.Warning, $"Drive {root} not ready");

            var freePct = drive.AvailableFreeSpace * 100.0 / drive.TotalSize;
            var freeGb = drive.AvailableFreeSpace / 1_073_741_824.0;
            var detail = $"{freeGb:F1} GB free ({freePct:F1}%) on {root}";
            var threshold = _diskMon.CurrentValue.ThresholdPercent;
            return freePct < threshold / 2.0 ? new HealthItem("Disk Space", HealthStatus.Error, detail)
                 : freePct < threshold ? new HealthItem("Disk Space", HealthStatus.Warning, detail)
                 : new HealthItem("Disk Space", HealthStatus.Ok, detail);
        }
        catch (Exception ex)
        {
            return new HealthItem("Disk Space", HealthStatus.Unknown, ex.Message);
        }
    }

    private static HealthItem CheckQueue(int queued, int failed)
    {
        var detail = $"{queued} queued, {failed} failed";
        return failed > 0 ? new HealthItem("Mail Queue", HealthStatus.Warning, detail)
                          : new HealthItem("Mail Queue", HealthStatus.Ok, detail);
    }

    private HealthItem CheckGraphApi(DateTimeOffset now)
    {
        try
        {
            if (!File.Exists(DbPath))
                return new HealthItem("Graph API", HealthStatus.Unknown, "No delivery data");

            using var conn = new SqliteConnection(MetricsDatabase.ConnectionString(DbPath, readOnly: true));
            conn.Open();
            var last = MetricsQueries.LastSentUtc(conn);
            if (last is null)
                return new HealthItem("Graph API", HealthStatus.Unknown, "No deliveries recorded");

            return new HealthItem("Graph API", HealthStatus.Ok,
                $"Last delivery: {MetricsQueries.FormatAgo(now.UtcDateTime - last.Value)}");
        }
        catch (Exception ex)
        {
            return new HealthItem("Graph API", HealthStatus.Unknown, ex.Message);
        }
    }

    // ── System / performance ─────────────────────────────────────────────────

    private static string GetUptime()
    {
        try
        {
            var elapsed = DateTime.Now - Process.GetCurrentProcess().StartTime;
            return elapsed.TotalDays >= 1 ? $"{(int)elapsed.TotalDays}d {elapsed.Hours}h"
                 : elapsed.TotalHours >= 1 ? $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m"
                 : $"{elapsed.Minutes}m";
        }
        catch { return "—"; }
    }

    private double? TryDiskFreePercent()
    {
        try
        {
            var dir = Directory.Exists(MailDir) ? MailDir : AppPaths.BaseDir;
            var root = Path.GetPathRoot(Path.GetFullPath(dir)) ?? dir;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace * 100.0 / drive.TotalSize : null;
        }
        catch { return null; }
    }
}
