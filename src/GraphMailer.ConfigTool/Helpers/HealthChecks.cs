using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using GraphMailer.ConfigTool.Services;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Certificates;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Infrastructure.Encryption;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Services;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>One raw check of the Status page. <see cref="HealthSummary"/> reads the texts, so keep them.</summary>
internal sealed record HealthRow(string Component, string Status, string Detail, string LastCheck);

/// <summary>
/// What the health checks need from the saved configuration. Built from it each time, so a
/// moved mail folder or a changed threshold applies at the next refresh.
/// </summary>
internal sealed record HealthCheckSettings(
    string MailDir,
    int DiskWarnPercent,
    int CertWarnDays,
    string? CertSubjectName,
    string? CertIssuer,
    string CertStoreLocation,
    string CertStoreName,
    int MinFreeDiskSpaceMb = 0,
    int QueueMaxMessageAgeMinutes = 0)
{
    internal static HealthCheckSettings From(ConfigDocument doc) => new(
        AppPaths.ResolveMailDir(doc.MailQueue.MailDir),
        doc.Monitoring.DiskWarnPct,
        doc.Monitoring.CertWarnDays,
        doc.Certificate.SubjectName,
        doc.Certificate.Issuer,
        doc.Certificate.StoreLocation,
        doc.Certificate.StoreName,
        doc.MailQueue.MinFreeDiskSpaceMb,
        doc.Monitoring.QueueMonitoringEnabled ? doc.Monitoring.QueueMaxMessageAgeMinutes : 0);
}

/// <summary>
/// The checks behind the Status page's system health. They run in the Configuration Tool,
/// independently of the service, and use the same thresholds the service alerts on.
/// </summary>
internal static class HealthChecks
{
    private static string DbPath => Path.Combine(AppPaths.DataDir, "metrics.db");

    /// <summary>
    /// Runs every check that answers from this machine: service, secrets, certificate, ports, disk,
    /// mail queue and last delivery. Slow (sc.exe and the TCP table), so call it off the UI thread.
    /// </summary>
    internal static IReadOnlyList<HealthRow> Run(HealthCheckSettings settings)
    {
        var now = DateTime.UtcNow;
        var checkTime = now.ToLocalTime().ToString("HH:mm:ss");
        // Query service state once and share it with checks that need it
        var (svcState, _, _) = ServiceControl.Query();
        return
        [
            CheckSmtpServiceHealth(svcState, checkTime),
            CheckSecretsHealth(checkTime),
            CheckCertHealth(settings, checkTime),
            CheckPortsHealth(svcState, checkTime),
            CheckDiskHealth(settings, checkTime),
            CheckQueueHealth(settings, checkTime),
            CheckGraphApiHealth(now, checkTime),
        ];
    }

    private static HealthRow CheckSmtpServiceHealth(string svcState, string checkTime)
    {
        return svcState switch
        {
            "RUNNING" => new HealthRow("SMTP Service", "OK", "Running", checkTime),
            "Not Installed" => new HealthRow("SMTP Service", "Error", "Not installed", checkTime),
            _ => new HealthRow("SMTP Service", "Warning", svcState, checkTime),
        };
    }

    private const string SecretsComponent = "Config Secrets";

    // Config protector shares the service's Data Protection key ring; build it once.
    private static IDataProtector? _configProtector;
    private static bool _configProtectorTried;

    private static IDataProtector? GetConfigProtector()
    {
        if (_configProtectorTried) return _configProtector;
        _configProtectorTried = true;
        try
        {
            _configProtector = DataProtectionExtensions.BuildConfigProtector();
        }
        catch
        {
            _configProtector = null; // registry/key ring not accessible
        }
        return _configProtector;
    }

