using GraphMailer.Service.Configuration;
using GraphMailer.Service.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Graph.Models;
using MimeKit;
using NSubstitute;

namespace GraphMailer.Tests.Unit.Services;

/// <summary>
/// Static delivery logic of <see cref="GraphApiClient"/>:
/// permanent-vs-transient classification of Graph rejections, the total-request-size
/// rebalancing that keeps direct sendMail requests under Graph's hard 4 MB cap, the
/// recipient-count guard, and the MIME → Graph fidelity mapping (inline CID images,
/// importance, custom x-headers, Message-ID/threading).
/// </summary>
public sealed class GraphApiClientTests
{
    // =========================================================================
    // IsPermanentRejection — classification
    // =========================================================================

    [Theory]
    [InlineData(400, "BadRequest")]                       // malformed request — identical resend cannot succeed
    [InlineData(404, "ErrorItemNotFound")]                // sender mailbox/user does not exist
    [InlineData(413, "PayloadTooLarge")]                  // exceeds the 4 MB request cap
    [InlineData(409, "MailboxNotEnabledForRESTAPI")]      // hybrid mailbox without EXO REST — code-based
    [InlineData(403, "ErrorInvalidRecipients")]           // code-based regardless of status
    [InlineData(422, "ErrorRecipientLimitExceeded")]
    [InlineData(500, "ErrorMessageSizeExceeded")]
    [InlineData(200, "ErrorInvalidUser")]
    public void IsPermanentRejection_PermanentCases_ReturnsTrue(int status, string code)
        => GraphErrorClassifier.IsPermanentRejection(status, code).Should().BeTrue();

    [Theory]
    [InlineData(429, "TooManyRequests")]                  // throttling — retry after back-off
    [InlineData(500, "InternalServerError")]              // outage
    [InlineData(503, "ServiceUnavailable")]
    [InlineData(401, "InvalidAuthenticationToken")]       // operator-fixable config problem
    [InlineData(403, "Authorization_RequestDenied")]      // missing permission — operator can grant it
    [InlineData(408, "Timeout")]
    public void IsPermanentRejection_TransientCases_ReturnsFalse(int status, string code)
        => GraphErrorClassifier.IsPermanentRejection(status, code).Should().BeFalse();

    // =========================================================================
    // RebalanceForRequestCap — total-size routing
    // =========================================================================

    private static FileAttachment Att(string name, int sizeBytes) => new()
    {
        Name = name,
        ContentType = "application/octet-stream",
        ContentBytes = new byte[sizeBytes],
    };

    [Fact]
    public void Rebalance_TotalUnderCap_MovesNothing()
    {
        var small = new List<FileAttachment> { Att("a", 1_000_000), Att("b", 1_000_000) };
        var large = new List<GraphMessageBuilder.LargeAttachment>();

        var moved = GraphMessageBuilder.RebalanceForRequestCap(bodyLength: 10_000, small, large);

        moved.Should().Be(0);
        small.Should().HaveCount(2);
        large.Should().BeEmpty();
    }

    [Fact]
    public void Rebalance_IndividuallySmallButCollectivelyLarge_MovesLargestUntilFit()
    {
        // Three attachments below the 3 MB per-attachment threshold, but ~4.6 MB total
        // after base64 — the old per-attachment routing sent this directly and Graph
        // rejected it with 413.
        var small = new List<FileAttachment> { Att("big", 2_000_000), Att("mid", 1_000_000), Att("tiny", 500_000) };
        var large = new List<GraphMessageBuilder.LargeAttachment>();

        var moved = GraphMessageBuilder.RebalanceForRequestCap(bodyLength: 10_000, small, large);

        moved.Should().BeGreaterThan(0);
        large.Select(a => a.Name).Should().Contain("big", "the largest attachment is moved first");
        // The remaining direct payload must fit the budget.
        var estimate = 10_000 + small.Sum(a => (long)a.ContentBytes!.Length * 4 / 3);
        estimate.Should().BeLessThanOrEqualTo(GraphMessageBuilder.MaxDirectRequestBytes);
    }

    [Fact]
    public void Rebalance_HugeBodyAloneOverCap_MovesAllAttachmentsAndStops()
    {
        // A body that alone exceeds the cap cannot be fixed by rebalancing —
        // the loop must terminate (no infinite loop) with every attachment moved.
        var small = new List<FileAttachment> { Att("a", 100_000) };
        var large = new List<GraphMessageBuilder.LargeAttachment>();

        var moved = GraphMessageBuilder.RebalanceForRequestCap(bodyLength: 5_000_000, small, large);

        moved.Should().Be(1);
        small.Should().BeEmpty();
    }

