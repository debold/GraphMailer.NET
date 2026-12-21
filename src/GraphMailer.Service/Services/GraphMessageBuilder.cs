using Microsoft.Graph.Models;
using MimeKit;
using GraphMailer.Service.Infrastructure.Rules;

namespace GraphMailer.Service.Services;

/// <summary>
/// Translates a queued MIME message into the Graph <see cref="Message"/> that is sent:
/// recipients (only those in the SMTP envelope), body, headers Graph accepts, importance and
/// sensitivity, and the split of attachments between the direct request and upload sessions.
/// Pure functions, no Graph calls; <see cref="GraphApiClient"/> does the sending.
/// </summary>
internal static class GraphMessageBuilder
{
    // Attachments above this size are uploaded via a dedicated upload session
    internal const long LargeAttachmentThreshold = 3 * 1024 * 1024; // 3 MB

    // Graph hard-caps write requests at 4 MB. Base64 inflates attachment bytes by ~4/3;
    // this budget leaves headroom for the JSON envelope, subject/body and recipients.
    internal const long MaxDirectRequestBytes = 3_500_000;

    // Graph rejects a message carrying more custom internet headers than this with
    // 400 InvalidInternetMessageHeaderCollection ("Maximum number of headers in one
    // message should be less than or equal to 5"). Exchange limits it because every
    // custom header burns a named property in the store ("X-haustion"). Real-world mail
    // routinely carries more (X-Mailer, X-Originating-IP, X-Spam-*, X-Virus-Scanned, …),
    // so the list must be capped here — sending more can never succeed.
    internal const int MaxCustomHeaders = 5;

    /// <summary>An attachment routed to the draft + upload-session delivery path.</summary>
    internal readonly record struct LargeAttachment(
        string Name, string ContentType, byte[] Content, string? ContentId, bool IsInline);

    /// <summary>How much of the original message is carried over.</summary>
    internal enum MessageFidelity
    {
        /// <summary>Everything Graph accepts, including custom headers and Sender.</summary>
        Full,
        /// <summary>
        /// Without the extras Graph may reject (custom internet headers, Sender). Used for
        /// the one retry after such a rejection — delivering the mail beats preserving a header.
        /// </summary>
        WithoutOptionalExtras,
    }

