using System.IO;
using System.Text.Json;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Infrastructure.Encryption;
using GraphMailer.Service.Infrastructure.Metrics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GraphMailer.UiSnapshots;

/// <summary>
/// Builds a believable GraphMailer data directory (config, metrics.db with traces, logs, mail
/// folders, blocked IPs) so every page shows content instead of empty states. Deterministic apart
/// from "now": the same seed gives the same rows, so before and after images differ only where
/// the UI differs.
/// </summary>
internal static class DemoData
{
    private static readonly string[] Apps = ["erp", "scanner", "backup", "monitoring", "crm", "hr-portal", "printer-3og", "nas"];
    private static readonly string[] Recipients =
        ["buchhaltung@contoso.de", "it-ops@contoso.de", "m.weber@contoso.de", "s.keller@contoso.de", "service@fabrikam.com", "einkauf@contoso.de"];
    private static readonly string[] Subjects =
    [
        "Rechnung RE-2026-{0:D5}", "Scan vom Multifunktionsgerät ({0})", "Backup-Bericht: erfolgreich",
        "Warnung: Datenträger D: 87 % belegt", "Neuer Lead #{0} aus Webformular", "Gehaltsabrechnung 12/2026",
        "Druckauftrag abgeschlossen", "NAS: Snapshot erstellt",
    ];

    public static void Seed(string dir)
    {
        foreach (var sub in new[] { "config", "logs", "data", "backups", @"mail\queue", @"mail\failed", @"mail\sent" })
            Directory.CreateDirectory(Path.Combine(dir, sub));

        WriteConfig(dir);
        var now = DateTime.UtcNow;
        WriteMetrics(dir, now);
        WriteLogs(dir, now);
        WriteMailFolders(dir, now);
        WriteBlockedIps(dir, now);
    }

    // ── Config ────────────────────────────────────────────────────────────────

