using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;

namespace GraphMailer.Service.Infrastructure.Config;

/// <summary>
/// Versioned, forward-only migration of <c>graphmailer.json</c>. The file carries a top-level
/// <c>"SchemaVersion"</c>; an upgraded binary migrates an older file up to <see cref="Current"/>
/// (rename / move / drop keys) before it is read. Migrations operate on the raw JSON structure
/// only and leave encrypted <c>ENC[…]</c> values alone, with one exception: v16 replaces the
/// SMTP users' encrypted passwords by hashes and needs the key ring for that.
///
/// To add a schema change: bump <see cref="Current"/>, add a <c>MigrateToN</c> step + its call
/// in <see cref="Migrate"/>, and add tests. Never change the config shape silently.
/// </summary>
internal static class ConfigSchema
{
    /// <summary>Config schema version understood by this build.</summary>
    internal const int Current = 18;

    internal const string VersionKey = "SchemaVersion";

    /// <summary>On-disk schema version; <c>0</c> when the marker is absent (pre-versioning files).</summary>
    internal static int ReadVersion(JsonObject root)
        => root[VersionKey] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;

    /// <summary>
    /// Migrates <paramref name="root"/> in place up to <see cref="Current"/> and stamps the version.
    /// Returns <see langword="true"/> when the file content changed. No-op when already at (or above)
    /// the current version — callers detect "newer than this build" via <see cref="ReadVersion"/>.
    /// </summary>
    /// <param name="protector">
    /// The configuration's data protector. Only v16 uses it; without one, encrypted SMTP
    /// passwords stay as they are and are converted the next time the configuration is saved.
    /// </param>
    internal static bool Migrate(JsonObject root, IDataProtector? protector = null)
    {
        var from = ReadVersion(root);
        if (from >= Current) return false;

        if (from < 1) MigrateTo1(root);
        if (from < 2) MigrateTo2(root);
        if (from < 3) MigrateTo3(root);
        if (from < 4) MigrateTo4(root);
        if (from < 5) MigrateTo5(root);
        if (from < 6) MigrateTo6(root);
        if (from < 7) MigrateTo7(root);
        if (from < 8) MigrateTo8(root);
        if (from < 9) MigrateTo9(root);
        if (from < 10) MigrateTo10(root);
        if (from < 11) MigrateTo11(root);
        if (from < 12) MigrateTo12(root);
        if (from < 13) MigrateTo13(root);
        if (from < 14) MigrateTo14(root);
        if (from < 15) MigrateTo15(root);
        if (from < 16) MigrateTo16(root, protector);
        if (from < 17) MigrateTo17(root);
        if (from < 18) MigrateTo18(root);
        // if (from < 19) MigrateTo19(root);   // future steps go here, in order

        root[VersionKey] = Current;
        return true;
    }

    /// <summary>
    /// v0 → v1: the mail-queue retry policy changed from a count-based exponential model
    /// (<c>MaxRetries</c> / <c>RetryDelaySeconds</c>) to a time-based one. Remove the obsolete keys
    /// so the file matches the current shape; the new keys fall back to their defaults.
    /// </summary>
    private static void MigrateTo1(JsonObject root)
    {
        if (root["MailQueue"] is not JsonObject mq) return;
        mq.Remove("MaxRetries");
        mq.Remove("RetryDelaySeconds");
    }

    /// <summary>
    /// v1 → v2: additive only — <c>Certificate.FailClosed</c> (bool, default false) and
    /// <c>MailQueue.FailedEmailRetentionDays</c> (int, default 60) were introduced.
    /// Older files without the keys are already valid (the option binder falls back to
    /// the defaults), so there is nothing to transform; the version bump records which
    /// shape wrote the file.
    /// </summary>
    private static void MigrateTo2(JsonObject root)
    {
        // Intentionally empty: purely additive schema change.
        _ = root;
    }