    internal static Message BuildMessage(
        MimeMessage mime,
        List<FileAttachment> attachments,
        IReadOnlyList<string> envelopeRecipients,
        MessageFidelity fidelity = MessageFidelity.Full)
    {
        // Delivery follows the SMTP envelope, never the headers. The envelope holds every
        // RCPT TO address (To + Cc + Bcc); a To:/Cc: header may list addresses the client
        // never sent RCPT TO for (per-domain splitting, selective relaying). Handing those
        // to Graph would make the relay invent recipients, so header addresses are kept
        // only where the envelope confirms them — and every envelope address still lands in
        // exactly one of To/Cc/Bcc, so no recipient is lost either.
        var envelope = new HashSet<string>(envelopeRecipients, StringComparer.OrdinalIgnoreCase);

        // BCC = envelope addresses in neither header. Clients strip the Bcc header before
        // sending, so mime.Bcc is always empty and BCC has to be derived.
        var headerAddresses = new HashSet<string>(
            mime.To.Mailboxes.Concat(mime.Cc.Mailboxes).Select(m => m.Address),
            StringComparer.OrdinalIgnoreCase);

        var bccRecipients = envelopeRecipients
            .Where(addr => !headerAddresses.Contains(addr))
            .Select(addr => new Recipient { EmailAddress = new EmailAddress { Address = addr } })
            .ToList();

        // Body selection must use the same classification as CollectAttachments —
        // otherwise a part could end up in both places (duplicated) or neither (lost).
        // MimeKit's HtmlBody/TextBody use a stricter attachment notion and disagree
        // with the splitter for e.g. named text parts.
        var split = MimeMessageSplitter.Split(mime);

        var message = new Message
        {
            Subject = mime.Subject,
            Body = new ItemBody
            {
                ContentType = split.HtmlBody is not null ? BodyType.Html : BodyType.Text,
                Content = split.HtmlBody?.Text ?? split.TextBody?.Text ?? string.Empty
            },
            From = ConvertMailbox(mime.From.Mailboxes.FirstOrDefault()),
            ReplyTo = ConvertAddressList(mime.ReplyTo),
            ToRecipients = ConvertAddressList(mime.To, envelope),
            CcRecipients = ConvertAddressList(mime.Cc, envelope),
            BccRecipients = bccRecipients,
            Attachments = attachments.ConvertAll(a => (Attachment)a),
            Importance = MapImportance(mime),
        };

        // Receipt requests: the sender asked to be told when the mail is delivered/read.
        // Graph carries only the boolean — the receipt goes to the message sender, not to
        // the address named in the header, so the routing is an approximation.
        if (mime.Headers.Contains(HeaderId.DispositionNotificationTo)
            || mime.Headers.Contains("X-Confirm-Reading-To"))
            message.IsReadReceiptRequested = true;
        if (mime.Headers.Contains(HeaderId.ReturnReceiptTo))
            message.IsDeliveryReceiptRequested = true;

        // Sender differs from From for shared mailboxes and "on behalf of" senders.
        // Exchange may refuse a Sender the mailbox cannot send as — that rejection is
        // caught and retried without it (see DeliverWithFallbacksAsync).
        if (fidelity == MessageFidelity.Full && mime.Sender is not null)
            message.Sender = ConvertMailbox(mime.Sender);

        // Original Message-ID: preserved so replies and threading on the recipient
        // side keep referencing the relayed message. Graph accepts it at creation.
        if (!string.IsNullOrWhiteSpace(mime.MessageId))
            message.InternetMessageId = $"<{mime.MessageId}>";

        if (fidelity == MessageFidelity.Full)
        {
            var xHeaders = CollectCustomHeaders(mime);
            if (xHeaders.Count > 0)
                message.InternetMessageHeaders = xHeaders;
        }

        // Properties without a first-class Graph equivalent, carried as the underlying
        // MAPI properties — the same mechanism Outlook itself stores them in.
        var extended = new List<SingleValueLegacyExtendedProperty>();

        // Threading: In-Reply-To / References cannot be set as internet headers (no
        // x- prefix) — PidTagInReplyToId (0x1042) / PidTagInternetReferences (0x1039).
        if (!string.IsNullOrWhiteSpace(mime.InReplyTo))
            extended.Add(new() { Id = "String 0x1042", Value = $"<{mime.InReplyTo}>" });
        if (mime.References.Count > 0)
            extended.Add(new() { Id = "String 0x1039", Value = string.Join(" ", mime.References.Select(r => $"<{r}>")) });

        // Private/confidential marking: Graph's message resource has no sensitivity
        // property (only event does), so PidTagSensitivity (0x0036) is the only way to
        // keep it. Without this the marking is silently lost on every relayed mail.
        if (MapSensitivity(mime) is { } sensitivity)
            extended.Add(new() { Id = "Integer 0x0036", Value = sensitivity.ToString() });

        if (extended.Count > 0)
            message.SingleValueExtendedProperties = extended;

        return message;
    }

    /// <summary>
    /// Custom internet headers to carry over, capped at Graph's hard limit of
    /// <see cref="MaxCustomHeaders"/>. Graph only permits names starting with "x-";
    /// transport-reserved x-ms-exchange-* headers are skipped, and x-priority is skipped
    /// because it is already mapped to Importance.
    /// </summary>
    internal static List<InternetMessageHeader> CollectCustomHeaders(MimeMessage mime) =>
        mime.Headers
            .Where(h => h.Field.StartsWith("x-", StringComparison.OrdinalIgnoreCase)
                     && !h.Field.StartsWith("x-ms-exchange", StringComparison.OrdinalIgnoreCase)
                     && !h.Field.Equals("x-priority", StringComparison.OrdinalIgnoreCase))
            .Take(MaxCustomHeaders)
            .Select(h => new InternetMessageHeader { Name = h.Field, Value = h.Value })
            .ToList();

    /// <summary>
    /// Maps the MIME priority signals to Graph's Importance. The Importance header wins;
    /// X-Priority (used by many legacy senders) and the RFC 2156 Priority header are the
    /// fallbacks. Returns null for normal priority so the property is simply omitted.
    /// </summary>
    private static Importance? MapImportance(MimeMessage mime) => mime.Importance switch
    {
        MessageImportance.High => Importance.High,
        MessageImportance.Low => Importance.Low,
        _ => mime.XPriority switch
        {
            XMessagePriority.Highest or XMessagePriority.High => Importance.High,
            XMessagePriority.Lowest or XMessagePriority.Low => Importance.Low,
            _ => mime.Priority switch
            {
                MessagePriority.Urgent => Importance.High,
                MessagePriority.NonUrgent => Importance.Low,
                _ => null,
            },
        },
    };