    [Fact]
    public void Rebalance_MovedInlineAttachment_KeepsContentIdAndInlineFlag()
    {
        var inline = Att("logo.png", 3_000_000);
        inline.ContentId = "logo@example.com";
        inline.IsInline = true;
        var small = new List<FileAttachment> { inline };
        var large = new List<GraphMessageBuilder.LargeAttachment>();

        GraphMessageBuilder.RebalanceForRequestCap(bodyLength: 1_000_000, small, large);

        large.Should().ContainSingle();
        large[0].ContentId.Should().Be("logo@example.com");
        large[0].IsInline.Should().BeTrue("a moved inline image must not become a visible attachment");
    }

    // =========================================================================
    // Recipient-count guard
    // =========================================================================

    private static GraphApiClient MakeClient(int maxRecipients)
    {
        var opts = Substitute.For<IOptionsMonitor<GraphApiOptions>>();
        opts.CurrentValue.Returns(new GraphApiOptions
        {
            TenantId = "tenant", ClientId = "client", ClientSecret = "s3cr3t"
        });
        var smtp = Substitute.For<IOptionsMonitor<SmtpOptions>>();
        smtp.CurrentValue.Returns(new SmtpOptions { MaxRecipients = maxRecipients });

        return new GraphApiClient(
            opts,
            smtp,
            new GraphClientProvider(NullLogger<GraphClientProvider>.Instance),
            NullLogger<GraphApiClient>.Instance);
    }

    [Fact]
    public async Task SendAsync_TooManyRecipients_ThrowsPermanentWithoutGraphCall()
    {
        // A non-default limit: this also proves SendAsync reads Smtp.MaxRecipients
        // rather than a hard-coded 500.
        var sut = MakeClient(maxRecipients: 10);
        var recipients = Enumerable.Range(0, 11)
            .Select(i => $"rcpt{i}@example.com").ToList();

        var act = () => sut.SendAsync([1, 2, 3], "sender@example.com", recipients, "msg-too-many", saveToSentItems: true);

        (await act.Should().ThrowAsync<GraphDeliveryException>(
                "over-limit messages must fail fast instead of a doomed Graph call"))
            .Which.IsPermanent.Should().BeTrue();
    }

    [Fact]
    public async Task SendAsync_UnreadableContent_ThrowsPermanentWithoutGraphCall()
    {
        // An empty .eml (a queue file damaged by a power loss) or content MimeKit cannot load
        // fails the same way on every retry — the sender must get the NDR now, not in 24 hours.
        var sut = MakeClient(maxRecipients: 10);

        var act = () => sut.SendAsync([], "sender@example.com", ["rcpt@example.com"], "msg-unreadable", saveToSentItems: true);

        (await act.Should().ThrowAsync<GraphDeliveryException>())
            .Which.IsPermanent.Should().BeTrue();
    }

    [Theory]
    [InlineData(500, 500)]    // exactly at the limit — must pass
    [InlineData(499, 500)]
    [InlineData(700, 800)]    // tenant raised RecipientLimits: mail Exchange accepts must not be rejected here
    [InlineData(1, 1)]
    public void EnsureRecipientLimit_WithinConfiguredLimit_DoesNotThrow(int count, int max)
    {
        var act = () => GraphApiClient.EnsureRecipientLimit(count, max);

        act.Should().NotThrow(
            $"{count} recipients are within the configured limit of {max}");
    }

    [Theory]
    [InlineData(501, 500)]    // default limit, one over
    [InlineData(200, 100)]    // tenant lowered RecipientLimits
    [InlineData(1001, 1000)]  // Microsoft's ceiling, one over
    public void EnsureRecipientLimit_AboveConfiguredLimit_ThrowsPermanent(int count, int max)
    {
        var act = () => GraphApiClient.EnsureRecipientLimit(count, max);

        act.Should().Throw<GraphDeliveryException>(
                "over-limit messages must fail fast instead of a doomed Graph call")
            .Which.IsPermanent.Should().BeTrue(
                "no retry can make an over-limit message deliverable");
    }

    // =========================================================================
    // BuildMessage — MIME → Graph fidelity
    // =========================================================================

