using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure;

namespace GraphMailer.Service.Infrastructure.Metrics;

/// <summary>
/// SQLite-backed metrics store.
///
/// Schema (created on first use):
///
///   email_events
///     id            TEXT  PRIMARY KEY   – GUID
///     event_type    TEXT  NOT NULL      – 'received' | 'queued' | 'sent' | 'failed'
///     from_addr     TEXT  NOT NULL
///     to_count      INT   NOT NULL      – envelope recipient count
///     to_addrs      TEXT               – comma-separated recipient addresses
///     message_id    TEXT  NOT NULL
///     subject       TEXT               – RFC-2822 Subject header value
///     occurred_at   TEXT  NOT NULL      – ISO 8601 UTC
///     size_bytes    INT   NOT NULL
///     duration_ms   INT   NOT NULL
///     error_detail  TEXT               – non-null for 'failed'
///     client_ip     TEXT               – SMTP client IP for 'received' events
///     ── v2, reception context ('received') ──
///     cc_count / bcc_count / attachment_count / attachment_bytes  INT
///     listener_port INT · tls INT · authenticated INT · auth_user TEXT
///     ── v2, delivery context ('sent'/'failed') ──
///     retry_count INT · delivery_variant TEXT ('sendMail'|'draftUpload')
///     queue_latency_ms INT · permanent INT
///
///   smtp_session_stats                 – hourly aggregate, one row per bucket key
///     bucket_hour TEXT ('yyyy-MM-ddTHH' UTC) · listener_port INT · client_ip TEXT
///     outcome TEXT ('clean'|'aborted'|'faulted'|'cancelled') · last_stage TEXT
///     tls INT · authenticated INT · count INT · total_duration_ms INT
///
///   smtp_rejection_stats               – hourly aggregate, one row per bucket key
///     bucket_hour TEXT · listener_port INT · client_ip TEXT · reason TEXT · count INT
///
///   message_traces / message_trace_events  – per-message history (v5), see MessageTrace.cs
///     message_traces: message_id PK · received_at · from_addr · to_addrs · subject · client_ip
///       size_bytes · status ('queued'|'sent'|'failed'|'rejected'|'discarded') · attempts
///       finished_at · updated_at
///     message_trace_events: message_id · occurred_at · stage · outcome · summary · detail · attempt
///
///   perf_metrics
///     id           INT   PRIMARY KEY AUTOINCREMENT
///     metric_type  TEXT  NOT NULL      – 'memory_mb' | 'cpu_percent' | 'disk_free_percent'
///     value        REAL  NOT NULL
///     recorded_at  TEXT  NOT NULL      – ISO 8601 UTC
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "The only disposable field is a SemaphoreSlim that never allocates a wait handle; disposing it would only add ObjectDisposedException races during shutdown.")]
internal sealed class MetricsService : IMetricsService
{
    private readonly string _dbPath;
    private readonly IOptionsMonitor<MetricsOptions> _options;
    private readonly ILogger<MetricsService> _logger;

    // SQLite WAL mode supports concurrent reads + one writer; a single lock suffices for writes.
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public MetricsService(
        IOptionsMonitor<MetricsOptions> options,
        ILogger<MetricsService> logger)
    {
        _options = options;
        _logger = logger;

        var opts = options.CurrentValue;
        var baseDir = string.IsNullOrEmpty(opts.BasePath)
            ? AppPaths.BaseDir
            : opts.BasePath;
        var dataDir = Path.Combine(baseDir, "data");
        Directory.CreateDirectory(dataDir);
        _dbPath = Path.Combine(dataDir, "metrics.db");

        InitialiseSchema();
    }

    // -------------------------------------------------------------------------
    // Public API — email events
    // -------------------------------------------------------------------------

    public Task RecordEmailReceivedAsync(ReceivedEmailEvent e, CancellationToken ct = default)
        => InsertEmailEventAsync(new EmailEventRow
        {
            EventType = "received",
            From = e.From,
            To = e.To,
            MessageId = e.MessageId,
            Subject = e.Subject,
            SizeBytes = e.SizeBytes,
            DurationMs = e.DurationMs,
            ClientIp = e.ClientIp,
            CcCount = e.CcCount,
            BccCount = e.BccCount,
            AttachmentCount = e.AttachmentCount,
            AttachmentBytes = e.AttachmentBytes,
            ListenerPort = e.ListenerPort,
            Tls = e.Tls,
            Authenticated = e.Authenticated,
            AuthUser = e.AuthUser,
        }, ct);

    public Task RecordEmailQueuedAsync(string messageId, CancellationToken ct = default)
        => InsertEmailEventAsync(new EmailEventRow { EventType = "queued", MessageId = messageId }, ct);

