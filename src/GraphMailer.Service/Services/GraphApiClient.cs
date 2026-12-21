using Azure.Identity;
using Microsoft.Graph;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Graph.Models;
using Microsoft.Graph.Users.Item.Messages.Item.Attachments.CreateUploadSession;
using Microsoft.Graph.Users.Item.SendMail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Http.HttpClientLibrary.Middleware.Options;
using MimeKit;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Rules;

using static GraphMailer.Service.Services.GraphErrorClassifier;
using static GraphMailer.Service.Services.GraphMessageBuilder;

namespace GraphMailer.Service.Services;

/// <summary>
/// Delivers mail to Microsoft 365 via the Microsoft Graph API.
///
/// Routing:
///   - Messages where all attachments are &lt; 3 MB  →  POST /users/{id}/sendMail  (single request)
///   - Messages with any attachment ≥ 3 MB         →  POST /users/{id}/messages (draft)
///                                                     + upload session per large attachment
///                                                     + POST /messages/{id}/send
///
/// The Graph API /sendMail endpoint accepts a maximum total request body of 4 MB.
/// Base64-encoding inflates binary content by ~33 %, so 3 MB raw ≈ 4 MB on the wire.
///
/// The translation MIME → Graph message lives in <see cref="GraphMessageBuilder"/>, the
/// sorting of Graph errors (permanent, throttled, optional extra rejected) in
/// <see cref="GraphErrorClassifier"/>. This class makes the calls.
/// </summary>
internal sealed class GraphApiClient : IGraphApiClient
{
    // Upload-session slices must be multiples of 320 KiB; 12 × 320 KiB ≈ 3.75 MiB
    // stays under the 4 MB per-request cap.
    private const int UploadSliceSize = 320 * 1024 * 12;

    // The recipient ceiling is a per-mailbox Exchange Online setting (RecipientLimits) that
    // no Graph permission exposes, so it comes from Smtp.MaxRecipients (default 500) rather
    // than a constant — see SmtpOptions.MaxRecipients.

    private readonly IOptionsMonitor<GraphApiOptions> _options;
    private readonly IOptionsMonitor<SmtpOptions> _smtpOptions;
    private readonly GraphClientProvider _clientProvider;
    private readonly ILogger<GraphApiClient> _logger;

    public GraphApiClient(
        IOptionsMonitor<GraphApiOptions> options,
        IOptionsMonitor<SmtpOptions> smtpOptions,
        GraphClientProvider clientProvider,
        ILogger<GraphApiClient> logger)
    {
        _options = options;
        _smtpOptions = smtpOptions;
        _clientProvider = clientProvider;
        _logger = logger;
    }

    // -------------------------------------------------------------------------
    // Public API
    // -------------------------------------------------------------------------

    public async Task<GraphDeliveryResult> SendAsync(byte[] emlContent, string senderAddress, IReadOnlyList<string> envelopeRecipients, string messageId, bool saveToSentItems, string? relayMailbox = null, bool sendingAsRelay = false, CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!opts.IsConfigured)
            throw new InvalidOperationException(
                "[GraphApi] Graph API is not configured – cannot deliver message. " +
                "Set TenantId, ClientId and ClientSecret in config/graphmailer.json.");

        EnsureRecipientLimit(envelopeRecipients.Count, _smtpOptions.CurrentValue.MaxRecipients);

        var client = GetOrCreateClient(opts);
        var sendAs = senderAddress;

        using var stream = new MemoryStream(emlContent);
        MimeMessage mime;
        try
        {
            mime = await MimeMessage.LoadAsync(stream, ct);
        }
        catch (FormatException ex)
        {
            // The same bytes will fail the same way on every retry: permanent, so the sender gets
            // the non-delivery report now instead of after the whole expiration window. New mail
            // like this is refused at SMTP already; this covers messages queued before that and
            // a queue file damaged on disk (an empty .eml after a power loss).
            throw new GraphDeliveryException(
                $"The message content could not be read: {ex.Message}", isPermanent: true, ex);
        }

        var split = MimeMessageSplitter.Split(mime);
        if (split.DroppedAlternativeBodies > 0)
            _logger.LogDebug(
                "[GraphApi] {MessageId}: {Count} surplus multipart/alternative body rendering(s) not carried over (clients would not display them either)",
                messageId, split.DroppedAlternativeBodies);

