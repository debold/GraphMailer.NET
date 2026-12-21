using System.Text.Json;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GraphMailer.Service.Services;

/// <summary>
/// Housekeeping of the mail folders, run by <see cref="QueueProcessor"/> at start and then
/// hourly: retention of <c>sent\</c> and <c>failed\</c>, and orphaned or abandoned files in
/// <c>queue\</c>. Separate from delivery so neither has to be read to understand the other.
/// </summary>
internal sealed class QueueRetention(
    IOptionsMonitor<MailQueueOptions> options, string queuePath, string sentPath, string failedPath, ILogger logger)
{
    private readonly IOptionsMonitor<MailQueueOptions> _options = options;
    private readonly string _queuePath = queuePath;
    private readonly string _sentPath = sentPath;
    private readonly string _failedPath = failedPath;
    private readonly ILogger _logger = logger;

    /// <summary>
    /// Deletes file pairs from mail/sent/ that have exceeded the configured retention period.
    /// Runs on startup and then every hour. No-op when ArchiveSentEmails is false.
    /// </summary>
    internal Task CleanupSentEmailsAsync(CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!opts.ArchiveSentEmails) return Task.CompletedTask;

        var cutoff = DateTime.UtcNow.AddDays(-opts.SentEmailRetentionDays);
        var deleted = 0;

        foreach (var metaPath in Directory.GetFiles(_sentPath, "*.meta.json"))
        {
            if (ct.IsCancellationRequested) break;

            if (File.GetLastWriteTimeUtc(metaPath) < cutoff)
            {
                var messageId = Path.GetFileNameWithoutExtension(metaPath).Replace(".meta", string.Empty);
                var emlPath = Path.Combine(_sentPath, $"{messageId}.eml");

                File.Delete(metaPath);
                if (File.Exists(emlPath)) File.Delete(emlPath);

                _logger.LogDebug("[QueueProcessor] Retention: deleted {MessageId} from sent/", messageId);
                deleted++;
            }
        }

        if (deleted > 0)
            _logger.LogInformation(
                "[QueueProcessor] Retention cleanup: deleted {Count} sent email(s) older than {Days} day(s)",
                deleted, opts.SentEmailRetentionDays);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Deletes file pairs from mail/failed/ that have exceeded FailedEmailRetentionDays.
    /// 0 disables the cleanup (keep forever). Runs on startup and then hourly —
    /// without it, permanently failed mail accumulates unbounded.
    /// </summary>
    internal void CleanupFailedEmails(CancellationToken ct = default)
    {
        var retentionDays = _options.CurrentValue.FailedEmailRetentionDays;
        if (retentionDays <= 0) return;

        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        var deleted = 0;

        foreach (var metaPath in Directory.GetFiles(_failedPath, "*.meta.json"))
        {
            if (ct.IsCancellationRequested) break;

            if (File.GetLastWriteTimeUtc(metaPath) < cutoff)
            {
                var messageId = Path.GetFileNameWithoutExtension(metaPath).Replace(".meta", string.Empty);
                var emlPath = Path.Combine(_failedPath, $"{messageId}.eml");

                File.Delete(metaPath);
                if (File.Exists(emlPath)) File.Delete(emlPath);

                _logger.LogDebug("[QueueProcessor] Retention: deleted {MessageId} from failed/", messageId);
                deleted++;
            }
        }

        if (deleted > 0)
            _logger.LogInformation(
                "[QueueProcessor] Retention cleanup: deleted {Count} failed email(s) older than {Days} day(s)",
                deleted, retentionDays);
    }

    /// <summary>
    /// Runs at startup and then hourly. Moves any .eml file that has no matching .meta.json
    /// to mail/failed/ so it does not silently accumulate in the queue directory.
    /// This can happen if the service crashed between writing the .eml and the .meta.json.
    /// </summary>
    internal async Task CleanupOrphanedEmlsAsync(CancellationToken ct = default)
    {
        // Grace period: the queue writer renames the .eml before the .meta.json, so a
        // scan running exactly between the two renames would see a healthy message as
        // an orphan. Anything younger than this is left for the next pass (the cleanup
        // now runs hourly, no longer only at startup).
        var graceCutoff = DateTime.UtcNow.AddMinutes(-5);

        // Temporary files of a write that never finished (crash, power loss). Their names are
        // random, so nothing would ever overwrite them — remove the ones clearly abandoned.
        var staleTempCutoff = DateTime.UtcNow.AddDays(-1);
        foreach (var tempPath in Directory.GetFiles(_queuePath, "*" + AtomicFile.TempSuffix))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(tempPath) < staleTempCutoff)
                    File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* next pass */ }
        }

        var emlFiles = Directory.GetFiles(_queuePath, "*.eml");

        foreach (var emlPath in emlFiles)
        {
            if (ct.IsCancellationRequested) break;

            var messageId = Path.GetFileNameWithoutExtension(emlPath);
            var metaPath = Path.Combine(_queuePath, $"{messageId}.meta.json");

            if (!File.Exists(metaPath) && File.GetCreationTimeUtc(emlPath) < graceCutoff)
            {
                _logger.LogWarning(
                    "[QueueProcessor] Orphaned EML found (no matching meta): {MessageId}, moving to failed",
                    messageId);

                var destEml = Path.Combine(_failedPath, Path.GetFileName(emlPath));
                File.Move(emlPath, destEml, overwrite: true);

                // Write a minimal meta so the failed/ folder stays consistent
                var meta = new MailMetadata
                {
                    MessageId = messageId,
                    Status = "failed",
                    ReceivedAt = DateTime.UtcNow,
                    LastAttemptAt = DateTime.UtcNow,
                    LastError = "Orphaned EML without matching meta file (service possibly crashed mid-write)",
                };
                var destMeta = Path.Combine(_failedPath, $"{messageId}.meta.json");
                await File.WriteAllTextAsync(
                    destMeta,
                    JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata),
                    ct);
            }
        }
    }
}