    public Task RecordEmailSentAsync(SentEmailEvent e, CancellationToken ct = default)
        => InsertEmailEventAsync(new EmailEventRow
        {
            EventType = "sent",
            From = e.From,
            To = e.To,
            MessageId = e.MessageId,
            Subject = e.Subject,
            SizeBytes = e.SizeBytes,
            DurationMs = e.DurationMs,
            RetryCount = e.RetryCount,
            DeliveryVariant = e.DeliveryVariant,
            QueueLatencyMs = e.QueueLatencyMs,
            AttachmentCount = e.AttachmentCount,
            AttachmentBytes = e.AttachmentBytes,
        }, ct);

    public Task RecordEmailFailedAsync(string messageId, string error, string from = "", string subject = "", int retryCount = 0, bool permanent = false, CancellationToken ct = default)
        => InsertEmailEventAsync(new EmailEventRow
        {
            EventType = "failed",
            From = from,
            MessageId = messageId,
            Subject = subject,
            Error = error,
            RetryCount = retryCount,
            Permanent = permanent,
        }, ct);

    // -------------------------------------------------------------------------
    // Public API — session / rejection aggregates
    // -------------------------------------------------------------------------

    public async Task RecordSmtpSessionAsync(SmtpSessionRecord r, CancellationToken ct = default)
    {
        if (!_options.CurrentValue.Enabled) return;

        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = OpenConnection();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO smtp_session_stats
                    (bucket_hour, listener_port, client_ip, outcome, last_stage, tls, authenticated, count, total_duration_ms)
                VALUES ($bucket, $port, $ip, $outcome, $stage, $tls, $auth, 1, $dur)
                ON CONFLICT(bucket_hour, listener_port, client_ip, outcome, last_stage, tls, authenticated)
                DO UPDATE SET count = count + 1, total_duration_ms = total_duration_ms + $dur
                """;
            cmd.Parameters.AddWithValue("$bucket", BucketHour(DateTime.UtcNow));
            cmd.Parameters.AddWithValue("$port", r.ListenerPort);
            cmd.Parameters.AddWithValue("$ip", r.ClientIp);
            cmd.Parameters.AddWithValue("$outcome", OutcomeToDb(r.Outcome));
            cmd.Parameters.AddWithValue("$stage", r.LastStage);
            cmd.Parameters.AddWithValue("$tls", r.Tls ? 1 : 0);
            cmd.Parameters.AddWithValue("$auth", r.Authenticated ? 1 : 0);
            cmd.Parameters.AddWithValue("$dur", r.DurationMs);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Metrics] Failed to record SMTP session for {Ip}", r.ClientIp);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task RecordRejectionAsync(string reason, string clientIp, int listenerPort, CancellationToken ct = default)
    {
        if (!_options.CurrentValue.Enabled) return;

        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = OpenConnection();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO smtp_rejection_stats (bucket_hour, listener_port, client_ip, reason, count)
                VALUES ($bucket, $port, $ip, $reason, 1)
                ON CONFLICT(bucket_hour, listener_port, client_ip, reason)
                DO UPDATE SET count = count + 1
                """;
            cmd.Parameters.AddWithValue("$bucket", BucketHour(DateTime.UtcNow));
            cmd.Parameters.AddWithValue("$port", listenerPort);
            cmd.Parameters.AddWithValue("$ip", clientIp);
            cmd.Parameters.AddWithValue("$reason", reason);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Metrics] Failed to record rejection {Reason}", reason);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task RecordMalwareDetectionAsync(
        bool blocked, string detectedIn, string clientIp, int listenerPort, CancellationToken ct = default)
    {
        if (!_options.CurrentValue.Enabled) return;

        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = OpenConnection();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO malware_detections (bucket_hour, listener_port, client_ip, blocked, detected_in, count)
                VALUES ($bucket, $port, $ip, $blocked, $where, 1)
                ON CONFLICT(bucket_hour, listener_port, client_ip, blocked, detected_in)
                DO UPDATE SET count = count + 1
                """;
            cmd.Parameters.AddWithValue("$bucket", BucketHour(DateTime.UtcNow));
            cmd.Parameters.AddWithValue("$port", listenerPort);
            cmd.Parameters.AddWithValue("$ip", clientIp);
            cmd.Parameters.AddWithValue("$blocked", blocked ? 1 : 0);
            cmd.Parameters.AddWithValue("$where", detectedIn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Metrics] Failed to record malware detection");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task RecordRuleHitAsync(
        string ruleName, string mode, string outcome, int listenerPort, CancellationToken ct = default)
    {
        if (!_options.CurrentValue.Enabled) return;

        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = OpenConnection();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO message_rule_hits (bucket_hour, listener_port, rule_name, mode, outcome, count)
                VALUES ($bucket, $port, $rule, $mode, $outcome, 1)
                ON CONFLICT(bucket_hour, listener_port, rule_name, mode, outcome)
                DO UPDATE SET count = count + 1
                """;
            cmd.Parameters.AddWithValue("$bucket", BucketHour(DateTime.UtcNow));
            cmd.Parameters.AddWithValue("$port", listenerPort);
            // Rule names are operator-authored free text — always a bound parameter.
            cmd.Parameters.AddWithValue("$rule", ruleName);
            cmd.Parameters.AddWithValue("$mode", mode);
            cmd.Parameters.AddWithValue("$outcome", outcome);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Metrics] Failed to record message-rule hit");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task RecordPerfMetricAsync(string metricType, double value, CancellationToken ct = default)
    {
        if (!_options.CurrentValue.Enabled) return;

        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = OpenConnection();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO perf_metrics (metric_type, value, recorded_at)
                VALUES ($type, $value, $at)
                """;
            cmd.Parameters.AddWithValue("$type", metricType);
            cmd.Parameters.AddWithValue("$value", value);
            cmd.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Metrics] Failed to record perf metric {Type}", metricType);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // -------------------------------------------------------------------------
    // Public API — message trace (ConfigTool message timeline)
    // -------------------------------------------------------------------------

    public async Task RecordTraceAsync(
        MessageTraceHeader header,
        string? status,
        int? attempts,
        IReadOnlyList<MessageTraceEvent> events,
        CancellationToken ct = default)
    {
        if (!_options.CurrentValue.Enabled) return;

        // Not cancellable once started: a trace written halfway (list entry without its last
        // step) would tell the operator a wrong story, and the write is a few small rows.
        await _writeLock.WaitAsync(CancellationToken.None);
        try
        {
            await using var conn = OpenConnection();
            await using var tx = await conn.BeginTransactionAsync(CancellationToken.None);
            var now = DateTime.UtcNow.ToString("O");

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = (SqliteTransaction)tx;
                // First write creates the list entry; later writes only move the status and the
                // attempt count, and fill fields an earlier writer could not know (a message
                // queued by an older version reaches the trace only at its first delivery attempt).
                // 'queued' clears finished_at: a failed message sent back for another try is open again.
                cmd.CommandText = """
                    INSERT INTO message_traces
                        (message_id, received_at, from_addr, to_addrs, subject, client_ip, size_bytes,
                         status, attempts, finished_at, updated_at)
                    VALUES ($id, $received, $from, $to, $subject, $ip, $size,
                            COALESCE($status, 'queued'), COALESCE($attempts, 0), $finished, $now)
                    ON CONFLICT(message_id) DO UPDATE SET
                        from_addr   = CASE WHEN from_addr = '' THEN excluded.from_addr ELSE from_addr END,
                        to_addrs    = COALESCE(to_addrs, excluded.to_addrs),
                        subject     = COALESCE(subject, excluded.subject),
                        client_ip   = COALESCE(client_ip, excluded.client_ip),
                        size_bytes  = CASE WHEN size_bytes = 0 THEN excluded.size_bytes ELSE size_bytes END,
                        status      = COALESCE($status, status),
                        attempts    = COALESCE($attempts, attempts),
                        finished_at = CASE WHEN $status = 'queued' THEN NULL ELSE COALESCE($finished, finished_at) END,
                        updated_at  = $now
                    """;
                var toAddrs = header.To.Count > 0 ? string.Join(", ", header.To) : null;
                cmd.Parameters.AddWithValue("$id", header.MessageId);
                cmd.Parameters.AddWithValue("$received", header.ReceivedAtUtc.ToString("O"));
                cmd.Parameters.AddWithValue("$from", header.From);
                cmd.Parameters.AddWithValue("$to", (object?)toAddrs ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$subject", header.Subject.Length > 0 ? header.Subject : DBNull.Value);
                cmd.Parameters.AddWithValue("$ip", header.ClientIp.Length > 0 ? header.ClientIp : DBNull.Value);
                cmd.Parameters.AddWithValue("$size", header.SizeBytes);
                cmd.Parameters.AddWithValue("$status", (object?)status ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$attempts", (object?)attempts ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$finished", IsFinal(status) ? now : DBNull.Value);
                cmd.Parameters.AddWithValue("$now", now);
                await cmd.ExecuteNonQueryAsync(CancellationToken.None);
            }

            foreach (var e in events)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = (SqliteTransaction)tx;
                cmd.CommandText = """
                    INSERT INTO message_trace_events (message_id, occurred_at, stage, outcome, summary, detail, attempt)
                    VALUES ($id, $at, $stage, $outcome, $summary, $detail, $attempt)
                    """;
                cmd.Parameters.AddWithValue("$id", header.MessageId);
                cmd.Parameters.AddWithValue("$at", e.OccurredAtUtc.ToString("O"));
                cmd.Parameters.AddWithValue("$stage", e.Stage);
                cmd.Parameters.AddWithValue("$outcome", e.Outcome);
                cmd.Parameters.AddWithValue("$summary", e.Summary);
                cmd.Parameters.AddWithValue("$detail", (object?)e.Detail ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$attempt", (object?)e.Attempt ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync(CancellationToken.None);
            }

            await tx.CommitAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Metrics] Failed to record the message trace for {MessageId}", header.MessageId);
        }
        finally
        {
            _writeLock.Release();
        }

        static bool IsFinal(string? status) => status is TraceStatuses.Sent or TraceStatuses.Failed
            or TraceStatuses.Rejected or TraceStatuses.Discarded;
    }

    // -------------------------------------------------------------------------
    // Public API — aggregate read (telemetry heartbeat)
    // -------------------------------------------------------------------------

    public async Task<MetricsAggregates> GetAggregatesAsync(DateTime sinceUtc, CancellationToken ct = default)
    {
        // Read-only: WAL mode allows this concurrently with writes — no write lock needed.
        try
        {
            await using var conn = OpenConnection();
            var sinceIso = sinceUtc.ToString("O");
            var sinceBucket = BucketHour(sinceUtc);

            var result = new MetricsAggregates();

            // Email event counters (one grouped pass).
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT event_type,
                           COUNT(*),
                           SUM(CASE WHEN attachment_count > 0 THEN 1 ELSE 0 END),
                           SUM(CASE WHEN retry_count = 0 THEN 1 ELSE 0 END),
                           SUM(CASE WHEN retry_count > 0 THEN 1 ELSE 0 END),
                           SUM(CASE WHEN delivery_variant = 'draftUpload' THEN 1 ELSE 0 END),
                           AVG(CASE WHEN queue_latency_ms > 0 THEN queue_latency_ms END)
                    FROM email_events
                    WHERE occurred_at >= $since
                    GROUP BY event_type
                    """;
                cmd.Parameters.AddWithValue("$since", sinceIso);

                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var count = reader.GetInt32(1);
                    switch (reader.GetString(0))
                    {
                        case "received":
                            result = result with
                            {
                                Received = count,
                                MailsWithAttachments = reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                            };
                            break;
                        case "sent":
                            result = result with
                            {
                                Sent = count,
                                DeliveredFirstTry = reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                                DeliveredAfterRetry = reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
                                DeliveredViaUpload = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                                AvgQueueLatencyMs = reader.IsDBNull(6) ? null : reader.GetDouble(6),
                            };
                            break;
                        case "failed":
                            result = result with { Failed = count };
                            break;
                    }
                }
            }

            // Session counters.
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT COALESCE(SUM(count), 0),
                           COALESCE(SUM(CASE WHEN outcome = 'aborted' THEN count ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN outcome = 'faulted' THEN count ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN tls = 1 THEN count ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN authenticated = 1 THEN count ELSE 0 END), 0)
                    FROM smtp_session_stats
                    WHERE bucket_hour >= $since
                    """;
                cmd.Parameters.AddWithValue("$since", sinceBucket);

                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    result = result with
                    {
                        SessionsTotal = reader.GetInt32(0),
                        SessionsAborted = reader.GetInt32(1),
                        SessionsFaulted = reader.GetInt32(2),
                        SessionsTls = reader.GetInt32(3),
                        SessionsAuthenticated = reader.GetInt32(4),
                    };
                }
            }

            // Rejection counters, grouped for telemetry (no per-reason detail needed there).
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT COALESCE(SUM(count), 0),
                           COALESCE(SUM(CASE WHEN reason IN ('ip_blacklist','ip_not_whitelisted','ip_blocked') THEN count ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN reason IN ('auth_required','auth_failed','prior_auth_failed') THEN count ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN reason IN ('from_restriction','blocked_sender','unknown_sender','sender_validation_unavailable') THEN count ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN reason = 'blocked_recipient' THEN count ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN reason = 'size_exceeded' THEN count ELSE 0 END), 0),
                           COALESCE(SUM(CASE WHEN reason = 'malware_detected' THEN count ELSE 0 END), 0)
                    FROM smtp_rejection_stats
                    WHERE bucket_hour >= $since
                    """;
                cmd.Parameters.AddWithValue("$since", sinceBucket);

                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    result = result with
                    {
                        RejectionsTotal = reader.GetInt32(0),
                        RejectedIp = reader.GetInt32(1),
                        RejectedAuth = reader.GetInt32(2),
                        RejectedSender = reader.GetInt32(3),
                        RejectedRecipient = reader.GetInt32(4),
                        RejectedSize = reader.GetInt32(5),
                        RejectedMalware = reader.GetInt32(6),
                    };
                }
            }

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Metrics] Failed to aggregate metrics since {Since}", sinceUtc);
            return new MetricsAggregates();
        }
    }

    // -------------------------------------------------------------------------
    // Cleanup (called by MetricsCollectorService)
    // -------------------------------------------------------------------------

    internal async Task CleanupOldRecordsAsync(CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        var cutoffUtc = DateTime.UtcNow.AddDays(-opts.RetentionDays);
        var cutoff = cutoffUtc.ToString("O");
        // Bucket tables use '<=': the bucket containing the cutoff hour is removed as
        // well (retention off by at most 1 h — irrelevant at day-scale retention).
        var cutoffBucket = BucketHour(cutoffUtc);

        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = OpenConnection();

            var removed = 0;
            foreach (var (table, column, op, value) in new[]
            {
                ("email_events", "occurred_at", "<", cutoff),
                ("perf_metrics", "recorded_at", "<", cutoff),
                ("smtp_session_stats", "bucket_hour", "<=", cutoffBucket),
                ("smtp_rejection_stats", "bucket_hour", "<=", cutoffBucket),
                ("malware_detections", "bucket_hour", "<=", cutoffBucket),
                ("message_rule_hits", "bucket_hour", "<=", cutoffBucket),
            })
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"DELETE FROM {table} WHERE {column} {op} $cutoff";   // names/operators are compile-time constants
                cmd.Parameters.AddWithValue("$cutoff", value);
                removed += await cmd.ExecuteNonQueryAsync(ct);
            }

            // Message history: an entry goes when it was last touched before the cutoff, so a
            // message still being retried keeps its whole story. Its steps go with it.
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    DELETE FROM message_trace_events
                    WHERE message_id IN (SELECT message_id FROM message_traces WHERE updated_at < $cutoff)
                       OR (occurred_at < $cutoff AND message_id NOT IN (SELECT message_id FROM message_traces));
                    DELETE FROM message_traces WHERE updated_at < $cutoff;
                    """;
                cmd.Parameters.AddWithValue("$cutoff", cutoff);
                removed += await cmd.ExecuteNonQueryAsync(ct);
            }

            if (removed > 0)
            {
                _logger.LogInformation(
                    "[Metrics] Retention cleanup: removed {Count} expired row(s) across all metric tables",
                    removed);

                // Reclaim the freed pages — without VACUUM the file only ever grows —
                // and truncate the WAL so it cannot accumulate unbounded either.
                await using var maintenance = conn.CreateCommand();
                maintenance.CommandText = "VACUUM; PRAGMA wal_checkpoint(TRUNCATE);";
                await maintenance.ExecuteNonQueryAsync(ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Metrics] Retention cleanup failed");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // -------------------------------------------------------------------------
    // Internals
    // -------------------------------------------------------------------------

    /// <summary>Flat row model for email_events inserts (internal to keep one INSERT path).</summary>
    private sealed record EmailEventRow
    {
        public required string EventType { get; init; }
        public string From { get; init; } = string.Empty;
        public IReadOnlyList<string> To { get; init; } = [];
        public required string MessageId { get; init; }
        public string Subject { get; init; } = string.Empty;
        public long SizeBytes { get; init; }
        public int DurationMs { get; init; }
        public string? Error { get; init; }
        public string ClientIp { get; init; } = string.Empty;
        public int CcCount { get; init; }
        public int BccCount { get; init; }
        public int AttachmentCount { get; init; }
        public long AttachmentBytes { get; init; }
        public int ListenerPort { get; init; }
        public bool Tls { get; init; }
        public bool Authenticated { get; init; }
        public string AuthUser { get; init; } = string.Empty;
        public int RetryCount { get; init; }
        public string DeliveryVariant { get; init; } = string.Empty;
        public long QueueLatencyMs { get; init; }
        public bool Permanent { get; init; }
    }

    private async Task InsertEmailEventAsync(EmailEventRow row, CancellationToken ct)
    {
        if (!_options.CurrentValue.Enabled) return;

        var toAddrs = row.To.Count > 0 ? string.Join(", ", row.To) : string.Empty;

        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = OpenConnection();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO email_events (
                    id, event_type, from_addr, to_count, to_addrs, message_id, subject, occurred_at,
                    size_bytes, duration_ms, error_detail, client_ip,
                    cc_count, bcc_count, attachment_count, attachment_bytes,
                    listener_port, tls, authenticated, auth_user,
                    retry_count, delivery_variant, queue_latency_ms, permanent)
                VALUES (
                    $id, $type, $from, $toCount, $toAddrs, $msgId, $subject, $at,
                    $size, $dur, $error, $clientIp,
                    $ccCount, $bccCount, $attCount, $attBytes,
                    $port, $tls, $auth, $authUser,
                    $retries, $variant, $latency, $permanent)
                """;
            cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
            cmd.Parameters.AddWithValue("$type", row.EventType);
            cmd.Parameters.AddWithValue("$from", row.From);
            cmd.Parameters.AddWithValue("$toCount", row.To.Count);
            cmd.Parameters.AddWithValue("$toAddrs", toAddrs.Length > 0 ? toAddrs : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$msgId", row.MessageId);
            cmd.Parameters.AddWithValue("$subject", row.Subject.Length > 0 ? row.Subject : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("$size", row.SizeBytes);
            cmd.Parameters.AddWithValue("$dur", row.DurationMs);
            cmd.Parameters.AddWithValue("$error", (object?)row.Error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$clientIp", row.ClientIp.Length > 0 ? row.ClientIp : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$ccCount", row.CcCount);
            cmd.Parameters.AddWithValue("$bccCount", row.BccCount);
            cmd.Parameters.AddWithValue("$attCount", row.AttachmentCount);
            cmd.Parameters.AddWithValue("$attBytes", row.AttachmentBytes);
            cmd.Parameters.AddWithValue("$port", row.ListenerPort);
            cmd.Parameters.AddWithValue("$tls", row.Tls ? 1 : 0);
            cmd.Parameters.AddWithValue("$auth", row.Authenticated ? 1 : 0);
            cmd.Parameters.AddWithValue("$authUser", row.AuthUser.Length > 0 ? row.AuthUser : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$retries", row.RetryCount);
            cmd.Parameters.AddWithValue("$variant", row.DeliveryVariant.Length > 0 ? row.DeliveryVariant : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$latency", row.QueueLatencyMs);
            cmd.Parameters.AddWithValue("$permanent", row.Permanent ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Metrics] Failed to record {EventType} for {MessageId}", row.EventType, row.MessageId);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Hourly aggregation bucket key: 'yyyy-MM-ddTHH' in UTC.</summary>
    internal static string BucketHour(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH");

    private static string OutcomeToDb(SessionOutcome outcome) => outcome switch
    {
        SessionOutcome.Clean => "clean",
        SessionOutcome.Aborted => "aborted",
        SessionOutcome.Faulted => "faulted",
        SessionOutcome.Cancelled => "cancelled",
        _ => "unknown",
    };

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(MetricsDatabase.ConnectionString(_dbPath));
        conn.Open();
        return conn;
    }

    private void InitialiseSchema()
    {
        try
        {
            using var conn = OpenConnection();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;

                CREATE TABLE IF NOT EXISTS email_events (
                    id               TEXT NOT NULL PRIMARY KEY,
                    event_type       TEXT NOT NULL,
                    from_addr        TEXT NOT NULL DEFAULT '',
                    to_count         INT  NOT NULL DEFAULT 0,
                    to_addrs         TEXT,
                    message_id       TEXT NOT NULL DEFAULT '',
                    subject          TEXT,
                    occurred_at      TEXT NOT NULL,
                    size_bytes       INT  NOT NULL DEFAULT 0,
                    duration_ms      INT  NOT NULL DEFAULT 0,
                    error_detail     TEXT,
                    client_ip        TEXT,
                    cc_count         INT  NOT NULL DEFAULT 0,
                    bcc_count        INT  NOT NULL DEFAULT 0,
                    attachment_count INT  NOT NULL DEFAULT 0,
                    attachment_bytes INT  NOT NULL DEFAULT 0,
                    listener_port    INT  NOT NULL DEFAULT 0,
                    tls              INT  NOT NULL DEFAULT 0,
                    authenticated    INT  NOT NULL DEFAULT 0,
                    auth_user        TEXT,
                    retry_count      INT  NOT NULL DEFAULT 0,
                    delivery_variant TEXT,
                    queue_latency_ms INT  NOT NULL DEFAULT 0,
                    permanent        INT  NOT NULL DEFAULT 0
                );

                CREATE INDEX IF NOT EXISTS idx_email_type_time
                    ON email_events(event_type, occurred_at);

                CREATE TABLE IF NOT EXISTS smtp_session_stats (
                    bucket_hour       TEXT NOT NULL,
                    listener_port     INT  NOT NULL,
                    client_ip         TEXT NOT NULL,
                    outcome           TEXT NOT NULL,
                    last_stage        TEXT NOT NULL,
                    tls               INT  NOT NULL,
                    authenticated     INT  NOT NULL,
                    count             INT  NOT NULL DEFAULT 0,
                    total_duration_ms INT  NOT NULL DEFAULT 0,
                    UNIQUE(bucket_hour, listener_port, client_ip, outcome, last_stage, tls, authenticated)
                );

                CREATE INDEX IF NOT EXISTS idx_session_bucket
                    ON smtp_session_stats(bucket_hour);

                CREATE TABLE IF NOT EXISTS smtp_rejection_stats (
                    bucket_hour   TEXT NOT NULL,
                    listener_port INT  NOT NULL,
                    client_ip     TEXT NOT NULL,
                    reason        TEXT NOT NULL,
                    count         INT  NOT NULL DEFAULT 0,
                    UNIQUE(bucket_hour, listener_port, client_ip, reason)
                );

                CREATE INDEX IF NOT EXISTS idx_rejection_bucket
                    ON smtp_rejection_stats(bucket_hour);

                -- Malware findings, counted in BOTH scan modes. Deliberately its own table
                -- rather than a reason in smtp_rejection_stats: an audit-mode finding is not a
                -- rejection (the message was delivered), and folding it in would inflate the
                -- rejection totals with something that never rejected anything.
                CREATE TABLE IF NOT EXISTS malware_detections (
                    bucket_hour   TEXT NOT NULL,
                    listener_port INT  NOT NULL,
                    client_ip     TEXT NOT NULL,
                    blocked       INT  NOT NULL,
                    detected_in   TEXT NOT NULL,
                    count         INT  NOT NULL DEFAULT 0,
                    PRIMARY KEY (bucket_hour, listener_port, client_ip, blocked, detected_in)
                );

                CREATE INDEX IF NOT EXISTS idx_malware_bucket
                    ON malware_detections(bucket_hour);

                -- Message-rule hits, counted in BOTH rule modes. Its own table for the same
                -- reason as malware_detections: most hits are manipulations of a message that
                -- was delivered normally, so folding them into smtp_rejection_stats would
                -- inflate the rejection totals with mail nobody rejected.
                -- Deliberately no client_ip column: a rule can match a large share of all mail,
                -- and per-IP rows would grow the table without answering a question anyone asks.
                CREATE TABLE IF NOT EXISTS message_rule_hits (
                    bucket_hour   TEXT NOT NULL,
                    listener_port INT  NOT NULL,
                    rule_name     TEXT NOT NULL,
                    mode          TEXT NOT NULL,
                    outcome       TEXT NOT NULL,
                    count         INT  NOT NULL DEFAULT 0,
                    PRIMARY KEY (bucket_hour, listener_port, rule_name, mode, outcome)
                );

                CREATE INDEX IF NOT EXISTS idx_rule_hits_bucket
                    ON message_rule_hits(bucket_hour);

                -- Message history for the ConfigTool's timeline: one list entry per message plus
                -- its steps. Kept as long as the other metrics (Metrics:RetentionDays), so the
                -- history outlives the .eml files in mail\sent\ and mail\failed\.
                CREATE TABLE IF NOT EXISTS message_traces (
                    message_id  TEXT NOT NULL PRIMARY KEY,
                    received_at TEXT NOT NULL,
                    from_addr   TEXT NOT NULL DEFAULT '',
                    to_addrs    TEXT,
                    subject     TEXT,
                    client_ip   TEXT,
                    size_bytes  INT  NOT NULL DEFAULT 0,
                    status      TEXT NOT NULL,
                    attempts    INT  NOT NULL DEFAULT 0,
                    finished_at TEXT,
                    updated_at  TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_message_traces_received
                    ON message_traces(received_at);

                CREATE TABLE IF NOT EXISTS message_trace_events (
                    id          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    message_id  TEXT    NOT NULL,
                    occurred_at TEXT    NOT NULL,
                    stage       TEXT    NOT NULL,
                    outcome     TEXT    NOT NULL,
                    summary     TEXT    NOT NULL,
                    detail      TEXT,
                    attempt     INT
                );

                CREATE INDEX IF NOT EXISTS idx_message_trace_events_msg
                    ON message_trace_events(message_id, occurred_at);

                CREATE TABLE IF NOT EXISTS perf_metrics (
                    id          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    metric_type TEXT    NOT NULL,
                    value       REAL    NOT NULL,
                    recorded_at TEXT    NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_perf_type_time
                    ON perf_metrics(metric_type, recorded_at);
                """;
            cmd.ExecuteNonQuery();

            ApplyMigrations(conn);

            _logger.LogInformation("[Metrics] SQLite database ready: {Path}", _dbPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Metrics] Failed to initialise SQLite database at {Path}", _dbPath);
        }
    }

    // -------------------------------------------------------------------------
    // Schema versioning (PRAGMA user_version)
    // -------------------------------------------------------------------------

    /// <summary>metrics.db schema version understood by this build.</summary>
    internal const int SchemaVersion = 5;

    /// <summary>
    /// Brings an existing database up to <see cref="SchemaVersion"/> via idempotent, forward-only
    /// steps, tracked by <c>PRAGMA user_version</c>. Fresh databases already have the current shape
    /// (from the CREATE statements) and are simply stamped. A database newer than this build is left
    /// as-is with a warning. Table/column names are compile-time constants — no injection risk.
    /// </summary>
    private void ApplyMigrations(SqliteConnection conn)
    {
        var ver = ReadUserVersion(conn);
        if (ver > SchemaVersion)
        {
            _logger.LogWarning(
                "[Metrics] metrics.db schema v{Found} is newer than this build (v{Supported}) — using it as-is",
                ver, SchemaVersion);
            return;
        }
        if (ver == SchemaVersion) return;

        var migrated = false;
        // v0 → v1: client_ip column added for the top-sending-hosts report.
        if (ver < 1) migrated |= EnsureColumn(conn, "email_events", "client_ip", "TEXT");
        // v1 → v2: reception/delivery context columns; the smtp_session_stats and
        // smtp_rejection_stats tables are created by InitialiseSchema (IF NOT EXISTS).
        if (ver < 2)
        {
            migrated |= EnsureColumn(conn, "email_events", "cc_count", "INT NOT NULL DEFAULT 0");
            migrated |= EnsureColumn(conn, "email_events", "bcc_count", "INT NOT NULL DEFAULT 0");
            migrated |= EnsureColumn(conn, "email_events", "attachment_count", "INT NOT NULL DEFAULT 0");
            migrated |= EnsureColumn(conn, "email_events", "attachment_bytes", "INT NOT NULL DEFAULT 0");
            migrated |= EnsureColumn(conn, "email_events", "listener_port", "INT NOT NULL DEFAULT 0");
            migrated |= EnsureColumn(conn, "email_events", "tls", "INT NOT NULL DEFAULT 0");
            migrated |= EnsureColumn(conn, "email_events", "authenticated", "INT NOT NULL DEFAULT 0");
            migrated |= EnsureColumn(conn, "email_events", "auth_user", "TEXT");
            migrated |= EnsureColumn(conn, "email_events", "retry_count", "INT NOT NULL DEFAULT 0");
            migrated |= EnsureColumn(conn, "email_events", "delivery_variant", "TEXT");
            migrated |= EnsureColumn(conn, "email_events", "queue_latency_ms", "INT NOT NULL DEFAULT 0");
            migrated |= EnsureColumn(conn, "email_events", "permanent", "INT NOT NULL DEFAULT 0");
        }
        // v2 → v3: the malware_detections table, created by InitialiseSchema (IF NOT EXISTS)
        // like the other stats tables — nothing to transform, only the version to record.
        // v3 → v4: the message_rule_hits table, likewise created by InitialiseSchema.
        // v4 → v5: message_traces and message_trace_events (message timeline), likewise.

        SetUserVersion(conn, SchemaVersion);
        if (migrated)
            _logger.LogInformation("[Metrics] Migrated metrics.db schema v{From} → v{To}", ver, SchemaVersion);
    }

    private static int ReadUserVersion(SqliteConnection conn)
    {
        using var c = conn.CreateCommand();
        c.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(c.ExecuteScalar());
    }

    private static void SetUserVersion(SqliteConnection conn, int version)
    {
        using var c = conn.CreateCommand();
        c.CommandText = $"PRAGMA user_version = {version}";   // PRAGMA values cannot be parameterised; version is an int constant
        c.ExecuteNonQuery();
    }

    /// <summary>Adds <paramref name="column"/> to <paramref name="table"/> when missing. Returns true if it was added.</summary>
    private static bool EnsureColumn(SqliteConnection conn, string table, string column, string type)
    {
        using (var check = conn.CreateCommand())
        {
            check.CommandText = $"PRAGMA table_info({table})";
            using var r = check.ExecuteReader();
            while (r.Read())
                if (string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                    return false;
        }

        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {type}";
        alter.ExecuteNonQuery();
        return true;
    }
}