    /// <summary>
    /// v2 → v3: additive only — <c>UpdateCheck.Enabled</c> (bool, default false) and
    /// <c>AdminNotifications.NotificationTypes.UpdateAvailable.Enabled</c> (bool, default
    /// false) were introduced for the opt-in weekly GitHub release check. Older files
    /// without the keys are already valid (the option binder falls back to the defaults),
    /// so there is nothing to transform; the version bump records which shape wrote the file.
    /// </summary>
    private static void MigrateTo3(JsonObject root)
    {
        // Intentionally empty: purely additive schema change.
        _ = root;
    }

    /// <summary>
    /// v3 → v4: additive only — <c>Telemetry.Enabled</c> (bool, default false) was introduced
    /// for the opt-in anonymous usage telemetry. Older files without the key are already valid
    /// (the option binder falls back to the default), so there is nothing to transform; the
    /// version bump records which shape wrote the file.
    /// </summary>
    private static void MigrateTo4(JsonObject root)
    {
        // Intentionally empty: purely additive schema change.
        _ = root;
    }

    /// <summary>
    /// v4 → v5: additive only — <c>Recommendations.Dismissed</c> (string array, default empty) was
    /// introduced so operators can permanently hide individual recommendation hints in the ConfigTool
    /// and in the periodic report. Older files without the key are already valid (the option binder
    /// falls back to an empty list, i.e. nothing is hidden), so there is nothing to transform; the
    /// version bump records which shape wrote the file.
    /// </summary>
    private static void MigrateTo5(JsonObject root)
    {
        // Intentionally empty: purely additive schema change.
        _ = root;
    }

    /// <summary>
    /// v5 → v6: <c>AdminNotifications.Enabled</c> becomes an authoritative setting instead of a value
    /// the ConfigTool derived from the recipient count on every save. The key already existed and
    /// already carried that derived value, so the only work is materialising it for files that never
    /// had it written (hand-edited configs): absent → <c>true</c> when recipients are configured.
    /// Without this an operator who adds a master switch to an existing install would find
    /// notifications silently off after the upgrade.
    /// </summary>
    private static void MigrateTo6(JsonObject root)
    {
        if (root["AdminNotifications"] is not JsonObject notifications) return;
        if (notifications["Enabled"] is not null) return;

        var recipients = notifications["RecipientAddresses"] as JsonArray;
        notifications["Enabled"] = recipients is { Count: > 0 };
    }

    /// <summary>
    /// v6 → v7: additive only — <c>AdminNotifications.NotificationTypes.GraphCertificateExpiringWarning</c>
    /// (bool, default true) was introduced for the advance warning before the Graph client certificate
    /// expires. Older files without the key are already valid (the option binder falls back to the
    /// default, i.e. the warning is on), so there is nothing to transform; the version bump records
    /// which shape wrote the file.
    /// </summary>
    private static void MigrateTo7(JsonObject root)
    {
        // Intentionally empty: purely additive schema change.
        _ = root;
    }

    /// <summary>
    /// v7 → v8: <c>Smtp.MaxRecipients</c> (int, default 500) was introduced so the envelope
    /// recipient ceiling can follow the sender mailbox's Exchange Online <c>RecipientLimits</c>
    /// instead of a hard-coded 500. Older files without the key fall back to that same default,
    /// so nothing has to be transformed for the additive part.
    ///
    /// The one real fix: <c>Smtp.MaxSizeBytes = 0</c> used to be documented as "no limit", but
    /// <c>SmtpOptionsValidator</c> rejects it and the SMTP listeners never start. Such a file can
    /// only have been written by an older ConfigTool, and it leaves the service dead on every
    /// boot — so 0 is lifted to the 150 MB Exchange Online ceiling, the closest working reading
    /// of "no limit".
    /// </summary>
    private static void MigrateTo8(JsonObject root)
    {
        if (root["Smtp"] is not JsonObject smtp) return;
        if (smtp["MaxSizeBytes"] is not JsonValue v) return;
        if (!v.TryGetValue<long>(out var bytes) || bytes > 0) return;

        smtp["MaxSizeBytes"] = 150L * 1024 * 1024;
    }