        WarnAboutUnrelayableContent(mime, split, messageId);

        // Policy rejection with the concrete reason: these addresses stand in the To:/Cc:
        // header but were never RCPT TO'd, so they are not delivered to.
        var notInEnvelope = FindNonEnvelopeRecipients(mime, envelopeRecipients);
        if (notInEnvelope.Count > 0)
            _logger.LogWarning(
                "[GraphApi] {MessageId}: {Count} header recipient(s) not in the SMTP envelope — not delivered to: {Recipients}",
                messageId, notInEnvelope.Count, string.Join(", ", notInEnvelope));

        var (smallAttachments, largeAttachments) = CollectAttachments(split);

        // The 4 MB request cap applies to the TOTAL request, not per attachment:
        // several individually small attachments can still overflow a direct send.
        var moved = RebalanceForRequestCap(
            EstimateBodyBytes(split), smallAttachments, largeAttachments);
        if (moved > 0)
            _logger.LogDebug(
                "[GraphApi] {MessageId}: moved {Moved} attachment(s) to the upload-session path to stay under the 4 MB request cap",
                messageId, moved);

        var attachmentBytes =
            smallAttachments.Sum(a => (long)(a.ContentBytes?.Length ?? 0)) +
            largeAttachments.Sum(a => (long)a.Content.Length);
        var attachmentCount = smallAttachments.Count + largeAttachments.Count;

        // Everything that could plausibly make one mailbox's sends slower or more fragile than
        // another's — size, the draft path's extra requests, the Sent Items write — so a
        // throttling incident can be correlated with what was being sent.
        _logger.LogDebug(
            "[GraphApi] {MessageId}: sending through mailbox {Mailbox} — {MimeBytes:N0} bytes MIME, " +
            "{Small} small + {Large} large attachment(s) ({AttachmentBytes:N0} bytes), {Recipients} recipient(s), " +
            "saveToSentItems: {SaveToSentItems}, relay: {Relay}",
            messageId, sendAs, emlContent.Length, smallAttachments.Count, largeAttachments.Count,
            attachmentBytes, envelopeRecipients.Count, saveToSentItems, sendingAsRelay);

