using FluentAssertions;
using GraphMailer.Service.Infrastructure.Metrics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace GraphMailer.Tests.Unit.Infrastructure.Metrics;

/// <summary>
/// The shared read queries behind the weekly report, the Status page and the Metrics page.
/// Each test builds an in-memory database with the real schema and checks one query.
/// </summary>
public sealed class MetricsQueriesTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _conn;
    private int _id;

    public MetricsQueriesTests()
    {
        _conn = new SqliteConnection("Data Source=:memory:");
        _conn.Open();
        MetricsSchema.Apply(_conn, NullLogger.Instance);
    }

    public void Dispose() => _conn.Dispose();

    private void Event(string type, DateTime at, string from = "", long size = 0, long durationMs = 0,
        string? clientIp = null, int permanent = 0)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO email_events (id, event_type, from_addr, occurred_at, size_bytes, duration_ms, client_ip, permanent)
            VALUES ($id, $t, $f, $at, $size, $d, $ip, $p)
            """;
        cmd.Parameters.AddWithValue("$id", (++_id).ToString(System.Globalization.CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$t", type);
        cmd.Parameters.AddWithValue("$f", from);
        cmd.Parameters.AddWithValue("$at", at.ToString("O"));
        cmd.Parameters.AddWithValue("$size", size);
        cmd.Parameters.AddWithValue("$d", durationMs);
        cmd.Parameters.AddWithValue("$ip", (object?)clientIp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$p", permanent);
        cmd.ExecuteNonQuery();
    }

    private void Exec(string sql)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static SqliteConnection OpenWithoutSchema()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        return conn;
    }

    [Fact]
    public void ReadSummary_EventsInsideAndOutsideWindow_CountsOnlyTheWindow()
    {
        Event("received", T0.AddHours(1));
        Event("sent", T0.AddHours(1), from: "a@example.org", size: 1000, durationMs: 200);
        Event("sent", T0.AddHours(2), from: "b@example.org", size: 3000, durationMs: 400);
        Event("failed", T0.AddHours(3));
        Event("sent", T0.AddDays(-1), from: "c@example.org", size: 9999, durationMs: 9999);

        var s = MetricsQueries.ReadSummary(_conn, new MetricsWindow(T0, T0.AddDays(1)));

        s.Received.Should().Be(1);
        s.Sent.Should().Be(2);
        s.Failed.Should().Be(1);
        s.VolumeBytes.Should().Be(4000);
        s.AvgDurationMs.Should().Be(300);
        s.MaxDurationMs.Should().Be(400);
        s.DistinctSenders.Should().Be(2);
        s.SuccessRatePercent.Should().BeApproximately(66.67, 0.01);
    }

    [Fact]
    public void ReadSummary_EmptyDatabase_ReturnsZerosAndNoDurations()
    {
        var s = MetricsQueries.ReadSummary(_conn, new MetricsWindow(T0));

        s.Should().Be(new DeliverySummary(0, 0, 0, 0, null, null, 0));
        s.SuccessRatePercent.Should().BeNull();
    }

    [Fact]
    public void ReadSummary_ZeroDuration_LeftOutOfTheAverage()
    {
        // A zero duration means "not measured", not "instant".
        Event("sent", T0.AddHours(1), durationMs: 0);
        Event("sent", T0.AddHours(2), durationMs: 500);

        MetricsQueries.ReadSummary(_conn, new MetricsWindow(T0)).AvgDurationMs.Should().Be(500);
    }

    [Fact]
    public void CountEvents_EventAtUpperBound_IsExcluded()
    {
        Event("sent", T0);
        Event("sent", T0.AddDays(1));

        MetricsQueries.CountEvents(_conn, MetricsQueries.Sent, new MetricsWindow(T0, T0.AddDays(1))).Should().Be(1);
        MetricsQueries.CountEvents(_conn, MetricsQueries.Sent, new MetricsWindow(T0)).Should().Be(2);
    }

    [Fact]
    public void TopSenders_MoreSendersThanLimit_ReturnsBusiestFirst()
    {
        for (var i = 0; i < 3; i++) Event("sent", T0.AddHours(i), from: "busy@example.org");
        for (var i = 0; i < 2; i++) Event("sent", T0.AddHours(i), from: "mid@example.org");
        Event("sent", T0, from: "quiet@example.org");
        Event("sent", T0, from: "");

        MetricsQueries.TopSenders(_conn, new MetricsWindow(T0), 2).Should().Equal(
            ("busy@example.org", 3L), ("mid@example.org", 2L));
    }

    [Fact]
    public void TopClientIps_ReceivedEvents_CountsPerAddress()
    {
        Event("received", T0, clientIp: "10.0.0.1");
        Event("received", T0, clientIp: "10.0.0.1");
        Event("received", T0, clientIp: "10.0.0.2");
        Event("sent", T0, clientIp: "10.0.0.2");

        MetricsQueries.TopClientIps(_conn, new MetricsWindow(T0), 5).Should().Equal(
            ("10.0.0.1", 2L), ("10.0.0.2", 1L));
    }

    [Fact]
    public void TopClientIps_DatabaseWithoutClientIpColumn_ReturnsEmpty()
    {
        using var old = OpenWithoutSchema();
        using (var cmd = old.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE email_events (id TEXT, event_type TEXT, occurred_at TEXT)";
            cmd.ExecuteNonQuery();
        }

        MetricsQueries.TopClientIps(old, new MetricsWindow(T0), 5).Should().BeEmpty();
    }

    [Fact]
    public void CountPermanentFailures_DatabaseWithoutPermanentColumn_ReturnsNull()
    {
        using var old = OpenWithoutSchema();
        using (var cmd = old.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE email_events (id TEXT, event_type TEXT, occurred_at TEXT)";
            cmd.ExecuteNonQuery();
        }

        MetricsQueries.CountPermanentFailures(old, new MetricsWindow(T0)).Should().BeNull();
    }

    [Fact]
    public void CountPermanentFailures_MixedFailures_CountsOnlyPermanent()
    {
        Event("failed", T0, permanent: 1);
        Event("failed", T0, permanent: 0);

        MetricsQueries.CountPermanentFailures(_conn, new MetricsWindow(T0)).Should().Be(1);
    }

    [Fact]
    public void CountsPerBucket_Daily_GroupsSentAndFailedPerDay()
    {
        Event("sent", T0.AddHours(1));
        Event("sent", T0.AddHours(5));
        Event("failed", T0.AddHours(6));
        Event("sent", T0.AddDays(1).AddHours(1));
        Event("received", T0.AddHours(1));

        var counts = MetricsQueries.CountsPerBucket(_conn, new MetricsWindow(T0), hourly: false);

        counts.Should().HaveCount(2);
        counts["2026-12-14"].Should().Be((2L, 1L));
        counts["2026-12-15"].Should().Be((1L, 0L));
    }

    [Fact]
    public void CountsPerBucket_Hourly_GroupsPerHour()
    {
        Event("sent", T0.AddMinutes(10));
        Event("sent", T0.AddMinutes(50));
        Event("failed", T0.AddHours(1).AddMinutes(5));

        var counts = MetricsQueries.CountsPerBucket(_conn, new MetricsWindow(T0), hourly: true);

        counts["2026-12-14T00"].Should().Be((2L, 0L));
        counts["2026-12-14T01"].Should().Be((0L, 1L));
    }

    [Fact]
    public void PerfStats_Samples_ReturnsAverageAndPeak()
    {
        Exec($"INSERT INTO perf_metrics (metric_type, value, recorded_at) VALUES ('memory_mb', 100, '{T0.AddHours(1):O}')");
        Exec($"INSERT INTO perf_metrics (metric_type, value, recorded_at) VALUES ('memory_mb', 200, '{T0.AddHours(2):O}')");
        Exec($"INSERT INTO perf_metrics (metric_type, value, recorded_at) VALUES ('cpu_percent', 90, '{T0.AddHours(2):O}')");

        MetricsQueries.PerfStats(_conn, "memory_mb", new MetricsWindow(T0)).Should().Be(((double?)150, (double?)200));
    }

    [Fact]
    public void PerfStats_NoSamples_ReturnsNulls()
    {
        MetricsQueries.PerfStats(_conn, "memory_mb", new MetricsWindow(T0)).Should().Be(((double?)null, (double?)null));
    }

    [Fact]
    public void MalwareDetections_FindingsInsideAndOutsideWindow_SplitsBlockedAndAudited()
    {
        Exec("INSERT INTO malware_detections VALUES ('2026-12-14T03', 25, '10.0.0.1', 1, 'body', 2)");
        Exec("INSERT INTO malware_detections VALUES ('2026-12-14T04', 25, '10.0.0.1', 0, 'body', 1)");
        Exec("INSERT INTO malware_detections VALUES ('2026-12-15T00', 25, '10.0.0.1', 1, 'body', 7)");
        Exec("INSERT INTO malware_detections VALUES ('2026-12-13T23', 25, '10.0.0.1', 1, 'body', 7)");

        var counts = MetricsQueries.MalwareDetections(_conn, new MetricsWindow(T0, T0.AddDays(1)));

        counts.Should().Be(new MalwareCounts(2, 1));
        counts.Total.Should().Be(3);
        counts.Any.Should().BeTrue();
    }

    [Fact]
    public void MalwareDetections_DatabaseWithoutTable_ReturnsZeros()
    {
        using var old = OpenWithoutSchema();

        MetricsQueries.MalwareDetections(old, new MetricsWindow(T0)).Any.Should().BeFalse();
    }

    [Fact]
    public void LastSentUtc_SeveralDeliveries_ReturnsTheLatest()
    {
        Event("sent", T0.AddHours(1));
        Event("sent", T0.AddHours(3));
        Event("failed", T0.AddHours(5));

        MetricsQueries.LastSentUtc(_conn).Should().Be(T0.AddHours(3));
    }

    [Fact]
    public void LastSentUtc_NoDeliveries_ReturnsNull()
    {
        Event("failed", T0);

        MetricsQueries.LastSentUtc(_conn).Should().BeNull();
    }

    [Theory]
    [InlineData(0, "0m ago")]
    [InlineData(59, "59m ago")]
    [InlineData(60, "1h ago")]
    [InlineData(1439, "23h ago")]
    [InlineData(1440, "1d ago")]
    [InlineData(-5, "0m ago")]
    public void FormatAgo_Minutes_UsesLargestWholeUnit(int minutes, string expected)
    {
        MetricsQueries.FormatAgo(TimeSpan.FromMinutes(minutes)).Should().Be(expected);
    }

    [Fact]
    public void MetricsWindow_Bounds_UseStoredTimestampAndBucketFormats()
    {
        var w = new MetricsWindow(T0.AddHours(5), T0.AddDays(1));

        w.FromIso.Should().Be("2026-12-14T05:00:00.0000000Z");
        w.FromBucket.Should().Be("2026-12-14T05");
        w.ToBucket.Should().Be("2026-12-15T00");
        new MetricsWindow(T0).ToIso.Should().BeNull();
    }
}