    /// <summary>
    /// Verifies that every <c>ENC[...]</c> value in graphmailer.json can be decrypted with the
    /// current Data Protection key ring. Runs independently of the service, so an operator can
    /// spot a key-ring/config mismatch (e.g. after a restore) before the service is even started.
    /// </summary>
    private static HealthRow CheckSecretsHealth(string checkTime)
    {
        try
        {
            if (!File.Exists(AppPaths.ConfigFilePath))
                return new HealthRow(SecretsComponent, "Unknown", "No configuration file", checkTime);

            var protector = GetConfigProtector();
            if (protector is null)
                return new HealthRow(SecretsComponent, "Unknown", "Data Protection key ring not accessible", checkTime);

            var json = File.ReadAllText(AppPaths.ConfigFilePath);

            SecretIntegrityChecker.SecretScanResult scan;
            try
            {
                scan = SecretIntegrityChecker.Scan(json, protector);
            }
            catch (JsonException)
            {
                return new HealthRow(SecretsComponent, "Unknown", "Configuration is not valid JSON", checkTime);
            }

            if (scan.TotalEncrypted == 0)
                return new HealthRow(SecretsComponent, "Unknown", "No encrypted secrets configured", checkTime);

            if (scan.Undecryptable.Count == 0)
                return new HealthRow(SecretsComponent, "OK",
                    $"{scan.TotalEncrypted} encrypted secret(s) decryptable", checkTime);

            return new HealthRow(SecretsComponent, "Error",
                "Cannot decrypt: " + string.Join(", ", scan.Undecryptable), checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "Secrets health check failed");
            return new HealthRow(SecretsComponent, "Unknown", ex.Message, checkTime);
        }
    }

    /// <summary>
    /// Finds the listener certificate with the service's own selector (exact CN or SAN, optional
    /// issuer, newest expiry wins; see <see cref="CertificateStoreService"/>) in the configured
    /// store. Unlike the service it keeps expired certificates, so an expired one is reported as such.
    /// </summary>
    private static HealthRow CheckCertHealth(HealthCheckSettings settings, string checkTime)
    {
        try
        {
            var subjectName = settings.CertSubjectName;
            if (string.IsNullOrWhiteSpace(subjectName))
                return new HealthRow("TLS Certificate", "Unknown", "SubjectName not configured", checkTime);

            X509Certificate2? cert = null;
            if (Enum.TryParse<StoreLocation>(settings.CertStoreLocation, ignoreCase: true, out var location)
                && Enum.TryParse<StoreName>(settings.CertStoreName, ignoreCase: true, out var name))
            {
                using var store = new X509Store(name, location);
                store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                cert = store.Certificates
                    .Where(c => CertificateStoreService.SubjectMatches(c, subjectName)
                             && (string.IsNullOrWhiteSpace(settings.CertIssuer)
                                 || CertificateStoreService.IssuerMatches(c, settings.CertIssuer)))
                    .OrderByDescending(c => c.NotAfter)
                    .FirstOrDefault();
            }

            if (cert is null)
                return new HealthRow("TLS Certificate", "Error", $"No cert found for '{subjectName}'", checkTime);

            var daysLeft = (cert.NotAfter.ToUniversalTime() - DateTime.UtcNow).TotalDays;
            var detail = $"{subjectName} — expires {cert.NotAfter:yyyy-MM-dd} ({(int)daysLeft}d)";
            var status = CertificateStatus(daysLeft, settings.CertWarnDays);
            return new HealthRow("TLS Certificate", status, status == "Error" ? "EXPIRED: " + detail : detail, checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "TLS certificate health check failed");
            return new HealthRow("TLS Certificate", "Unknown", ex.Message, checkTime);
        }
    }

    /// <summary>
    /// Expired is an error; inside the warning window of the Monitoring page
    /// (<c>CertificateMonitoring.WarningThresholdDays</c>) a warning, as the service's alert.
    /// </summary>
    internal static string CertificateStatus(double daysLeft, int warnDays) =>
        daysLeft < 0 ? "Error" : daysLeft < warnDays ? "Warning" : "OK";

    private static HealthRow CheckPortsHealth(string svcState, string checkTime)
    {
        try
        {
            // Read SMTP server ports from graphmailer.json
            var ports = new List<(int port, string name)>();
            if (File.Exists(AppPaths.ConfigFilePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(AppPaths.ConfigFilePath));
                if (doc.RootElement.TryGetProperty("Servers", out var servers) &&
                    servers.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in servers.EnumerateArray())
                    {
                        var port = entry.TryGetProperty("Port", out var p) ? p.GetInt32() : 2525;
                        var name = entry.TryGetProperty("Name", out var n) ? n.GetString() ?? "SMTP" : "SMTP";
                        ports.Add((port, name));
                    }
                }
            }

            if (ports.Count == 0)
            {
                // Fall back to appsettings.json (bundled defaults next to the service exe)
                var appSettings = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
                if (File.Exists(appSettings))
                {
                    using var doc2 = JsonDocument.Parse(File.ReadAllText(appSettings));
                    if (doc2.RootElement.TryGetProperty("Servers", out var servers2) &&
                        servers2.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in servers2.EnumerateArray())
                        {
                            var port = entry.TryGetProperty("Port", out var p) ? p.GetInt32() : 2525;
                            var name = entry.TryGetProperty("Name", out var n) ? n.GetString() ?? "SMTP" : "SMTP";
                            ports.Add((port, name));
                        }
                    }
                }
            }

