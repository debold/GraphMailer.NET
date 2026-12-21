using System.Text.Json.Nodes;
using GraphMailer.Service.Configuration;

namespace GraphMailer.Service.Infrastructure.Config;

/// <summary>
/// Mutable in-memory model of <c>config\graphmailer.json</c>.
/// All sections default to safe values when the file is absent or a section is missing.
/// Passed between the ConfigTool pages and <see cref="ConfigService"/> for load/save.
/// </summary>
internal sealed class ConfigDocument
{
    /// <summary>On-disk config schema version (see <see cref="ConfigSchema"/>); 0 for pre-versioning files.</summary>
    public int SchemaVersion { get; set; } = ConfigSchema.Current;

    public GraphApiSection GraphApi { get; set; } = new();
    public SmtpSection Smtp { get; set; } = new();
    public CertSection Certificate { get; set; } = new();
    public MailQueueSection MailQueue { get; set; } = new();
    public AccessSection Access { get; set; } = new();
    public List<ServerEntry> Servers { get; set; } = [];
    public IpBlockingSection IpBlocking { get; set; } = new();
    public MonitoringSection Monitoring { get; set; } = new();
    public MetricsSection Metrics { get; set; } = new();
    public NotificationSection Notification { get; set; } = new();
    public NdrSection Ndr { get; set; } = new();
    public SenderValidationSection SenderValidation { get; set; } = new();
    public SenderRoutingSection SenderRouting { get; set; } = new();
    public MalwareScanSection MalwareScan { get; set; } = new();
    public MessageRulesSection MessageRules { get; set; } = new();
    public LoggingSection Logging { get; set; } = new();
    public BackupSection Backup { get; set; } = new();
    public RecommendationsSection Recommendations { get; set; } = new();

    /// <summary>
    /// The original parsed document. Preserved on load so <see cref="ConfigService.Save"/>
    /// can carry forward any unknown top-level keys written by future versions.
    /// Null when the config file did not exist at load time (fresh defaults).
    /// </summary>
    internal JsonObject? RawSource { get; init; }

    /// <summary>
    /// JSON paths of <c>ENC[…]</c> values that could not be decrypted on load
    /// (e.g. <c>GraphApi.ClientSecret</c>, <c>Users[0].Password</c>). The affected fields
    /// are left blank so the rest of the configuration still loads; the caller surfaces
    /// these to the operator. Empty when everything decrypted.
    /// </summary>
    internal IReadOnlyList<string> DecryptionFailures { get; init; } = [];

    // ── Section models ─────────────────────────────────────────────────────

    internal sealed class GraphApiSection
    {
        public string? TenantId { get; set; }
        public string? ClientId { get; set; }
        /// <summary>Sensitive – stored as <c>ENC[…]</c> in the file.</summary>
        public string? ClientSecret { get; set; }
        public string? ClientCertificateThumbprint { get; set; }
        public string? ClientCertificateSubjectName { get; set; }
        public string? ClientCertificateIssuer { get; set; }
        /// <summary>Mail permissions are assigned in Exchange Online, limited to some mailboxes.</summary>
        public bool MailAccessScopedInExchange { get; set; }
    }

    internal sealed class SmtpSection
    {
        public long MaxSizeBytes { get; set; } = 26_214_400;
        public int MaxRecipients { get; set; } = 500;
        public int IdleTimeoutSeconds { get; set; } = 300;
        public int SessionTimeoutSeconds { get; set; } = 600;
        /// <summary>Simultaneous SMTP connections over all listeners; 0 = no limit.</summary>
        public int MaxConnections { get; set; } = 200;
        /// <summary>Simultaneous SMTP connections from one client address; 0 = no limit.</summary>
        public int MaxConnectionsPerIp { get; set; } = 50;
        public string Banner { get; set; } = "GraphMailer";
    }

    internal sealed class CertSection
    {
        public string StoreLocation { get; set; } = "LocalMachine";
        public string StoreName { get; set; } = "My";
        public string? SubjectName { get; set; }
        public string? Issuer { get; set; }
        /// <summary>TLS listeners without a certificate are not started (no plain fallback).</summary>
        public bool FailClosed { get; set; }
    }

    internal sealed class MailQueueSection
    {
        public string MailDir { get; set; } = string.Empty;
        public int PollingIntervalSeconds { get; set; } = 5;
        public int TransientRetryCount { get; set; } = 6;
        public int TransientRetryIntervalSeconds { get; set; } = 300;
        public int RetryIntervalSeconds { get; set; } = 900;
        public int MessageExpirationHours { get; set; } = 24;
        public int BatchSize { get; set; } = 10;
        public bool ArchiveSentEmails { get; set; }
        public int SentEmailRetentionDays { get; set; } = 7;
        /// <summary>Days failed mail is kept in mail/failed/; 0 = keep forever.</summary>
        public int FailedEmailRetentionDays { get; set; } = 60;
        /// <summary>Free MB the mail drive must keep; below it new mail gets 452. 0 = off.</summary>
        public int MinFreeDiskSpaceMb { get; set; } = 1024;
    }

