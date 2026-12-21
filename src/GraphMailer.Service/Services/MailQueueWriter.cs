using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GraphMailer.Service.Services;

/// <summary>Represents the metadata written alongside each queued .eml file.</summary>
public sealed class MailMetadata
{
    public string MessageId { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public List<string> To { get; set; } = [];
    public string Subject { get; set; } = string.Empty;
    public string SmtpMessageId { get; set; } = string.Empty;
    public DateTime ReceivedAt { get; set; }
    public string ClientIp { get; set; } = string.Empty;
    public int RetryCount { get; set; }
    public string Status { get; set; } = "queued";
    public DateTime? NextRetryAt { get; set; }
    /// <summary>UTC time of the most recent failed delivery attempt.</summary>
    public DateTime? LastAttemptAt { get; set; }
    /// <summary>Error message of the most recent failed delivery attempt.</summary>
    public string? LastError { get; set; }
    /// <summary>UTC time of the successful Graph delivery.</summary>
    public DateTime? SentAt { get; set; }
    /// <summary>
    /// True for system-generated messages (NDRs, admin notifications) queued by the
    /// service itself. When such a message permanently fails, no NDR is generated for
    /// it — prevents NDR-for-NDR loops. Absent in older meta files → false.
    /// </summary>
    public bool IsNotification { get; set; }

    // Reception statistics (schema v2 metrics). Absent in older meta files → 0.

    /// <summary>Recipients listed in the Cc header.</summary>
    public int CcCount { get; set; }
    /// <summary>Envelope recipients that appear in neither the To nor the Cc header.</summary>
    public int BccCount { get; set; }
    public int AttachmentCount { get; set; }
    /// <summary>Approximate total size of all attachments (raw encoded bytes).</summary>
    public long AttachmentBytes { get; set; }

    // Manual retry (ConfigTool, Messages page). Absent in older meta files → null/0/false.

    /// <summary>
    /// UTC time an operator sent this message back from the failed folder for another try. The
    /// expiration window starts over from here instead of from <see cref="ReceivedAt"/>.
    /// </summary>
    public DateTime? RequeuedAt { get; set; }
    /// <summary>Windows account that sent the message back, for the message history.</summary>
    public string? RequeuedBy { get; set; }
    /// <summary>
    /// <see cref="RetryCount"/> at the moment the message was sent back: the retry schedule starts
    /// over with its short transient intervals, while the attempt numbers keep counting.
    /// </summary>
    public int RetryCountAtRequeue { get; set; }
    /// <summary>The service has written the manual retry to the message history.</summary>
    public bool RequeueRecorded { get; set; }
}

[JsonSerializable(typeof(MailMetadata))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal sealed partial class MailMetadataJsonContext : JsonSerializerContext { }

/// <summary>
/// Writes incoming SMTP messages to the on-disk mail queue.
///
/// For each message two files are created atomically (write then rename) in
/// <c>mail/queue/</c> relative to the working directory:
///   {messageId}.eml      – raw RFC-5321 message bytes as received
///   {messageId}.meta.json – metadata (sender, recipients, timestamp, IP)
/// </summary>
internal sealed class MailQueueWriter
{
    private readonly ILogger<MailQueueWriter> _logger;
    private readonly IOptionsMonitor<LogFilesOptions>? _logFiles;
    private readonly string _queuePath;
    private readonly QueueWakeSignal? _wake;

    /// <param name="wake">Wakes the queue processor for each new message; null where nothing delivers (tests).</param>
    public MailQueueWriter(
        IOptionsMonitor<MailQueueOptions> options,
        ILogger<MailQueueWriter> logger,
        QueueWakeSignal? wake = null,
        IOptionsMonitor<LogFilesOptions>? logFiles = null)
    {
        _logger = logger;
        _wake = wake;
        _logFiles = logFiles;
        var mailDir = AppPaths.ResolveMailDir(options.CurrentValue.MailDir);
        _queuePath = Path.Combine(mailDir, "queue");
        Directory.CreateDirectory(_queuePath);
    }

    /// <summary>
    /// Writes the raw EML bytes and a matching meta.json file to the queue directory.
    /// Files are written to a temporary name first, then renamed to make the
    /// appearance of both files as atomic as possible.
    /// </summary>
    /// <param name="messageId">
    /// Pre-assigned id, so a caller that already recorded something about this message under an
    /// id (the malware scan writes a blocked-message record before queueing in audit mode) can
    /// keep both sides correlated. Null generates a fresh one.
    /// </param>
    public async Task<MailMetadata> WriteAsync(
        string from,
        IReadOnlyList<string> recipients,
        string clientIp,
        ReadOnlyMemory<byte> emlData,
        bool isNotification = false,
        string? messageId = null,
        CancellationToken ct = default)
    {
        messageId ??= Guid.NewGuid().ToString("N");
        var info = ExtractMessageInfo(emlData, recipients);

        // A message MimeKit cannot read at all can never be delivered: GraphApiClient builds the
        // Graph request from the parsed message. Queueing it would only end in a non-delivery
        // report much later — refusing it now tells the sending program while it can still react.
        if (!info.Readable)
            throw new UnreadableMessageException(info.ReadError);

        string? tmpEml = null, tmpMeta = null;
        var finalEml = Path.Combine(_queuePath, $"{messageId}.eml");
        var finalMeta = Path.Combine(_queuePath, $"{messageId}.meta.json");

        try
        {
            tmpEml = await AtomicFile.WriteTempAsync(finalEml, emlData, ct);

            var meta = new MailMetadata
            {
                MessageId = messageId,
                From = from,
                To = [.. recipients],
                Subject = info.Subject,
                SmtpMessageId = info.SmtpMessageId,
                ReceivedAt = DateTime.UtcNow,
                ClientIp = clientIp,
                Status = "queued",
                IsNotification = isNotification,
                CcCount = info.CcCount,
                BccCount = info.BccCount,
                AttachmentCount = info.AttachmentCount,
                AttachmentBytes = info.AttachmentBytes,
            };

            var json = JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata);
            tmpMeta = await AtomicFile.WriteTempAsync(finalMeta, AtomicFile.Utf8(json), ct);

            File.Move(tmpEml, finalEml, overwrite: false);
            File.Move(tmpMeta, finalMeta, overwrite: false);
            _wake?.MessageQueued(messageId);

            // Attachment count at Information level, mirroring the "Delivered" line:
            // a mismatch between the two is visible from the default log alone.
            // Subject and recipient addresses only when the operator asked for them
            // (LogFiles.MessageDetails); the message history holds them in any case.
            if (_logFiles?.CurrentValue.MessageDetails == true)
                _logger.LogInformation(
                    "[MailQueue] Queued {MessageId} | From: {From} | To: {Recipients} | Subject: {Subject} | Attachments: {AttachmentCount} (IP: {Ip})",
                    messageId, from, string.Join(", ", recipients), info.Subject, info.AttachmentCount, clientIp);
            else
                _logger.LogInformation(
                    "[MailQueue] Queued {MessageId} | From: {From} | Recipients: {RecipientCount} | Attachments: {AttachmentCount} (IP: {Ip})",
                    messageId, from, recipients.Count, info.AttachmentCount, clientIp);

            return meta;
        }
        catch
        {
            // Clean up temp files on failure
            if (tmpEml is not null) AtomicFile.TryDelete(tmpEml);
            if (tmpMeta is not null) AtomicFile.TryDelete(tmpMeta);
            throw;
        }
    }

    /// <summary>Metadata extracted from the raw EML for logs, metrics and the ConfigTool.</summary>
    internal readonly record struct MessageInfo(
        string Subject, string SmtpMessageId, int CcCount, int BccCount,
        int AttachmentCount, long AttachmentBytes, bool Readable = true, string? ReadError = null);

    /// <summary>
    /// Parses the EML once with MimeKit and extracts Subject, Message-ID, recipient header
    /// counts and attachment statistics. BCC is derived, not read from a header: envelope
    /// recipients that appear in neither the To nor the Cc header were blind-copied.
    /// Metadata only — an error while collecting the statistics degrades to header-less defaults.
    /// A message MimeKit cannot load at all is reported as not <see cref="MessageInfo.Readable"/>.
    /// </summary>
    internal static MessageInfo ExtractMessageInfo(ReadOnlyMemory<byte> emlData, IReadOnlyList<string> envelopeRecipients)
    {
        try
        {
            // Avoid duplicating a potentially large message: wrap the backing array when possible.
            using var stream = System.Runtime.InteropServices.MemoryMarshal.TryGetArray(emlData, out var segment)
                ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
                : new MemoryStream(emlData.ToArray(), writable: false);

            MimeKit.MimeMessage mime;
            try
            {
                mime = MimeKit.MimeMessage.Load(stream);
            }
            catch (FormatException ex)
            {
                return new MessageInfo(string.Empty, string.Empty, 0, 0, 0, 0, Readable: false, ReadError: ex.Message);
            }

            var headerAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mailbox in mime.To.Mailboxes) headerAddresses.Add(mailbox.Address);
            var ccCount = 0;
            foreach (var mailbox in mime.Cc.Mailboxes) { ccCount++; headerAddresses.Add(mailbox.Address); }
            var bccCount = envelopeRecipients.Count(r => !headerAddresses.Contains(r));

            // Same classification the Graph delivery uses (MimeMessageSplitter), so the
            // recorded count always equals what actually leaves via Graph — including
            // inline images and parts with malformed Content-Disposition headers that
            // MimeKit's own Attachments view does not count.
            var split = MimeMessageSplitter.Split(mime);
            var attachmentCount = split.Attachments.Count;
            long attachmentBytes = 0;
            foreach (var attachment in split.Attachments)
            {
                // Raw (still-encoded) content size — close enough for statistics and
                // avoids decoding every attachment just to measure it.
                attachmentBytes += MimeMessageSplitter.MeasureEncodedSize(attachment.Entity);
            }

            return new MessageInfo(
                Subject: mime.Subject ?? string.Empty,
                SmtpMessageId: (mime.MessageId ?? string.Empty).Trim('<', '>'),
                CcCount: ccCount,
                BccCount: bccCount,
                AttachmentCount: attachmentCount,
                AttachmentBytes: attachmentBytes);
        }
        catch
        {
            return new MessageInfo(string.Empty, string.Empty, 0, 0, 0, 0);
        }
    }
}

/// <summary>
/// The message could not be parsed as MIME at all, so it can never be delivered through Graph.
/// The SMTP layer answers it with a permanent 554 instead of queueing it.
/// </summary>
internal sealed class UnreadableMessageException(string? detail)
    : Exception($"The message content could not be read: {detail}");
