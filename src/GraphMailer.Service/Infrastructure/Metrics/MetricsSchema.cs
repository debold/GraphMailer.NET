using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace GraphMailer.Service.Infrastructure.Metrics;

/// <summary>
/// The shape of <c>metrics.db</c>: the tables (created when missing) and the forward-only
/// migrations, tracked by <c>PRAGMA user_version</c>. Only the service writes the file and calls
/// this; readers open it read-only and tolerate an older shape.
/// </summary>
internal static class MetricsSchema
{
    /// <summary>metrics.db schema version understood by this build.</summary>
    internal const int Version = 5;

    /// <summary>Creates missing tables, then migrates an older database to <see cref="Version"/>.</summary>
    internal static void Apply(SqliteConnection conn, ILogger logger)
    {
        using (var cmd = conn.CreateCommand())
        {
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
        }

        ApplyMigrations(conn, logger);
    }

    /// <summary>
    /// Brings an existing database up to <see cref="Version"/> via idempotent, forward-only
    /// steps, tracked by <c>PRAGMA user_version</c>. Fresh databases already have the current shape
    /// (from the CREATE statements) and are simply stamped. A database newer than this build is left
    /// as-is with a warning. Table/column names are compile-time constants — no injection risk.
    /// </summary>
    private static void ApplyMigrations(SqliteConnection conn, ILogger logger)
    {
        var ver = ReadUserVersion(conn);
        if (ver > Version)
        {
            logger.LogWarning(
                "[Metrics] metrics.db schema v{Found} is newer than this build (v{Supported}) — using it as-is",
                ver, Version);
            return;
        }
        if (ver == Version) return;

        var migrated = false;
        // v0 → v1: client_ip column added for the top-sending-hosts report.
        if (ver < 1) migrated |= EnsureColumn(conn, "email_events", "client_ip", "TEXT");
        // v1 → v2: reception/delivery context columns; the smtp_session_stats and
        // smtp_rejection_stats tables are created by Apply (IF NOT EXISTS).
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
        // v2 → v3: the malware_detections table, created by Apply (IF NOT EXISTS)
        // like the other stats tables — nothing to transform, only the version to record.
        // v3 → v4: the message_rule_hits table, likewise created by Apply.
        // v4 → v5: message_traces and message_trace_events (message timeline), likewise.

        SetUserVersion(conn, Version);
        if (migrated)
            logger.LogInformation("[Metrics] Migrated metrics.db schema v{From} → v{To}", ver, Version);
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
