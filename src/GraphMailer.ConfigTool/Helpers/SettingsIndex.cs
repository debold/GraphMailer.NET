using GraphMailer.ConfigTool.Views;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// One entry the title-bar search can find: a setting (a SettingsCard) or a page.
/// </summary>
/// <param name="Title">The card's header, shown as the suggestion.</param>
/// <param name="Description">The card's short description; searched too.</param>
/// <param name="PageTitle">Where it lives, shown under the suggestion.</param>
/// <param name="NavItem"><c>x:Name</c> of the sidebar entry that opens the page.</param>
/// <param name="Page">The page class, for the test that checks the anchor; null for a page entry.</param>
/// <param name="Anchor"><c>x:Name</c> of an element in the card; null for a page entry.</param>
internal sealed record SettingEntry(
    string Title, string Description, string PageTitle, string NavItem, Type? Page, string? Anchor);

/// <summary>
/// The settings the title-bar search finds, and the search itself (docs/design/configtool-ui.md).
/// The entries were generated from the SettingsCards of the pages; a unit test checks that every
/// sidebar entry and every anchor exists, so a renamed control fails the tests instead of
/// leaving a suggestion that leads nowhere. Add an entry when you add a setting.
/// </summary>
internal static class SettingsIndex
{
    internal static readonly IReadOnlyList<SettingEntry> All =
    [
        // Pages: found by their name and their intro.
        new("Status", "Service state, health checks and today's mail at a glance.", "Status", "NavStatus", null, null),
        new("Recommendations", "Suggestions that make this installation safer or easier to run.", "Recommendations", "NavRecommendations", null, null),
        new("Listeners", "Ports, TLS and limits the SMTP service listens with.", "Mail reception", "NavSmtpListeners", null, null),
        new("Certificate", "The TLS certificate the listeners present.", "Mail reception", "NavSmtpCertificate", null, null),
        new("SMTP users", "Accounts applications sign in with.", "Mail reception", "NavAccessUsers", null, null),
        new("Sender lists", "Which sender addresses are allowed or blocked.", "Senders and content", "NavAccessSenders", null, null),
        new("Recipient lists", "Which recipient addresses are allowed or blocked.", "Senders and content", "NavAccessRecipients", null, null),
        new("Sender validation", "Check senders against the Microsoft 365 tenant.", "Senders and content", "NavAccessValidation", null, null),
        new("Sender routing", "Send through another mailbox for groups and public folders.", "Delivery", "NavAccessRouting", null, null),
        new("IP filtering", "Which client IP addresses may connect.", "IP filtering", "NavIpFiltering", null, null),
        new("Malware scan", "Scan attachments before a message is delivered.", "Malware scan", "NavMalwareScan", null, null),
        new("Message rules", "Change, redirect or reject messages that match conditions.", "Message rules", "NavMessageRules", null, null),
        new("Graph API", "The Entra app that delivers mail through Microsoft Graph.", "Graph API", "NavGraphApi", null, null),
        new("Mail queue", "Polling, retries, folders and archive.", "Mail queue", "NavQueue", null, null),
        new("Monitoring", "Health checks, logs, update check and telemetry.", "Monitoring", "NavMonitoring", null, null),
        new("Notifications", "Alerts, reports and non-delivery reports.", "Notifications", "NavNotifications", null, null),
        new("Backup & restore", "Configuration backups and restore.", "Backup & restore", "NavBackup", null, null),
        new("Metrics", "Charts and figures about mail and sessions.", "Metrics", "NavMetrics", null, null),
        new("Messages", "Every message with its status and history.", "Messages", "NavMessages", null, null),
        new("Logs", "The service log with filters.", "Logs", "NavLogs", null, null),
        new("About", "Version, updates, help and folders.", "About", "NavAbout", null, null),

        // Settings: one per SettingsCard.
        new("Allowed senders", "Addresses or whole domains (@contoso.com) that may send. While this list is empty, any address may be used as sender.", "Sender lists", "NavAccessSenders", typeof(AccessControlPage), "SendersGrid"),
        new("Blocked senders", "Addresses or domains that may never send, even when they are allowed above.", "Sender lists", "NavAccessSenders", typeof(AccessControlPage), "BlockedSendersGrid"),
        new("Allowed recipients", "Addresses or whole domains (@contoso.com) mail may go to. While this list is empty, mail may go to anyone.", "Recipient lists", "NavAccessRecipients", typeof(AccessControlPage), "RecipientsGrid"),
        new("Blocked recipients", "Addresses or domains mail may never go to, even when they are allowed above.", "Recipient lists", "NavAccessRecipients", typeof(AccessControlPage), "BlockedRecipientsGrid"),
        new("Validate senders against the Microsoft 365 tenant", "Rejects unknown sender addresses with 550 during the SMTP session instead of failing later. Needs the User.Read.All permission.", "Sender validation", "NavAccessValidation", typeof(AccessControlPage), "SenderValidationRecBadge"),
        new("Reject senders when validation is unavailable", "Off: while Microsoft 365 cannot be reached, senders are accepted unchecked and you are notified. On: they are rejected.", "Sender validation", "NavAccessValidation", typeof(AccessControlPage), "SvFailClosed"),
        new("Refresh interval (minutes)", "How often the whole tenant directory is synced again. New mailboxes are also found between syncs. 1 to 1440.", "Sender validation", "NavAccessValidation", typeof(AccessControlPage), "SvRefreshInterval"),
        new("Directory sync", "", "Sender validation", "NavAccessValidation", typeof(AccessControlPage), "SvSyncStatus"),
        new("Send as recipients that have no mailbox of their own", "Microsoft 365 only sends from real mailboxes. Other senders go out through a relay mailbox. Recipients still see their address.", "Sender routing", "NavAccessRouting", typeof(AccessControlPage), "SrEnabled"),
        new("Routes", "Send a sender or a whole domain through a mailbox of your choice. Works without a relay mailbox and is needed for public folders.", "Sender routing", "NavAccessRouting", typeof(AccessControlPage), "RoutesGrid"),
        new("Relay mailbox for all other senders", "Optional. Catches senders without a route, such as groups. Leave empty if routes cover all your senders.", "Sender routing", "NavAccessRouting", typeof(AccessControlPage), "SrRelayChip"),
        new("Relay mailbox", "An existing mailbox. A shared mailbox works, needs no licence and keeps no copy of relayed mail.", "Sender routing", "NavAccessRouting", typeof(AccessControlPage), "SrRelayMailbox"),
        new("Accept groups, public folders and mail users as senders", "", "Sender routing", "NavAccessRouting", typeof(AccessControlPage), "SrAcceptHint"),
        new("SendAs script", "An Exchange Online script that lets the relay mailbox send for the groups and folders it relays. Graph cannot set this permission.", "Sender routing", "NavAccessRouting", typeof(AccessControlPage), "SrGenerateScript"),
        new("Maximum message size (MB)", "Match your tenant's MaxSendSize (often 35 MB, at most 150 MB). When unsure, set it higher rather than lower.", "Listeners", "NavSmtpListeners", typeof(SmtpPage), "MaxSizeMb"),
        new("Maximum recipients per message", "Match your tenant's RecipientLimits (default 500). Set too low, mail is rejected that Microsoft 365 would accept.", "Listeners", "NavSmtpListeners", typeof(SmtpPage), "MaxRecipients"),
        new("Idle timeout (seconds)", "How long a connection may wait for the next command. Raise it if programs that connect early end with an idle timeout.", "Listeners", "NavSmtpListeners", typeof(SmtpPage), "IdleTimeoutSeconds"),
        new("Session timeout (seconds)", "Longest a whole session may take, upload included. Raise it for large attachments over slow lines.", "Listeners", "NavSmtpListeners", typeof(SmtpPage), "SessionTimeoutSeconds"),
        new("Simultaneous connections", "Most connections open at the same time, over all listeners. Further ones are asked to try again later. 0 means no limit.", "Listeners", "NavSmtpListeners", typeof(SmtpPage), "MaxConnections"),
        new("Simultaneous connections per address", "Most connections open at the same time from one IP address. Devices behind the same router count as one. 0 means no limit.", "Listeners", "NavSmtpListeners", typeof(SmtpPage), "MaxConnectionsPerIp"),
        new("Server name in the greeting", "Shown to clients in the SMTP greeting. Does not affect delivery.", "Listeners", "NavSmtpListeners", typeof(SmtpPage), "SmtpBanner"),
        new("Keep encrypted listeners closed", "On: listeners with TLS stay closed until a certificate is available. Off: they start unencrypted. Needs a service restart.", "Certificate", "NavSmtpCertificate", typeof(SmtpPage), "TlsFailClosed"),
        new("Allowed IP addresses", "Computers and networks that may send. While this list is empty, any address may connect.", "IP filtering", "NavIpFiltering", typeof(IpFilteringPage), "WhitelistGrid"),
        new("Blocked IP addresses", "Computers and networks whose mail is always rejected, even when they are allowed above.", "IP filtering", "NavIpFiltering", typeof(IpFilteringPage), "BlacklistGrid"),
        new("Failures before blocking", "Failed sign-ins or rejected senders from one address. 1 to 100.", "IP filtering", "NavIpFiltering", typeof(IpFilteringPage), "MaxFailures"),
        new("Counting window (minutes)", "The time the failures are counted in. 1 to 1440.", "IP filtering", "NavIpFiltering", typeof(IpFilteringPage), "WindowMinutes"),
        new("Block duration (minutes)", "How long all connections from the address are rejected. 1 to 1440.", "IP filtering", "NavIpFiltering", typeof(IpFilteringPage), "BlockMinutes"),
        new("Blocked right now", "", "IP filtering", "NavIpFiltering", typeof(IpFilteringPage), "BlockedAgeText"),
        new("Registered providers", "Antivirus products that registered with the Windows Antimalware Scan Interface (AMSI).", "Malware scan", "NavMalwareScan", typeof(MalwareScanPage), "ProviderCount"),
        new("Test scanner", "Scans the harmless antivirus test file with the values on this page. Nothing is sent or stored.", "Malware scan", "NavMalwareScan", typeof(MalwareScanPage), "TestScannerButton"),
        new("Scan mode", "Audit records detections and still delivers. Enforce rejects flagged mail.", "Malware scan", "NavMalwareScan", typeof(MalwareScanPage), "ScanMode"),
        new("Scan timeout (seconds)", "Time allowed per message. After that, the message is delivered unscanned. 1 to 600.", "Malware scan", "NavMalwareScan", typeof(MalwareScanPage), "TimeoutSeconds"),
        new("Maximum part size (KB)", "Larger parts are delivered unscanned. Keep it at or above the maximum message size.", "Malware scan", "NavMalwareScan", typeof(MalwareScanPage), "MaxScanKb"),
        new("Keep detection records (days)", "Only sender, subject, attachment name and hash are kept, never the message. 0 keeps them forever.", "Malware scan", "NavMalwareScan", typeof(MalwareScanPage), "RetentionDays"),
        new("Recent detections", "Messages the scanner flagged, newest first. Only their details are kept.", "Malware scan", "NavMalwareScan", typeof(MalwareScanPage), "DetectionHint"),
        new("Allowed attachments", "Exact files that are never flagged, identified by their SHA-256.", "Malware scan", "NavMalwareScan", typeof(MalwareScanPage), "HashGrid"),
        new("Bypass for SMTP users", "Signed-in SMTP users whose mail is not scanned.", "Malware scan", "NavMalwareScan", typeof(MalwareScanPage), "BypassUserPicker"),
        new("Bypass for client IP addresses", "Computers and networks whose mail is not scanned.", "Malware scan", "NavMalwareScan", typeof(MalwareScanPage), "BypassIpGrid"),
        new("Apply message rules", "Rules run from top to bottom on every incoming message, before it is queued.", "Message rules", "NavMessageRules", typeof(MessageRulesPage), "EnabledBox"),
        new("Body examined (KB)", "How much of the body conditions look at. A longer body is examined up to this point. 1 to 102400.", "Message rules", "NavMessageRules", typeof(MessageRulesPage), "MaxBodyScanKb"),
        new("Pattern time limit (milliseconds)", "How long a regular expression may run on one value. Longer counts as no match. 1 to 10000.", "Message rules", "NavMessageRules", typeof(MessageRulesPage), "RegexTimeoutMs"),
        new("Records of discarded messages", "A discarded message leaves no other trace: the sender was told it was accepted.", "Message rules", "NavMessageRules", typeof(MessageRulesPage), "DiscardRetentionDays"),
        new("Keep records (days)", "Separate from the malware scan setting, so it applies even with scanning off. 1 to 3650.", "Message rules", "NavMessageRules", typeof(MessageRulesPage), "DiscardRetentionDays"),
        new("Store the full message", "Keeps a copy of every discarded message, not just its record. Off by default.", "Message rules", "NavMessageRules", typeof(MessageRulesPage), "StoreDiscardedBox"),
        new("Automatic setup", "Sign in as an Entra administrator. GraphMailer creates the app, or completes an existing one.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "RunSetupButton"),
        new("Registration details", "The app, tenant and certificate in use.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "SetupInfoPanel"),
        new("App name", "Name of the app registration in Entra ID.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "InfoAppName"),
        new("Tenant ID", "Your Microsoft 365 organisation.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "InfoTenantId"),
        new("Client ID", "The app GraphMailer signs in as.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "InfoClientId"),
        new("Certificate", "Used to sign in instead of a client secret.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "InfoCertSubject"),
        new("Thumbprint", "Identifies the certificate in the computer store.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "InfoThumbprint"),
        new("Valid until", "Renew the certificate before this date.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "InfoValidUntil"),
        new("Send a test email", "Uses the settings on this page, including unsaved changes.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "TestFrom"),
        new("From", "A licensed mailbox in your tenant.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "TestFrom"),
        new("To", "Who receives the test email.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "TestTo"),
        new("Send now", "Sends one email with the settings above.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "TestSendButton"),
        new("Tenant, app and sign-in", "Only needed without the automatic setup, or to switch the sign-in method.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "ManualExpander"),
        new("Sign-in method", "A client secret, or a certificate from the computer store.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "AuthMethodBox"),
        new("Client secret", "App registrations › your app › Certificates & secrets. Stored encrypted.", "Graph API", "NavGraphApi", typeof(GraphApiPage), "ClientSecretBox"),
        new("Polling interval (seconds)", "New mail goes out at once. This is how often the queue folder is read again to find other changes. 1 to 1440.", "Mail queue", "NavQueue", typeof(MailQueuePage), "PollingInterval"),
        new("Retry schedule", "", "Mail queue", "NavQueue", typeof(MailQueuePage), "RetryScheduleText"),
        new("Fast retries (count)", "Quick retries after a temporary error, before the slower interval starts. Exchange uses 6. 0 to 20.", "Mail queue", "NavQueue", typeof(MailQueuePage), "TransientCount"),
        new("Wait between fast retries (seconds)", "Exchange uses 300 (5 minutes). 10 to 3600.", "Mail queue", "NavQueue", typeof(MailQueuePage), "TransientInterval"),
        new("Then retry every (seconds)", "Exchange uses 900 (15 minutes). 30 to 86400.", "Mail queue", "NavQueue", typeof(MailQueuePage), "SteadyInterval"),
        new("Give up after (hours)", "After this time the sender gets a non-delivery report and the message counts as failed. 0 gives up on the first error. 0 to 240.", "Mail queue", "NavQueue", typeof(MailQueuePage), "ExpirationHours"),
        new("Mail folder", "Holds the queue, sent and failed folders. Empty uses the default.", "Mail queue", "NavQueue", typeof(MailQueuePage), "QueueDir"),
        new("Queue", "Incoming mail waits here until it is delivered.", "Mail queue", "NavQueue", typeof(MailQueuePage), "QueueSubDir"),
        new("Sent", "Delivered mail, while archiving is on.", "Mail queue", "NavQueue", typeof(MailQueuePage), "SentDir"),
        new("Failed", "Mail that could not be delivered, kept for diagnosis.", "Mail queue", "NavQueue", typeof(MailQueuePage), "FailedDir"),
        new("Archive sent mail", "Keeps a copy of every delivered mail in the sent folder.", "Mail queue", "NavQueue", typeof(MailQueuePage), "ArchivingEnabled"),
        new("Keep sent mail (days)", "Archived mail older than this is deleted. 1 to 9125.", "Mail queue", "NavQueue", typeof(MailQueuePage), "RetentionDays"),
        new("Keep failed mail (days)", "Failed mail is kept for diagnosis, then deleted. 0 keeps it forever. Up to 9125.", "Mail queue", "NavQueue", typeof(MailQueuePage), "FailedRetentionDays"),
        new("Disk space reserve (MB)", "Below this much free space, new mail is refused for now and senders try again later. 0 turns it off. Up to 1048576.", "Mail queue", "NavQueue", typeof(MailQueuePage), "MinFreeDiskSpaceMb"),
        new("Check for updates", "Looks at the GitHub releases once a week. A newer version shows on the About page.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "UpdateCheckRecBadge"),
        new("Anonymous usage telemetry", "One anonymous report a day helps improve GraphMailer. Never addresses, IPs or message content.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "TelemetryRecBadge"),
        new("Last report", "When the service last sent the daily report.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "TelemetryStatusText"),
        new("Log level", "The lowest level written to the log files. Applies right away.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "LogLevel"),
        new("Log retention (days)", "Older log files are deleted at the daily rollover. 1 to 3650. Needs a service restart.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "LogRetentionDays"),
        new("Error log retention (days)", "The error log holds errors only, so it can be kept longer. 1 to 3650. Needs a service restart.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "ErrorLogRetentionDays"),
        new("Subject and recipients in the log", "Adds the subject and every recipient address to the log lines of received and delivered mail. Applies right away.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "LogMessageDetails"),
        new("Certificate expiry", "Watches the SMTP listener certificate and the Graph client certificate.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "CertMonitoringEnabled"),
        new("Check interval (hours)", "How often the certificates are checked. 1 to 168.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "CertCheckInterval"),
        new("Warning threshold (days)", "Warn when a certificate expires within this many days. 1 to 60.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "CertWarnDays"),
        new("Disk space", "Watches free space on the drive that holds the mail queue.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "DiskMonitoringEnabled"),
        new("Check interval (minutes)", "How often free space is measured. 1 to 1440.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "DiskCheckInterval"),
        new("Warning threshold (%)", "Warn when less space than this is free. 1 to 100.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "DiskWarnPct"),
        new("Port connectivity", "Connects to each SMTP listener port to check that it answers.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "PortMonitoringEnabled"),
        new("Outage threshold (minutes)", "Report a port only after it was unreachable this long, so a restart raises no alert. 1 to 1440.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "PortOutageThreshold"),
        new("Mail queue", "Checks that queue processing runs and that no mail waits too long.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "QueueMonitoringEnabled"),
        new("Maximum wait (minutes)", "Report mail that has waited in the queue longer than this. 5 to 10080.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "QueueMaxMessageAge"),
        new("Graph API", "Signs in to Microsoft 365 to check the credentials and the granted permissions.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "GraphMonitoringEnabled"),
        new("Mail statistics", "Records mail and performance figures for the Metrics page.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "MetricsEnabled"),
        new("Retention (days)", "Older records are deleted automatically. 1 to 3650.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "MetricsRetentionDays"),
        new("Cleanup interval (hours)", "How often old records are removed. 1 to 168.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "MetricsCleanupIntervalHours"),
        new("Performance samples", "Records memory, CPU and disk usage of the service.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "PerfMetricsEnabled"),
        new("Memory sample interval (seconds)", "How often memory use is recorded. 10 to 3600.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "PerfMemoryInterval"),
        new("CPU sample interval (seconds)", "How often CPU use is recorded. 10 to 3600.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "PerfCpuInterval"),
        new("Disk sample interval (seconds)", "How often disk use is recorded. 10 to 86400.", "Monitoring", "NavMonitoring", typeof(MonitoringPage), "PerfDiskInterval"),
        new("Sender address", "The mailbox notifications and reports are sent from. Graph needs Mail.Send for it.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifFrom"),
        new("Subject prefix", "Put in front of every subject. Useful for inbox rules.", "Notifications", "NavNotifications", typeof(NotificationsPage), "SubjectPrefix"),
        new("Admin recipients", "Receive alerts, copies of non-delivery reports and the periodic report.", "Notifications", "NavNotifications", typeof(NotificationsPage), "AdminNotificationsRecBadge"),
        new("Send admin notifications", "Off stops every alert below. Your choices are kept. Reports and non-delivery reports have their own switches.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifEnabled"),
        new("Events", "Which events send an alert.", "Notifications", "NavNotifications", typeof(NotificationsPage), "AllEventsLabel"),
        new("IP address blocked", "An address was blocked after too many failed sign-ins.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifIpBlocked"),
        new("Delivery failed", "A message could not be delivered after all retries.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifDeliveryFailed"),
        new("Listener certificate expiring", "The TLS certificate of the SMTP ports nears its end date.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifCertExpiring"),
        new("Listener certificate expired", "The TLS certificate of the SMTP ports has expired.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifCertExpired"),
        new("Graph certificate expiring", "Last warning before sign-in to Microsoft 365 stops working.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifGraphCertExpiring"),
        new("Low disk space", "Free space on the data drive is below the warning threshold.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifDiskSpace"),
        new("Graph API unreachable", "Microsoft 365 could not be reached.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifGraphDown"),
        new("SMTP port not reachable", "A listener port stopped accepting connections.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifPortDown"),
        new("Mail queue not moving", "Queue processing stopped, or mail has waited longer than the limit on the Monitoring page.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifQueueStalled"),
        new("Service started or stopped", "Every start and stop of the GraphMailer service.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifServiceStartStop"),
        new("Backup result", "Success or failure of each scheduled configuration backup.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifBackup"),
        new("New version available", "One email per new version. Needs the update check on the Monitoring page.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifUpdateAvailable"),
        new("Malware detected", "Several detections come as one email. Includes detections in Audit mode, which are delivered.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifMalwareDetected"),
        new("Malware scans failing", "The affected messages are delivered unscanned.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifMalwareScanFailure"),
        new("Secrets cannot be read", "A stored password or secret no longer decrypts, for example after a restore on another server.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NotifConfigDecryption"),
        new("Reminders and all-clear", "How lasting problems such as low disk space are reported again and when they end.", "Notifications", "NavNotifications", typeof(NotificationsPage), "RenotifyMinutes"),
        new("Reminder interval (minutes)", "While a problem lasts. 0 reports it only once.", "Notifications", "NavNotifications", typeof(NotificationsPage), "RenotifyMinutes"),
        new("All-clear notification", "An email when a reported problem is resolved.", "Notifications", "NavNotifications", typeof(NotificationsPage), "SendRecoveryNotification"),
        new("Non-delivery reports", "Tell the sender when Microsoft 365 rejects a message for good.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NdrEnabled"),
        new("Send to the original sender", "The usual non-delivery report, from the sender address above.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NdrNotifySender"),
        new("Send a copy to the admin recipients", "Useful to spot devices with wrong addresses.", "Notifications", "NavNotifications", typeof(NotificationsPage), "NdrNotifyAdminHint"),
        new("Periodic report", "Health, statistics, queue and recent failures as an HTML email to the admin recipients.", "Notifications", "NavNotifications", typeof(NotificationsPage), "ReportEnabled"),
        new("Frequency", "How often the report is sent.", "Notifications", "NavNotifications", typeof(NotificationsPage), "ReportFrequencyBox"),
        new("Day of the week", "Only used for weekly reports.", "Notifications", "NavNotifications", typeof(NotificationsPage), "ReportDayOfWeekLabel"),
        new("Day of the month", "1 to 28, so the day exists in every month.", "Notifications", "NavNotifications", typeof(NotificationsPage), "ReportDayOfMonthLabel"),
        new("Time of day", "24-hour clock, local time of the server.", "Notifications", "NavNotifications", typeof(NotificationsPage), "ReportHourBox"),
        new("Back up automatically", "An encrypted copy of the configuration, secrets included. It can be restored on any server.", "Backup & restore", "NavBackup", typeof(BackupPage), "EnabledToggle"),
        new("Frequency", "How often a backup is made.", "Backup & restore", "NavBackup", typeof(BackupPage), "FrequencyBox"),
        new("Day of the week", "Only used for weekly backups.", "Backup & restore", "NavBackup", typeof(BackupPage), "DayOfWeekLabel"),
        new("Time of day", "24-hour clock, local time of the server.", "Backup & restore", "NavBackup", typeof(BackupPage), "HourBox"),
        new("Number of backups to keep", "Older backups are deleted. 1 to 365.", "Backup & restore", "NavBackup", typeof(BackupPage), "MaxBackupsBox"),
        new("Folder", "Default: %ProgramData%\\GraphMailer\\backups.", "Backup & restore", "NavBackup", typeof(BackupPage), "DirectoryBox"),
        new("Password", "At least 8 characters.", "Backup & restore", "NavBackup", typeof(BackupPage), "PasswordBoxCtl"),
        new("Confirm password", "Type it again to rule out typos.", "Backup & restore", "NavBackup", typeof(BackupPage), "PasswordConfirmCtl"),
        new("Email each scheduled backup", "To these recipients, from the sender address on the Notifications page.", "Backup & restore", "NavBackup", typeof(BackupPage), "EmailEnabledToggle"),
        new("Create a backup", "Written to the folder above, encrypted with the backup password.", "Backup & restore", "NavBackup", typeof(BackupPage), "CreateNowButton"),
        new("Restore from a file", "Replaces the current configuration. Restart the service afterwards.", "Backup & restore", "NavBackup", typeof(BackupPage), "RestoreButton"),
        new("GraphMailer", "Relays SMTP mail to Microsoft 365 through Microsoft Graph.", "About", "NavAbout", typeof(AboutPage), "UpdInstalledVersion"),
        new("Software update", "", "About", "NavAbout", typeof(AboutPage), "UpdDetail"),
        new("Configuration", "", "About", "NavAbout", typeof(AboutPage), "DirConfig"),
        new("Logs", "", "About", "NavAbout", typeof(AboutPage), "DirLogs"),
        new("Mail", "", "About", "NavAbout", typeof(AboutPage), "DirMail"),
        new("Data and backups", "", "About", "NavAbout", typeof(AboutPage), "DirData"),
        new("Third-party software", "Libraries and icons GraphMailer is built on, with their licences.", "About", "NavAbout", typeof(AboutPage), "ThirdParty"),
    ];

    /// <summary>
    /// Entries matching every word of <paramref name="query"/>, best first: a title that starts
    /// with the query, then titles containing all words, then matches in the description or page.
    /// </summary>
    internal static IReadOnlyList<SettingEntry> Search(string query, int max = 8)
    {
        var q = query.Trim();
        if (q.Length == 0) return [];
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        return All
            .Select(e => (Entry: e, Score: Score(e, q, words)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Entry.Anchor is null ? 0 : 1)   // the page before its settings
            .ThenBy(x => x.Entry.Title.Length)
            .Take(max)
            .Select(x => x.Entry)
            .ToList();
    }

    private static int Score(SettingEntry e, string query, string[] words)
    {
        static bool Has(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);

        if (e.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 4;
        if (words.All(w => Has(e.Title, w))) return 3;
        if (words.All(w => Has(e.Title, w) || Has(e.PageTitle, w))) return 2;
        if (words.All(w => Has(e.Title, w) || Has(e.PageTitle, w) || Has(e.Description, w))) return 1;
        return 0;
    }
}
