using System.Collections.Concurrent;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Services.Reporting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text;

namespace GraphMailer.Service.Services;

/// <summary>
/// Routes monitoring alerts to the admin via Graph API. Three delivery models, picked by what the
/// notification actually reports:
///
/// <b>State-based</b> (disk space, certificates, ports, Graph connectivity and permissions): the
/// condition either holds or it does not. <see cref="IAlertStateStore"/> owns the cadence — one mail
/// when the condition appears or changes, a repeat only after
/// <see cref="AdminNotificationsOptions.RenotifyMinutes"/>, and one recovery mail when it clears
/// (<see cref="AdminNotificationsOptions.SendRecoveryNotification"/>). The monitors report the
/// current state on every check and hold no notification state of their own.
///
/// <b>Batching</b> (EmailDeliveryFailed): accumulates failures for
/// <see cref="BatchedNotificationTypeOptions.BatchDelaySeconds"/> seconds before sending a single
/// summary message. Subsequent calls reset the timer.
///
/// <b>Threshold</b> (IpBlocked, AuthFailure): only notifies when the event count inside a rolling
/// <see cref="ThresholdNotificationTypeOptions.TimeWindowSeconds"/> window reaches
/// <see cref="ThresholdNotificationTypeOptions.FailureThreshold"/>.
///
/// The batched and threshold models plus the one-shot event mails (backup, update, service
/// start/stop, config decryption) share a minimum 60-second per-type gap to prevent flooding.
/// State-based alerts do not use it — their repetition is governed entirely by
/// <see cref="AdminNotificationsOptions.RenotifyMinutes"/>.
/// </summary>
internal sealed class AdminNotificationService : IAdminNotificationService, IDisposable
{
    private const int MinCooldownSeconds = 60;

    private readonly IGraphApiClient _graph;
    private readonly MailQueueWriter _queueWriter;
    private readonly IAlertStateStore _alertState;
    private readonly IOptionsMonitor<AdminNotificationsOptions> _options;
    private readonly IOptionsMonitor<NdrOptions> _ndrOptions;
    private readonly ILogger<AdminNotificationService> _logger;

    // --- Batching (EmailDeliveryFailed) ---
    private readonly object _batchLock = new();
    private readonly List<string> _pendingFailures = [];
    private Timer? _batchFlushTimer;
    private DateTime? _firstPendingFailureUtc;

    /// <summary>
    /// Longest a delivery failure waits for the batched notification. Each new failure restarts
    /// the <c>BatchDelaySeconds</c> wait so that a burst ends up in one mail — but failures arriving
    /// steadily, faster than that wait, would otherwise postpone the mail for as long as they keep
    /// coming: exactly when the operator needs it most.
    /// </summary>
    internal TimeSpan MaxBatchWait { get; set; } = TimeSpan.FromMinutes(15);

    // --- Batching (MalwareDetected) — separate list and timer so a malware wave and a
    //     delivery outage cannot flush each other's pending items into the wrong mail.
    private readonly List<string> _pendingMalware = [];
    private Timer? _malwareBatchTimer;

    // --- Threshold sliding windows ---
    private readonly ConcurrentDictionary<string, Queue<DateTime>> _eventWindows = new();

    // --- Cooldown tracking ---
    private readonly object _cooldownLock = new();
    private readonly Dictionary<string, DateTime> _lastSent = new();

    public AdminNotificationService(
        IGraphApiClient graph,
        MailQueueWriter queueWriter,
        IAlertStateStore alertState,
        IOptionsMonitor<AdminNotificationsOptions> options,
        IOptionsMonitor<NdrOptions> ndrOptions,
        ILogger<AdminNotificationService> logger)
    {
        _graph = graph;
        _queueWriter = queueWriter;
        _alertState = alertState;
        _options = options;
        _ndrOptions = ndrOptions;
        _logger = logger;
    }

    // -------------------------------------------------------------------------
    // Public notification methods
    // -------------------------------------------------------------------------

    public Task NotifyEmailDeliveryFailedAsync(string messageId, string error, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!opts.Enabled || !opts.NotificationTypes.EmailDeliveryFailed.Enabled) return Task.CompletedTask;