    internal sealed class AccessSection
    {
        public List<string> IpWhitelist { get; set; } = [];
        public Dictionary<string, string> IpWhitelistComments { get; set; } = new();
        public List<string> IpBlacklist { get; set; } = [];
        public Dictionary<string, string> IpBlacklistComments { get; set; } = new();
        public List<string> AllowedSenders { get; set; } = [];
        public List<string> BlockedSenders { get; set; } = [];
        public List<string> AllowedRecipients { get; set; } = [];
        public List<string> BlockedRecipients { get; set; } = [];
        public List<UserEntry> Users { get; set; } = [];
    }

    internal sealed class UserEntry
    {
        public bool Enabled { get; set; } = true;
        public string Username { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        /// <summary>Sensitive – stored as <c>ENC[…]</c> in the file.</summary>
        public string? Password { get; set; }
        /// <summary>
        /// When true, the next successful SMTP AUTH for this user will capture and
        /// persist the supplied password. Cleared automatically after first capture.
        /// </summary>
        public bool CaptureNextPassword { get; set; }
        /// <summary>
        /// End of the capture window (UTC). Set when capture is switched on; the service ignores
        /// and clears the flag afterwards. Null when capture is off.
        /// </summary>
        public DateTimeOffset? CaptureExpiresAt { get; set; }
        public List<string> FromRestrictions { get; set; } = [];
    }

    internal sealed class ServerEntry
    {
        public bool Enabled { get; set; } = true;
        public string Name { get; set; } = "SMTP";
        public int Port { get; set; } = 2525;
        public string Mode { get; set; } = "Plain";
        public string AuthMode { get; set; } = "Optional";
        /// <summary>STARTTLS listeners only: refuse mail on a connection that was not upgraded.</summary>
        public bool RequireTls { get; set; }
    }

    internal sealed class IpBlockingSection
    {
        public int FailureThreshold { get; set; } = 10;
        public int TimeframeSeconds { get; set; } = 600;
        public int BlockDurationSeconds { get; set; } = 600;
    }

    /// <summary>
    /// The four periodic monitors. Every one of them exposes the same three controls — on/off,
    /// how often it checks, and what counts as a problem — so none of them behaves differently
    /// from the others for reasons the operator cannot see.
    /// </summary>
    internal sealed class MonitoringSection
    {
        public bool CertMonitoringEnabled { get; set; } = true;
        public int CertCheckIntervalHours { get; set; } = 24;
        public int CertWarnDays { get; set; } = 14;

        public bool DiskMonitoringEnabled { get; set; } = true;
        public int DiskCheckIntervalMinutes { get; set; } = 60;
        public int DiskWarnPct { get; set; } = 10;

        public bool PortMonitoringEnabled { get; set; } = true;
        public int PortCheckIntervalMinutes { get; set; } = 5;
        public int PortOutageThresholdMinutes { get; set; } = 10;

        public bool QueueMonitoringEnabled { get; set; } = true;
        public int QueueCheckIntervalMinutes { get; set; } = 5;
        public int QueueMaxMessageAgeMinutes { get; set; } = 60;

        public bool GraphMonitoringEnabled { get; set; } = true;
        public int GraphCheckIntervalMinutes { get; set; } = 15;
        /// <summary>Opt-in weekly GitHub release check (queries api.github.com).</summary>
        public bool UpdateCheckEnabled { get; set; } = false;
        /// <summary>Opt-in anonymous usage telemetry (daily heartbeat + PII-free error reports).</summary>
        public bool TelemetryEnabled { get; set; } = false;
    }

    internal sealed class MetricsSection
    {
        public bool Enabled { get; set; } = true;
        public int RetentionDays { get; set; } = 90;
        public int CleanupIntervalHours { get; set; } = 24;
        public bool PerfMetricsEnabled { get; set; } = true;
        public int PerfMemoryIntervalSeconds { get; set; } = 60;
        public int PerfCpuIntervalSeconds { get; set; } = 60;
        public int PerfDiskIntervalSeconds { get; set; } = 300;
    }

    internal sealed class NdrSection
    {
        public bool NdrEnabled { get; set; } = false;
        public bool NdrNotifySender { get; set; } = true;
        public bool NdrNotifyAdmin { get; set; } = false;
    }

