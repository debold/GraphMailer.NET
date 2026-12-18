using GraphMailer.Service.Infrastructure.Config;

namespace GraphMailer.Service.Services.Advisor;

/// <summary>
/// Flat snapshot of everything <see cref="RecommendationEngine"/> needs to decide which hints
/// apply. Deliberately free of <c>IOptions</c>, <c>IConfiguration</c> and WPF types so the
/// rules stay a pure function of plain values and are trivially testable.
///
/// Two producers feed it: the service builds it from its options monitors
/// (<see cref="Reporting.ReportDataCollector"/>), the ConfigTool from the document it has in
/// memory (<see cref="FromConfigDocument"/>). Both must describe the *persisted* configuration
/// so the sidebar badge and the emailed report never disagree.
/// </summary>
internal sealed record RecommendationInput
{
    // ── Graph / Entra ──
    /// <summary>Tenant id and client id are both present — the install got past initial setup.</summary>
    public bool GraphConfigured { get; init; }
    public bool GraphUsesClientSecret { get; init; }
    public bool GraphUsesCertificate { get; init; }

    // ── Listeners ──
    /// <summary>Number of enabled SMTP listeners; 0 means nothing is configured yet.</summary>
    public int EnabledListenerCount { get; init; }
    /// <summary>At least one enabled listener uses StartTls or Ssl.</summary>
    public bool HasTlsListener { get; init; }
    /// <summary>
    /// Names of enabled listeners that run in plain mode <b>and</b> accept SMTP authentication
    /// (AuthMode Optional or Required) — those carry credentials over an unencrypted connection.
    /// A plain listener with AuthMode "None" is not listed: it never sees a password.
    /// </summary>
    public IReadOnlyList<string> PlaintextAuthListeners { get; init; } = [];

    /// <summary>
    /// Names of enabled STARTTLS listeners that only offer the encryption: a client that does
    /// not ask for it sends its mail, and any password, in the clear.
    /// </summary>
    public IReadOnlyList<string> OptionalStartTlsListeners { get; init; } = [];

    /// <summary>
    /// Whether the installer's Windows Firewall rule also applies to networks classified as
    /// public. Null when there is no such rule or it cannot be read. Describes the machine, not
    /// the configuration, so the caller supplies it.
    /// </summary>
    public bool? FirewallRuleCoversPublic { get; init; }

    /// <summary>
    /// The account the Windows service is registered under. Unknown when the service is not
    /// registered. Describes the machine, not the configuration, so the caller supplies it.
    /// </summary>
    public Infrastructure.Security.ServiceAccountKind ServiceAccount { get; init; }

    // ── Feature toggles ──
    public bool SenderValidationEnabled { get; init; }

    /// <summary>Configured malware-scan mode ("Off", "Audit" or "Enforce").</summary>
    public string MalwareScanMode { get; init; } = "Audit";

    /// <summary>
    /// Whether an AMSI provider is registered on this machine. Read from the registry rather
    /// than from the config, because it describes the machine, not the configuration.
    /// </summary>
    public bool MalwareScanProviderPresent { get; init; }
    public bool BackupEnabled { get; init; }
    public bool NdrEnabled { get; init; }
    public bool UpdateCheckEnabled { get; init; }
    public bool TelemetryEnabled { get; init; }

    // ── Operations ──
    /// <summary>Serilog minimum level, e.g. "Information". Empty when not configured anywhere.</summary>
    public string LogLevel { get; init; } = "Information";
    public bool HasAdminNotificationRecipients { get; init; }
    /// <summary>The admin-notification master switch.</summary>
    public bool AdminNotificationsEnabled { get; init; }
    /// <summary>
    /// Display names of the early-warning alerts that are switched off. These are the ones that
    /// tell an operator <i>before</i> something breaks; the remaining event types report things
    /// that have already happened and are a matter of taste.
    /// </summary>
    public IReadOnlyList<string> DisabledCriticalNotifications { get; init; } = [];

    /// <summary>The recommended Serilog level — anything else raises the log-level hint.</summary>
    internal const string RecommendedLogLevel = "Information";

    /// <summary>
    /// Collects the display names of the early-warning alerts that are switched off. Shared by both
    /// producers so the ConfigTool and the report agree on what counts as critical.
    ///
    /// The Graph client certificate warning only counts when Graph actually authenticates with a
    /// certificate — and it is listed first, because it is the only alert whose absence is
    /// unrecoverable: once that certificate lapses, GraphMailer cannot send the bad news either.
    /// </summary>
    internal static IReadOnlyList<string> CollectDisabledCriticalNotifications(
        bool graphUsesCertificate,
        bool graphCertExpiringEnabled,
        bool deliveryFailedEnabled,
        bool graphDownEnabled,
        bool tlsCertExpiringEnabled,
        bool diskSpaceEnabled,
        bool portDownEnabled)
    {
        var off = new List<string>();
        if (graphUsesCertificate && !graphCertExpiringEnabled) off.Add("Graph client certificate expiring");
        if (!deliveryFailedEnabled) off.Add("Email delivery failed");
        if (!graphDownEnabled) off.Add("Graph API unreachable");
        if (!tlsCertExpiringEnabled) off.Add("TLS listener certificate expiring");
        if (!diskSpaceEnabled) off.Add("Low disk space");
        if (!portDownEnabled) off.Add("SMTP port connectivity failure");
        return off;
    }