    /// <summary>
    /// v8 → v9: the repeat cadence of state-based alerts (disk space, certificates, ports, Graph
    /// connectivity and permissions) becomes uniform and configurable via the new global
    /// <c>AdminNotifications.RenotifyMinutes</c> (default 1440) and
    /// <c>AdminNotifications.SendRecoveryNotification</c> (default true). Both fall back to their
    /// defaults, so the additive part needs no transformation.
    ///
    /// The clean-up: four notification-type keys are removed.
    /// <list type="bullet">
    ///   <item><c>QueueProcessorFailure</c> and <c>PortMonitoringSustainedOutage</c> never had a
    ///   caller — they were switches for notifications that do not exist.</item>
    ///   <item><c>PortMonitoringRecovery</c> and <c>GraphApiConnectivityRestored</c> are superseded
    ///   by the global <c>SendRecoveryNotification</c>, which now covers every monitor instead of
    ///   just these two. An explicit <c>false</c> on either is carried over to the global switch so
    ///   an operator who silenced recovery mails stays silenced; the ConfigTool never exposed them,
    ///   so in practice only hand-edited files can carry a value at all.</item>
    /// </list>
    /// </summary>
    private static void MigrateTo9(JsonObject root)
    {
        // Independent of the AdminNotifications section below — a file can carry one without the other.
        if (root["PortMonitoring"] is JsonObject port)
            port.Remove("AlertCooldownMinutes");

        if (root["AdminNotifications"] is not JsonObject notifications) return;
        if (notifications["NotificationTypes"] is not JsonObject types) return;

        if (notifications["SendRecoveryNotification"] is null
            && (IsExplicitlyDisabled(types, "PortMonitoringRecovery")
                || IsExplicitlyDisabled(types, "GraphApiConnectivityRestored")))
        {
            notifications["SendRecoveryNotification"] = false;
        }

        types.Remove("QueueProcessorFailure");
        types.Remove("PortMonitoringSustainedOutage");
        types.Remove("PortMonitoringRecovery");
        types.Remove("GraphApiConnectivityRestored");
    }

    /// <summary>
    /// v9 → v10: additive only — the <c>MalwareScan</c> section (AMSI-based scanning of incoming
    /// messages) and the <c>MalwareDetected</c> / <c>MalwareScanFailure</c> notification types
    /// were introduced. Older files without the keys are already valid: the option binder falls
    /// back to the defaults, and <c>MalwareScan.Mode</c> defaults to <c>Audit</c>, so an upgraded
    /// installation starts observing rather than rejecting. Deliberately no key is written here —
    /// materialising Enforce (or any mode) into an existing file would be a policy decision the
    /// operator never made. The version bump records which shape wrote the file.
    /// </summary>
    private static void MigrateTo10(JsonObject root)
    {
        // Intentionally empty: purely additive schema change.
        _ = root;
    }

    /// <summary>
    /// v10 → v11: additive only — the <c>MessageRules</c> section (ordered rules that manipulate
    /// or refuse incoming mail) was introduced. Older files without the key are already valid:
    /// the option binder falls back to the defaults, and <c>MessageRules.Enabled</c> defaults to
    /// <c>false</c>, so an upgraded installation relays exactly as it did before. Deliberately no
    /// key is written here — materialising the section into an existing file would suggest a
    /// policy the operator never configured. The version bump records which shape wrote the file.
    /// </summary>
    private static void MigrateTo11(JsonObject root)
    {
        // Intentionally empty: purely additive schema change.
        _ = root;
    }