    internal sealed class SenderValidationSection
    {
        public bool SvEnabled { get; set; } = false;
        public int SvRefreshIntervalMinutes { get; set; } = 60;
        public bool SvFailClosed { get; set; } = false;
        public bool SvAcceptMailboxless { get; set; } = false;
    }

    /// <summary>
    /// Sending as recipients without a mailbox of their own — distribution groups,
    /// mail-enabled public folders, mail users.
    /// </summary>
    internal sealed class SenderRoutingSection
    {
        public bool SrEnabled { get; set; } = false;
        public string SrRelayMailbox { get; set; } = "";
        public int SrRelayCacheMinutes { get; set; } = 60;
        public List<SenderRouteEntry> SrRoutes { get; set; } = [];
    }

    internal sealed class SenderRouteEntry
    {
        public string Sender { get; set; } = "";
        public string Mailbox { get; set; } = "";
    }

    internal sealed class LoggingSection
    {
        public string DefaultLevel { get; set; } = "Information";

        /// <summary><c>LogFiles.RetentionDays</c>: days to keep graphmailer-*.log.</summary>
        public int RetentionDays { get; set; } = LogFilesOptions.DefaultRetentionDays;

        /// <summary><c>LogFiles.ErrorRetentionDays</c>: days to keep error-*.log.</summary>
        public int ErrorRetentionDays { get; set; } = LogFilesOptions.DefaultErrorRetentionDays;

        /// <summary><c>LogFiles.MessageDetails</c>: subject and recipient addresses in the log.</summary>
        public bool MessageDetails { get; set; }
    }

    internal sealed class RecommendationsSection
    {
        /// <summary>
        /// Stable ids of recommendation hints the operator has permanently hidden
        /// (see <c>RecommendationIds</c>). Empty means every applicable hint is shown.
        /// </summary>
        public List<string> Dismissed { get; set; } = [];
    }

    /// <summary>One allowlisted false positive; mirrors <c>Configuration.AllowedContentHash</c>.</summary>
    internal sealed class AllowedHashEntry
    {
        public string Sha256 { get; set; } = string.Empty;
        public string? Note { get; set; }
        public DateTime? AddedAt { get; set; }
    }

    internal sealed class MalwareScanSection
    {
        /// <summary>"Off", "Audit" or "Enforce". Audit is the default everywhere — see MalwareScanOptions.</summary>
        public string Mode { get; set; } = "Audit";
        public int TimeoutSeconds { get; set; } = 30;
        public long MaxScanBytes { get; set; } = 26_214_400;
        public int BlockedRecordRetentionDays { get; set; } = 60;

        /// <summary>Attachment hashes allowed despite a detection.</summary>
        public List<AllowedHashEntry> AllowedContentHashes { get; set; } = [];

        /// <summary>Authenticated SMTP users exempt from scanning. Never envelope senders.</summary>
        public List<string> BypassAuthenticatedUsers { get; set; } = [];

        /// <summary>Client IPs/CIDR ranges exempt from scanning.</summary>
        public List<string> BypassIpAddresses { get; set; } = [];

        /// <summary>
        /// Optional per-address note, keyed by the entry itself — the same parallel-map shape the
        /// IP whitelist and blacklist use. Kept out of <see cref="BypassIpAddresses"/> so the
        /// runtime option stays a plain string list; the service never reads the notes.
        ///
        /// Worth persisting: a bypass is a standing hole in the enforcement, and "why is this
        /// source exempt" is exactly what nobody remembers a year later.
        /// </summary>
        public Dictionary<string, string> BypassIpComments { get; set; } = new();
    }

    /// <summary>One condition of a rule; mirrors <c>Configuration.RuleCondition</c>.</summary>
    internal sealed class RuleConditionEntry
    {
        /// <summary>Enum token, e.g. "EnvelopeRecipient". Kept as a string so an unknown value
        /// from a newer build survives a round-trip instead of being silently reset.</summary>
        public string Field { get; set; } = "Subject";
        public string Operator { get; set; } = "Contains";
        public string Value { get; set; } = string.Empty;
        public string? HeaderName { get; set; }
        public bool Negate { get; set; }
        public bool CaseSensitive { get; set; }
    }

    /// <summary>One action of a rule; mirrors <c>Configuration.RuleAction</c>.</summary>
    internal sealed class RuleActionEntry
    {
        public string Type { get; set; } = "PrefixSubject";
        public string? Value { get; set; }
        public string? Html { get; set; }
        public string? HeaderName { get; set; }
        public string? Recipient { get; set; }
        public string? Match { get; set; }
        public string? AttachmentMatch { get; set; }
        public int? SmtpCode { get; set; }
    }