    public static ConfigDocument BuildConfig(string dataDir) => new()
    {
        GraphApi = new()
        {
            TenantId = "8f3c2a71-5d4e-4b6a-9c1f-2e7d8a9b0c13",
            ClientId = "c41e9b02-7a3d-4f58-b6e2-91d0a5c7e384",
            ClientCertificateThumbprint = "3A7F0C9E5B2D41E8A6C0F7B3D9E2A1C4B8F6D051",
            ClientCertificateSubjectName = "CN=GraphMailer Relay",
        },
        Smtp = new() { Banner = "GraphMailer Relay", MaxSizeBytes = 36_700_160, MaxRecipients = 200 },
        Certificate = new() { SubjectName = "CN=relay.contoso.local" },
        Servers =
        [
            new() { Name = "Intern (Geräte)", Port = 25, Mode = "Plain", AuthMode = "None" },
            new() { Name = "Submission", Port = 587, Mode = "StartTls", AuthMode = "Required" },
            new() { Name = "Legacy TLS", Port = 465, Mode = "Tls", AuthMode = "Required", Enabled = false },
        ],
        MailQueue = new() { MailDir = Path.Combine(dataDir, "mail"), ArchiveSentEmails = true },
        Access = new()
        {
            IpWhitelist = ["10.0.0.0/16", "192.168.20.15"],
            IpWhitelistComments = new() { ["10.0.0.0/16"] = "Server-VLAN", ["192.168.20.15"] = "Drucker 3. OG" },
            IpBlacklist = ["203.0.113.0/24"],
            IpBlacklistComments = new() { ["203.0.113.0/24"] = "Scanner aus dem Internet" },
            AllowedSenders = ["@contoso.de", "noreply@fabrikam.com"],
            BlockedSenders = ["newsletter@contoso.de"],
            AllowedRecipients = ["@contoso.de", "@fabrikam.com"],
            BlockedRecipients = ["ceo@contoso.de"],
            Users =
            [
                new() { Username = "erp-app", DisplayName = "ERP-System", FromRestrictions = ["erp@contoso.de"] },
                new() { Username = "scanner", DisplayName = "Multifunktionsgeräte", FromRestrictions = ["@contoso.de"] },
                new() { Username = "monitoring", DisplayName = "PRTG Monitoring", CaptureNextPassword = true },
                new() { Username = "alt-crm", DisplayName = "Altes CRM (abgeschaltet)", Enabled = false },
            ],
        },
        IpBlocking = new() { FailureThreshold = 10, TimeframeSeconds = 600, BlockDurationSeconds = 900 },
        Monitoring = new() { UpdateCheckEnabled = true },
        Notification = new()
        {
            NotifEnabled = true,
            RecipientAddresses = ["it-ops@contoso.de", "m.weber@contoso.de"],
            NotifFrom = "graphmailer@contoso.de",
            ReportEnabled = true,
        },
        Ndr = new() { NdrEnabled = true, NdrNotifyAdmin = true },
        SenderValidation = new() { SvEnabled = true },
        SenderRouting = new()
        {
            SrEnabled = true,
            SrRelayMailbox = "relay@contoso.de",
            SrRoutes =
            [
                new() { Sender = "@fabrikam.com", Mailbox = "fabrikam-relay@contoso.de" },
                new() { Sender = "rechnung@contoso.de", Mailbox = "buchhaltung@contoso.de" },
            ],
        },
        MalwareScan = new()
        {
            Mode = "Enforce",
            BypassAuthenticatedUsers = ["scanner"],
            BypassIpAddresses = ["10.0.5.20"],
            BypassIpComments = new() { ["10.0.5.20"] = "Backup-Server, nur PDF-Berichte" },
            AllowedContentHashes =
            [
                new() { Sha256 = "9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08", Note = "Makro-Vorlage Buchhaltung", AddedAt = DateTime.UtcNow.AddDays(-20) },
            ],
        },
        MessageRules = new()
        {
            Enabled = true,
            Rules =
            [
                new()
                {
                    Name = "Externe Empfänger kennzeichnen",
                    Description = "Präfix im Betreff, wenn eine Mail die Organisation verlässt.",
                    Mode = "Enforce",
                    Conditions = [new() { Field = "EnvelopeRecipient", Operator = "DomainIs", Value = "contoso.de", Negate = true }],
                    Actions = [new() { Type = "PrefixSubject", Value = "[EXTERN] " }],
                },
                new()
                {
                    Name = "Ausführbare Anhänge abweisen",
                    Mode = "Enforce",
                    StopProcessing = true,
                    Conditions = [new() { Field = "AttachmentExtension", Operator = "Equals", Value = ".exe" }],
                    Actions = [new() { Type = "Reject", Value = "Executable attachments are not accepted", SmtpCode = 550 }],
                },
                new()
                {
                    Name = "Scanner-Mails an Archiv (Test)",
                    Mode = "Audit",
                    Match = "Any",
                    Conditions =
                    [
                        new() { Field = "AuthUser", Operator = "Equals", Value = "scanner" },
                        new() { Field = "Subject", Operator = "StartsWith", Value = "Scan" },
                    ],
                    Actions = [new() { Type = "AddRecipient", Recipient = "archiv@contoso.de" }],
                },
            ],
        },
        Logging = new() { DefaultLevel = "Information" },
        Backup = new() { BackupEnabled = true, Frequency = "Daily", Directory = Path.Combine(dataDir, "backups"), EmailEnabled = false },
    };

    private static void WriteConfig(string dir)
    {
        var path = Path.Combine(dir, "config", "graphmailer.json");
        // The key ring is the machine's (HKLM); the demo config carries no secrets, so nothing is
        // actually encrypted — the protector is only needed because ConfigService takes one.
        var service = new ConfigService(path, DataProtectionExtensions.BuildConfigProtector());
        service.Save(BuildConfig(dir));
    }

    // ── metrics.db ────────────────────────────────────────────────────────────