    /// <summary>
    /// v11 → v12: adds the <c>SenderRouting</c> section (sending as distribution groups,
    /// mail-enabled public folders and mail users through a relay mailbox) plus the two new
    /// <c>SenderValidation</c> flags. Purely additive — every new key defaults to the previous
    /// behaviour, so an existing installation keeps working unchanged until the operator opts in.
    /// </summary>
    private static void MigrateTo12(JsonObject root)
    {
        // Intentionally empty: purely additive schema change.
        _ = root;
    }

    /// <summary>
    /// v12 → v13: additive only — the <c>LogFiles</c> section (<c>RetentionDays</c>, default 7, and
    /// <c>ErrorRetentionDays</c>, default 30) makes the log file retention configurable in days.
    /// Older files without the section are already valid: the defaults match the fixed retention of
    /// earlier versions (7 and 30 files, one per day), so nothing is transformed; the version bump
    /// records which shape wrote the file.
    /// </summary>
    private static void MigrateTo13(JsonObject root)
    {
        // Intentionally empty: purely additive schema change.
        _ = root;
    }

    /// <summary>
    /// v13 → v14: additive only — <c>Smtp.IdleTimeoutSeconds</c> (default 300) and
    /// <c>Smtp.SessionTimeoutSeconds</c> (default 600) make the SMTP timeouts configurable.
    /// Older files without the keys are already valid: the options binder falls back to the
    /// defaults. The idle default equals the SmtpServer library's built-in five minutes; the
    /// session default deliberately replaces the library's two minutes, which ended slow clients
    /// mid-session. Nothing is written; the version bump records which shape wrote the file.
    /// </summary>
    private static void MigrateTo14(JsonObject root)
    {
        // Intentionally empty: purely additive schema change.
        _ = root;
    }

    /// <summary>
    /// v14 → v15 (1.8.0). Three additions, written so that an upgraded installation accepts and
    /// delivers mail exactly as before:
    /// <list type="bullet">
    /// <item><c>Servers[].RequireTls</c> — "STARTTLS required" becomes a setting of its own.
    /// Before, the ConfigTool showed "STARTTLS (required)" for a STARTTLS listener whose sign-in
    /// was required, and nothing enforced the encryption itself. Exactly those listeners get
    /// <c>true</c>: a client there already had to use TLS, because the sign-in it needs is only
    /// offered on an encrypted connection. Every other listener gets <c>false</c> and behaves as
    /// it did.</item>
    /// <item><c>Users[].CaptureExpiresAt</c> — "capture the next password" gets an end. A capture
    /// that is switched on at the time of the upgrade stays open for another 24 hours.</item>
    /// <item><c>Smtp.MaxConnections</c> / <c>Smtp.MaxConnectionsPerIp</c> — additive, the defaults
    /// (200 / 50) apply.</item>
    /// </list>
    /// </summary>
    private static void MigrateTo15(JsonObject root)
    {
        if (root["Servers"] is JsonArray servers)
        {
            foreach (var item in servers)
            {
                if (item is not JsonObject server || server["RequireTls"] is not null)
                    continue;

                var startTls = string.Equals(ReadString(server, "Mode"), "StartTls", StringComparison.OrdinalIgnoreCase);
                var authRequired =
                    string.Equals(ReadString(server, "AuthMode"), "Required", StringComparison.OrdinalIgnoreCase)
                    || (server["AuthRequired"] is JsonValue flag && flag.TryGetValue<bool>(out var required) && required);
                server["RequireTls"] = startTls && authRequired;
            }
        }

        if (root["Users"] is JsonArray users)
        {
            var expires = DateTimeOffset.UtcNow + Security.PasswordCapturePolicy.UpgradeGrace;
            foreach (var item in users)
            {
                if (item is not JsonObject user || user["CaptureExpiresAt"] is not null)
                    continue;
                if (user["CaptureNextPassword"] is JsonValue flag && flag.TryGetValue<bool>(out var capture) && capture)
                    user["CaptureExpiresAt"] = expires.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            }
        }
    }

