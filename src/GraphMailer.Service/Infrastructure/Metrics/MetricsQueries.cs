using System.Globalization;
using Microsoft.Data.Sqlite;

namespace GraphMailer.Service.Infrastructure.Metrics;

/// <summary>
/// A half-open time window <c>[From, To)</c> for the read queries on <c>metrics.db</c>.
/// <c>To = null</c> means "up to now". Times are UTC.
/// </summary>
internal readonly record struct MetricsWindow(DateTime FromUtc, DateTime? ToUtc = null)
{
    /// <summary>The last <paramref name="days"/> days up to now.</summary>
    internal static MetricsWindow LastDays(double days, DateTime nowUtc) => new(nowUtc.AddDays(-days));

    /// <summary>Timestamp form stored in <c>occurred_at</c> and <c>recorded_at</c> (round-trip "O").</summary>
    internal string FromIso => FromUtc.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>Upper bound in the same form, or <c>null</c> when the window is open.</summary>
    internal string? ToIso => ToUtc?.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>Hourly bucket form stored in the aggregate tables. Must match <c>MetricsService.BucketHour</c>.</summary>
    internal string FromBucket => FromUtc.ToString("yyyy-MM-dd'T'HH", CultureInfo.InvariantCulture);

    /// <summary>Upper bound as an hourly bucket, or <c>null</c> when the window is open.</summary>
    internal string? ToBucket => ToUtc?.ToString("yyyy-MM-dd'T'HH", CultureInfo.InvariantCulture);
}

/// <summary>Delivery figures of a window, as the weekly report and the Metrics page show them.</summary>
internal readonly record struct DeliverySummary(
    long Received,
    long Sent,
    long Failed,
    long VolumeBytes,
    double? AvgDurationMs,
    double? MaxDurationMs,
    long DistinctSenders)
{
    /// <summary>Share of delivered messages among the finished ones, or <c>null</c> without any.</summary>
    internal double? SuccessRatePercent => Sent + Failed > 0 ? Sent * 100.0 / (Sent + Failed) : null;
}

/// <summary>Malware findings of a window, split by whether they blocked the message.</summary>
internal readonly record struct MalwareCounts(long Blocked, long Audited)
{
    internal long Total => Blocked + Audited;
    internal bool Any => Total > 0;
}

/// <summary>
/// The read queries on <c>metrics.db</c> that more than one place needs: the weekly report in the
/// service, and the Status and Metrics pages in the ConfigTool. Keeping them in one class means
/// every view counts the same thing the same way.
///
/// All methods take an open (usually read-only) connection and never write. Queries on columns
/// or tables that a database from an older build may lack return an empty result instead of
/// throwing: the service adds them at its next start (<see cref="MetricsSchema"/>), and the
/// ConfigTool may read the file before that.
/// </summary>
internal static class MetricsQueries
{
    internal const string Received = "received";
    internal const string Sent = "sent";
    internal const string Failed = "failed";

    /// <summary>Number of <paramref name="eventType"/> events in the window.</summary>
    internal static long CountEvents(SqliteConnection conn, string eventType, MetricsWindow window)
    {
        using var cmd = Command(conn,
            "SELECT COUNT(*) FROM email_events WHERE event_type=$t AND " + TimeFilter("occurred_at", window),
            window);
        cmd.Parameters.AddWithValue("$t", eventType);
        return AsLong(cmd.ExecuteScalar());
    }

    /// <summary>Received, delivered and failed counts plus volume, duration and sender figures.</summary>
    internal static DeliverySummary ReadSummary(SqliteConnection conn, MetricsWindow window)
    {
        var time = TimeFilter("occurred_at", window);
        using var counts = Command(conn, $"""
            SELECT COALESCE(SUM(event_type='received'),0),
                   COALESCE(SUM(event_type='sent'),0),
                   COALESCE(SUM(event_type='failed'),0)
            FROM email_events WHERE event_type IN ('received','sent','failed') AND {time}
            """, window);
        long received = 0, sent = 0, failed = 0;
        using (var reader = counts.ExecuteReader())
        {
            if (reader.Read())
            {
                received = reader.GetInt64(0);
                sent = reader.GetInt64(1);
                failed = reader.GetInt64(2);
            }
        }

        using var stats = Command(conn, $"""
            SELECT COALESCE(SUM(size_bytes),0),
                   AVG(CASE WHEN duration_ms > 0 THEN duration_ms END),
                   MAX(duration_ms),
                   COUNT(DISTINCT CASE WHEN from_addr <> '' THEN from_addr END)
            FROM email_events WHERE event_type='sent' AND {time}
            """, window);
        using var r = stats.ExecuteReader();
        if (!r.Read())
            return new DeliverySummary(received, sent, failed, 0, null, null, 0);

        return new DeliverySummary(
            received, sent, failed,
            VolumeBytes: r.GetInt64(0),
            AvgDurationMs: r.IsDBNull(1) ? null : r.GetDouble(1),
            MaxDurationMs: r.IsDBNull(2) ? null : r.GetDouble(2),
            DistinctSenders: r.GetInt64(3));
    }

