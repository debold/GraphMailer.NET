using GraphMailer.Service.Configuration;
using GraphMailer.Service.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace GraphMailer.Tests.Unit.Services;

public sealed class MailQueueWriterTests : IDisposable
{
    private readonly string _workDir = Path.Combine(Path.GetTempPath(), "mailqueue-tests-" + Guid.NewGuid().ToString("N"));

    public MailQueueWriterTests()
    {
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_workDir))
            Directory.Delete(_workDir, recursive: true);
    }

    private MailQueueWriter CreateSut(ILogger<MailQueueWriter>? logger = null, LogFilesOptions? logFiles = null)
    {
        var monitor = Substitute.For<IOptionsMonitor<MailQueueOptions>>();
        monitor.CurrentValue.Returns(new MailQueueOptions { MailDir = _workDir });
        IOptionsMonitor<LogFilesOptions>? logMonitor = null;
        if (logFiles is not null)
        {
            logMonitor = Substitute.For<IOptionsMonitor<LogFilesOptions>>();
            logMonitor.CurrentValue.Returns(logFiles);
        }
        return new MailQueueWriter(monitor, logger ?? NullLogger<MailQueueWriter>.Instance, logFiles: logMonitor);
    }

    [Fact]
    public async Task WriteAsync_MessageDetailsOff_QueuedLineHasRecipientCountButNoAddressOrSubject()
    {
        var logger = new FakeLogger<MailQueueWriter>();
        var sut = CreateSut(logger, new LogFilesOptions { MessageDetails = false });

        await sut.WriteAsync("from@test.com", ["to1@test.com", "to2@test.com"], "1.2.3.4",
            "Subject: Salary review\r\n\r\nBody"u8.ToArray());

        var line = logger.EntriesAt(LogLevel.Information).Single(e => e.Message.Contains("[MailQueue] Queued"));
        line.Message.Should().Contain("From: from@test.com").And.Contain("Recipients: 2");
        line.Message.Should().NotContain("to1@test.com").And.NotContain("Salary review");
    }

    [Fact]
    public async Task WriteAsync_MessageDetailsOn_QueuedLineNamesRecipientsAndSubject()
    {
        var logger = new FakeLogger<MailQueueWriter>();
        var sut = CreateSut(logger, new LogFilesOptions { MessageDetails = true });

        await sut.WriteAsync("from@test.com", ["to1@test.com", "to2@test.com"], "1.2.3.4",
            "Subject: Salary review\r\n\r\nBody"u8.ToArray());

        logger.EntriesAt(LogLevel.Information).Should().ContainSingle(e =>
            e.Message.Contains("[MailQueue] Queued") &&
            e.Message.Contains("To: to1@test.com, to2@test.com") &&
            e.Message.Contains("Subject: Salary review"));
    }

    [Fact]
    public async Task WriteAsync_NoLogFilesOptions_LeavesSubjectOutOfTheLog()
    {
        var logger = new FakeLogger<MailQueueWriter>();
        var sut = CreateSut(logger);

        await sut.WriteAsync("from@test.com", ["to1@test.com"], "1.2.3.4",
            "Subject: Salary review\r\n\r\nBody"u8.ToArray());

        logger.Entries.Should().NotContain(e => e.Message.Contains("Salary review"));
    }

    [Fact]
    public async Task WriteAsync_WithWakeSignal_SignalsTheQueuedMessageId()
    {
        var monitor = Substitute.For<IOptionsMonitor<MailQueueOptions>>();
        monitor.CurrentValue.Returns(new MailQueueOptions { MailDir = _workDir });
        var wake = new QueueWakeSignal();
        var sut = new MailQueueWriter(monitor, NullLogger<MailQueueWriter>.Instance, wake);

        var meta = await sut.WriteAsync("sender@example.com", ["rcpt@example.com"], "127.0.0.1",
            "Subject: Test\r\n\r\nHello"u8.ToArray());

        wake.TryTake(out var signalled).Should().BeTrue();
        signalled.Should().Be(meta.MessageId);
        File.Exists(Path.Combine(_workDir, "queue", signalled + ".meta.json")).Should().BeTrue(
            "the signal comes only once both files are in place");
    }

    [Fact]
    public async Task WriteAsync_CreatesEmlAndMetaFiles()
    {
        var sut = CreateSut();
        var body = "Subject: Test\r\n\r\nHello"u8.ToArray();

        await sut.WriteAsync("sender@example.com", ["rcpt@example.com"], "127.0.0.1", body);

        var queuePath = Path.Combine(_workDir, "queue");
        var emlFiles = Directory.GetFiles(queuePath, "*.eml");
        var metaFiles = Directory.GetFiles(queuePath, "*.meta.json");

        emlFiles.Should().HaveCount(1);
        metaFiles.Should().HaveCount(1);
    }

    [Fact]
    public async Task WriteAsync_EmlContainsCorrectBytes()
    {
        var sut = CreateSut();
        var body = "Subject: Hello\r\n\r\nBody text"u8.ToArray();

        await sut.WriteAsync("a@b.com", ["x@y.com"], "10.0.0.1", body);

        var queuePath = Path.Combine(_workDir, "queue");
        var eml = File.ReadAllBytes(Directory.GetFiles(queuePath, "*.eml")[0]);
        eml.Should().Equal(body);
    }

    [Fact]
    public async Task WriteAsync_MetaContainsCorrectFields()
    {
        var sut = CreateSut();

        await sut.WriteAsync("from@test.com", ["to1@test.com", "to2@test.com"], "1.2.3.4", "Subject: t\r\n\r\ndata"u8.ToArray());

        var queuePath = Path.Combine(_workDir, "queue");
        var metaJson = File.ReadAllText(Directory.GetFiles(queuePath, "*.meta.json")[0]);

        metaJson.Should().Contain("from@test.com");
        metaJson.Should().Contain("to1@test.com");
        metaJson.Should().Contain("to2@test.com");
        metaJson.Should().Contain("1.2.3.4");
        metaJson.Should().Contain("\"Status\": \"queued\"");
    }

    [Fact]
    public async Task WriteAsync_MultipleMessages_EachGetUniqueId()
    {
        var sut = CreateSut();
        var body = "Subject: t\r\n\r\ntest"u8.ToArray();

        await sut.WriteAsync("a@b.com", ["c@d.com"], "127.0.0.1", body);
        await sut.WriteAsync("a@b.com", ["c@d.com"], "127.0.0.1", body);

        var queuePath = Path.Combine(_workDir, "queue");
        Directory.GetFiles(queuePath, "*.eml").Should().HaveCount(2);
        Directory.GetFiles(queuePath, "*.meta.json").Should().HaveCount(2);
    }

    [Fact]
    public async Task WriteAsync_NoTempFilesLeftOnSuccess()
    {
        var sut = CreateSut();

        await sut.WriteAsync("a@b.com", ["c@d.com"], "127.0.0.1", "Subject: t\r\n\r\nbody"u8.ToArray());

        var queuePath = Path.Combine(_workDir, "queue");
        Directory.GetFiles(queuePath, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public async Task WriteAsync_ReturnsMailMetadataWithCorrectFields()
    {
        var sut = CreateSut();
        var body = "Subject: Test\r\nMessage-ID: <abc@example.com>\r\n\r\nHello"u8.ToArray();

        var meta = await sut.WriteAsync("from@example.com", ["to@example.com"], "10.0.0.1", body);

        meta.From.Should().Be("from@example.com");
        meta.To.Should().ContainSingle().Which.Should().Be("to@example.com");
        meta.ClientIp.Should().Be("10.0.0.1");
        meta.Status.Should().Be("queued");
        meta.MessageId.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task WriteAsync_ExtractsSubjectFromEmlHeaders()
    {
        var sut = CreateSut();
        var body = "Subject: Invoice #42\r\nFrom: sender@x.com\r\n\r\nBody"u8.ToArray();

        var meta = await sut.WriteAsync("sender@x.com", ["rcpt@x.com"], "127.0.0.1", body);

        meta.Subject.Should().Be("Invoice #42");
    }

    [Fact]
    public async Task WriteAsync_ExtractsSmtpMessageIdFromEmlHeaders()
    {
        var sut = CreateSut();
        var body = "Message-ID: <unique-id-123@mail.example.com>\r\nSubject: Hi\r\n\r\nBody"u8.ToArray();

        var meta = await sut.WriteAsync("a@b.com", ["c@d.com"], "127.0.0.1", body);

        meta.SmtpMessageId.Should().Be("unique-id-123@mail.example.com");
    }

    [Fact]
    public async Task WriteAsync_HandlesHeaderFolding()
    {
        var sut = CreateSut();
        var body = "Subject: Long subject\r\n that continues here\r\n\r\nBody"u8.ToArray();

        var meta = await sut.WriteAsync("a@b.com", ["c@d.com"], "127.0.0.1", body);

        meta.Subject.Should().Be("Long subject that continues here");
    }

    [Fact]
    public async Task WriteAsync_DecodesEncodedWordSubject()
    {
        // Regression: RFC 2047 encoded words were stored raw — UTF-8 subjects were
        // unreadable in logs, metrics and the ConfigTool Messages page.
        var sut = CreateSut();
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Grüße aus München"));
        var body = System.Text.Encoding.ASCII.GetBytes($"Subject: =?utf-8?B?{encoded}?=\r\n\r\nBody");

        var meta = await sut.WriteAsync("a@b.com", ["c@d.com"], "127.0.0.1", body);

        meta.Subject.Should().Be("Grüße aus München");
    }

    [Fact]
    public async Task WriteAsync_SubjectAfterLargeHeaderBlock_IsStillExtracted()
    {
        // Regression: the old extractor scanned only the first 8 KB — messages with
        // many Received/DKIM headers lost their Subject and Message-ID in the metadata.
        var sut = CreateSut();
        var received = string.Concat(Enumerable.Repeat(
            "Received: from relay.example.com by mx.example.com with ESMTP id abcdef1234567890abcdef; Thu, 10 Jul 2026 12:00:00 +0000\r\n", 100));
        var body = System.Text.Encoding.ASCII.GetBytes(received + "Subject: After the wall\r\n\r\nBody");

        var meta = await sut.WriteAsync("a@b.com", ["c@d.com"], "127.0.0.1", body);

        meta.Subject.Should().Be("After the wall");
    }

    [Fact]
    public async Task WriteAsync_SubjectLookalikeInBody_IsNotExtracted()
    {
        // The parser must stop at the blank line — a "Subject:" in the body is content.
        var sut = CreateSut();
        var body = "From: a@b.com\r\n\r\nSubject: not a header\r\n"u8.ToArray();

        var meta = await sut.WriteAsync("a@b.com", ["c@d.com"], "127.0.0.1", body);

        meta.Subject.Should().BeEmpty();
    }

    // =========================================================================
    // Reception statistics (attachments, To/Cc/Bcc) — metrics.db schema v2
    // =========================================================================

    private static byte[] BuildMimeMessage(
        string[] to, string[] cc, params (string Name, byte[] Content)[] attachments)
    {
        var message = new MimeKit.MimeMessage();
        message.From.Add(MimeKit.MailboxAddress.Parse("sender@example.com"));
        foreach (var addr in to) message.To.Add(MimeKit.MailboxAddress.Parse(addr));
        foreach (var addr in cc) message.Cc.Add(MimeKit.MailboxAddress.Parse(addr));
        message.Subject = "Attachment test";

        var builder = new MimeKit.BodyBuilder { TextBody = "Body" };
        foreach (var (name, content) in attachments)
            builder.Attachments.Add(name, content);
        message.Body = builder.ToMessageBody();

        using var stream = new MemoryStream();
        message.WriteTo(stream);
        return stream.ToArray();
    }

    [Fact]
    public async Task WriteAsync_CountsAttachmentsAndBytes()
    {
        var sut = CreateSut();
        var body = BuildMimeMessage(
            to: ["rcpt@example.com"], cc: [],
            ("report.pdf", new byte[2048]), ("data.csv", new byte[512]));

        var meta = await sut.WriteAsync("sender@example.com", ["rcpt@example.com"], "127.0.0.1", body);

        meta.AttachmentCount.Should().Be(2);
        meta.AttachmentBytes.Should().BeGreaterThan(0, "raw encoded attachment size is recorded for statistics");
    }

    [Fact]
    public async Task WriteAsync_MalformedAttachmentDisposition_IsCounted()
    {
        // Regression for the 2026-07-22 incident: a Content-Disposition whose type is
        // the file name instead of "attachment" (SecureBlackbox 16). MimeKit's own
        // Attachments view does not count it — the shared splitter must.
        var sut = CreateSut();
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

        var meta = await sut.WriteAsync("sender@example.com", ["rcpt@example.com"], "127.0.0.1",
            System.Text.Encoding.ASCII.GetBytes(eml));

        meta.AttachmentCount.Should().Be(1,
            "the reception statistics must count what Graph delivery will actually send");
        meta.AttachmentBytes.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task WriteAsync_InlineCidImage_IsCountedAsAttachment()
    {
        // Inline images travel in the Graph attachment list (IsInline), so the reception
        // count includes them — keeping received == sent semantics.
        var sut = CreateSut();
        var message = new MimeKit.MimeMessage();
        message.From.Add(MimeKit.MailboxAddress.Parse("sender@example.com"));
        message.To.Add(MimeKit.MailboxAddress.Parse("rcpt@example.com"));
        message.Subject = "Inline image";
        var builder = new MimeKit.BodyBuilder();
        var logo = builder.LinkedResources.Add("logo.png", new byte[128],
            new MimeKit.ContentType("image", "png"));
        logo.ContentId = MimeKit.Utils.MimeUtils.GenerateMessageId();
        builder.HtmlBody = $"""<img src="cid:{logo.ContentId}">""";
        message.Body = builder.ToMessageBody();
        using var stream = new MemoryStream();
        message.WriteTo(stream);

        var meta = await sut.WriteAsync("sender@example.com", ["rcpt@example.com"], "127.0.0.1",
            stream.ToArray());

        meta.AttachmentCount.Should().Be(1);
    }

    [Fact]
    public async Task WriteAsync_NoAttachments_CountsZero()
    {
        var sut = CreateSut();
        var body = BuildMimeMessage(to: ["rcpt@example.com"], cc: []);

        var meta = await sut.WriteAsync("sender@example.com", ["rcpt@example.com"], "127.0.0.1", body);

        meta.AttachmentCount.Should().Be(0);
        meta.AttachmentBytes.Should().Be(0);
    }

    [Fact]
    public async Task WriteAsync_DerivesCcAndBccFromHeadersAndEnvelope()
    {
        // BCC has no header by design: an envelope recipient that appears in neither
        // the To nor the Cc header was blind-copied.
        var sut = CreateSut();
        var body = BuildMimeMessage(to: ["visible@example.com"], cc: ["copy@example.com"]);

        var meta = await sut.WriteAsync(
            "sender@example.com",
            ["visible@example.com", "copy@example.com", "hidden@example.com"],
            "127.0.0.1", body);

        meta.CcCount.Should().Be(1);
        meta.BccCount.Should().Be(1, "hidden@example.com is in the envelope but in no header");
    }

    [Fact]
    public async Task WriteAsync_BccDerivation_IsCaseInsensitive()
    {
        var sut = CreateSut();
        var body = BuildMimeMessage(to: ["visible@example.com"], cc: []);

        var meta = await sut.WriteAsync(
            "sender@example.com", ["VISIBLE@EXAMPLE.COM"], "127.0.0.1", body);

        meta.BccCount.Should().Be(0, "address matching between envelope and headers ignores case");
    }

    [Fact]
    public async Task WriteAsync_UnreadableContent_IsRefusedAndNothingIsQueued()
    {
        // A message MimeKit cannot load can never be delivered through Graph. Refusing it lets the
        // SMTP layer answer 554 at once instead of an NDR a day later.
        var sut = CreateSut();

        var act = () => sut.WriteAsync("a@b.com", ["c@d.com"], "127.0.0.1", Array.Empty<byte>());

        await act.Should().ThrowAsync<UnreadableMessageException>();
        Directory.GetFiles(Path.Combine(_workDir, "queue")).Should().BeEmpty("no file of a refused message may stay behind");
    }

    [Fact]
    public async Task WriteAsync_HeaderlessBodyOnly_IsStillQueued()
    {
        // Plain text without headers is odd but readable — only content MimeKit cannot load at all is refused.
        var sut = CreateSut();

        var meta = await sut.WriteAsync("a@b.com", ["c@d.com"], "127.0.0.1", "\r\njust a body"u8.ToArray());

        meta.AttachmentCount.Should().Be(0);
        Directory.GetFiles(Path.Combine(_workDir, "queue"), "*.eml").Should().HaveCount(1);
    }
}