    /// <summary>
    /// RFC 2156 <c>Sensitivity:</c> header → PidTagSensitivity value
    /// (0 Normal · 1 Personal · 2 Private · 3 Company-Confidential). Returns null for
    /// Normal, absent or unknown tokens so the property is omitted (Normal is the default).
    /// </summary>
    internal static int? MapSensitivity(MimeMessage mime)
    {
        var value = mime.Headers[HeaderId.Sensitivity]?.Trim();
        if (string.IsNullOrEmpty(value)) return null;

        if (value.Equals("Personal", StringComparison.OrdinalIgnoreCase)) return 1;
        if (value.Equals("Private", StringComparison.OrdinalIgnoreCase)) return 2;
        if (value.Equals("Company-Confidential", StringComparison.OrdinalIgnoreCase)) return 3;
        return null;
    }

    /// <summary>
    /// The 4 MB Graph request cap applies to the whole request, not to a single
    /// attachment. When the body plus the inline (small) attachments would exceed the
    /// budget, the largest small attachments are moved to the upload-session path until
    /// the direct payload fits — otherwise a message whose attachments are individually
    /// small but collectively large is rejected with HTTP 413 and never deliverable.
    /// Returns the number of attachments moved.
    /// </summary>
    internal static int RebalanceForRequestCap(
        long bodyLength,
        List<FileAttachment> small,
        List<LargeAttachment> large)
    {
        long Estimate() => bodyLength + small.Sum(a => Base64Length(a.ContentBytes?.Length ?? 0));

        var moved = 0;
        while (small.Count > 0 && Estimate() > MaxDirectRequestBytes)
        {
            var biggest = small.MaxBy(a => a.ContentBytes?.Length ?? 0)!;
            small.Remove(biggest);
            large.Add(new LargeAttachment(
                biggest.Name ?? "attachment",
                biggest.ContentType ?? "application/octet-stream",
                biggest.ContentBytes ?? [],
                biggest.ContentId,
                biggest.IsInline ?? false));
            moved++;
        }
        return moved;
    }

    /// <summary>Exact base64 length of <paramref name="rawBytes"/> raw bytes, padding included.</summary>
    internal static long Base64Length(long rawBytes) => (rawBytes + 2) / 3 * 4;

    /// <summary>
    /// Size the message body contributes to the request, in bytes on the wire: UTF-8 rather
    /// than UTF-16 characters (the old estimate compared char counts against a byte budget).
    /// Deliberately not padded with a safety factor — <see cref="MaxDirectRequestBytes"/>
    /// already keeps 500 KB clear of Graph's 4 MB cap, and an over-cautious estimate would
    /// push messages onto the slower upload path that the direct send handles fine. A real
    /// 413 is recovered by retrying via the upload session (see DeliverWithFallbacksAsync).
    /// </summary>
    internal static long EstimateBodyBytes(MimeMessageSplitter.SplitResult split)
    {
        var body = split.HtmlBody?.Text ?? split.TextBody?.Text;
        return string.IsNullOrEmpty(body) ? 0 : System.Text.Encoding.UTF8.GetByteCount(body);
    }