        try
        {
            var (variant, relayed) = await DeliverWithFallbacksAsync(
                client, sendAs, mime, smallAttachments, largeAttachments,
                envelopeRecipients, messageId, saveToSentItems, relayMailbox, sendingAsRelay, ct);

            return new GraphDeliveryResult(variant, attachmentCount, attachmentBytes, relayed || sendingAsRelay);
        }
        catch (Exception ex) when (TryReadApiFailure(ex, out var failure))
        {
            // Extract the structured fields Microsoft Graph returns on every error response.
            // These are lost when the exception propagates as-is because QueueProcessor only
            // stores ex.Message in the metrics DB and the failed-mail metadata. Covers both
            // shapes a rejection arrives in: an ODataError, and the AggregateException the
            // SDK's retry handler throws once its own retries are used up.
            var (status, code, msg, reqId) = (failure.Status, failure.Code, failure.Message, failure.RequestId);
            var isPermanent = IsPermanentRejection(status, code);
            var isThrottled = IsThrottlingRejection(status, code);
            var retryAfter = ParseRetryAfter(failure.RetryAfter, failure.ServerDate, DateTimeOffset.UtcNow);

            // The response headers are what Microsoft support needs to find the request in the
            // Exchange backend (x-ms-ags-diagnostic names the serving datacenter/scale unit) and
            // tell us whether Exchange asked for a specific back-off (Retry-After).
            _logger.LogWarning(
                "[GraphApi] {MessageId} rejected – HTTP {HttpStatus} {ErrorCode}: {ErrorMessage} (RequestId: {RequestId}, permanent: {Permanent}, throttled: {Throttled}; " +
                "response: {ResponseHeaders})",
                messageId, status, code, msg, reqId, isPermanent, isThrottled, failure.DescribeHeaders());

            throw new GraphDeliveryException(
                $"HTTP {status} {code}: \"{msg}\" (RequestId: {reqId})", isPermanent, ex, code, isThrottled,
                isThrottled && IsRateLimitRejection(status, code), retryAfter);
        }
        catch (AuthenticationFailedException ex)
        {
            // Auth failures are always configuration errors (wrong secret, expired cert,
            // tenant/clientId mismatch) and require operator action – log at Error.
            _logger.LogError(ex,
                "[GraphApi] {MessageId} – authentication failed: {Detail}",
                messageId, ex.Message);

            throw new InvalidOperationException(
                $"Authentication failed – cannot obtain Graph API access token. " +
                $"Check TenantId, ClientId and credentials in config. Detail: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Runs the delivery, degrading rather than failing when Graph objects to something
    /// that is not the message itself. Two rejections are recoverable and are retried once:
    ///
    ///   1. The optional fidelity extras (custom headers, <c>Sender</c>) — resent without
    ///      them. A mail must never be lost over an <c>X-Spam-Level</c> header.
    ///   2. Request too large on the direct path — resent through the draft + upload
    ///      session, which moves the attachment bytes out of the request body. Only a
    ///      message whose *body* alone busts the cap is genuinely undeliverable.
    ///   3. The sender has no mailbox at all (distribution group, mail-enabled public
    ///      folder, mail user) — resent through the relay mailbox, keeping the original
    ///      From. Exchange authorises that pairing via the relay mailbox's SendAs right.
    ///
    /// Returns the <see cref="GraphDeliveryResult"/> variant that actually delivered, and
    /// whether it went out through the relay mailbox.
    /// </summary>
    private async Task<(string Variant, bool Relayed)> DeliverWithFallbacksAsync(
        GraphServiceClient client,
        string sendAs,
        MimeMessage mime,
        List<FileAttachment> smallAttachments,
        List<LargeAttachment> largeAttachments,
        IReadOnlyList<string> envelopeRecipients,
        string messageId,
        bool saveToSentItems,
        string? relayMailbox,
        bool sendingAsRelay,
        CancellationToken ct)
    {
        try
        {
            return (await DeliverAsync(
                client, sendAs, mime, smallAttachments, largeAttachments,
                envelopeRecipients, messageId, saveToSentItems, MessageFidelity.Full, ct), false);
        }
        catch (ODataError ex) when (sendingAsRelay && IsSendAsRejection(ex.Error?.Code))
        {
            // This send already goes through the relay mailbox — the router recognised the sender
            // as one without a mailbox and picked the relay up front, so there is no fallback left
            // to try. A SendAs rejection here means exactly one thing: the relay mailbox has not
            // been granted the permission on this sender. Without this branch the rejection fell
            // through to the header-fidelity handler below, which resent the message identically,
            // logged a misleading warning about headers, and — the part that matters — never told
            // the operator which permission to grant.
            LogSendAsDenied(messageId, sendAs, mime, ex);
            throw;
        }
        catch (ODataError ex) when (relayMailbox is not null
                                    && IsMailboxUnavailable(ex.ResponseStatusCode, ex.Error?.Code))
        {
            // The sender is a real tenant recipient but owns no Exchange Online mailbox, so it
            // can never be the user key of a sendMail call. Send through the relay mailbox
            // instead — the message keeps its From, which is exactly the pairing Exchange
            // evaluates against the relay mailbox's SendAs permission.
            _logger.LogWarning(
                "[GraphApi] {MessageId}: sender {SendAs} has no Exchange Online mailbox ({ErrorCode}) — " +
                "resending through relay mailbox {Relay} with the original From preserved",
                messageId, sendAs, ex.Error?.Code, relayMailbox);

            return (await DeliverViaRelayAsync(
                client, relayMailbox, mime, smallAttachments, largeAttachments,
                envelopeRecipients, messageId, ct), true);
        }
        catch (ODataError ex) when (IsOptionalPropertyRejection(ex.Error?.Code))
        {
            // The message is fine — Graph objects to the extras we added for fidelity.
            // Warning with the concrete cause: the operator must be able to see that the
            // delivered mail is missing headers the sender set.
            _logger.LogWarning(
                "[GraphApi] {MessageId}: Graph rejected the preserved headers/sender ({ErrorCode}) — " +
                "resending without custom headers and the Sender header so the message still arrives",
                messageId, ex.Error?.Code);

            return (await DeliverAsync(
                client, sendAs, mime, smallAttachments, largeAttachments,
                envelopeRecipients, messageId, saveToSentItems, MessageFidelity.WithoutOptionalExtras, ct), false);
        }
        catch (ODataError ex) when (IsRequestTooLarge(ex) && smallAttachments.Count > 0)
        {
            // Our size estimate was too optimistic. Rather than NDR a message that is
            // deliverable, move every remaining attachment onto the upload-session path —
            // that leaves only the body in the request.
            _logger.LogWarning(
                "[GraphApi] {MessageId}: direct send exceeded Graph's request cap ({ErrorCode}) — " +
                "retrying via draft + upload session with all {Count} attachment(s) uploaded separately",
                messageId, ex.Error?.Code, smallAttachments.Count);

            foreach (var attachment in smallAttachments)
                largeAttachments.Add(new LargeAttachment(
                    attachment.Name ?? "attachment",
                    attachment.ContentType ?? "application/octet-stream",
                    attachment.ContentBytes ?? [],
                    attachment.ContentId,
                    attachment.IsInline ?? false));
            smallAttachments.Clear();

            return (await DeliverAsync(
                client, sendAs, mime, smallAttachments, largeAttachments,
                envelopeRecipients, messageId, saveToSentItems, MessageFidelity.Full, ct), false);
        }
    }

    /// <summary>
    /// Sends through the relay mailbox on behalf of a sender that has no mailbox of its own.
    ///
    /// Never saves to Sent Items: the copy would land in the relay mailbox rather than with the
    /// actual sender — a distribution group, public folder or mail user has no Sent Items at all —
    /// and would fill the relay mailbox up over time. (The draft + upload path used for
    /// attachments ≥ 3 MB still leaves a copy; /send has no way to suppress it.)
    /// </summary>
    private async Task<string> DeliverViaRelayAsync(
        GraphServiceClient client,
        string relayMailbox,
        MimeMessage mime,
        List<FileAttachment> smallAttachments,
        List<LargeAttachment> largeAttachments,
        IReadOnlyList<string> envelopeRecipients,
        string messageId,
        CancellationToken ct)
    {
        try
        {
            return await DeliverAsync(
                client, relayMailbox, mime, smallAttachments, largeAttachments,
                envelopeRecipients, messageId, saveToSentItems: false, MessageFidelity.Full, ct);
        }
        catch (ODataError ex) when (IsSendAsRejection(ex.Error?.Code))
        {
            LogSendAsDenied(messageId, relayMailbox, mime, ex);
            throw;
        }
        catch (ODataError ex) when (IsOptionalPropertyRejection(ex.Error?.Code))
        {
            _logger.LogWarning(
                "[GraphApi] {MessageId}: Graph rejected the preserved headers on the relay path ({ErrorCode}) — " +
                "resending without custom headers and the Sender header",
                messageId, ex.Error?.Code);

            return await DeliverAsync(
                client, relayMailbox, mime, smallAttachments, largeAttachments,
                envelopeRecipients, messageId, saveToSentItems: false,
                MessageFidelity.WithoutOptionalExtras, ct);
        }
    }

    /// <summary>
    /// The operator's only notification channel for a missing Exchange permission — nothing else
    /// surfaces it, so it goes out at Error level with the exact command to run. The rejection
    /// stays transient (see IsPermanentRejection), which leaves the whole retry window to grant
    /// the right; Exchange takes up to an hour to replicate it, and the message goes out by
    /// itself once it is live.
    /// </summary>
    private void LogSendAsDenied(string messageId, string relayMailbox, MimeMessage mime, ODataError ex)
    {
        var from = mime.From.Mailboxes.FirstOrDefault()?.Address ?? "?";

        _logger.LogError(
            "[GraphApi] {MessageId}: relay mailbox {Relay} may not send as {From} ({ErrorCode}) — " +
            "grant the permission in Exchange Online PowerShell: " +
            "Add-RecipientPermission -Identity \"{From}\" -Trustee \"{Relay}\" -AccessRights SendAs",
            messageId, relayMailbox, from, ex.Error?.Code, from, relayMailbox);
    }

    private async Task<string> DeliverAsync(
        GraphServiceClient client,
        string sendAs,
        MimeMessage mime,
        List<FileAttachment> smallAttachments,
        List<LargeAttachment> largeAttachments,
        IReadOnlyList<string> envelopeRecipients,
        string messageId,
        bool saveToSentItems,
        MessageFidelity fidelity,
        CancellationToken ct)
    {
        if (largeAttachments.Count == 0)
        {
            await SendDirectAsync(client, sendAs, mime, smallAttachments, envelopeRecipients,
                messageId, saveToSentItems, fidelity, ct);
            return GraphDeliveryResult.VariantSendMail;
        }

        await SendViaDraftAsync(client, sendAs, mime, smallAttachments, largeAttachments,
            envelopeRecipients, messageId, fidelity, ct);
        return GraphDeliveryResult.VariantDraftUpload;
    }

    /// <summary>
    /// Fails fast when a message carries more envelope recipients than the sender mailbox
    /// accepts. Exchange would reject it anyway, and without the permanent classification the
    /// sender's NDR would be needlessly late. <paramref name="max"/> mirrors the mailbox's
    /// <c>RecipientLimits</c> (<c>Smtp.MaxRecipients</c>) because no Graph permission the
    /// service holds can read that value.
    /// </summary>
    internal static void EnsureRecipientLimit(int count, int max)
    {
        if (count <= max) return;

        throw new GraphDeliveryException(
            $"Message has {count} envelope recipients — the configured limit is {max} per message " +
            "(Smtp.MaxRecipients, which must match the sender mailbox's Exchange Online RecipientLimits). " +
            "Split the distribution list or use a group address.",
            isPermanent: true);
    }

    /// <summary>
    /// Logs the parts of a message that cannot survive the MIME → Graph translation, so the
    /// degradation is visible instead of silent. S/MIME and PGP are a Warning: the relay
    /// rebuilds the message, which invalidates the signature the sender relied on.
    /// </summary>
    internal void WarnAboutUnrelayableContent(
        MimeMessage mime, MimeMessageSplitter.SplitResult split, string messageId)
    {
        // Content-type based (MimeProtection), not MimeKit's MultipartSigned/MultipartEncrypted
        // classes: those only appear when the cryptography assembly has registered its parser
        // hooks, so a type check would silently stop warning if that ever changes.
        if (MimeProtection.Classify(mime) != MimeProtectionKind.None)
            _logger.LogWarning(
                "[GraphApi] {MessageId} is S/MIME/PGP protected — Graph delivery rebuilds the message, " +
                "so the signature will not verify at the recipient (encrypted parts arrive as an attachment)",
                messageId);

        // A Graph message body is single-typed: with both renderings present the HTML one
        // wins and the plain-text alternative cannot come along. Debug rather than Warning
        // on purpose — this is the normal shape of almost every HTML mail, and Exchange
        // regenerates a text version, so warning here would drown the real warnings.
        if (split.HtmlBody is not null && split.TextBody is not null)
            _logger.LogDebug(
                "[GraphApi] {MessageId}: plain-text alternative not carried over — the Graph message body " +
                "holds one rendering and the HTML one takes precedence (Exchange regenerates the text part)",
                messageId);

        // Headers Graph has no place for: it accepts custom internet headers only with an
        // "x-" prefix, so everything else (Date, Received, List-*, Auto-Submitted, …) is
        // dropped. Per-message flow detail → Debug.
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            var dropped = mime.Headers
                .Select(h => h.Field)
                .Where(f => !f.StartsWith("x-", StringComparison.OrdinalIgnoreCase)
                         && !RelayedHeaders.Contains(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (dropped.Count > 0)
                _logger.LogDebug(
                    "[GraphApi] {MessageId}: {Count} header(s) not carried over (Graph accepts custom headers only with an x- prefix): {Headers}",
                    messageId, dropped.Count, string.Join(", ", dropped));
        }
    }

    // -------------------------------------------------------------------------
    // GraphServiceClient lifecycle — client creation and certificate loading
    // live in GraphClientProvider (shared with GraphDirectoryGateway).
    // -------------------------------------------------------------------------

    private GraphServiceClient GetOrCreateClient(GraphApiOptions opts) =>
        _clientProvider.GetClient(opts);

    // -------------------------------------------------------------------------
    // Delivery paths
    // -------------------------------------------------------------------------

    /// <summary>
    /// Retry policy for the non-idempotent mailbox writes of the delivery path (sendMail,
    /// draft create/send, upload-session create). The SDK's default retries 429, 503 and 504
    /// up to three times within seconds; here only 429 is kept:
    ///   - 429 means Graph refused the request before running it and says when to come back
    ///     (Retry-After) — retrying in place is safe and cheap.
    ///   - 504 gives no such guarantee: Exchange may still complete the send behind the timed-out
    ///     gateway, so an immediate resend risks a duplicate at the recipient.
    ///   - 503 from Exchange is mostly a per-mailbox concurrency limit. Three quick resends only add
    ///     load to a mailbox that is already saturated and stall the (sequential) queue for tens of
    ///     seconds per message.
    /// The queue's retry — at the server's Retry-After when it sent one, and holding back the
    /// sender's other messages meanwhile — takes over for 503/504 instead.
    /// </summary>
    internal static RetryHandlerOption MailboxWriteRetryOption() =>
        new() { ShouldRetry = (_, _, response) => ShouldRetryMailboxWrite(response.StatusCode) };

    internal static bool ShouldRetryMailboxWrite(System.Net.HttpStatusCode status) =>
        status == System.Net.HttpStatusCode.TooManyRequests;

    /// <summary>
    /// The <c>client-request-id</c> sent with every delivery request of a message: its queue id,
    /// in the GUID form Graph expects. Graph echoes it and records it server-side, so Microsoft
    /// support can find every request of one queued message from our id alone — across all its
    /// attempts — without anyone digging request ids out of the log. Null for a non-GUID id; the
    /// SDK then generates a random one as before.
    /// </summary>
    internal static string? ClientRequestIdFor(string messageId) =>
        Guid.TryParse(messageId, out var id) ? id.ToString("D") : null;

    /// <summary>Request configuration for a delivery request: correlation id, plus the mailbox-write retry policy.</summary>
    internal static Action<RequestConfiguration<DefaultQueryParameters>> DeliveryRequest(
        string messageId, bool mailboxWrite = true) => rc =>
    {
        if (ClientRequestIdFor(messageId) is { } clientRequestId)
            rc.Headers.Add("client-request-id", clientRequestId);
        if (mailboxWrite)
            rc.Options.Add(MailboxWriteRetryOption());
    };

    /// <summary>
    /// Runs one Graph request and logs at Debug what it did and how long it took, success or not.
    /// Read in sequence, these lines show whether a mailbox gets slower before Exchange starts
    /// refusing it, and that GraphMailer never has more than one request in flight. The time
    /// includes the SDK's in-place 429 retries.
    /// </summary>
    private async Task<T> TimedAsync<T>(string messageId, string operation, string mailbox, Func<Task<T>> request)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var result = await request();
            _logger.LogDebug("[GraphApi] {MessageId}: {Operation} on {Mailbox} succeeded in {ElapsedMs} ms",
                messageId, operation, mailbox, sw.ElapsedMilliseconds);
            return result;
        }
        catch (Exception ex)
        {
            var outcome = TryReadApiFailure(ex, out var failure)
                ? $"HTTP {failure.Status} {failure.Code}"
                : ex.GetType().Name;
            _logger.LogDebug("[GraphApi] {MessageId}: {Operation} on {Mailbox} failed ({Outcome}) after {ElapsedMs} ms",
                messageId, operation, mailbox, outcome, sw.ElapsedMilliseconds);
            throw;
        }
    }

    private Task TimedAsync(string messageId, string operation, string mailbox, Func<Task> request) =>
        TimedAsync<object?>(messageId, operation, mailbox, async () => { await request(); return null; });

    /// <summary>Single-request delivery for messages with small or no attachments.</summary>
    private async Task SendDirectAsync(
        GraphServiceClient client,
        string sendAs,
        MimeMessage mime,
        List<FileAttachment> attachments,
        IReadOnlyList<string> envelopeRecipients,
        string messageId,
        bool saveToSentItems,
        MessageFidelity fidelity,
        CancellationToken ct)
    {
        var requestBody = new SendMailPostRequestBody
        {
            Message = BuildMessage(mime, attachments, envelopeRecipients, fidelity),
            SaveToSentItems = saveToSentItems
        };

        await TimedAsync(messageId, "sendMail", sendAs, () =>
            client.Users[sendAs].SendMail.PostAsync(requestBody, DeliveryRequest(messageId), ct));

        // Attachment count at Information level: operators must be able to see from the
        // default log alone whether a delivered message carried its attachments.
        _logger.LogInformation("[GraphApi] Delivered {MessageId} via sendMail (from: {From}, attachments: {AttachmentCount})",
            messageId, mime.From.ToString(), attachments.Count);
    }

    /// <summary>
    /// Draft + upload-session delivery for messages with large attachments.
    /// Creates a draft, uploads each large attachment via a dedicated upload session,
    /// then sends the draft. Deletes the draft if anything fails.
    ///
    /// This path always leaves a copy in Sent Items: POST /messages/{id}/send has no
    /// saveToSentItems switch. That matches what relayed SMTP mail wants anyway, and
    /// service-generated mail (NDRs, notifications) never carries large attachments.
    /// </summary>
    private async Task SendViaDraftAsync(
        GraphServiceClient client,
        string sendAs,
        MimeMessage mime,
        List<FileAttachment> smallAttachments,
        List<LargeAttachment> largeAttachments,
        IReadOnlyList<string> envelopeRecipients,
        string messageId,
        MessageFidelity fidelity,
        CancellationToken ct)
    {
        var draft = await TimedAsync(messageId, "create draft", sendAs, () =>
            client.Users[sendAs].Messages.PostAsync(
                BuildMessage(mime, smallAttachments, envelopeRecipients, fidelity),
                DeliveryRequest(messageId), ct));

        if (draft?.Id is null)
            throw new InvalidOperationException("[GraphApi] Graph API did not return a draft ID.");

        try
        {
            foreach (var attachment in largeAttachments)
            {
                _logger.LogDebug("[GraphApi] Uploading '{Name}' ({Size:N0} bytes) for {MessageId}",
                    attachment.Name, attachment.Content.Length, messageId);

                await UploadLargeAttachmentAsync(client, sendAs, draft.Id, attachment, messageId, ct);
            }

            await TimedAsync(messageId, "send draft", sendAs, () =>
                client.Users[sendAs].Messages[draft.Id].Send.PostAsync(DeliveryRequest(messageId), ct));

            _logger.LogInformation(
                "[GraphApi] Delivered {MessageId} via draft + upload session (from: {From}, attachments: {AttachmentCount})",
                messageId, mime.From.ToString(), smallAttachments.Count + largeAttachments.Count);
        }
        catch
        {
            // Best-effort draft cleanup so the mailbox doesn't accumulate orphaned drafts
            try
            {
                // Idempotent — the SDK's default retries stay on.
                await TimedAsync(messageId, "delete draft", sendAs, () =>
                    client.Users[sendAs].Messages[draft.Id].DeleteAsync(
                        DeliveryRequest(messageId, mailboxWrite: false), CancellationToken.None));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "[GraphApi] Could not delete orphaned draft {DraftId} after {MessageId} failed",
                    draft.Id, messageId);
            }

            throw;
        }
    }