    /// <summary>
    /// Failures marked as permanent (rejected by Exchange, not retried). <c>null</c> when the
    /// database predates the <c>permanent</c> column.
    /// </summary>
    internal static long? CountPermanentFailures(SqliteConnection conn, MetricsWindow window)
    {
        try
        {
            using var cmd = Command(conn,
                "SELECT COUNT(*) FROM email_events WHERE event_type='failed' AND permanent=1 AND " + TimeFilter("occurred_at", window),
                window);
            return AsLong(cmd.ExecuteScalar());
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    /// <summary>Senders with the most delivered messages, most first.</summary>
    internal static IReadOnlyList<(string Name, long Count)> TopSenders(SqliteConnection conn, MetricsWindow window, int limit)
        => TopN(conn, $"""
            SELECT from_addr, COUNT(*) AS n FROM email_events
            WHERE event_type='sent' AND from_addr<>'' AND {TimeFilter("occurred_at", window)}
            GROUP BY from_addr ORDER BY n DESC, from_addr LIMIT $limit
            """, window, limit);

    /// <summary>
    /// Client addresses with the most received messages, most first. Empty when the database
    /// predates the <c>client_ip</c> column.
    /// </summary>
    internal static IReadOnlyList<(string Name, long Count)> TopClientIps(SqliteConnection conn, MetricsWindow window, int limit)
    {
        try
        {
            return TopN(conn, $"""
                SELECT client_ip, COUNT(*) AS n FROM email_events
                WHERE event_type='received' AND client_ip IS NOT NULL AND client_ip<>'' AND {TimeFilter("occurred_at", window)}
                GROUP BY client_ip ORDER BY n DESC, client_ip LIMIT $limit
                """, window, limit);
        }
        catch (SqliteException)
        {
            return [];
        }
    }

    /// <summary>
    /// Delivered and failed counts per time bucket. Keys are the UTC timestamp prefix: per day
    /// (<c>yyyy-MM-dd</c>) or, with <paramref name="hourly"/>, per hour (<c>yyyy-MM-ddTHH</c>).
    /// Buckets without events are absent; callers fill the gaps they want to show.
    /// </summary>
    internal static IReadOnlyDictionary<string, (long Sent, long Failed)> CountsPerBucket(
        SqliteConnection conn, MetricsWindow window, bool hourly)
    {
        var keyLen = hourly ? 13 : 10;
        using var cmd = Command(conn, $"""
            SELECT substr(occurred_at,1,{keyLen}) AS bucket,
                   SUM(event_type='sent'), SUM(event_type='failed')
            FROM email_events
            WHERE event_type IN ('sent','failed') AND {TimeFilter("occurred_at", window)}
            GROUP BY bucket
            """, window);
        var result = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result[reader.GetString(0)] = (reader.GetInt64(1), reader.GetInt64(2));
        return result;
    }

    /// <summary>Average and peak of a performance sample type (<c>memory_mb</c>, <c>cpu_percent</c>, …).</summary>
    internal static (double? Avg, double? Max) PerfStats(SqliteConnection conn, string metricType, MetricsWindow window)
    {
        using var cmd = Command(conn,
            "SELECT AVG(value), MAX(value) FROM perf_metrics WHERE metric_type=$t AND " + TimeFilter("recorded_at", window),
            window);
        cmd.Parameters.AddWithValue("$t", metricType);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(0)) return (null, null);
        return (reader.GetDouble(0), reader.GetDouble(1));
    }

    /// <summary>Malware findings in the window. Zeros when the database predates the table.</summary>
    internal static MalwareCounts MalwareDetections(SqliteConnection conn, MetricsWindow window)
    {
        try
        {
            using var cmd = Command(conn, $"""
                SELECT COALESCE(SUM(CASE WHEN blocked = 1 THEN count ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN blocked = 0 THEN count ELSE 0 END), 0)
                FROM malware_detections
                WHERE {BucketFilter(window)}
                """, window);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? new MalwareCounts(reader.GetInt64(0), reader.GetInt64(1)) : default;
        }
        catch (SqliteException)
        {
            return default;
        }
    }

    /// <summary>Time of the most recent delivery, or <c>null</c> when nothing was delivered yet.</summary>
    internal static DateTime? LastSentUtc(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MAX(occurred_at) FROM email_events WHERE event_type='sent'";
        return cmd.ExecuteScalar() is string s
            && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)
            ? last.ToUniversalTime()
            : null;
    }

    /// <summary>Short form of an age for the health rows: "5m ago", "3h ago", "2d ago".</summary>
    internal static string FormatAgo(TimeSpan age)
    {
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;
        return age.TotalDays >= 1 ? $"{(int)age.TotalDays}d ago"
             : age.TotalHours >= 1 ? $"{(int)age.TotalHours}h ago"
             : $"{(int)age.TotalMinutes}m ago";
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static string TimeFilter(string column, MetricsWindow window)
        => window.ToUtc is null ? $"{column} >= $from" : $"{column} >= $from AND {column} < $to";

    private static string BucketFilter(MetricsWindow window)
        => window.ToUtc is null ? "bucket_hour >= $fromBucket" : "bucket_hour >= $fromBucket AND bucket_hour < $toBucket";

    /// <summary>
    /// Creates a command with the window bounds bound. Microsoft.Data.Sqlite ignores parameters
    /// a statement does not use, so every bound is always added.
    /// </summary>
    private static SqliteCommand Command(SqliteConnection conn, string sql, MetricsWindow window)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$from", window.FromIso);
        cmd.Parameters.AddWithValue("$to", (object?)window.ToIso ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fromBucket", window.FromBucket);
        cmd.Parameters.AddWithValue("$toBucket", (object?)window.ToBucket ?? DBNull.Value);
        return cmd;
    }

    private static List<(string Name, long Count)> TopN(SqliteConnection conn, string sql, MetricsWindow window, int limit)
    {
        using var cmd = Command(conn, sql, window);
        cmd.Parameters.AddWithValue("$limit", limit);
        var list = new List<(string, long)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add((reader.GetString(0), reader.GetInt64(1)));
        return list;
    }

    private static long AsLong(object? value) => value is long l ? l : 0;
}
