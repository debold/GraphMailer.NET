using GraphMailer.Service.Infrastructure.Config;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Fingerprint of the settings the service reads only at start. The ConfigTool compares the
/// fingerprint of the saved file with the one the running service started with and shows the
/// restart badge when they differ. Every setting that needs a restart belongs in here; every
/// other one must stay out, or the badge asks for restarts nobody needs.
///
/// The log level is deliberately absent: graphmailer.json is loaded with reloadOnChange and
/// Serilog.Settings.Configuration hot-swaps the minimum level.
/// </summary>
internal static class RestartSnapshot
{
    internal static string Of(ConfigDocument doc) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            doc.Smtp.Banner,
            doc.Smtp.MaxSizeBytes,
            // The SMTP timeouts are applied when the listeners are built at service startup.
            doc.Smtp.IdleTimeoutSeconds,
            doc.Smtp.SessionTimeoutSeconds,
            doc.Certificate.StoreLocation,
            doc.Certificate.StoreName,
            doc.Certificate.SubjectName,
            doc.Certificate.Issuer,
            doc.Certificate.FailClosed,
            doc.MailQueue.MailDir,
            doc.MailQueue.PollingIntervalSeconds,
            // The log file sinks are built once at service startup.
            doc.Logging.RetentionDays,
            doc.Logging.ErrorRetentionDays,
            Servers = doc.Servers
                .Select(e => new { e.Enabled, e.Port, e.Mode, e.AuthMode, e.Name })
                .OrderBy(e => e.Port).ThenBy(e => e.Name)
                .ToArray(),
        });
}