            if (ports.Count == 0)
                return new HealthRow("SMTP Ports", "Unknown", "No SMTP servers configured", checkTime);

            var results = new List<string>();
            bool anyFailed = false;
            bool anyConflict = false;

            // Resolve port → owning process name via netstat + Process.GetProcessById.
            // IPGlobalProperties.GetActiveTcpListeners() only gives endpoints, not PIDs,
            // so we parse "netstat -ano" (no extra packages, no P/Invoke).
            var portOwner = GetListeningPortOwners();

            bool serviceRunning = svcState == "RUNNING";

            foreach (var (port, name) in ports)
            {
                if (portOwner.TryGetValue(port, out var ownerName))
                {
                    bool ownedByUs = ownerName.Equals("GraphMailer", StringComparison.OrdinalIgnoreCase);
                    if (ownedByUs)
                        results.Add($"{name}:{port} OK");
                    else
                    {
                        results.Add($"{name}:{port} occupied by '{ownerName}'");
                        anyConflict = true;
                    }
                }
                else
                {
                    results.Add($"{name}:{port} not listening");
                    anyFailed = true;
                }
            }

            var detail = string.Join(", ", results);
            if (anyConflict)
                return new HealthRow("SMTP Ports", "Warning", detail, checkTime);
            // If service is not running, port being down is expected — show Warning not Error
            if (anyFailed && !serviceRunning)
                return new HealthRow("SMTP Ports", "Warning", detail + " (service stopped)", checkTime);
            return anyFailed
                ? new HealthRow("SMTP Ports", "Error", detail, checkTime)
                : new HealthRow("SMTP Ports", "OK", detail, checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "SMTP ports health check failed");
            return new HealthRow("SMTP Ports", "Unknown", ex.Message, checkTime);
        }
    }

    /// <summary>
    /// Returns a dictionary mapping TCP LISTEN port → owning process name.
    /// Uses P/Invoke <c>GetExtendedTcpTable</c> (iphlpapi.dll) — locale-independent,
    /// no text parsing, no child process, no external package.
    /// Falls back to an empty dictionary on any error.
    /// </summary>
    private static Dictionary<int, string> GetListeningPortOwners()
    {
        var result = new Dictionary<int, string>();
        try
        {
            // TCP_TABLE_OWNER_PID_LISTENER = 3  →  only LISTEN rows + PID
            const int AF_INET = 2;
            const int tableClass = 3;

            // Size probe: with no buffer the call is expected to fail (ERROR_INSUFFICIENT_BUFFER)
            // and only fills bufLen. The real call below checks its result.
            int bufLen = 0;
            _ = NativeMethods.GetExtendedTcpTable(IntPtr.Zero, ref bufLen, false, AF_INET, tableClass, 0);
            if (bufLen <= 0)
                return result;

            var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(bufLen);
            try
            {
                if (NativeMethods.GetExtendedTcpTable(buf, ref bufLen, false, AF_INET, tableClass, 0) != 0)
                    return result;

                int rowCount = System.Runtime.InteropServices.Marshal.ReadInt32(buf);
                int offset = 4; // skip dwNumEntries

                for (int i = 0; i < rowCount; i++)
                {
                    // MIB_TCPROW_OWNER_PID: dwState(4) + dwLocalAddr(4) + dwLocalPort(4) + dwRemoteAddr(4) + dwRemotePort(4) + dwOwningPid(4)
                    int localPortNetOrder = System.Runtime.InteropServices.Marshal.ReadInt32(buf, offset + 8);
                    int pid = System.Runtime.InteropServices.Marshal.ReadInt32(buf, offset + 20);
                    offset += 24;

                    // Port is stored as a DWORD in network byte order in the low 16 bits
                    // e.g. port 25 (0x0019) is stored as bytes 0x19,0x00,0x00,0x00 → ReadInt32 = 0x1900
                    int port = System.Net.IPAddress.NetworkToHostOrder((short)(localPortNetOrder & 0xFFFF)) & 0xFFFF;
                    if (result.ContainsKey(port)) continue;

                    try { result[port] = Process.GetProcessById(pid).ProcessName; }
                    catch { result[port] = $"PID {pid}"; }
                }
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(buf);
            }
        }
        catch { /* best-effort */ }
        return result;
    }

    private static class NativeMethods
    {
        /// <summary>
        /// <c>iphlpapi.dll</c> is not a KnownDLL, so the default probing order would search the
        /// application directory first — a planted copy would load into this elevated process.
        /// Pinned to <c>System32</c>.
        /// </summary>
        [System.Runtime.InteropServices.DllImport("iphlpapi.dll", SetLastError = true)]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(
            System.Runtime.InteropServices.DllImportSearchPath.System32)]
        internal static extern uint GetExtendedTcpTable(
            IntPtr pTcpTable, ref int dwOutBufLen, bool sort,
            int ipVersion, int tableClass, int reserved);
    }

    private static HealthRow CheckDiskHealth(HealthCheckSettings settings, string checkTime)
    {
        try
        {
            var dir = Directory.Exists(settings.MailDir) ? settings.MailDir : AppPaths.BaseDir;
            var root = Path.GetPathRoot(Path.GetFullPath(dir)) ?? dir;
            var drive = new DriveInfo(root);
            if (!drive.IsReady)
                return new HealthRow("Disk Space", "Warning", $"Drive {root} not ready", checkTime);

            var freePct = drive.AvailableFreeSpace * 100.0 / drive.TotalSize;
            var freeGb = drive.AvailableFreeSpace / 1_073_741_824.0;
            var freeMb = drive.AvailableFreeSpace / (1024 * 1024);
            var detail = $"{freeGb:F1} GB free ({freePct:F1}%) on {root}";
            if (BelowReserve(freeMb, settings.MinFreeDiskSpaceMb))
                return new HealthRow("Disk Space", "Error", detail + ", below the reserve: new mail is refused", checkTime);
            return new HealthRow("Disk Space", DiskStatus(freePct, settings.DiskWarnPercent), detail, checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "Disk space health check failed");
            return new HealthRow("Disk Space", "Unknown", ex.Message, checkTime);
        }
    }

    /// <summary>
    /// Below the warning threshold of the Monitoring page (<c>DiskSpaceMonitoring.ThresholdPercent</c>,
    /// the value the service alerts on) a warning; below half of it an error. The default of 10 %
    /// gives the former fixed 10 % and 5 %.
    /// </summary>
    internal static string DiskStatus(double freePercent, int warnPercent) =>
        freePercent < warnPercent / 2.0 ? "Error" : freePercent < warnPercent ? "Warning" : "OK";

    /// <summary>
    /// Below <c>MailQueue.MinFreeDiskSpaceMb</c> the service refuses new mail with 452, whatever the
    /// percentage says. <c>0</c> turns the reserve off.
    /// </summary>
    internal static bool BelowReserve(long freeMb, int reserveMb) => reserveMb > 0 && freeMb < reserveMb;

    /// <summary>
    /// Failed mail, or mail waiting longer than the queue check's limit (<c>0</c> = not checked),
    /// is a warning.
    /// </summary>
    internal static string QueueStatus(int failed, double oldestWaitMinutes, int maxWaitMinutes) =>
        failed > 0 || (maxWaitMinutes > 0 && oldestWaitMinutes > maxWaitMinutes) ? "Warning" : "OK";

    private static HealthRow CheckQueueHealth(HealthCheckSettings settings, string checkTime)
    {
        try
        {
            var queueDir = Path.Combine(settings.MailDir, "queue");
            var failedDir = Path.Combine(settings.MailDir, "failed");
            var queued = Directory.Exists(queueDir) ? Directory.GetFiles(queueDir, "*.meta.json").Length : 0;
            var failed = Directory.Exists(failedDir) ? Directory.GetFiles(failedDir, "*.meta.json").Length : 0;
            var detail = $"{queued} queued, {failed} failed";
            // The .eml creation time is the receipt time, as in the service's queue check.
            var oldest = Directory.Exists(queueDir)
                ? new DirectoryInfo(queueDir).EnumerateFiles("*.eml")
                    .Select(f => (DateTime.UtcNow - f.CreationTimeUtc).TotalMinutes)
                    .DefaultIfEmpty(0).Max()
                : 0;
            if (settings.QueueMaxMessageAgeMinutes > 0 && oldest > settings.QueueMaxMessageAgeMinutes)
                detail += $", oldest waiting {oldest:F0} min";
            return new HealthRow("Mail Queue", QueueStatus(failed, oldest, settings.QueueMaxMessageAgeMinutes), detail, checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "Mail queue health check failed");
            return new HealthRow("Mail Queue", "Unknown", ex.Message, checkTime);
        }
    }

    private static HealthRow CheckGraphApiHealth(DateTime now, string checkTime)
    {
        try
        {
            if (!File.Exists(DbPath))
                return new HealthRow("Graph API", "Unknown", "No delivery data", checkTime);

            using var conn = new SqliteConnection(MetricsDatabase.ConnectionString(DbPath, readOnly: true));
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT MAX(occurred_at) FROM email_events WHERE event_type='sent'";
            var result = cmd.ExecuteScalar();

            if (result is null or DBNull)
                return new HealthRow("Graph API", "Unknown", "No deliveries recorded", checkTime);

            var lastSent = DateTime.Parse((string)result, null,
                System.Globalization.DateTimeStyles.RoundtripKind);
            var ago = now - lastSent;
            var agoStr = ago.TotalDays >= 1 ? $"{(int)ago.TotalDays}d ago"
                       : ago.TotalHours >= 1 ? $"{(int)ago.TotalHours}h ago"
                                             : $"{(int)ago.TotalMinutes}m ago";
            return new HealthRow("Graph API", "OK", $"Last delivery: {agoStr}", checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "Graph API health check failed");
            return new HealthRow("Graph API", "Unknown", ex.Message, checkTime);
        }
    }

    private const string GraphPermissionsComponent = "Graph Permissions";

    /// <summary>
    /// Reports whether the app registration grants every Graph permission the current
    /// configuration needs — the same check the service runs before it mails the admin about a
    /// gap. Without this row the ConfigTool had no answer to that mail: the Graph API row below
    /// only reports when mail last went out, which stays green while a directory permission is
    /// missing.
    /// </summary>
    internal static async Task<HealthRow> CheckGraphPermissionsHealthAsync()
    {
        var checkTime = DateTime.Now.ToString("HH:mm:ss");
        try
        {
            var protector = GetConfigProtector();
            if (protector is null)
                return new HealthRow(GraphPermissionsComponent, "Unknown",
                    "Data Protection key ring not accessible", checkTime);

            if (!File.Exists(AppPaths.ConfigFilePath))
                return new HealthRow(GraphPermissionsComponent, "Unknown",
                    "No configuration file", checkTime);

            var doc = new ConfigService(AppPaths.ConfigFilePath, protector).Load();
            var g = doc.GraphApi;

            var result = await GraphPermissionCheckService.CheckAsync(
                g.TenantId, g.ClientId, g.ClientSecret, g.ClientCertificateThumbprint,
                new SenderValidationOptions
                {
                    Enabled = doc.SenderValidation.SvEnabled,
                    AcceptMailboxlessSenders = doc.SenderValidation.SvAcceptMailboxless,
                },
                CancellationToken.None, g.MailAccessScopedInExchange);

            return result.State switch
            {
                GraphPermissionState.Complete => new HealthRow(GraphPermissionsComponent, "OK",
                    "All required permissions granted", checkTime),

                // Error, not Warning: mail that needs a missing permission fails, and the service
                // has already raised a critical notification for the same condition.
                GraphPermissionState.Incomplete => new HealthRow(GraphPermissionsComponent, "Error",
                    $"Missing: {GraphPermissions.NameList(result.Missing)} — re-run the Entra setup "
                    + "wizard on the Graph API page", checkTime),

                _ => new HealthRow(GraphPermissionsComponent, "Unknown", result.Reason ?? "Not checked", checkTime),
            };
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "Graph permission health check failed");
            return new HealthRow(GraphPermissionsComponent, "Unknown", ex.Message, checkTime);
        }
    }
}