    // -------------------------------------------------------------------------
    // Large attachment upload
    // -------------------------------------------------------------------------

    /// <summary>
    /// Creates an upload session for a single attachment and uploads it via the SDK's
    /// <see cref="LargeFileUploadTask{T}"/>: slices go through the Graph middleware
    /// pipeline (429/Retry-After and 5xx retries included), and an interrupted upload
    /// is resumed once at the server's NextExpectedRanges instead of restarting from
    /// byte 0.
    /// </summary>
    private async Task UploadLargeAttachmentAsync(
        GraphServiceClient client,
        string sendAs,
        string draftId,
        LargeAttachment attachment,
        string messageId,
        CancellationToken ct)
    {
        var (name, contentType, content, contentId, isInline) = attachment;

        var uploadSession = await TimedAsync(messageId, "create upload session", sendAs, () =>
            client.Users[sendAs].Messages[draftId]
                .Attachments.CreateUploadSession.PostAsync(
                    new CreateUploadSessionPostRequestBody
                    {
                        AttachmentItem = new AttachmentItem
                        {
                            AttachmentType = AttachmentType.File,
                            Name = name,
                            Size = content.Length,
                            ContentType = contentType,
                            ContentId = contentId,
                            IsInline = isInline,
                        }
                    },
                    DeliveryRequest(messageId), ct));

        if (uploadSession?.UploadUrl is null)
            throw new InvalidOperationException(
                $"[GraphApi] Graph API returned no upload URL for attachment '{name}'.");

        using var contentStream = new MemoryStream(content);
        var uploadTask = new LargeFileUploadTask<FileAttachment>(
            uploadSession, contentStream, UploadSliceSize, client.RequestAdapter);

        // Timed as one step: the slices are separate requests inside the SDK's upload task.
        var result = await TimedAsync(messageId, $"upload '{name}' ({content.Length:N0} bytes)", sendAs, async () =>
        {
            try
            {
                return await uploadTask.UploadAsync(cancellationToken: ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "[GraphApi] Upload of attachment '{Name}' was interrupted — resuming at the last confirmed range",
                    name);
                return await uploadTask.ResumeAsync(cancellationToken: ct);
            }
        });

        if (!result.UploadSucceeded)
            throw new InvalidOperationException(
                $"[GraphApi] Upload session for attachment '{name}' did not complete.");
    }