    /// <summary>
    /// Builds the snapshot from the ConfigTool's in-memory document. Mirrors the service-side
    /// construction in <see cref="Reporting.ReportDataCollector"/> — when a rule gains an input,
    /// both producers must be extended.
    /// </summary>
    /// <param name="amsiProviderPresent">
    /// Overrides the registry lookup. Every other input describes the persisted configuration;
    /// this one describes the machine, so it is the single value a caller cannot derive from the
    /// document — and the only one that would otherwise make the result differ between machines.
    /// </param>
    /// <param name="firewallRuleCoversPublic">
    /// The reading of the installer's firewall rule (<see cref="Infrastructure.Security.InstallerFirewallRule"/>).
    /// Not read here: it needs a COM call the caller makes once, and tests stay independent of the machine.
    /// </param>
    internal static RecommendationInput FromConfigDocument(
        ConfigDocument doc, bool? amsiProviderPresent = null, bool? firewallRuleCoversPublic = null,
        Infrastructure.Security.ServiceAccountKind serviceAccount = Infrastructure.Security.ServiceAccountKind.Unknown)
    {
        var enabledServers = doc.Servers.Where(s => s.Enabled).ToList();
        return new RecommendationInput
        {
            GraphConfigured = !string.IsNullOrWhiteSpace(doc.GraphApi.TenantId)
                           && !string.IsNullOrWhiteSpace(doc.GraphApi.ClientId),
            GraphUsesClientSecret = !string.IsNullOrWhiteSpace(doc.GraphApi.ClientSecret),
            GraphUsesCertificate = !string.IsNullOrWhiteSpace(doc.GraphApi.ClientCertificateThumbprint)
                                || !string.IsNullOrWhiteSpace(doc.GraphApi.ClientCertificateSubjectName),
            EnabledListenerCount = enabledServers.Count,
            HasTlsListener = enabledServers.Any(s => !s.Mode.Equals("Plain", StringComparison.OrdinalIgnoreCase)),
            PlaintextAuthListeners =
            [
                .. enabledServers
                    .Where(s => s.Mode.Equals("Plain", StringComparison.OrdinalIgnoreCase)
                             && !s.AuthMode.Equals("None", StringComparison.OrdinalIgnoreCase))
                    .Select(s => $"{s.Name} (port {s.Port})")
            ],
            OptionalStartTlsListeners =
            [
                .. enabledServers
                    .Where(s => s.Mode.Equals("StartTls", StringComparison.OrdinalIgnoreCase) && !s.RequireTls)
                    .Select(s => $"{s.Name} (port {s.Port})")
            ],
            FirewallRuleCoversPublic = firewallRuleCoversPublic,
            ServiceAccount = serviceAccount,
            SenderValidationEnabled = doc.SenderValidation.SvEnabled,
            MalwareScanMode = doc.MalwareScan.Mode,
            MalwareScanProviderPresent = amsiProviderPresent
                ?? Infrastructure.Security.Amsi.AmsiProviderRegistry.Enumerate().Count > 0,
            BackupEnabled = doc.Backup.BackupEnabled,
            NdrEnabled = doc.Ndr.NdrEnabled,
            UpdateCheckEnabled = doc.Monitoring.UpdateCheckEnabled,
            TelemetryEnabled = doc.Monitoring.TelemetryEnabled,
            LogLevel = doc.Logging.DefaultLevel,
            HasAdminNotificationRecipients = doc.Notification.RecipientAddresses.Count > 0,
            AdminNotificationsEnabled = doc.Notification.NotifEnabled,
            DisabledCriticalNotifications = CollectDisabledCriticalNotifications(
                graphUsesCertificate: !string.IsNullOrWhiteSpace(doc.GraphApi.ClientCertificateThumbprint)
                                   || !string.IsNullOrWhiteSpace(doc.GraphApi.ClientCertificateSubjectName),
                graphCertExpiringEnabled: doc.Notification.NotifGraphCertExpiring,
                deliveryFailedEnabled: doc.Notification.NotifDeliveryFailed,
                graphDownEnabled: doc.Notification.NotifGraphDown,
                tlsCertExpiringEnabled: doc.Notification.NotifCertExpiring,
                diskSpaceEnabled: doc.Notification.NotifDiskSpace,
                portDownEnabled: doc.Notification.NotifPortDown),
        };
    }
}