    private static string? ReadString(JsonObject o, string key)
        => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>
    /// v16 → v17: additive only — <c>MailQueue.MinFreeDiskSpaceMb</c> (int, default 1024), the
    /// <c>QueueMonitoring</c> section (<c>Enabled</c> true, <c>CheckIntervalMinutes</c> 5,
    /// <c>MaxMessageAgeMinutes</c> 60) and
    /// <c>AdminNotifications.NotificationTypes.QueueStalled.Enabled</c> (bool, default true) were
    /// introduced. Older files without the keys are already valid (the option binder falls back to
    /// the defaults), so there is nothing to transform; the version bump records which shape wrote
    /// the file.
    /// </summary>
    private static void MigrateTo17(JsonObject root)
    {
        // Intentionally empty: purely additive schema change.
        _ = root;
    }

    /// <summary>
    /// v17 → v18: <c>LogFiles.MessageDetails</c> (bool) was introduced. It decides whether the
    /// <c>Queued</c> and <c>Delivered</c> log lines carry the subject and every recipient address.
    /// A new installation starts without them (default false); an existing file always logged them,
    /// so the step sets the switch to true and the log of an updated installation stays as it was.
    /// A value already in the file (written by hand) is kept.
    /// </summary>
    private static void MigrateTo18(JsonObject root)
    {
        if (root["LogFiles"] is not JsonObject files)
            root["LogFiles"] = files = new JsonObject();
        files["MessageDetails"] ??= true;
    }

    /// <summary>
    /// v15 → v16: SMTP user passwords are stored as a salted hash
    /// (<see cref="Security.PasswordHash"/>) instead of <c>ENC[…]</c>. Each stored password is
    /// decrypted once and replaced by its hash, so every device keeps signing in with the password
    /// it has and nobody has to enter one again.
    /// <para>
    /// A value that cannot be decrypted (key ring from another machine) is left as it is: it did
    /// not work before either, and the ConfigTool keeps flagging it. A password typed into the
    /// file by hand is hashed as well. The backup the migrator takes beforehand still holds the
    /// encrypted values; it is the way back to an older version, which cannot read hashes.
    /// </para>
    /// </summary>
    private static void MigrateTo16(JsonObject root, IDataProtector? protector)
    {
        if (root["Users"] is not JsonArray users) return;

        foreach (var item in users)
        {
            if (item is not JsonObject user) continue;
            var stored = ReadString(user, "Password");
            if (string.IsNullOrEmpty(stored) || Security.PasswordHash.IsHash(stored))
                continue;

            string? password;
            if (stored.StartsWith("ENC[", StringComparison.Ordinal) && stored.EndsWith(']'))
            {
                if (protector is null) continue;
                try
                {
                    password = protector.Unprotect(stored[4..^1]);
                }
                catch (System.Security.Cryptography.CryptographicException)
                {
                    continue;
                }
            }
            else
            {
                password = stored;
            }

            if (!string.IsNullOrEmpty(password))
                user["Password"] = Security.PasswordHash.Create(password);
        }
    }

    private static bool IsExplicitlyDisabled(JsonObject types, string key)
        => (types[key] as JsonObject)?["Enabled"] is JsonValue v
           && v.TryGetValue<bool>(out var enabled)
           && !enabled;
}

/// <summary>Outcome of a <see cref="ConfigMigrator.MigrateFile"/> call.</summary>
internal readonly record struct ConfigMigrationResult(
    bool Migrated, int From, int To, string? BackupPath, bool Incompatible);