    /// <summary>Headers that reach the recipient through a mapped Graph property rather than verbatim.</summary>
    internal static readonly HashSet<string> RelayedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Subject", "From", "To", "Cc", "Bcc", "Reply-To", "Sender", "Message-Id",
        "In-Reply-To", "References", "Importance", "Priority", "Sensitivity",
        "Disposition-Notification-To", "Return-Receipt-To",
        "Content-Type", "Content-Transfer-Encoding", "Mime-Version",
    };

    /// <summary>
    /// Splits message attachments into small (&lt; 3 MB) and large (≥ 3 MB) lists.
    /// Classification comes from <see cref="MimeMessageSplitter"/> (RFC-2183-lenient:
    /// no part is silently discarded). Inline parts (embedded images etc.) keep their
    /// ContentId and IsInline flag so <c>&lt;img src="cid:…"&gt;</c> references in the
    /// HTML body keep working — without them the image shows up as a visible attachment
    /// instead. Attached messages (message/rfc822) are forwarded byte-exact as .eml files.
    /// </summary>
    internal static (List<FileAttachment> Small, List<LargeAttachment> Large)
        CollectAttachments(MimeMessage message)
        => CollectAttachments(MimeMessageSplitter.Split(message));

    internal static (List<FileAttachment> Small, List<LargeAttachment> Large)
        CollectAttachments(MimeMessageSplitter.SplitResult split)
    {
        var small = new List<FileAttachment>();
        var large = new List<LargeAttachment>();
        var unnamed = 0;

        foreach (var (entity, isInline) in split.Attachments)
        {
            string name;
            string mediaType;
            string? contentId;
            byte[] bytes;

            switch (entity)
            {
                case MimePart part:
                {
                    name = part.FileName ?? FallbackFileName(part.ContentType.MimeType, ++unnamed);
                    mediaType = part.ContentType.MimeType;
                    contentId = string.IsNullOrWhiteSpace(part.ContentId) ? null : part.ContentId;

                    using var ms = new MemoryStream();
                    part.Content?.DecodeTo(ms);
                    bytes = ms.ToArray();
                    break;
                }
                case MessagePart rfc822:
                {
                    // Attached e-mail → standard .eml file attachment: byte-exact, and
                    // every mail client opens it as the original message.
                    var dispositionName = rfc822.ContentDisposition?.FileName;
                    name = !string.IsNullOrWhiteSpace(dispositionName)
                        ? dispositionName
                        : string.IsNullOrWhiteSpace(rfc822.Message?.Subject)
                            ? "attached-message" : rfc822.Message.Subject;
                    if (!name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase))
                        name += ".eml";
                    mediaType = rfc822.ContentType.MimeType;
                    contentId = null;

                    using var ms = new MemoryStream();
                    rfc822.Message?.WriteTo(ms);
                    bytes = ms.ToArray();
                    break;
                }
                default:
                    continue; // unreachable: the splitter emits only MimePart/MessagePart
            }

            if (bytes.Length <= LargeAttachmentThreshold)
                small.Add(new FileAttachment
                {
                    Name = name,
                    ContentBytes = bytes,
                    ContentType = mediaType,
                    ContentId = contentId,
                    IsInline = isInline,
                });
            else
                large.Add(new LargeAttachment(name, mediaType, bytes, contentId, isInline));
        }

        return (small, large);
    }

    /// <summary>
    /// File name for a part that announces none. The extension is derived from the media
    /// type, so an unnamed <c>text/calendar</c> alternative arrives as <c>invite-1.ics</c>
    /// and is recognised as a meeting request instead of a nameless "attachment" blob.
    /// The counter keeps several unnamed parts of one message apart.
    /// </summary>
    internal static string FallbackFileName(string mimeType, int index)
    {
        var stem = mimeType.Equals("text/calendar", StringComparison.OrdinalIgnoreCase)
            ? "invite"
            : "attachment";

        var extension = MimeTypes.TryGetExtension(mimeType, out var ext) && !string.IsNullOrEmpty(ext)
            ? "." + ext.TrimStart('.')
            : string.Empty;

        return $"{stem}-{index}{extension}";
    }

    /// <summary>
    /// Converts a header address list to Graph recipients. When <paramref name="envelope"/>
    /// is given, addresses missing from the SMTP envelope are left out — they were never
    /// RCPT TO'd and must not be delivered to.
    /// </summary>
    private static List<Recipient> ConvertAddressList(InternetAddressList list, HashSet<string>? envelope = null)
    {
        return list.Mailboxes
            .Where(m => envelope is null || envelope.Contains(m.Address))
            .Select(m => new Recipient { EmailAddress = new EmailAddress { Address = m.Address, Name = m.Name } })
            .ToList();
    }

    /// <summary>
    /// Header addresses that are not in the SMTP envelope. Delivering to them would invent
    /// recipients the sending client never asked for; the caller logs them.
    /// </summary>
    internal static List<string> FindNonEnvelopeRecipients(
        MimeMessage mime, IReadOnlyList<string> envelopeRecipients)
    {
        var envelope = new HashSet<string>(envelopeRecipients, StringComparer.OrdinalIgnoreCase);
        return mime.To.Mailboxes.Concat(mime.Cc.Mailboxes)
            .Select(m => m.Address)
            .Where(addr => !envelope.Contains(addr))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static Recipient? ConvertMailbox(MailboxAddress? mailbox) =>
        mailbox is null
            ? null
            : new Recipient { EmailAddress = new EmailAddress { Address = mailbox.Address, Name = mailbox.Name } };
}