        var delay = opts.NotificationTypes.EmailDeliveryFailed.BatchDelaySeconds;
        lock (_batchLock)
        {
            _pendingFailures.Add($"{messageId}: {error}");

            // Restart the flush timer on every new failure, so a burst becomes one mail — but never
            // past MaxBatchWait after the first failure still waiting.
            var now = DateTime.UtcNow;
            _firstPendingFailureUtc ??= now;
            var latest = _firstPendingFailureUtc.Value + (MaxBatchWait > TimeSpan.FromSeconds(delay) ? MaxBatchWait : TimeSpan.FromSeconds(delay));
            var due = TimeSpan.FromSeconds(delay);
            if (latest - now < due) due = latest - now;
            ScheduleFailureFlush(due < TimeSpan.Zero ? TimeSpan.Zero : due);
        }
        return Task.CompletedTask;
    }

    /// <summary>(Re)starts the timer of the delivery-failure batch. Call under <c>_batchLock</c>.</summary>
    private void ScheduleFailureFlush(TimeSpan due)
    {
        _batchFlushTimer?.Dispose();
        _batchFlushTimer = new Timer(
            _ => Task.Run(async () =>
            {
                try { await FlushFailureBatchAsync(); }
                catch (Exception ex) { _logger.LogError(ex, "[AdminNotify] Batch flush failed"); }
            }),
            null,
            due,
            Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Sends the batched notifications that are still waiting, now. Called when the service stops:
    /// the batches live in memory only, and a delivery failure reported in the last minutes before
    /// a restart would otherwise never reach the operator.
    /// </summary>
    public async Task FlushPendingAsync(CancellationToken ct = default)
    {
        await FlushFailureBatchAsync(ignoreCooldown: true, ct);
        await FlushMalwareBatchAsync(ignoreCooldown: true, ct);
    }

    public Task NotifyMalwareDetectedAsync(
        string from, IReadOnlyList<string> recipients, string clientIp, string subject,
        string threatLocation, string? sha256, bool blocked, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!opts.Enabled || !opts.NotificationTypes.MalwareDetected.Enabled) return Task.CompletedTask;

        var line =
            $"{(blocked ? "BLOCKED" : "AUDIT (delivered)")} – \"{subject}\" from {from} " +
            $"to {string.Join(", ", recipients)} (IP {clientIp}); detected in {threatLocation}" +
            (sha256 is null ? string.Empty : $"; SHA-256 {sha256}");

        var delay = opts.NotificationTypes.MalwareDetected.BatchDelaySeconds;
        lock (_batchLock)
        {
            _pendingMalware.Add(line);

            // Deliberately NOT the restart-on-every-event batching used for delivery failures.
            // Restarting would let a steady trickle of detections postpone the alert indefinitely —
            // precisely the situation in which the operator most needs to hear about it. The first
            // detection opens a fixed window; everything inside it joins the same mail, and the
            // alert always goes out within BatchDelaySeconds of that first detection.
            if (_malwareBatchTimer is not null) return Task.CompletedTask;

            _malwareBatchTimer = new Timer(
                _ => Task.Run(async () =>
                {
                    try { await FlushMalwareBatchAsync(); }
                    catch (Exception ex) { _logger.LogError(ex, "[AdminNotify] Malware batch flush failed"); }
                }),
                null,
                TimeSpan.FromSeconds(delay),
                Timeout.InfiniteTimeSpan);

            _logger.LogDebug(
                "[AdminNotify] Malware detection queued – the batched notification is sent in {Delay}s",
                delay);
        }
        return Task.CompletedTask;
    }

    public Task NotifyMalwareScanFailureAsync(string reason, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!opts.Enabled || !opts.NotificationTypes.MalwareScanFailure.Enabled) return Task.CompletedTask;

        var thr = opts.NotificationTypes.MalwareScanFailure;
        if (!IsAboveThreshold("malware-scan-failure", thr.FailureThreshold, thr.TimeWindowSeconds)) return Task.CompletedTask;
        if (!CanSend("malware-scan-failure")) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Warning,
            Title = "Malware scans are failing",
            Intro = "Repeated malware scans did not complete. The affected messages " +
                    "were delivered without being checked. Check that the antivirus product on this server " +
                    "works.",
            Fields = [new("Last reason", reason)],
        };
        return SendAsync(opts, "Malware scan failures", mail, ct);
    }

    public Task NotifyCertificateExpiringAsync(string certSubject, DateTime notAfter, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!ShouldRaise(opts, opts.NotificationTypes.CertificateExpiringWarning, AlertKeys.TlsCertificate, $"expiring:{certSubject}"))
            return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Warning,
            Title = "Certificate is expiring soon",
            Intro = "A certificate used by GraphMailer expires shortly. Renew or replace it before the expiry date.",
            Fields = [new("Subject", certSubject), new("Expires", $"{notAfter:R}")],
        };
        return SendAsync(opts, $"Certificate expiring: {certSubject}", mail, ct);
    }

    public Task NotifyCertificateExpiredAsync(string certSubject, DateTime notAfter, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!ShouldRaise(opts, opts.NotificationTypes.CertificateExpired, AlertKeys.TlsCertificate, $"expired:{certSubject}"))
            return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Critical,
            Title = "Certificate has expired",
            Intro = "A certificate used by GraphMailer has expired and must be renewed or replaced now.",
            Fields = [new("Subject", certSubject), new("Expired", $"{notAfter:R}")],
        };
        return SendAsync(opts, $"Certificate expired: {certSubject}", mail, ct);
    }

    public Task NotifyCertificateRenewedAsync(string certSubject, DateTime notAfter, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!ShouldClear(opts, AlertKeys.TlsCertificate)) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Success,
            Title = "Certificate is valid again",
            Intro = "The certificate that was reported as expiring or expired has been replaced. The one in use now is valid long enough.",
            Fields = [new("Subject", certSubject), new("Expires", $"{notAfter:R}")],
        };
        return SendAsync(opts, $"Certificate renewed: {certSubject}", mail, ct);
    }

    public Task NotifyGraphCertificateExpiringAsync(string certSubject, DateTime notAfter, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!ShouldRaise(opts, opts.NotificationTypes.GraphCertificateExpiringWarning, AlertKeys.GraphCertificate, certSubject))
            return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Critical,
            Title = "Graph client certificate is expiring soon",
            Intro = "The certificate GraphMailer uses to authenticate against Microsoft Entra expires shortly. "
                  + "When it expires, mail delivery stops completely. This warning is also the last one you "
                  + "get: without a valid certificate GraphMailer cannot reach Graph and therefore cannot send "
                  + "any further notification. Renew the certificate and register the new one in the Entra app "
                  + "registration before the expiry date.",
            Fields = [new("Subject", certSubject), new("Expires", $"{notAfter:R}")],
        };
        return SendAsync(opts, $"Graph client certificate expiring: {certSubject}", mail, ct);
    }

    public Task NotifyGraphCertificateRenewedAsync(string certSubject, DateTime notAfter, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!ShouldClear(opts, AlertKeys.GraphCertificate)) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Success,
            Title = "Graph client certificate is valid again",
            Intro = "The Graph client certificate that was reported as expiring is valid long enough again.",
            Fields = [new("Subject", certSubject), new("Expires", $"{notAfter:R}")],
        };
        return SendAsync(opts, $"Graph client certificate renewed: {certSubject}", mail, ct);
    }

    public Task NotifyLowDiskSpaceAsync(string drivePath, double freePercent, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!ShouldRaise(opts, opts.NotificationTypes.LowDiskSpaceWarning, AlertKeys.DiskSpace, drivePath))
            return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Warning,
            Title = "Disk space is low",
            Intro = "Free space on the drive holding the GraphMailer data directory is running low. The mail queue and logs stop working when the disk is full.",
            Fields = [new("Drive", drivePath), new("Free", $"{freePercent:F1}%")],
        };
        return SendAsync(opts, $"Low disk space: {freePercent:F1}% free on {drivePath}", mail, ct);
    }

    public Task NotifyDiskSpaceRecoveredAsync(string drivePath, double freePercent, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!ShouldClear(opts, AlertKeys.DiskSpace)) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Success,
            Title = "Disk space is back to normal",
            Intro = "Free space on the drive holding the GraphMailer data directory is above the warning threshold again.",
            Fields = [new("Drive", drivePath), new("Free", $"{freePercent:F1}%")],
        };
        return SendAsync(opts, $"Disk space recovered: {freePercent:F1}% free on {drivePath}", mail, ct);
    }

    public Task NotifyIpBlockedAsync(string ip, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!opts.Enabled || !opts.NotificationTypes.IpBlockedAlert.Enabled) return Task.CompletedTask;

        var thr = opts.NotificationTypes.IpBlockedAlert;
        if (!IsAboveThreshold("ip-blocked", thr.FailureThreshold, thr.TimeWindowSeconds)) return Task.CompletedTask;
        if (!CanSend("ip-blocked")) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Critical,
            Title = "IP address blocked",
            Intro = "An SMTP client failed too often and is blocked for a while. Repeated blocks can mean an attack or a wrongly configured application.",
            Fields = [new("Blocked IP", ip)],
        };
        return SendAsync(opts, $"IP blocked: {ip}", mail, ct);
    }

    public Task NotifyGraphApiErrorAsync(string error, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        // The error text carries request ids and timestamps that differ on every probe, so the alert
        // detail is the plain condition — otherwise each check would read as a new problem.
        if (!ShouldRaise(opts, opts.NotificationTypes.GraphApiConnectionError, AlertKeys.GraphApi, "unreachable"))
            return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Critical,
            Title = "Graph API cannot be reached",
            Intro = "GraphMailer cannot reach the Microsoft Graph API. Queued mail is retried automatically and delivered once the connection is back.",
            Fields = [new("Error", error)],
        };
        return SendAsync(opts, "Graph API connection error", mail, ct);
    }

    public Task NotifyGraphApiRestoredAsync(CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!ShouldClear(opts, AlertKeys.GraphApi)) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Success,
            Title = "Graph API connection restored",
            Intro = "The Microsoft Graph API can be reached again. Queued mail is being delivered.",
        };
        return SendAsync(opts, "Graph API connection restored", mail, ct);
    }

    public Task NotifyGraphPermissionsMissingAsync(IReadOnlyList<string> missingRoles, string detail, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        // Keyed on the set of missing roles: a changed gap (one more permission revoked) is a new
        // situation and is reported immediately, the same gap follows the normal repeat interval.
        var roleKey = string.Join(",", missingRoles);
        if (!ShouldRaise(opts, opts.NotificationTypes.GraphApiConnectionError, AlertKeys.GraphPermissions, roleKey))
            return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Critical,
            Title = "Graph application permissions are missing",
            Intro = "The Entra app registration does not grant every permission GraphMailer needs. "
                  + "Run the automatic setup again on the Graph API page, or grant them in Entra ID with admin consent.",
            ItemsTitle = "Missing permissions",
            Items = [detail],
        };
        return SendAsync(opts, "Missing Graph application permissions", mail, ct);
    }

    public Task NotifyGraphPermissionsRestoredAsync(CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!ShouldClear(opts, AlertKeys.GraphPermissions)) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Success,
            Title = "Graph application permissions are complete again",
            Intro = "The Entra app registration now grants every permission GraphMailer needs.",
        };
        return SendAsync(opts, "Graph application permissions restored", mail, ct);
    }

    public Task NotifyConfigDecryptionFailedAsync(IReadOnlyList<string> fieldPaths, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!IsEnabled(opts, opts.NotificationTypes.ConfigDecryptionError, "config-decrypt-error")) return Task.CompletedTask;

        // Note: this notification is sent via Graph API. If the Graph client secret itself is
        // among the undecryptable values, the send will fail and only the LogError remains.
        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Critical,
            Title = "Stored passwords or secrets cannot be read",
            Intro = "One or more stored passwords or secrets in the configuration cannot be read.",
            ItemsTitle = "Affected configuration values",
            Items = [.. fieldPaths],
            Note = "This usually happens after the configuration was restored on another server. Enter the affected values again in the Configuration Tool and save.",
        };
        return SendAsync(opts, "Encrypted settings cannot be decrypted", mail, ct);
    }

    public Task NotifyBackupResultAsync(bool succeeded, string detail, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!IsEnabled(opts, opts.NotificationTypes.BackupResult, "backup-result")) return Task.CompletedTask;

        var subject = succeeded ? "Configuration backup succeeded" : "Configuration backup failed";
        var mail = new NotificationEmail
        {
            Severity = succeeded ? NotificationSeverity.Success : NotificationSeverity.Critical,
            Title = succeeded ? "Configuration backup created" : "Configuration backup failed",
            Intro = succeeded
                ? "A scheduled configuration backup was created."
                : "A scheduled configuration backup failed. Check the log and the settings on the Backup & restore page.",
            Items = detail.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        };
        return SendAsync(opts, subject, mail, ct);
    }

    public Task NotifyUpdateAvailableAsync(string currentVersion, string latestVersion, string? releaseUrl, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!IsEnabled(opts, opts.NotificationTypes.UpdateAvailable, "update-available")) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Info,
            Title = "A newer GraphMailer version is available",
            Fields = [new("Installed", currentVersion), new("Latest", latestVersion)],
            LinkUrl = releaseUrl,
            LinkLabel = "Release notes & download",
        };
        return SendAsync(opts, $"Update available: {latestVersion}", mail, ct);
    }

    public Task NotifyPortOutageAsync(int port, string reason, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        // "down" rather than the reason: it contains the running outage duration, which would make
        // every check look like a new condition.
        if (!ShouldRaise(opts, opts.NotificationTypes.PortMonitoringAlert, AlertKeys.Port(port), "down"))
            return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Critical,
            Title = $"Port {port} is not reachable",
            Intro = "A monitored SMTP listener port failed its connectivity check.",
            Fields = [new("Port", port.ToString()), new("Reason", reason)],
        };
        return SendAsync(opts, $"Port {port} outage", mail, ct);
    }

    public Task NotifyPortRestoredAsync(int port, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!ShouldClear(opts, AlertKeys.Port(port))) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Success,
            Title = $"Port {port} is reachable again",
            Intro = "The monitored SMTP listener port passed its connectivity check again.",
        };
        return SendAsync(opts, $"Port {port} restored", mail, ct);
    }

    public Task NotifyQueueStalledAsync(QueueProblem problem, string detail, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        // The problem, not the detail: the detail holds a running wait time, which would make every
        // check look like a new condition.
        if (!ShouldRaise(opts, opts.NotificationTypes.QueueStalled, AlertKeys.Queue, problem.ToString()))
            return Task.CompletedTask;

        var (title, intro, subject) = problem switch
        {
            QueueProblem.ProcessingStopped => (
                "Mail queue processing has stopped",
                "The service is running, but it has stopped working through the mail queue. New mail is accepted and waits. Restart the GraphMailer service and check the error log.",
                "Mail queue processing stopped"),
            _ => (
                "Mail is waiting in the queue",
                "Mail has been in the queue longer than expected. Microsoft 365 may be refusing it or throttling the sending mailbox. The Messages page shows the last error of each message.",
                "Mail waiting in the queue"),
        };
        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Critical,
            Title = title,
            Intro = intro,
            Fields = [new("Details", detail)],
        };
        return SendAsync(opts, subject, mail, ct);
    }

    public Task NotifyQueueRecoveredAsync(CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!ShouldClear(opts, AlertKeys.Queue)) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Success,
            Title = "Mail queue is moving again",
            Intro = "Queue processing is running and no mail has waited longer than the limit.",
        };
        return SendAsync(opts, "Mail queue moving again", mail, ct);
    }

    public Task NotifyServiceStartedAsync(CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!IsEnabled(opts, opts.NotificationTypes.ServiceStartStopAlert, "service-started")) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Info,
            Title = "GraphMailer service started",
            Fields = [new("Started at", $"{DateTimeOffset.UtcNow:R}")],
        };
        return SendAsync(opts, "Service started", mail, ct);
    }

    public Task NotifyServiceStoppedAsync(CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!IsEnabled(opts, opts.NotificationTypes.ServiceStartStopAlert, "service-stopped")) return Task.CompletedTask;

        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Info,
            Title = "GraphMailer service is stopping",
            Fields = [new("Stopping at", $"{DateTimeOffset.UtcNow:R}")],
        };
        return SendAsync(opts, "Service stopping", mail, ct);
    }

    public async Task SendNdrAsync(MailMetadata meta, string deliveryError, CancellationToken ct = default)
    {
        var ndrOpts = _ndrOptions.CurrentValue;
        if (!ndrOpts.Enabled) return;

        var adminOpts = _options.CurrentValue;
        if (string.IsNullOrWhiteSpace(adminOpts.SenderAddress))
        {
            _logger.LogWarning("[AdminNotify] Cannot send NDR for {MessageId} – SenderAddress not configured", meta.MessageId);
            return;
        }

        var subject = $"Undeliverable: {(string.IsNullOrEmpty(meta.Subject) ? "(no subject)" : meta.Subject)}";
        var body = BuildNdrBody(meta, deliveryError);
        var bodyHtml = NotificationHtmlRenderer.Render(BuildNdrEmail(meta, deliveryError));

        // NDRs are enqueued into the service's own mail queue instead of being sent
        // one-shot via Graph: a permanent delivery failure usually coincides with a
        // Graph outage, and a direct send would fail silently — the sender would never
        // learn the mail was lost. Queued NDRs inherit the full retry schedule.
        // IsNotification marks them so a failed NDR never generates an NDR for itself.

        if (ndrOpts.NotifySender
            && !string.IsNullOrWhiteSpace(meta.From)
            && !meta.From.Equals(adminOpts.SenderAddress, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("[AdminNotify] Queueing NDR for {MessageId} to original sender <{From}>",
                meta.MessageId, meta.From);
            await EnqueueNotificationMailAsync(adminOpts.SenderAddress, [meta.From], subject, body, bodyHtml,
                $"NDR for {meta.MessageId} to sender <{meta.From}>", ct);
        }

        if (ndrOpts.NotifyAdmin && adminOpts.RecipientAddresses.Count > 0)
        {
            var adminSubject = NotificationSubject.Build(adminOpts.SubjectPrefix,
                $"Non-delivery report: {(string.IsNullOrEmpty(meta.Subject) ? meta.MessageId : meta.Subject)}");
            _logger.LogInformation("[AdminNotify] Queueing NDR admin copy for {MessageId}", meta.MessageId);
            await EnqueueNotificationMailAsync(adminOpts.SenderAddress, adminOpts.RecipientAddresses, adminSubject, body, bodyHtml,
                $"admin NDR copy for {meta.MessageId}", ct);
        }
    }

    /// <summary>
    /// Builds a multipart/alternative mail (plain text + HTML) as EML and writes it to
    /// the mail queue with the IsNotification flag, so the queue processor delivers it
    /// with the normal retry schedule. Never throws — a failed enqueue is logged like a
    /// failed send.
    /// </summary>
    private async Task EnqueueNotificationMailAsync(
        string from,
        IReadOnlyList<string> to,
        string subject,
        string bodyText,
        string bodyHtml,
        string logContext,
        CancellationToken ct)
    {
        try
        {
            using var mime = new MimeKit.MimeMessage();
            mime.From.Add(MimeKit.MailboxAddress.Parse(from));
            foreach (var addr in to)
                mime.To.Add(MimeKit.MailboxAddress.Parse(addr));
            mime.Subject = subject;

            var builder = new MimeKit.BodyBuilder { TextBody = bodyText, HtmlBody = bodyHtml };
            mime.Body = builder.ToMessageBody();

            using var ms = new MemoryStream();
            await mime.WriteToAsync(ms, ct);

            await _queueWriter.WriteAsync(from, to, "internal", ms.ToArray(), isNotification: true, ct: ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AdminNotify] Failed to queue {Context}", logContext);
        }
    }

    private static string BuildNdrBody(MailMetadata meta, string deliveryError)
    {
        var toList = meta.To.Count > 0 ? string.Join(", ", meta.To) : "(unknown)";
        var msgId = string.IsNullOrEmpty(meta.SmtpMessageId) ? "N/A" : meta.SmtpMessageId;

        var sb = new StringBuilder();
        sb.AppendLine("Your message could not be delivered to one or more recipients.");
        sb.AppendLine();
        sb.AppendLine($"  From:       {meta.From}");
        sb.AppendLine($"  To:         {toList}");
        sb.AppendLine($"  Subject:    {meta.Subject ?? "(no subject)"}");
        sb.AppendLine($"  Sent:       {meta.ReceivedAt:R}");
        sb.AppendLine($"  Message-ID: {msgId}");
        sb.AppendLine();
        sb.AppendLine($"Reason: {deliveryError}");
        sb.AppendLine();
        sb.AppendLine("----");
        sb.Append("GraphMailer created this non-delivery report automatically.");
        return sb.ToString();
    }

    private static NotificationEmail BuildNdrEmail(MailMetadata meta, string deliveryError) => new()
    {
        Severity = NotificationSeverity.Critical,
        Title = "Your message could not be delivered",
        Intro = "The message below could not be delivered to one or more recipients.",
        Fields =
        [
            new("From", meta.From),
            new("To", meta.To.Count > 0 ? string.Join(", ", meta.To) : "(unknown)"),
            new("Subject", meta.Subject ?? "(no subject)"),
            new("Sent", $"{meta.ReceivedAt:R}"),
            new("Message-ID", string.IsNullOrEmpty(meta.SmtpMessageId) ? "N/A" : meta.SmtpMessageId),
            new("Reason", deliveryError),
        ],
        Kicker = "Non-delivery report",
        FooterNote = "GraphMailer created this non-delivery report automatically. Replies to this address are not read.",
    };

    public void Dispose()
    {
        lock (_batchLock)
        {
            _batchFlushTimer?.Dispose();
            _batchFlushTimer = null;
            _malwareBatchTimer?.Dispose();
            _malwareBatchTimer = null;
        }
    }

    // -------------------------------------------------------------------------
    // Internals
    // -------------------------------------------------------------------------

    /// <summary>Gate for one-shot event notifications: enabled, plus the anti-flood cooldown.</summary>
    private bool IsEnabled(AdminNotificationsOptions opts, NotificationTypeOptions typeOpts, string cooldownKey)
        => opts.Enabled && typeOpts.Enabled && CanSend(cooldownKey);

    /// <summary>
    /// Gate for a state-based alert. The alert store is only consulted once the type is enabled, so a
    /// suppressed condition never records state — otherwise switching the type back on could produce a
    /// recovery mail for something that was never announced.
    /// </summary>
    private bool ShouldRaise(AdminNotificationsOptions opts, NotificationTypeOptions typeOpts, string alertKey, string detail)
        => opts.Enabled
           && typeOpts.Enabled
           && _alertState.ShouldNotify(alertKey, detail, opts.RenotifyMinutes);

    /// <summary>
    /// Gate for a recovery notification. The alert is always cleared — even with notifications off —
    /// so stale state cannot linger and mute the next real occurrence. The mail itself only goes out
    /// when the condition had actually been reported, which implies its type was enabled at the time;
    /// no separate per-type check is needed here.
    /// </summary>
    private bool ShouldClear(AdminNotificationsOptions opts, string alertKey)
    {
        var wasActive = _alertState.Clear(alertKey);
        return wasActive && opts.Enabled && opts.SendRecoveryNotification;
    }

    private bool CanSend(string key)
    {
        var now = DateTime.UtcNow;
        lock (_cooldownLock)
        {
            if (_lastSent.TryGetValue(key, out var prev)
                && now - prev < TimeSpan.FromSeconds(MinCooldownSeconds))
                return false;
            _lastSent[key] = now;
            return true;
        }
    }

    /// <summary>Time left in the anti-flood gap of <paramref name="key"/>, or null when it may send.</summary>
    private TimeSpan? CooldownRemaining(string key)
    {
        lock (_cooldownLock)
        {
            if (!_lastSent.TryGetValue(key, out var last)) return null;
            var left = last + TimeSpan.FromSeconds(MinCooldownSeconds) - DateTime.UtcNow;
            return left > TimeSpan.Zero ? left : null;
        }
    }

    private void MarkSent(string key)
    {
        lock (_cooldownLock)
            _lastSent[key] = DateTime.UtcNow;
    }

    private bool IsInCooldown(string key)
    {
        lock (_cooldownLock)
            return _lastSent.TryGetValue(key, out var last)
                   && DateTime.UtcNow - last < TimeSpan.FromSeconds(MinCooldownSeconds);
    }

    private bool IsAboveThreshold(string key, int threshold, int windowSeconds)
    {
        var window = _eventWindows.GetOrAdd(key, _ => new Queue<DateTime>());
        var cutoff = DateTime.UtcNow.AddSeconds(-windowSeconds);

        lock (window)
        {
            // Don't record events during an active cooldown — they are already
            // represented by the notification that triggered it. Recording them
            // would inflate the window so the threshold is permanently exceeded
            // the moment cooldown expires.
            if (!IsInCooldown(key))
                window.Enqueue(DateTime.UtcNow);
            while (window.Count > 0 && window.Peek() < cutoff)
                window.Dequeue();
            return window.Count >= threshold;
        }
    }

    private async Task SendAsync(AdminNotificationsOptions opts, string subject, NotificationEmail mail, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(opts.SenderAddress) || opts.RecipientAddresses.Count == 0)
        {
            var missing = string.IsNullOrWhiteSpace(opts.SenderAddress) && opts.RecipientAddresses.Count == 0
                ? "SenderAddress and RecipientAddresses are"
                : string.IsNullOrWhiteSpace(opts.SenderAddress)
                    ? "SenderAddress is"
                    : "RecipientAddresses are";
            _logger.LogWarning("[AdminNotify] Cannot send notification – {Missing} not configured", missing);
            return;
        }

        var fullSubject = NotificationSubject.Build(opts.SubjectPrefix, subject);
        _logger.LogInformation("[AdminNotify] Sending notification: {Subject}", fullSubject);

        var html = NotificationHtmlRenderer.Render(mail);
        await _graph.SendHtmlNotificationAsync(opts.SenderAddress, opts.RecipientAddresses, fullSubject, html, ct: ct);
    }

    private async Task FlushFailureBatchAsync(bool ignoreCooldown = false, CancellationToken ct = default)
    {
        List<string> lines;
        lock (_batchLock)
        {
            if (_pendingFailures.Count == 0) return;

            // A batch inside the anti-flood gap (only possible with BatchDelaySeconds below it)
            // waits for the gap to end instead of being dropped.
            if (!ignoreCooldown && CooldownRemaining("delivery-failed-batch") is { } wait)
            {
                ScheduleFailureFlush(wait);
                return;
            }

            lines = [.. _pendingFailures];
            _pendingFailures.Clear();
            _firstPendingFailureUtc = null;
            _batchFlushTimer?.Dispose();
            _batchFlushTimer = null;
            MarkSent("delivery-failed-batch");
        }

        var opts = _options.CurrentValue;
        if (!opts.Enabled) return;

        var count = lines.Count;
        var subject = $"Email delivery failed ({count} message{(count == 1 ? "" : "s")})";
        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Critical,
            Title = $"Email delivery failed for {count} message{(count == 1 ? "" : "s")}",
            Intro = "These messages could not be delivered. Failed messages are retried automatically. Mail that fails for good ends up in the failed folder.",
            ItemsTitle = "Failed messages",
            Items = lines,
        };

        _logger.LogInformation("[AdminNotify] Flushing {Count} delivery failure(s) as batched notification", count);
        await SendAsync(opts, subject, mail, ct);
    }

    private async Task FlushMalwareBatchAsync(bool ignoreCooldown = false, CancellationToken ct = default)
    {
        List<string> lines;
        lock (_batchLock)
        {
            if (_pendingMalware.Count == 0) return;

            // Inside the anti-flood gap: wait for it to end instead of dropping the detections.
            if (!ignoreCooldown && CooldownRemaining("malware-detected-batch") is { } wait)
            {
                _malwareBatchTimer?.Dispose();
                _malwareBatchTimer = new Timer(
                    _ => Task.Run(async () =>
                    {
                        try { await FlushMalwareBatchAsync(); }
                        catch (Exception ex) { _logger.LogError(ex, "[AdminNotify] Malware batch flush failed"); }
                    }),
                    null, wait, Timeout.InfiniteTimeSpan);
                return;
            }

            lines = [.. _pendingMalware];
            _pendingMalware.Clear();
            _malwareBatchTimer?.Dispose();
            _malwareBatchTimer = null;
            MarkSent("malware-detected-batch");
        }

        var opts = _options.CurrentValue;
        if (!opts.Enabled) return;

        var count = lines.Count;
        var subject = $"Malware detected in {count} message{(count == 1 ? "" : "s")}";
        var mail = new NotificationEmail
        {
            Severity = NotificationSeverity.Critical,
            Title = subject,
            Intro = "The malware scan flagged these messages. Entries marked AUDIT were delivered " +
                    "because scanning is in Audit mode. The messages are not stored, only the " +
                    "details below. A false positive can be allowed on the Malware scan page under " +
                    "Allowed attachments. The sender then has to send again.",
            ItemsTitle = "Detections",
            Items = lines,
        };

        _logger.LogInformation("[AdminNotify] Flushing {Count} malware detection(s) as batched notification", count);
        await SendAsync(opts, subject, mail, ct);
    }
}