    /// <summary>One rule; mirrors <c>Configuration.MessageRule</c>. List order is rule order.</summary>
    internal sealed class MessageRuleEntry
    {
        public bool Enabled { get; set; } = true;
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        /// <summary>"Audit" or "Enforce". Audit is the default — see MessageRule.Mode.</summary>
        public string Mode { get; set; } = "Audit";
        /// <summary>"All" or "Any".</summary>
        public string Match { get; set; } = "All";
        public bool StopProcessing { get; set; }
        public List<RuleConditionEntry> Conditions { get; set; } = [];
        public List<RuleActionEntry> Actions { get; set; } = [];
    }

    internal sealed class MessageRulesSection
    {
        /// <summary>Off by default so an upgrade never starts rewriting mail — see MessageRulesOptions.</summary>
        public bool Enabled { get; set; }
        public long MaxBodyScanBytes { get; set; } = 1_048_576;
        public int RegexTimeoutMs { get; set; } = 100;
        public bool StoreDiscardedMessages { get; set; }
        public int DiscardRecordRetentionDays { get; set; } = 60;

        /// <summary>Ordered. The list order <i>is</i> the evaluation order.</summary>
        public List<MessageRuleEntry> Rules { get; set; } = [];
    }

    internal sealed class BackupSection
    {
        public bool BackupEnabled { get; set; } = false;
        /// <summary>"Daily" or "Weekly".</summary>
        public string Frequency { get; set; } = "Weekly";
        public string TimeOfDay { get; set; } = "03:00";
        /// <summary>"Sunday".."Saturday" (weekly only).</summary>
        public string DayOfWeek { get; set; } = "Sunday";
        public int MaxBackups { get; set; } = 14;
        /// <summary>Null/empty → default backups directory.</summary>
        public string? Directory { get; set; }
        /// <summary>Sensitive – stored as ENC[…].</summary>
        public string? Password { get; set; }
        public bool EmailEnabled { get; set; } = false;
        public List<string> EmailRecipients { get; set; } = [];
    }

    internal sealed class NotificationSection
    {
        /// <summary>
        /// Master switch for all admin notifications. When false nothing is sent, regardless of the
        /// per-event flags below — which keep their values so the setup survives a temporary silence.
        /// </summary>
        public bool NotifEnabled { get; set; }

        public List<string> RecipientAddresses { get; set; } = [];
        public string? NotifFrom { get; set; }
        public string SubjectPrefix { get; set; } = "[GraphMailer]";

        /// <summary>
        /// Minutes before a still-active condition (disk, certificate, port, Graph) is reported
        /// again; 0 = report once until it clears. Global on purpose — see
        /// <see cref="Configuration.AdminNotificationsOptions.RenotifyMinutes"/>.
        /// </summary>
        public int RenotifyMinutes { get; set; } = 1440;

        /// <summary>Send a follow-up mail when a reported condition clears.</summary>
        public bool SendRecoveryNotification { get; set; } = true;

        public bool NotifIpBlocked { get; set; } = true;
        public bool NotifDeliveryFailed { get; set; } = true;
        public bool NotifCertExpiring { get; set; } = true;
        public bool NotifCertExpired { get; set; } = true;
        /// <summary>Advance warning before the Graph client certificate (Entra auth) expires.</summary>
        public bool NotifGraphCertExpiring { get; set; } = true;
        public bool NotifDiskSpace { get; set; } = true;
        public bool NotifGraphDown { get; set; } = true;
        public bool NotifPortDown { get; set; } = true;
        public bool NotifServiceStartStop { get; set; } = false;
        public bool NotifBackup { get; set; } = true;
        public bool NotifUpdateAvailable { get; set; } = false;
        public bool NotifMalwareDetected { get; set; } = true;
        public bool NotifMalwareScanFailure { get; set; } = true;
        /// <summary>A stored secret no longer decrypts with this server's key ring.</summary>
        public bool NotifConfigDecryption { get; set; } = true;
        public bool NotifQueueStalled { get; set; } = true;

        // ── Periodic operations report (sent to RecipientAddresses above) ──
        public bool ReportEnabled { get; set; } = false;
        /// <summary>"Weekly" or "Monthly".</summary>
        public string ReportFrequency { get; set; } = "Weekly";
        public string ReportTimeOfDay { get; set; } = "07:00";
        /// <summary>"Sunday".."Saturday" (weekly only).</summary>
        public string ReportDayOfWeek { get; set; } = "Monday";
        /// <summary>1–28 (monthly only).</summary>
        public int ReportDayOfMonth { get; set; } = 1;
    }
}