/// <summary>
/// Applies <see cref="ConfigSchema"/> migrations to <c>graphmailer.json</c> on disk: backs up the
/// original (timestamped copy under <c>config\backups\</c>), migrates, and writes it back atomically.
/// Safe to call on every startup — a no-op when the file is already current.
/// </summary>
internal static class ConfigMigrator
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    /// <summary>How many schema-migration backups are kept in config\backups\.</summary>
    private const int MaxMigrationBackups = 10;

    /// <summary>
    /// Detects a syntactically corrupt <c>graphmailer.json</c> and moves it aside
    /// (<c>graphmailer.json.corrupt-&lt;timestamp&gt;</c>) so the service can start with
    /// built-in defaults instead of failing at configuration load on every start —
    /// a truncated hand-edit would otherwise keep the service down after each reboot.
    /// Returns the quarantine path, or null when the file is absent or parseable.
    /// </summary>
    public static string? QuarantineIfCorrupt(string path)
    {
        if (!File.Exists(path)) return null;

        try
        {
            _ = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject
                ?? throw new JsonException("Root element is not a JSON object");
            return null;
        }
        catch (JsonException)
        {
            var quarantine = $"{path}.corrupt-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
            try
            {
                File.Move(path, quarantine, overwrite: true);
                return quarantine;
            }
            catch
            {
                return null;   // cannot move — startup will fail at config load as before
            }
        }
    }

    /// <summary>Migrates the file if its schema version is below <see cref="ConfigSchema.Current"/>.</summary>
    /// <param name="protector">The configuration's data protector, see <see cref="ConfigSchema.Migrate"/>.</param>
    public static ConfigMigrationResult MigrateFile(string path, ILogger? logger = null, IDataProtector? protector = null)
    {
        if (!File.Exists(path))
            return new(false, ConfigSchema.Current, ConfigSchema.Current, null, false);

        JsonObject root;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) is not JsonObject obj)
                return new(false, 0, ConfigSchema.Current, null, false); // not a JSON object — leave it; ConfigService surfaces the error
            root = obj;
        }
        catch (JsonException)
        {
            return new(false, 0, ConfigSchema.Current, null, false); // invalid JSON — don't touch it
        }

        var from = ConfigSchema.ReadVersion(root);

        if (from > ConfigSchema.Current)
        {
            logger?.LogError(
                "[Config] graphmailer.json schema v{Found} is newer than this build (v{Supported}). " +
                "The file is used as-is; settings added by a newer version are ignored. Upgrade the application.",
                from, ConfigSchema.Current);
            return new(false, from, ConfigSchema.Current, null, Incompatible: true);
        }

        if (from == ConfigSchema.Current)
            return new(false, from, ConfigSchema.Current, null, false);

        // Back up the original before rewriting it.
        string backup;
        try
        {
            var dir = Path.Combine(Path.GetDirectoryName(path) ?? ".", "backups");
            Directory.CreateDirectory(dir);
            backup = Path.Combine(dir, $"{Path.GetFileName(path)}.v{from}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.bak");
            File.Copy(path, backup, overwrite: true);
            PruneMigrationBackups(dir);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "[Config] Could not back up graphmailer.json before migration — aborting migration");
            return new(false, from, ConfigSchema.Current, null, false);
        }

        ConfigSchema.Migrate(root, protector);

        AtomicFile.WriteAllText(path, root.ToJsonString(WriteOptions), Encoding.UTF8);

        logger?.LogInformation(
            "[Config] Migrated graphmailer.json schema v{From} → v{To} (backup: {Backup})",
            from, ConfigSchema.Current, backup);

        return new(true, from, ConfigSchema.Current, backup, false);
    }

    /// <summary>Keeps only the newest <see cref="MaxMigrationBackups"/> .bak files — migration backups must not accumulate forever.</summary>
    internal static void PruneMigrationBackups(string dir)
    {
        try
        {
            foreach (var old in Directory.GetFiles(dir, "*.bak")
                         .OrderByDescending(File.GetCreationTimeUtc)
                         .Skip(MaxMigrationBackups))
                File.Delete(old);
        }
        catch
        {
            // best-effort — a failed prune must never block a migration
        }
    }
}