    private sealed class FixedOptions(MetricsOptions value) : IOptionsMonitor<MetricsOptions>
    {
        public MetricsOptions CurrentValue => value;
        public MetricsOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<MetricsOptions, string?> listener) => null;
    }

    private static void WriteMetrics(string dir, DateTime now)
    {
        // The service creates the schema (all migrations included); the rows go in directly so
        // their timestamps can lie in the past.
        _ = new MetricsService(new FixedOptions(new MetricsOptions { BasePath = dir }), NullLogger<MetricsService>.Instance);

        var dbPath = Path.Combine(dir, "data", "metrics.db");
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var tx = conn.BeginTransaction();
        var rnd = new Random(4711);

        // Messages: two weeks, denser during office hours
        for (var i = 0; i < 900; i++)
        {
            var at = now.AddMinutes(-(i * 22 + rnd.Next(0, 15)));
            var app = Apps[i % Apps.Length];
            var from = $"{app}@contoso.de";
            var to = Recipients[(i * 7) % Recipients.Length];
            var subject = string.Format(Subjects[i % Subjects.Length], 10000 + i);
            var size = 4_000 + rnd.Next(0, 2_400_000);
            var port = i % 3 == 0 ? 587 : 25;
            var attachments = i % 4 == 0 ? 1 + i % 3 : 0;
            var id = $"demo-{i:D5}@relay.contoso.local";
            var ip = $"10.0.{i % 6}.{20 + i % 30}";

            // Status mix: mostly sent, a few late, failed, queued, rejected
            var status = i switch
            {
                < 3 => "queued",
                _ when i % 97 == 0 => "failed",
                _ when i % 61 == 0 => "rejected",
                _ when i % 43 == 0 => "discarded",
                _ => "sent",
            };
            var failedAttempts = status == "failed" ? 6 : i % 29 == 0 ? 2 : 0;

            Insert(conn, "INSERT INTO email_events (id, event_type, from_addr, to_count, to_addrs, message_id, subject, occurred_at, size_bytes, duration_ms, client_ip, attachment_count, listener_port, tls, authenticated, auth_user) VALUES ($id,'received',$f,1,$to,$mid,$s,$at,$sz,$d,$ip,$att,$p,$tls,$auth,$u)",
                ("$id", Guid.NewGuid().ToString()), ("$f", from), ("$to", to), ("$mid", id), ("$s", subject),
                ("$at", at.ToString("O")), ("$sz", size), ("$d", 120 + rnd.Next(0, 900)), ("$ip", ip), ("$att", attachments),
                ("$p", port), ("$tls", port == 587 ? 1 : 0), ("$auth", port == 587 ? 1 : 0), ("$u", port == 587 ? "erp-app" : ""));

            if (status is "sent")
                Insert(conn, "INSERT INTO email_events (id, event_type, from_addr, to_count, to_addrs, message_id, subject, occurred_at, size_bytes, duration_ms, retry_count, delivery_variant, queue_latency_ms, attachment_count) VALUES ($id,'sent',$f,1,$to,$mid,$s,$at,$sz,$d,$rc,'sendMail',$lat,$att)",
                    ("$id", Guid.NewGuid().ToString()), ("$f", from), ("$to", to), ("$mid", id), ("$s", subject),
                    ("$at", at.AddSeconds(3 + failedAttempts * 300).ToString("O")), ("$sz", size), ("$d", 300 + rnd.Next(0, 2500)),
                    ("$rc", failedAttempts), ("$lat", 2500 + failedAttempts * 300_000), ("$att", attachments));
            if (status is "failed")
                Insert(conn, "INSERT INTO email_events (id, event_type, from_addr, message_id, subject, occurred_at, error_detail, retry_count, permanent) VALUES ($id,'failed',$f,$mid,$s,$at,$e,6,1)",
                    ("$id", Guid.NewGuid().ToString()), ("$f", from), ("$mid", id), ("$s", subject),
                    ("$at", at.AddHours(24).ToString("O")),
                    ("$e", "ErrorInvalidRecipients: At least one recipient is not valid. (RequestId 5b1e…)"));

            WriteTrace(conn, now, at, id, from, to, subject, ip, size, attachments, port, status, failedAttempts);
        }

        // SMTP sessions and rejections per hour for three days
        for (var h = 0; h < 72; h++)
        {
            var bucket = MetricsService.BucketHour(now.AddHours(-h));
            for (var c = 0; c < 6; c++)
            {
                Insert(conn, "INSERT OR IGNORE INTO smtp_session_stats (bucket_hour, listener_port, client_ip, outcome, last_stage, tls, authenticated, count, total_duration_ms) VALUES ($b,$p,$ip,$o,$st,$t,$a,$c,$d)",
                    ("$b", bucket), ("$p", c % 2 == 0 ? 25 : 587), ("$ip", $"10.0.{c}.{20 + c}"), ("$o", "clean"), ("$st", "quit"),
                    ("$t", c % 2), ("$a", c % 2), ("$c", 3 + (h + c) % 9), ("$d", 1800 * (1 + c)));
                if ((h + c) % 5 == 0)
                    Insert(conn, "INSERT OR IGNORE INTO smtp_session_stats (bucket_hour, listener_port, client_ip, outcome, last_stage, tls, authenticated, count, total_duration_ms) VALUES ($b,25,$ip,'aborted','ehlo',0,0,$c,200)",
                        ("$b", bucket), ("$ip", $"192.168.20.{c}"), ("$c", 1 + c % 3));
            }
            if (h % 4 == 0)
                Insert(conn, "INSERT OR IGNORE INTO smtp_rejection_stats (bucket_hour, listener_port, client_ip, reason, count) VALUES ($b,25,$ip,$r,$c)",
                    ("$b", bucket), ("$ip", h % 8 == 0 ? "203.0.113.17" : "198.51.100.4"),
                    ("$r", h % 8 == 0 ? "ip_blacklisted" : "auth_failed"), ("$c", 1 + h % 5));
            if (h % 9 == 0)
                Insert(conn, "INSERT OR IGNORE INTO malware_detections (bucket_hour, listener_port, client_ip, blocked, detected_in, count) VALUES ($b,25,'10.0.3.44',1,'attachment',1)", ("$b", bucket));
            if (h % 3 == 0)
                Insert(conn, "INSERT OR IGNORE INTO message_rule_hits (bucket_hour, listener_port, rule_name, mode, outcome, count) VALUES ($b,25,$n,$m,$o,$c)",
                    ("$b", bucket), ("$n", h % 6 == 0 ? "Externe Empfänger kennzeichnen" : "Scanner-Mails an Archiv (Test)"),
                    ("$m", h % 6 == 0 ? "Enforce" : "Audit"), ("$o", h % 6 == 0 ? "applied" : "audited"), ("$c", 2 + h % 4));
        }

        // Performance samples every 5 minutes for a day
        for (var m = 0; m < 24 * 12; m++)
        {
            var at = now.AddMinutes(-m * 5).ToString("O");
            Insert(conn, "INSERT INTO perf_metrics (metric_type, value, recorded_at) VALUES ('memory_mb',$v,$at)", ("$v", 92 + 18 * Math.Sin(m / 20.0)), ("$at", at));
            Insert(conn, "INSERT INTO perf_metrics (metric_type, value, recorded_at) VALUES ('cpu_percent',$v,$at)", ("$v", Math.Max(0.3, 3 + 2.5 * Math.Sin(m / 7.0))), ("$at", at));
            if (m % 12 == 0)
                Insert(conn, "INSERT INTO perf_metrics (metric_type, value, recorded_at) VALUES ('disk_free_percent',$v,$at)", ("$v", 41 - m / 100.0), ("$at", at));
        }

        tx.Commit();
    }

    private static void WriteTrace(SqliteConnection conn, DateTime now, DateTime at, string id, string from, string to,
        string subject, string ip, long size, int attachments, int port, string status, int failedAttempts)
    {
        var finished = status switch
        {
            "queued" => (DateTime?)null,
            "failed" => at.AddHours(24),
            _ => at.AddSeconds(3 + failedAttempts * 300),
        };
        Insert(conn, "INSERT INTO message_traces (message_id, received_at, from_addr, to_addrs, subject, client_ip, size_bytes, status, attempts, finished_at, updated_at) VALUES ($id,$at,$f,$to,$s,$ip,$sz,$st,$a,$fin,$up)",
            ("$id", id), ("$at", at.ToString("O")), ("$f", from), ("$to", to), ("$s", subject), ("$ip", ip), ("$sz", size),
            ("$st", status), ("$a", failedAttempts + (status == "sent" ? 1 : 0)),
            ("$fin", finished?.ToString("O")), ("$up", (finished ?? at).ToString("O")));

        var t = at;
        void Step(string stage, string outcome, string summary, string? detail = null, int? attempt = null)
        {
            Insert(conn, "INSERT INTO message_trace_events (message_id, occurred_at, stage, outcome, summary, detail, attempt) VALUES ($id,$at,$st,$o,$s,$d,$a)",
                ("$id", id), ("$at", t.ToString("O")), ("$st", stage), ("$o", outcome), ("$s", summary), ("$d", detail), ("$a", attempt));
        }

        var mb = size / 1048576.0;
        Step(TraceStages.Smtp, TraceOutcomes.Ok, $"Received from {ip} on port {port}",
            $"{mb:0.0} MB · 1 recipient" + (attachments > 0 ? $" · {attachments} attachment(s)" : ""));
        if (status == "rejected")
        {
            Step(TraceStages.Rules, TraceOutcomes.Failed, "Rejected by rule \"Ausführbare Anhänge abweisen\"", "550 Executable attachments are not accepted");
            return;
        }
        t = t.AddMilliseconds(400);
        Step(TraceStages.Scan, TraceOutcomes.Ok, "Malware scan: clean", "Microsoft Defender (AMSI) · 0.3 s");
        if (status == "discarded")
        {
            Step(TraceStages.Rules, TraceOutcomes.Failed, "Discarded by rule \"Scanner-Mails an Archiv (Test)\"");
            return;
        }
        Step(TraceStages.Queue, TraceOutcomes.Info, "Queued for delivery");
        for (var a = 1; a <= failedAttempts; a++)
        {
            t = t.AddMinutes(a == 1 ? 0.1 : 5);
            Step(TraceStages.Graph, TraceOutcomes.Retry, $"Attempt {a} failed: 503 ServiceUnavailable",
                "Next attempt in 5 minutes", a);
        }
        if (status == "queued") return;
        t = finished ?? t;
        if (status == "failed")
            Step(TraceStages.Graph, TraceOutcomes.Failed, "Gave up after 24 hours",
                "ErrorInvalidRecipients: At least one recipient is not valid.", failedAttempts);
        else
            Step(TraceStages.Graph, TraceOutcomes.Ok, $"Delivered via Graph sendMail as {from}", "HTTP 202 · 0.8 s", failedAttempts + 1);
    }

    private static void Insert(SqliteConnection conn, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    // ── Logs ──────────────────────────────────────────────────────────────────

    private static void WriteLogs(string dir, DateTime nowUtc)
    {
        var now = nowUtc.ToLocalTime();
        var tz = now.ToString("zzz");
        var lines = new (string Level, string Component, string Text)[]
        {
            ("INF", "SmtpRelay", "Session 10.0.2.31:51544 → port 25: message accepted (demo-{0:D5}@relay.contoso.local, 1 recipient, 214 KB)"),
            ("INF", "QueueProcessor", "Delivered demo-{0:D5}@relay.contoso.local via Graph sendMail in 812 ms"),
            ("DBG", "GraphApi", "Token cache hit for tenant 8f3c2a71-5d4e-4b6a-9c1f-2e7d8a9b0c13"),
            ("INF", "Metrics", "Collected performance sample: 96 MB, CPU 2.4 %"),
            ("WRN", "GraphApi", "Attempt 1 for demo-{0:D5}@relay.contoso.local failed: 503 ServiceUnavailable — retrying in 5 minutes"),
            ("INF", "SmtpRelay", "Session 10.0.4.27:50112 → port 587: AUTH LOGIN as erp-app succeeded"),
            ("WRN", "IpBlocking", "203.0.113.17 blocked for 15 minutes after 10 failed attempts"),
            ("ERR", "QueueProcessor", "Giving up on demo-{0:D5}@relay.contoso.local after 24 hours: ErrorInvalidRecipients"),
            ("INF", "CertMonitor", "TLS certificate CN=relay.contoso.local valid for 212 more days"),
        };

        for (var d = 6; d >= 0; d--)
        {
            var day = now.Date.AddDays(-d);
            var sb = new System.Text.StringBuilder();
            var count = d == 0 ? (int)(now - day).TotalMinutes / 3 : 480;
            for (var i = 0; i < count; i++)
            {
                var ts = day.AddMinutes(i * 3).AddSeconds(i % 50);
                var (level, comp, text) = lines[(i + d) % lines.Length];
                sb.Append(ts.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ').Append(tz)
                  .Append(" [").Append(level).Append("] [").Append(comp).Append("] ")
                  .AppendLine(string.Format(text, 1000 + i));
                if (level == "ERR")
                {
                    sb.AppendLine("Microsoft.Graph.Models.ODataErrors.ODataError: At least one recipient is not valid.");
                    sb.AppendLine("   at GraphMailer.Service.Services.GraphMailSender.SendAsync(QueuedMessage message, CancellationToken ct)");
                }
            }
            File.WriteAllText(Path.Combine(dir, "logs", $"graphmailer-{day:yyyyMMdd}.log"), sb.ToString());
        }
    }

    // ── Mail folders ──────────────────────────────────────────────────────────

    private static void WriteMailFolders(string dir, DateTime now)
    {
        void Write(string folder, int i, string status, DateTime received)
        {
            var id = $"demo-{i:D5}@relay.contoso.local";
            var file = Path.Combine(dir, "mail", folder, $"20261212-{i:D5}");
            var from = $"{Apps[i % Apps.Length]}@contoso.de";
            var to = Recipients[(i * 7) % Recipients.Length];
            var subject = string.Format(Subjects[i % Subjects.Length], 10000 + i);
            File.WriteAllText(file + ".eml",
                $"From: {from}\r\nTo: {to}\r\nSubject: {subject}\r\nMessage-ID: <{id}>\r\nDate: {received:R}\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nDemo-Nachricht für die UI-Galerie.\r\n");
            var meta = new Dictionary<string, object?>
            {
                ["MessageId"] = id,
                ["From"] = from,
                ["To"] = new[] { to },
                ["Subject"] = subject,
                ["Status"] = status,
                ["ReceivedAt"] = received.ToString("O"),
                ["ClientIp"] = $"10.0.{i % 6}.{20 + i % 30}",
                ["SmtpMessageId"] = $"<{id}>",
                ["RetryCount"] = status == "failed" ? 6 : 0,
            };
            if (status == "failed")
            {
                meta["LastError"] = "ErrorInvalidRecipients: At least one recipient is not valid.";
                meta["LastAttemptAt"] = received.AddHours(24).ToString("O");
            }
            File.WriteAllText(file + ".meta.json", JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
        }

        for (var i = 0; i < 3; i++) Write("queue", i, "queued", now.AddMinutes(-(i * 22)));
        foreach (var i in new[] { 97, 194, 291 }) Write("failed", i, "failed", now.AddMinutes(-(i * 22)));
        for (var i = 3; i < 40; i++) if (i % 97 != 0) Write("sent", i, "sent", now.AddMinutes(-(i * 22)));
    }

    private static void WriteBlockedIps(string dir, DateTime now)
    {
        var snapshot = new
        {
            WrittenAtUtc = now,
            Entries = new[]
            {
                new { Ip = "203.0.113.17", Failures = 12, BlockedAtUtc = now.AddMinutes(-3), ExpiresAtUtc = now.AddMinutes(12) },
                new { Ip = "198.51.100.4", Failures = 10, BlockedAtUtc = now.AddMinutes(-8), ExpiresAtUtc = now.AddMinutes(7) },
            },
        };
        File.WriteAllText(Path.Combine(dir, "data", "blocked-ips.json"), JsonSerializer.Serialize(snapshot));
    }
}