    private static MimeMessage BaseMime(Action<MimeMessage>? mutate = null)
    {
        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse("sender@example.com"));
        mime.To.Add(MailboxAddress.Parse("rcpt@example.com"));
        mime.Subject = "Fidelity";
        mime.Body = new TextPart("plain") { Text = "Body" };
        mutate?.Invoke(mime);
        return mime;
    }

    [Fact]
    public void BuildMessage_HighImportance_IsMapped()
    {
        var mime = BaseMime(m => m.Importance = MessageImportance.High);

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.Importance.Should().Be(Importance.High);
    }

    [Fact]
    public void BuildMessage_XPriorityFallback_IsMapped()
    {
        var mime = BaseMime(m => m.XPriority = XMessagePriority.Highest);

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.Importance.Should().Be(Importance.High,
            "legacy senders signal priority via X-Priority instead of the Importance header");
    }

    [Fact]
    public void BuildMessage_MessageIdAndThreadingHeaders_AreForwarded()
    {
        var mime = BaseMime(m =>
        {
            m.MessageId = "original-id@example.com";
            m.InReplyTo = "parent-id@example.com";
            m.References.Add("thread-root@example.com");
        });

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.InternetMessageId.Should().Be("<original-id@example.com>");
        msg.SingleValueExtendedProperties.Should().Contain(p =>
            p.Id == "String 0x1042" && p.Value == "<parent-id@example.com>");   // PidTagInReplyToId
        msg.SingleValueExtendedProperties.Should().Contain(p =>
            p.Id == "String 0x1039" && p.Value!.Contains("<thread-root@example.com>"));   // PidTagInternetReferences
    }

    [Fact]
    public void BuildMessage_CustomXHeaders_AreForwarded_ReservedOnesAreNot()
    {
        var mime = BaseMime(m =>
        {
            m.Headers.Add("X-Legacy-App", "invoice-system");
            m.Headers.Add("X-MS-Exchange-Organization-SCL", "1");   // transport-reserved
            m.Headers.Add("X-Priority", "1");                       // mapped to Importance instead
            m.Headers.Add("Reply-By", "tomorrow");                  // non-x → Graph would reject it
        });

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.InternetMessageHeaders.Should().ContainSingle(h => h.Name == "X-Legacy-App" && h.Value == "invoice-system");
        msg.InternetMessageHeaders.Should().NotContain(h => h.Name!.StartsWith("X-MS-Exchange", StringComparison.OrdinalIgnoreCase));
        msg.InternetMessageHeaders.Should().NotContain(h => h.Name == "X-Priority");
        msg.InternetMessageHeaders.Should().NotContain(h => h.Name == "Reply-By");
    }

    [Fact]
    public void BuildMessage_MoreThanFiveCustomHeaders_AreCappedAtGraphsLimit()
    {
        // Graph rejects a message carrying more than 5 custom headers with 400
        // InvalidInternetMessageHeaderCollection, and 400 is classified permanent —
        // uncapped, an ordinary mail with X-Mailer + X-Spam-* headers would be NDR'd.
        var mime = BaseMime(m =>
        {
            for (var i = 1; i <= 9; i++)
                m.Headers.Add($"X-Scanner-{i}", $"value-{i}");
        });

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.InternetMessageHeaders.Should().HaveCount(GraphMessageBuilder.MaxCustomHeaders);
        msg.InternetMessageHeaders.Should().Contain(h => h.Name == "X-Scanner-1",
            "the first headers in message order are the ones kept");
        msg.InternetMessageHeaders.Should().NotContain(h => h.Name == "X-Scanner-9");
    }

    [Fact]
    public void BuildMessage_WithoutOptionalExtras_OmitsHeadersAndSender()
    {
        var mime = BaseMime(m =>
        {
            m.Headers.Add("X-Legacy-App", "invoice-system");
            m.Sender = MailboxAddress.Parse("shared@example.com");
        });

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"],
            GraphMessageBuilder.MessageFidelity.WithoutOptionalExtras);

        msg.InternetMessageHeaders.Should().BeNull("the retry after a header rejection must not resend them");
        msg.Sender.Should().BeNull();
        msg.Subject.Should().Be("Fidelity", "only the extras are dropped, never the message itself");
        msg.ToRecipients.Should().ContainSingle();
    }

    // =========================================================================
    // BuildMessage — sensitivity, receipts, sender, priority
    // =========================================================================

    [Theory]
    [InlineData("Personal", "1")]
    [InlineData("Private", "2")]
    [InlineData("Company-Confidential", "3")]
    public void BuildMessage_SensitivityHeader_IsMappedToMapiProperty(string header, string expected)
    {
        // Graph's message resource has no sensitivity property (only event does), so
        // PidTagSensitivity is the only carrier for the private/confidential marking.
        var mime = BaseMime(m => m.Headers.Add("Sensitivity", header));

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.SingleValueExtendedProperties.Should().Contain(p =>
            p.Id == "Integer 0x0036" && p.Value == expected);
    }

    [Theory]
    [InlineData("Normal")]
    [InlineData("")]
    public void BuildMessage_NormalOrEmptySensitivity_SetsNoMapiProperty(string header)
    {
        var mime = BaseMime(m => { if (header.Length > 0) m.Headers.Add("Sensitivity", header); });

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        (msg.SingleValueExtendedProperties ?? []).Should().NotContain(p => p.Id == "Integer 0x0036",
            "normal is Graph's default — the property is omitted rather than set to 0");
    }

    [Fact]
    public void BuildMessage_DispositionNotificationTo_RequestsReadReceipt()
    {
        var mime = BaseMime(m => m.Headers.Add("Disposition-Notification-To", "sender@example.com"));

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.IsReadReceiptRequested.Should().BeTrue();
        msg.IsDeliveryReceiptRequested.Should().BeNull("only a read receipt was requested");
    }

    [Fact]
    public void BuildMessage_ReturnReceiptTo_RequestsDeliveryReceipt()
    {
        var mime = BaseMime(m => m.Headers.Add("Return-Receipt-To", "sender@example.com"));

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.IsDeliveryReceiptRequested.Should().BeTrue();
    }

    [Fact]
    public void BuildMessage_NoReceiptHeaders_LeavesFlagsUnset()
    {
        var msg = GraphMessageBuilder.BuildMessage(BaseMime(), [], ["rcpt@example.com"]);

        msg.IsReadReceiptRequested.Should().BeNull();
        msg.IsDeliveryReceiptRequested.Should().BeNull();
    }

    [Fact]
    public void BuildMessage_SenderHeader_IsMapped()
    {
        var mime = BaseMime(m => m.Sender = MailboxAddress.Parse("shared@example.com"));

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.Sender!.EmailAddress!.Address.Should().Be("shared@example.com");
        msg.From!.EmailAddress!.Address.Should().Be("sender@example.com",
            "Sender and From are distinct for shared mailboxes and 'on behalf of' senders");
    }

    [Theory]
    [InlineData(MessagePriority.Urgent, Importance.High)]
    [InlineData(MessagePriority.NonUrgent, Importance.Low)]
    public void BuildMessage_PriorityHeader_IsMappedToImportance(MessagePriority priority, Importance expected)
    {
        var mime = BaseMime(m => m.Priority = priority);

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.Importance.Should().Be(expected, "RFC 2156 Priority is the third priority signal after Importance and X-Priority");
    }

    // =========================================================================
    // BuildMessage — envelope decides delivery, not the headers
    // =========================================================================

    [Fact]
    public void BuildMessage_HeaderRecipientNotInEnvelope_IsNotDeliveredTo()
    {
        // A client that RCPT TO's only a subset of its To: header (per-domain splitting)
        // must not make the relay invent recipients.
        var mime = BaseMime(m => m.To.Add(MailboxAddress.Parse("never-rcpt@example.com")));

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.ToRecipients.Should().ContainSingle()
            .Which.EmailAddress!.Address.Should().Be("rcpt@example.com");
        msg.BccRecipients.Should().BeEmpty();
    }

    [Fact]
    public void BuildMessage_EnvelopeRecipients_AreSplitAcrossToCcAndBcc_WithoutLoss()
    {
        var mime = BaseMime(m => m.Cc.Add(MailboxAddress.Parse("cc@example.com")));

        var msg = GraphMessageBuilder.BuildMessage(mime, [],
            ["rcpt@example.com", "cc@example.com", "blind@example.com"]);

        msg.ToRecipients.Should().ContainSingle(r => r.EmailAddress!.Address == "rcpt@example.com");
        msg.CcRecipients.Should().ContainSingle(r => r.EmailAddress!.Address == "cc@example.com");
        msg.BccRecipients.Should().ContainSingle(r => r.EmailAddress!.Address == "blind@example.com",
            "an envelope address in neither header was blind-copied");
    }

    [Fact]
    public void BuildMessage_ReplyTo_IsNotFilteredAgainstTheEnvelope()
    {
        // Reply-To is not a delivery target — filtering it against the envelope the way
        // To:/Cc: are would break every reply. The two sit next to each other in
        // BuildMessage, so this guards against "making it consistent".
        var mime = BaseMime(m => m.ReplyTo.Add(new MailboxAddress("Support Desk", "support@example.com")));

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        var replyTo = msg.ReplyTo.Should().ContainSingle().Subject;
        replyTo.EmailAddress!.Address.Should().Be("support@example.com");
        replyTo.EmailAddress.Name.Should().Be("Support Desk");
    }

    [Fact]
    public void BuildMessage_RecipientDisplayNames_ArePreserved()
    {
        var mime = BaseMime();
        mime.To.Clear();
        mime.To.Add(new MailboxAddress("Jane Doe", "rcpt@example.com"));

        var msg = GraphMessageBuilder.BuildMessage(mime, [], ["rcpt@example.com"]);

        msg.ToRecipients.Should().ContainSingle()
            .Which.EmailAddress!.Name.Should().Be("Jane Doe",
                "the envelope filter must not strip the display name off a kept address");
    }

    [Fact]
    public void FindNonEnvelopeRecipients_ReportsHeaderOnlyAddresses()
    {
        var mime = BaseMime(m =>
        {
            m.To.Add(MailboxAddress.Parse("ghost@example.com"));
            m.Cc.Add(MailboxAddress.Parse("cc@example.com"));
        });

        var dropped = GraphMessageBuilder.FindNonEnvelopeRecipients(mime, ["rcpt@example.com", "cc@example.com"]);

        dropped.Should().BeEquivalentTo(["ghost@example.com"]);
    }

    // =========================================================================
    // Optional-property rejections — degrade instead of losing the mail
    // =========================================================================

    [Theory]
    [InlineData("InvalidInternetMessageHeaderCollection")]
    [InlineData("ErrorSendAsDenied")]
    [InlineData("ErrorInvalidSender")]
    public void IsOptionalPropertyRejection_RecoverableCodes_ReturnTrue(string code)
        => GraphErrorClassifier.IsOptionalPropertyRejection(code).Should().BeTrue();

    [Theory]
    [InlineData("ErrorInvalidRecipients")]
    [InlineData("MailboxNotEnabledForRESTAPI")]
    [InlineData(null)]
    public void IsOptionalPropertyRejection_OtherCodes_ReturnFalse(string? code)
        => GraphErrorClassifier.IsOptionalPropertyRejection(code).Should().BeFalse();

    [Fact]
    public void IsPermanentRejection_TooManyCustomHeaders_IsNotPermanent()
    {
        // Graph returns this as HTTP 400, which the blanket rule would classify permanent —
        // a mail must never be NDR'd because it carried one X-Spam-Level header too many.
        GraphErrorClassifier.IsPermanentRejection(400, "InvalidInternetMessageHeaderCollection")
            .Should().BeFalse();
    }

    // =========================================================================
    // Size estimation
    // =========================================================================

    [Fact]
    public void Base64Length_MatchesFrameworkEncoding()
    {
        foreach (var size in new[] { 0, 1, 2, 3, 4, 100, 1023 })
            GraphMessageBuilder.Base64Length(size)
                .Should().Be(Convert.ToBase64String(new byte[size]).Length, "size {0}", size);
    }

    [Fact]
    public void EstimateBodyBytes_MultiByteCharacters_CountsUtf8Bytes()
    {
        var mime = BaseMime(m => m.Body = new TextPart("plain") { Text = "Grüße 😀" });

        var estimate = GraphMessageBuilder.EstimateBodyBytes(MimeMessageSplitter.Split(mime));

        estimate.Should().Be(System.Text.Encoding.UTF8.GetByteCount("Grüße 😀"))
            .And.BeGreaterThan("Grüße 😀".Length, "the old estimate compared UTF-16 chars against a byte budget");
    }

    // =========================================================================
    // CollectAttachments — inline CID parts
    // =========================================================================

    [Fact]
    public void CollectAttachments_InlineCidImage_KeepsContentIdAndInlineFlag()
    {
        var mime = BaseMime();
        var image = new MimePart("image", "png")
        {
            Content = new MimeKit.MimeContent(new MemoryStream(new byte[128])),
            ContentDisposition = new ContentDisposition(ContentDisposition.Inline),
            ContentTransferEncoding = ContentEncoding.Base64,
            ContentId = "logo@example.com",
            FileName = "logo.png",
        };
        var html = new TextPart("html") { Text = """<img src="cid:logo@example.com">""" };
        mime.Body = new Multipart("related") { html, image };

        var (small, large) = GraphMessageBuilder.CollectAttachments(mime);

        large.Should().BeEmpty();
        var att = small.Should().ContainSingle().Subject;
        att.ContentId.Should().Be("logo@example.com",
            "without the ContentId the cid: reference in the HTML body breaks");
        att.IsInline.Should().BeTrue("inline images must not show up as visible attachments");
    }

    [Fact]
    public void CollectAttachments_CidImageWithoutDisposition_IsInlineAttachment()
    {
        // Some mailers omit Content-Disposition on cid-referenced resources entirely.
        // The old filter (attachment or inline disposition required) silently dropped them.
        var mime = BaseMime();
        var image = new MimePart("image", "png")
        {
            Content = new MimeKit.MimeContent(new MemoryStream(new byte[64])),
            ContentTransferEncoding = ContentEncoding.Base64,
            ContentId = "chart@example.com",
        };
        var html = new TextPart("html") { Text = """<img src="cid:chart@example.com">""" };
        mime.Body = new Multipart("related") { html, image };

        var (small, large) = GraphMessageBuilder.CollectAttachments(mime);

        large.Should().BeEmpty();
        var att = small.Should().ContainSingle().Subject;
        att.ContentId.Should().Be("chart@example.com");
        att.IsInline.Should().BeTrue("a cid-referenced part without disposition is an embedded resource");
    }

    // =========================================================================
    // CollectAttachments — no silent drops (incident 2026-07-22)
    // =========================================================================

    [Fact]
    public void CollectAttachments_MalformedDispositionToken_IsAttached()
    {
        // Regression for the 2026-07-22 incident: SecureBlackbox 16 writes the file
        // name where RFC 2183 expects the disposition TYPE. §2.8 requires treating
        // any unrecognized type as "attachment" — the part must never be dropped.
        const string eml = """
            From: sender@example.com
            To: rcpt@example.com
            Subject: Anhang Test
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="B"; charset=UTF-8

            --B
            Content-Type: text/html; charset=UTF-8

            <html><body>Hi</body></html>
            --B
            Content-Type: application/octet-stream; name="scan.png"; charset=UTF-8
            Content-Disposition: scan.png; filename="scan.png"
            Content-Transfer-Encoding: base64

            iVBORw0KGgo=
            --B--
            """;
        var mime = MimeMessage.Load(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(eml)));

        var (small, large) = GraphMessageBuilder.CollectAttachments(mime);

        large.Should().BeEmpty();
        var att = small.Should().ContainSingle().Subject;
        att.Name.Should().Be("scan.png");
        att.IsInline.Should().BeFalse();
        att.ContentBytes.Should().NotBeEmpty();

        // …and the body must stay the body: exactly one place per part.
        var msg = GraphMessageBuilder.BuildMessage(mime, small, ["rcpt@example.com"]);
        msg.Body!.ContentType.Should().Be(BodyType.Html);
        msg.Body.Content.Should().Contain("Hi");
    }

    [Fact]
    public void CollectAttachments_TextPlainWithAttachmentDisposition_IsAttached()
    {
        // The old filter excluded text/plain and text/html by MIME type, dropping
        // genuine .txt/.html file attachments regardless of their disposition.
        var mime = BaseMime();
        var notes = new TextPart("plain")
        {
            Text = "attached notes",
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
        };
        notes.ContentDisposition.FileName = "notes.txt";
        mime.Body = new Multipart("mixed") { new TextPart("plain") { Text = "Body" }, notes };

        var (small, large) = GraphMessageBuilder.CollectAttachments(mime);

        large.Should().BeEmpty();
        var att = small.Should().ContainSingle().Subject;
        att.Name.Should().Be("notes.txt");
        att.ContentType.Should().Be("text/plain");
    }

    [Fact]
    public void CollectAttachments_NamedTextPartWithoutDisposition_IsAttached()
    {
        // A text part announcing a file name (Content-Type name parameter) is a file,
        // not a body candidate — even when the mailer sent no Content-Disposition.
        var mime = BaseMime();
        var csv = new TextPart("plain") { Text = "a;b;c" };
        csv.ContentType.Name = "data.csv";
        var html = new TextPart("html") { Text = "<p>Body</p>" };
        mime.Body = new Multipart("mixed") { html, csv };

        var (small, large) = GraphMessageBuilder.CollectAttachments(mime);

        large.Should().BeEmpty();
        small.Should().ContainSingle().Which.Name.Should().Be("data.csv");

        var msg = GraphMessageBuilder.BuildMessage(mime, small, ["rcpt@example.com"]);
        msg.Body!.Content.Should().Contain("Body").And.NotContain("a;b;c",
            "a part must end up in exactly one place — attachment, not also body");
    }

    [Fact]
    public void CollectAttachments_AttachedMessage_IsForwardedAsEmlFile()
    {
        // message/rfc822 parts are not MimeParts — the old OfType<MimePart>() filter
        // dropped the attached mail and hoisted its inner parts instead.
        var inner = BaseMime(m =>
        {
            m.Subject = "Inner mail";
            var builder = new BodyBuilder { TextBody = "inner body" };
            builder.Attachments.Add("inner.pdf", new byte[256]);
            m.Body = builder.ToMessageBody();
        });
        var mime = BaseMime();
        mime.Body = new Multipart("mixed")
        {
            new TextPart("plain") { Text = "see attached mail" },
            new MessagePart("rfc822") { Message = inner },
        };

        var (small, large) = GraphMessageBuilder.CollectAttachments(mime);

        large.Should().BeEmpty();
        var att = small.Should().ContainSingle(
            "the attached mail is one unit; its inner parts must not be hoisted").Subject;
        att.Name.Should().EndWith(".eml");
        att.ContentType.Should().Be("message/rfc822");
        var roundtrip = MimeMessage.Load(new MemoryStream(att.ContentBytes!));
        roundtrip.Subject.Should().Be("Inner mail", "the forwarded .eml must be the byte-exact inner message");
    }

    [Fact]
    public void CollectAttachments_AlternativeBodies_AreNotAttached()
    {
        var mime = BaseMime();
        mime.Body = new MultipartAlternative
        {
            new TextPart("plain") { Text = "plain body" },
            new TextPart("html") { Text = "<p>html body</p>" },
        };

        var (small, large) = GraphMessageBuilder.CollectAttachments(mime);

        small.Should().BeEmpty("alternative renderings of the body are not attachments");
        large.Should().BeEmpty();

        var msg = GraphMessageBuilder.BuildMessage(mime, small, ["rcpt@example.com"]);
        msg.Body!.ContentType.Should().Be(BodyType.Html, "the richest alternative wins, as in every mail client");
        msg.Body.Content.Should().Contain("html body");
    }

    [Fact]
    public void CollectAttachments_SecondTextPartInMixed_IsAttachedNotDropped()
    {
        // Outside multipart/alternative a second text part is content of its own
        // (digest-style mail) — it must survive as an attachment.
        var mime = BaseMime();
        mime.Body = new Multipart("mixed")
        {
            new TextPart("plain") { Text = "first" },
            new TextPart("plain") { Text = "second" },
        };

        var (small, large) = GraphMessageBuilder.CollectAttachments(mime);

        large.Should().BeEmpty();
        var att = small.Should().ContainSingle().Subject;
        System.Text.Encoding.UTF8.GetString(att.ContentBytes!).Should().Contain("second");
    }

    // =========================================================================
    // CollectAttachments — file names for parts that announce none
    // =========================================================================

    [Fact]
    public void CollectAttachments_UnnamedCalendarPart_GetsIcsFileName()
    {
        // A meeting invitation is a text/calendar alternative without a file name. Named
        // "attachment" it reaches the recipient as a nameless blob instead of an invite.
        var mime = BaseMime();
        mime.Body = new Multipart("alternative")
        {
            new TextPart("plain") { Text = "text" },
            new TextPart("calendar") { Text = "BEGIN:VCALENDAR\nEND:VCALENDAR" },
        };

        var (small, _) = GraphMessageBuilder.CollectAttachments(mime);

        small.Should().ContainSingle()
            .Which.Name.Should().EndWith(".ics");
    }

    [Fact]
    public void CollectAttachments_MultipleUnnamedParts_GetDistinctNames()
    {
        var mime = BaseMime();
        mime.Body = new Multipart("mixed")
        {
            new TextPart("plain") { Text = "body" },
            new MimePart("application", "octet-stream")
            {
                Content = new MimeKit.MimeContent(new MemoryStream(new byte[16])),
                ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            },
            new MimePart("application", "octet-stream")
            {
                Content = new MimeKit.MimeContent(new MemoryStream(new byte[16])),
                ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            },
        };

        var (small, _) = GraphMessageBuilder.CollectAttachments(mime);

        small.Should().HaveCount(2);
        small.Select(a => a.Name).Should().OnlyHaveUniqueItems(
            "colliding names make two distinct attachments look like one");
    }

    [Fact]
    public void FallbackFileName_KnownMediaType_GetsMatchingExtension()
    {
        GraphMessageBuilder.FallbackFileName("text/calendar", 1).Should().Be("invite-1.ics");
        GraphMessageBuilder.FallbackFileName("image/png", 2).Should().Be("attachment-2.png");
    }

    // =========================================================================
    // IsMailboxUnavailable — the senders that need the relay mailbox
    // =========================================================================

    [Theory]
    [InlineData(404, "MailboxNotEnabledForRESTAPI")]   // hybrid / on-prem hosted mailbox
    [InlineData(404, "ErrorInvalidUser")]              // distribution group, public folder
    [InlineData(400, "ErrorNonExistentMailbox")]
    [InlineData(400, "ResourceNotFound")]
    [InlineData(400, "Request_ResourceNotFound")]      // mail user without a mailbox
    [InlineData(404, "ErrorItemNotFound")]             // status alone is enough
    [InlineData(200, "mailboxnotenabledforrestapi")]   // codes are compared case-insensitively
    public void IsMailboxUnavailable_SenderHasNoMailbox_ReturnsTrue(int status, string code)
        => GraphErrorClassifier.IsMailboxUnavailable(status, code).Should().BeTrue();

    [Theory]
    [InlineData(403, "ErrorSendAsDenied")]             // mailbox exists, permission missing
    [InlineData(413, "ErrorMessageSizeExceeded")]
    [InlineData(429, "TooManyRequests")]
    [InlineData(500, "InternalServerError")]
    [InlineData(400, "InvalidInternetMessageHeaderCollection")]
    public void IsMailboxUnavailable_OtherRejections_ReturnsFalse(int status, string code)
        => GraphErrorClassifier.IsMailboxUnavailable(status, code).Should().BeFalse();

    [Fact]
    public void IsMailboxUnavailable_NoErrorCode_FallsBackToTheHttpStatus()
    {
        GraphErrorClassifier.IsMailboxUnavailable(404, null).Should().BeTrue();
        GraphErrorClassifier.IsMailboxUnavailable(500, null).Should().BeFalse();
    }

    // =========================================================================
    // IsSendAsRejection — the relay mailbox lacks SendAs on the sender
    // =========================================================================

    [Theory]
    [InlineData("ErrorSendAsDenied")]
    [InlineData("ErrorInvalidSender")]
    [InlineData("errorsendasdenied")]
    public void IsSendAsRejection_SendAsCodes_ReturnsTrue(string code)
        => GraphErrorClassifier.IsSendAsRejection(code).Should().BeTrue();

    [Theory]
    [InlineData("InvalidInternetMessageHeaderCollection")]
    [InlineData("ErrorInvalidUser")]
    [InlineData(null)]
    public void IsSendAsRejection_OtherCodes_ReturnsFalse(string? code)
        => GraphErrorClassifier.IsSendAsRejection(code).Should().BeFalse();

    [Fact]
    public void IsSendAsRejection_IsASubsetOfTheOptionalPropertyRejections()
    {
        // The direct path degrades on a rejected From by dropping the optional extras;
        // the relay path treats the same code as a missing Exchange permission instead.
        GraphErrorClassifier.IsOptionalPropertyRejection("ErrorSendAsDenied").Should().BeTrue();
        GraphErrorClassifier.IsOptionalPropertyRejection("ErrorInvalidSender").Should().BeTrue();
    }

    [Fact]
    public void IsPermanentRejection_SendAsDenied_StaysTransient_SoThePermissionCanStillBeGranted()
    {
        // Exchange takes up to an hour to replicate a new SendAs grant — NDR-ing immediately
        // would throw away mail the operator is in the middle of fixing.
        GraphErrorClassifier.IsPermanentRejection(403, "ErrorSendAsDenied").Should().BeFalse();
    }
}