    // -------------------------------------------------------------------------
    // Notification helper (used by AdminNotificationService)
    // -------------------------------------------------------------------------

    public async Task<bool> SendHtmlNotificationAsync(
        string from,
        IEnumerable<string> to,
        string subject,
        string htmlBody,
        GraphInlineImage? inlineImage = null,
        CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!opts.IsConfigured)
        {
            _logger.LogDebug("[GraphApi] SendHtmlNotification skipped – Graph API not configured");
            return false;
        }

        try
        {
            var client = GetOrCreateClient(opts);
            var message = new Message
            {
                Subject = subject,
                Body = new ItemBody { ContentType = BodyType.Html, Content = htmlBody },
                ToRecipients = to.Select(addr =>
                    new Recipient { EmailAddress = new EmailAddress { Address = addr } }).ToList()
            };

            if (inlineImage is not null)
            {
                // CID inline image: ContentId matches the <img src="cid:…"> in the HTML body;
                // IsInline keeps it out of the visible attachment list.
                message.Attachments =
                [
                    new FileAttachment
                    {
                        Name = "chart.png",
                        ContentType = inlineImage.ContentType,
                        ContentBytes = inlineImage.Bytes,
                        ContentId = inlineImage.ContentId,
                        IsInline = true,
                    }
                ];
            }

            await client.Users[from].SendMail.PostAsync(
                new SendMailPostRequestBody { Message = message, SaveToSentItems = false },
                cancellationToken: ct);
            return true;
        }
        catch (Exception ex)
        {
            // Reports must never crash the scheduler
            _logger.LogWarning(ex, "[GraphApi] Failed to send HTML notification: {Subject}", subject);
            return false;
        }
    }

    public async Task SendNotificationWithAttachmentAsync(
        string from,
        IEnumerable<string> to,
        string subject,
        string bodyHtml,
        string attachmentName,
        byte[] attachmentBytes,
        string attachmentContentType,
        CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!opts.IsConfigured)
            throw new InvalidOperationException("Graph API is not configured; cannot send the email.");

        // Inline attachment via sendMail — fine for the small backup files (< 3 MB request cap).
        var client = GetOrCreateClient(opts);
        var message = new Message
        {
            Subject = subject,
            Body = new ItemBody { ContentType = BodyType.Html, Content = bodyHtml },
            ToRecipients = to.Select(addr =>
                new Recipient { EmailAddress = new EmailAddress { Address = addr } }).ToList(),
            Attachments =
            [
                new FileAttachment
                {
                    Name = attachmentName,
                    ContentType = attachmentContentType,
                    ContentBytes = attachmentBytes,
                }
            ],
        };

        await client.Users[from].SendMail.PostAsync(
            new SendMailPostRequestBody { Message = message, SaveToSentItems = false },
            cancellationToken: ct);
    }
}
