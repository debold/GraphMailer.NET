using System.IO;
using System.Text.Json;
using GraphMailer.ConfigTool.Data;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Services;

namespace GraphMailer.ConfigTool.Services;

/// <summary>Outcome of one <see cref="FailedMailRequeue.Requeue"/> run.</summary>
/// <param name="Requeued">Messages moved back to the queue.</param>
/// <param name="Problems">One line per message that stayed where it was, for the operator.</param>
internal sealed record RequeueResult(int Requeued, IReadOnlyList<string> Problems);

/// <summary>
/// "Retry delivery" on the Messages page: moves failed messages from <c>mail\failed\</c> back to
/// <c>mail\queue\</c>, so the service tries them again — what operators used to do by moving the
/// files by hand once the cause (a missing permission, a full mailbox) was fixed.
/// </summary>
/// <remarks>
/// <para>The sidecar is reset to a queued message without a back-off, so the next polling tick
/// picks it up. <see cref="MailMetadata.RequeuedAt"/> restarts the expiration window and the
/// transient retry phase; the service writes the step to the message history when it first sees
/// the message (the ConfigTool never writes to <c>metrics.db</c>).</para>
/// <para>Order of the file operations: the sidecar is prepared as a temp file, then the .eml is
/// moved, then the sidecar is renamed into place — the service only ever looks at
/// <c>*.meta.json</c>, so it never finds a message without its .eml. The moved .eml gets a fresh
/// creation time: the queue is ordered by it, and the orphan cleanup leaves young files alone.</para>
/// </remarks>
internal static class FailedMailRequeue
{
    private const string FailedFolder = "failed";
    private const string QueueFolder = "queue";

    /// <summary>
    /// A row can be retried when it is a failed message whose .eml is still in the failed folder.
    /// Without the file there is nothing to deliver.
    /// </summary>
    internal static bool CanRetry(MessageRow row)
        => row.Status == "failed"
           && row.EmlPath is { } eml
           && string.Equals(Path.GetFileName(Path.GetDirectoryName(eml)), FailedFolder, StringComparison.OrdinalIgnoreCase);

    internal static RequeueResult Requeue(IEnumerable<MessageRow> rows, string user, DateTime nowUtc)
    {
        var requeued = 0;
        var problems = new List<string>();

        foreach (var row in rows)
        {
            if (!CanRetry(row))
            {
                problems.Add($"{Label(row)}: not a failed message with its file on disk.");
                continue;
            }

            var problem = RequeueOne(row.EmlPath!, user, nowUtc);
            if (problem is null) requeued++;
            else problems.Add($"{Label(row)}: {problem}");
        }

        return new RequeueResult(requeued, problems);
    }

    /// <summary>Moves one message back. Returns why it could not, or null on success.</summary>
    internal static string? RequeueOne(string failedEml, string user, DateTime nowUtc)
    {
        var failedMeta = MailPairLocator.MetaPathFor(failedEml)!;
        var failedDir = Path.GetDirectoryName(failedEml)!;
        var queueDir = Path.Combine(Path.GetDirectoryName(failedDir)!, QueueFolder);

        if (!File.Exists(failedEml) || !File.Exists(failedMeta))
            return "no longer in the failed folder. It was retried already or deleted by the cleanup.";

        MailMetadata meta;
        try
        {
            meta = JsonSerializer.Deserialize(File.ReadAllText(failedMeta), MailMetadataJsonContext.Default.MailMetadata)
                   ?? throw new JsonException("empty sidecar");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return $"its details could not be read ({ex.Message}).";
        }

        // Graph accepted it once already: sending again would deliver it twice.
        if (meta.SentAt is not null)
            return "was already delivered and is not sent again.";

        var queueEml = Path.Combine(queueDir, Path.GetFileName(failedEml));
        var queueMeta = Path.Combine(queueDir, Path.GetFileName(failedMeta));
        if (File.Exists(queueEml) || File.Exists(queueMeta))
            return "a message with the same ID is already in the queue.";

        meta.Status = "queued";
        meta.NextRetryAt = null;
        meta.RequeuedAt = nowUtc;
        meta.RequeuedBy = string.IsNullOrWhiteSpace(user) ? null : user;
        meta.RetryCountAtRequeue = meta.RetryCount;
        meta.RequeueRecorded = false;

        var tmpMeta = GraphMailer.Service.Infrastructure.AtomicFile.TempPathFor(queueMeta);
        var emlMoved = false;
        try
        {
            Directory.CreateDirectory(queueDir);
            using (var stream = new FileStream(tmpMeta, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(GraphMailer.Service.Infrastructure.AtomicFile.Utf8(JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata)));
            File.Move(failedEml, queueEml, overwrite: false);
            emlMoved = true;
            TryTouch(queueEml, nowUtc);
            File.Move(tmpMeta, queueMeta, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Put things back the way they were: the message stays failed, nothing is half-queued.
            TryDelete(tmpMeta);
            if (emlMoved)
            {
                try { File.Move(queueEml, failedEml, overwrite: false); }
                catch (Exception) { /* left in queue\ without a sidecar: the orphan cleanup returns it to failed\ */ }
            }
            return $"could not be moved ({ex.Message}).";
        }

        // The queue copy is complete; the old sidecar is only a leftover now. Should the delete
        // fail, the next requeue attempt finds no .eml beside it and reports it as gone.
        TryDelete(failedMeta);
        return null;
    }

    private static string Label(MessageRow row)
        => string.IsNullOrWhiteSpace(row.Subject) ? row.MessageId : $"\"{row.Subject}\"";

    private static void TryTouch(string path, DateTime nowUtc)
    {
        try { File.SetCreationTimeUtc(path, nowUtc); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
