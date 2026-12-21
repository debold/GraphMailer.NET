using System.Text.Json;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace GraphMailer.Tests.Unit.Services;

public sealed class QueueProcessorTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "queueprocessor-tests-" + Guid.NewGuid().ToString("N"));

    public QueueProcessorTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static IOptionsMonitor<T> Monitor<T>(T value)
    {
        var monitor = Substitute.For<IOptionsMonitor<T>>();
        monitor.CurrentValue.Returns(value);
        return monitor;
    }

    private static readonly GraphDeliveryResult SendOk =
        new(GraphDeliveryResult.VariantSendMail, AttachmentCount: 0, AttachmentBytes: 0);

    /// <summary>IGraphApiClient substitute whose SendAsync succeeds with a real delivery result.</summary>
    private static IGraphApiClient SucceedingClient()
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(SendOk);
        return client;
    }

    private QueueProcessor CreateProcessor(
        MailQueueOptions? queueOpts = null,
        GraphApiOptions? graphOpts = null,
        IGraphApiClient? graphClient = null,
        IMetricsService? metrics = null,
        IAdminNotificationService? notify = null,
        ISenderRouter? router = null,
        QueueActivity? activity = null,
        QueueWakeSignal? wake = null,
        ILogger<QueueProcessor>? logger = null,
        LogFilesOptions? logFiles = null)
    {
        var opts = queueOpts ?? new MailQueueOptions { MailDir = _tempDir };
        // Ensure MailDir is set when caller provides opts without it
        if (string.IsNullOrEmpty(opts.MailDir))
            opts = new MailQueueOptions
            {
                MailDir = _tempDir,
                PollingIntervalSeconds = opts.PollingIntervalSeconds,
                TransientRetryCount = opts.TransientRetryCount,
                TransientRetryIntervalSeconds = opts.TransientRetryIntervalSeconds,
                RetryIntervalSeconds = opts.RetryIntervalSeconds,
                MessageExpirationHours = opts.MessageExpirationHours,
                BatchSize = opts.BatchSize,
                ArchiveSentEmails = opts.ArchiveSentEmails,
                SentEmailRetentionDays = opts.SentEmailRetentionDays,
                FailedEmailRetentionDays = opts.FailedEmailRetentionDays
            };
        var gOpts = graphOpts ?? new GraphApiOptions
        {
            TenantId = "tenant-id",
            ClientId = "client-id",
            ClientSecret = "s3cr3t"
        };

        // Passthrough routing by default: every sender is its own Graph user key, no relay.
        // Only stubbed when the caller brought no router of its own — stubbing over theirs
        // would quietly replace the routing decision the test is about.
        if (router is null)
        {
            router = Substitute.For<ISenderRouter>();
            router.Resolve(Arg.Any<string>())
                  .Returns(ci => new SenderRoute(ci.Arg<string>(), false, null, false, "test passthrough"));
        }

        return new QueueProcessor(
            Monitor(opts),
            Monitor(gOpts),
            graphClient ?? SucceedingClient(),
            router,
            metrics ?? Substitute.For<IMetricsService>(),
            notify ?? Substitute.For<IAdminNotificationService>(),
            new BlockedMessageRecorder(
                Monitor(opts),
                Monitor(new MalwareScanOptions()),
                Monitor(new MessageRulesOptions()),
                NullLogger<BlockedMessageRecorder>.Instance),
            activity ?? new QueueActivity(),
            logger ?? NullLogger<QueueProcessor>.Instance,
            wake,
            logFiles is null ? null : Monitor(logFiles));
    }

    // =========================================================================
    // Delivered log line: subject and recipients only on request
    // =========================================================================

    [Fact]
    public async Task ProcessBatch_MessageDetailsOff_DeliveredLineHasRecipientCountButNoAddressOrSubject()
    {
        var logger = new FakeLogger<QueueProcessor>();
        var sut = CreateProcessor(logger: logger, logFiles: new LogFilesOptions { MessageDetails = false });
        await EnqueueMessageAsync("msg-log-off");

        await sut.ProcessBatchAsync();

        var line = logger.EntriesAt(LogLevel.Information).Single(e => e.Message.Contains("Delivered msg-log-off"));
        line.Message.Should().Contain("From: sender@example.com").And.Contain("Recipients: 1");
        line.Message.Should().NotContain("rcpt@example.com").And.NotContain("Subject");
    }

    [Fact]
    public async Task ProcessBatch_MessageDetailsOn_DeliveredLineNamesRecipientsAndSubject()
    {
        var logger = new FakeLogger<QueueProcessor>();
        var sut = CreateProcessor(logger: logger, logFiles: new LogFilesOptions { MessageDetails = true });
        await EnqueueMessageAsync("msg-log-on");

        await sut.ProcessBatchAsync();

        logger.EntriesAt(LogLevel.Information).Should().ContainSingle(e =>
            e.Message.Contains("Delivered msg-log-on") &&
            e.Message.Contains("To: rcpt@example.com") &&
            e.Message.Contains("Subject:"));
    }

    /// <summary>Writes a meta.json and an .eml file pair into queue/.</summary>
    private async Task<string> EnqueueMessageAsync(
        string messageId,
        int retryCount = 0,
        DateTime? nextRetryAt = null,
        DateTime? receivedAt = null,
        DateTime? sentAt = null,
        bool isNotification = false,
        string from = "sender@example.com")
    {
        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.CreateDirectory(queueDir);

        var meta = new MailMetadata
        {
            MessageId = messageId,
            From = from,
            To = ["rcpt@example.com"],
            ReceivedAt = receivedAt ?? DateTime.UtcNow,
            ClientIp = "127.0.0.1",
            RetryCount = retryCount,
            Status = "queued",
            NextRetryAt = nextRetryAt,
            SentAt = sentAt,
            IsNotification = isNotification
        };

        var metaPath = Path.Combine(queueDir, $"{messageId}.meta.json");
        var emlPath = Path.Combine(queueDir, $"{messageId}.eml");

        var json = JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata);
        await File.WriteAllTextAsync(metaPath, json);
        await File.WriteAllTextAsync(emlPath, "Subject: Test\r\n\r\nHello");

        return metaPath;
    }

    // =========================================================================
    // Graph API not configured
    // =========================================================================

    [Fact]
    public async Task ProcessBatch_GraphApiNotConfigured_DoesNotProcessFiles()
    {
        // Arrange – an unconfigured GraphApiOptions (empty credentials)
        var sut = CreateProcessor(graphOpts: new GraphApiOptions());
        await EnqueueMessageAsync("msg-not-configured");

        // Act
        await sut.ProcessBatchAsync();

        // Assert – both files still in queue
        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.GetFiles(queueDir, "*.meta.json").Should().HaveCount(1);
        Directory.GetFiles(queueDir, "*.eml").Should().HaveCount(1);
    }

    // =========================================================================
    // Successful delivery
    // =========================================================================

    [Fact]
    public async Task ProcessBatch_EmptyQueue_DoesNotCallGraphClient()
    {
        var client = Substitute.For<IGraphApiClient>();
        var sut = CreateProcessor(graphClient: client);

        Directory.CreateDirectory(Path.Combine(_tempDir, "queue"));

        await sut.ProcessBatchAsync();

        await client.DidNotReceive().SendAsync(
            Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessMessage_DeliverySucceeds_DeletesBothFiles()
    {
        var client = SucceedingClient();
        var sut = CreateProcessor(graphClient: client);
        await EnqueueMessageAsync("msg-delete");

        await sut.ProcessBatchAsync();

        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.GetFiles(queueDir, "*").Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessBatch_BackoffMessagesDoNotConsumeBatchBudget_EligibleMessageIsStillDelivered()
    {
        // Regression: a prefix of BatchSize messages still in their back-off window must not
        // block later, ready messages. Enumeration is by GUID filename, so the back-off
        // entries ("aaa…") sort before the eligible one ("zzz…"); the old Take(BatchSize)
        // logic only ever looked at the back-off prefix and never delivered the ready mail.
        var client = SucceedingClient();
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { MailDir = _tempDir, BatchSize = 10 },
            graphClient: client);

        for (int i = 0; i < 10; i++)
            await EnqueueMessageAsync($"aaa-backoff-{i:00}", retryCount: 1, nextRetryAt: DateTime.UtcNow.AddMinutes(5));
        await EnqueueMessageAsync("zzz-ready");

        await sut.ProcessBatchAsync();

        // The ready message was delivered (both files removed) …
        var queueDir = Path.Combine(_tempDir, "queue");
        File.Exists(Path.Combine(queueDir, "zzz-ready.meta.json")).Should().BeFalse();
        await client.Received(1).SendAsync(
            Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), "zzz-ready", Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        // … while the back-off messages were skipped, not attempted.
        await client.DidNotReceive().SendAsync(
            Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
            Arg.Is<string>(id => id != null && id.StartsWith("aaa-backoff")), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    // =========================================================================
    // Delivery commit / duplicate-send protection
    // =========================================================================

    [Fact]
    public async Task ProcessMessage_MetaAlreadyMarkedSent_CompletesCleanupWithoutResending()
    {
        // Regression: SentAt set means a previous run delivered the message but was
        // interrupted before removing the queue files. A restart must finish the
        // cleanup, never send again (duplicate delivery at the recipient).
        var client = Substitute.For<IGraphApiClient>();
        var sut = CreateProcessor(graphClient: client);
        await EnqueueMessageAsync("msg-already-sent", sentAt: DateTime.UtcNow.AddMinutes(-5));

        await sut.ProcessBatchAsync();

        await client.DidNotReceive().SendAsync(
            Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        Directory.GetFiles(Path.Combine(_tempDir, "queue"), "*").Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessMessage_MetaMarkedSentAndEmlAlreadyGone_ResumedArchiveCommitCompletes()
    {
        // Crash window in archive mode: eml already moved to sent/, queue meta still
        // present. The resumed commit must tolerate the missing eml and finish.
        var client = Substitute.For<IGraphApiClient>();
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { ArchiveSentEmails = true },
            graphClient: client);
        await EnqueueMessageAsync("msg-resume", sentAt: DateTime.UtcNow.AddMinutes(-5));
        File.Delete(Path.Combine(_tempDir, "queue", "msg-resume.eml"));

        await sut.ProcessBatchAsync();

        await client.DidNotReceive().SendAsync(
            Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        File.Exists(Path.Combine(_tempDir, "sent", "msg-resume.meta.json")).Should().BeTrue();
        Directory.GetFiles(Path.Combine(_tempDir, "queue"), "*").Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessMessage_ShutdownStartsDuringSend_CommitStillCompletes()
    {
        // Regression: the post-send commit (metrics, archive/delete) must not run on the
        // shutdown token. A stop request arriving while Graph accepts the message must
        // not leave the files in queue/ (they would be re-sent on the next start).
        using var cts = new CancellationTokenSource();
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cts.Cancel();   // shutdown begins while the send is in flight
                return Task.FromResult(SendOk);
            });
        var sut = CreateProcessor(graphClient: client);
        await EnqueueMessageAsync("msg-shutdown");

        await sut.ProcessBatchAsync(cts.Token);

        Directory.GetFiles(Path.Combine(_tempDir, "queue"), "*").Should().BeEmpty(
            "a message accepted by Graph must be committed even when shutdown started during the send");
    }

    private static IGraphApiClient ClientDoing(Func<CancellationToken, Task<GraphDeliveryResult>> send)
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ci => send(ci.ArgAt<CancellationToken>(7)));
        return client;
    }

    private static Task SendCalls(IGraphApiClient client, int times) =>
        client.Received(times).SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
            Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());

    [Fact]
    public async Task ProcessMessage_ShutdownDuringSend_SendInFlightMayFinish()
    {
        // A stop must not cut off a request Graph may already have accepted: the restart would
        // send the message again. The send in flight gets the grace period to finish.
        using var cts = new CancellationTokenSource();
        var client = ClientDoing(async token =>
        {
            await cts.CancelAsync();                       // the service is asked to stop …
            await Task.Delay(TimeSpan.FromMilliseconds(300), token);   // … while Graph still works on it
            return SendOk;
        });
        var sut = CreateProcessor(graphClient: client);
        await EnqueueMessageAsync("msg-grace");

        await sut.ProcessBatchAsync(cts.Token);

        Directory.GetFiles(Path.Combine(_tempDir, "queue"), "*").Should().BeEmpty(
            "the send finished within the grace period, so the message is delivered and committed");
    }

    [Fact]
    public async Task ProcessMessage_ShutdownGraceExceeded_MessageStaysQueuedWithoutCountingAFailure()
    {
        using var cts = new CancellationTokenSource();
        var client = ClientDoing(async token =>
        {
            await cts.CancelAsync();
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return SendOk;
        });
        var sut = CreateProcessor(graphClient: client);
        sut.ShutdownSendGrace = TimeSpan.FromMilliseconds(100);
        var metaPath = await EnqueueMessageAsync("msg-grace-over");

        var act = () => sut.ProcessBatchAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        var meta = JsonSerializer.Deserialize(await File.ReadAllTextAsync(metaPath), MailMetadataJsonContext.Default.MailMetadata)!;
        meta.RetryCount.Should().Be(0, "a stop is not a failed delivery attempt");
        meta.SentAt.Should().BeNull();
    }

    [Fact]
    public async Task ProcessMessage_SentMarkerCannotBeWritten_MessageIsNeverSentAgain()
    {
        // Graph accepted the message, but the meta file cannot be replaced (disk full, a scanner
        // holding it). The old meta without SentAt must not make the next pass send it again.
        var metaPath = Path.Combine(_tempDir, "queue", "msg-marker.meta.json");
        string? original = null;
        var client = ClientDoing(_ =>
        {
            original = File.ReadAllText(metaPath);
            File.Delete(metaPath);
            Directory.CreateDirectory(metaPath);   // the rename onto the meta file now fails
            return Task.FromResult(SendOk);
        });
        var sut = CreateProcessor(graphClient: client);
        await EnqueueMessageAsync("msg-marker");

        await sut.ProcessBatchAsync();
        Directory.Delete(metaPath);                 // the obstacle is gone, the old meta is back
        await File.WriteAllTextAsync(metaPath, original!);
        await sut.ProcessBatchAsync();

        await SendCalls(client, 1);
        Directory.GetFiles(Path.Combine(_tempDir, "queue"), "*").Should().BeEmpty(
            "the second pass completes the cleanup instead of sending");
    }

    [Fact]
    public async Task ProcessMessage_RetryTimeCannotBeWritten_MessageWaitsInsteadOfRetryingEveryTick()
    {
        // Disk full after a failed attempt: the new retry time cannot be saved, and the old one on
        // disk has already elapsed. The message must wait for its retry anyway, not go to Graph on
        // every polling tick.
        var metaPath = Path.Combine(_tempDir, "queue", "msg-noretrytime.meta.json");
        string? original = null;
        var client = ClientDoing(_ =>
        {
            original = File.ReadAllText(metaPath);
            File.Delete(metaPath);
            Directory.CreateDirectory(metaPath);   // the rename onto the meta file now fails
            throw new GraphDeliveryException("HTTP 503", isPermanent: false);
        });
        var sut = CreateProcessor(graphClient: client);
        await EnqueueMessageAsync("msg-noretrytime");

        await sut.ProcessBatchAsync();
        Directory.Delete(metaPath);
        await File.WriteAllTextAsync(metaPath, original!);
        await sut.ProcessBatchAsync();
        await sut.ProcessBatchAsync();

        await SendCalls(client, 1);
        File.Exists(metaPath).Should().BeTrue("the message stays queued for its retry");
    }

    [Fact]
    public async Task ProcessMessage_RetryTimeCannotBeWritten_RestOfTheBatchIsStillSent()
    {
        var metaPath = Path.Combine(_tempDir, "queue", "msg-a-blocked.meta.json");
        var calls = 0;
        var client = ClientDoing(_ =>
        {
            if (++calls == 1)
            {
                File.Delete(metaPath);
                Directory.CreateDirectory(metaPath);
                throw new GraphDeliveryException("HTTP 503", isPermanent: false);
            }
            return Task.FromResult(SendOk);
        });
        var sut = CreateProcessor(graphClient: client);
        await EnqueueMessageAsync("msg-a-blocked");
        await EnqueueMessageAsync("msg-b-fine");
        // Queue order is the .eml creation time: the blocked message goes first.
        File.SetCreationTimeUtc(Path.Combine(_tempDir, "queue", "msg-a-blocked.eml"), DateTime.UtcNow.AddMinutes(-2));

        await sut.ProcessBatchAsync();

        await SendCalls(client, 2);
        File.Exists(Path.Combine(_tempDir, "queue", "msg-b-fine.meta.json")).Should().BeFalse(
            "a write failure for one message must not end the batch");
    }

    [Fact]
    public async Task ProcessBatch_Pass_ReportsQueueActivity()
    {
        var activity = new QueueActivity();
        activity.Beat(DateTime.UtcNow.AddHours(-1));
        var sut = CreateProcessor(activity: activity);

        await sut.ProcessBatchAsync();

        activity.LastBeatUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task ProcessMessage_ArchiveCannotBeWritten_QueueFilesAreRemovedWithoutCopy()
    {
        // Marc's call: a missing archive copy is better than a duplicate at the recipient.
        var client = SucceedingClient();
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { MailDir = _tempDir, ArchiveSentEmails = true },
            graphClient: client);
        await EnqueueMessageAsync("msg-noarchive");
        Directory.CreateDirectory(Path.Combine(_tempDir, "sent", "msg-noarchive.meta.json"));   // archive write fails

        await sut.ProcessBatchAsync();
        await sut.ProcessBatchAsync();

        await SendCalls(client, 1);
        Directory.GetFiles(Path.Combine(_tempDir, "queue"), "*").Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessMessage_ShutdownDuringPermanentFailure_NdrIsStillSent()
    {
        // The quarantine moves the message out of the queue first. A stop right then must not
        // swallow the NDR: nothing would ever tell the sender.
        using var cts = new CancellationTokenSource();
        var client = ClientDoing(async _ =>
        {
            await cts.CancelAsync();
            throw new GraphDeliveryException("HTTP 400 ErrorInvalidRecipients", isPermanent: true, errorCode: "ErrorInvalidRecipients");
        });
        var notify = Substitute.For<IAdminNotificationService>();
        var sut = CreateProcessor(graphClient: client, notify: notify);
        await EnqueueMessageAsync("msg-quarantine-stop");

        await sut.ProcessBatchAsync(cts.Token);

        await notify.Received(1).SendNdrAsync(Arg.Any<MailMetadata>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await notify.Received(1).NotifyEmailDeliveryFailedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        Directory.GetFiles(Path.Combine(_tempDir, "failed"), "*.eml").Should().HaveCount(1);
    }

    [Fact]
    public async Task ProcessMessage_NdrCannotBeCreated_MessageIsStillQuarantined()
    {
        var notify = Substitute.For<IAdminNotificationService>();
        notify.SendNdrAsync(Arg.Any<MailMetadata>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("disk full"));
        var client = ClientDoing(_ => throw new GraphDeliveryException("HTTP 404", isPermanent: true));
        var sut = CreateProcessor(graphClient: client, notify: notify);
        await EnqueueMessageAsync("msg-ndr-fails");

        await sut.ProcessBatchAsync();

        Directory.GetFiles(Path.Combine(_tempDir, "queue"), "*").Should().BeEmpty();
        Directory.GetFiles(Path.Combine(_tempDir, "failed"), "*.meta.json").Should().HaveCount(1);
    }

    [Fact]
    public async Task ProcessMessage_MetricsFailAfterSend_MessageIsStillCompletedAndNotRetried()
    {
        // Metrics are telemetry: a failing metrics write after a successful send must
        // neither reschedule the message (duplicate) nor block the queue cleanup.
        var metrics = Substitute.For<IMetricsService>();
        metrics.RecordEmailSentAsync(Arg.Any<SentEmailEvent>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("metrics db locked"));
        var client = SucceedingClient();
        var sut = CreateProcessor(graphClient: client, metrics: metrics);
        await EnqueueMessageAsync("msg-metrics-fail");

        await sut.ProcessBatchAsync();

        await client.Received(1).SendAsync(
            Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        Directory.GetFiles(Path.Combine(_tempDir, "queue"), "*").Should().BeEmpty();
    }

    // =========================================================================
    // Last attempt / last error persistence (shown in the ConfigTool Messages page)
    // =========================================================================

    [Fact]
    public async Task ProcessMessage_FailedAttempt_PersistsLastAttemptAndError()
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("HTTP 404 ErrorInvalidUser: mailbox not found"));
        var sut = CreateProcessor(graphClient: client);
        var metaPath = await EnqueueMessageAsync("msg-lasterror");

        var before = DateTime.UtcNow;
        await sut.ProcessBatchAsync();

        var meta = JsonSerializer.Deserialize<MailMetadata>(await File.ReadAllTextAsync(metaPath))!;
        meta.RetryCount.Should().Be(1);
        meta.LastError.Should().Be("HTTP 404 ErrorInvalidUser: mailbox not found");
        meta.LastAttemptAt.Should().NotBeNull();
        meta.LastAttemptAt!.Value.Should().BeOnOrAfter(before.AddSeconds(-1));
    }

    [Fact]
    public async Task ProcessMessage_PermanentFailure_FailedMetaContainsLastAttemptAndError()
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("permanent boom"));
        // MessageExpirationHours = 0 → a message is given up on its first failure
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { MessageExpirationHours = 0 },
            graphClient: client);
        await EnqueueMessageAsync("msg-permanent");

        await sut.ProcessBatchAsync();

        var failedMetaPath = Path.Combine(_tempDir, "failed", "msg-permanent.meta.json");
        File.Exists(failedMetaPath).Should().BeTrue();
        var meta = JsonSerializer.Deserialize<MailMetadata>(await File.ReadAllTextAsync(failedMetaPath))!;
        meta.Status.Should().Be("failed");
        meta.LastError.Should().Be("permanent boom");
        meta.LastAttemptAt.Should().NotBeNull();
        meta.NextRetryAt.Should().BeNull("a permanently failed message has no scheduled retry");
    }

    [Fact]
    public async Task ProcessMessage_DeliveredAfterRetry_SentMetaHasSentAtAndNoNextRetry()
    {
        var client = SucceedingClient();
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { ArchiveSentEmails = true },
            graphClient: client);
        // Simulate a message that already failed once: retry window elapsed
        await EnqueueMessageAsync("msg-retry-ok", retryCount: 1,
            nextRetryAt: DateTime.UtcNow.AddMinutes(-1));

        var before = DateTime.UtcNow;
        await sut.ProcessBatchAsync();

        var sentMetaPath = Path.Combine(_tempDir, "sent", "msg-retry-ok.meta.json");
        File.Exists(sentMetaPath).Should().BeTrue();
        var meta = JsonSerializer.Deserialize<MailMetadata>(await File.ReadAllTextAsync(sentMetaPath))!;
        meta.Status.Should().Be("sent");
        meta.SentAt.Should().NotBeNull();
        meta.SentAt!.Value.Should().BeOnOrAfter(before.AddSeconds(-1));
        meta.NextRetryAt.Should().BeNull("the delivered message must not look like another attempt is pending");
        meta.RetryCount.Should().Be(1, "the failed-attempt history is kept");
    }

    [Fact]
    public async Task ProcessMessage_EmlMissing_FailedMetaContainsReason()
    {
        var sut = CreateProcessor();
        await EnqueueMessageAsync("msg-noeml");
        File.Delete(Path.Combine(_tempDir, "queue", "msg-noeml.eml"));

        await sut.ProcessBatchAsync();

        var failedMetaPath = Path.Combine(_tempDir, "failed", "msg-noeml.meta.json");
        File.Exists(failedMetaPath).Should().BeTrue();
        var meta = JsonSerializer.Deserialize<MailMetadata>(await File.ReadAllTextAsync(failedMetaPath))!;
        meta.LastError.Should().Be("EML file missing from queue directory");
        meta.LastAttemptAt.Should().NotBeNull();
    }

    [Fact]
    public async Task ProcessMessage_DeliverySucceeds_ArchivesFilesWhenEnabled()
    {
        var client = SucceedingClient();
        var opts = new MailQueueOptions { ArchiveSentEmails = true };
        var sut = CreateProcessor(queueOpts: opts, graphClient: client);
        await EnqueueMessageAsync("msg-archive");

        await sut.ProcessBatchAsync();

        var sentDir = Path.Combine(_tempDir, "sent");
        Directory.GetFiles(sentDir, "*.eml").Should().HaveCount(1);
        Directory.GetFiles(sentDir, "*.meta.json").Should().HaveCount(1);

        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.GetFiles(queueDir, "*").Should().BeEmpty();
    }

    // =========================================================================
    // Retry logic
    // =========================================================================

    [Fact]
    public async Task ProcessMessage_FirstDeliveryFails_IncrementsRetryCountAndSetsBackoff()
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
              .ThrowsAsync(new InvalidOperationException("Simulated failure"));

        var sut = CreateProcessor(graphClient: client);
        await EnqueueMessageAsync("msg-retry");

        await sut.ProcessBatchAsync();

        // File must still be in queue (not moved to failed)
        var metaPath = Path.Combine(_tempDir, "queue", "msg-retry.meta.json");
        File.Exists(metaPath).Should().BeTrue();

        var json = await File.ReadAllTextAsync(metaPath);
        var meta = JsonSerializer.Deserialize(json, MailMetadataJsonContext.Default.MailMetadata)!;
        meta.RetryCount.Should().Be(1);
        meta.NextRetryAt.Should().NotBeNull();
        meta.NextRetryAt!.Value.Should().BeAfter(DateTime.UtcNow);
    }

    [Fact]
    public async Task ProcessMessage_ExpirationReached_MovesToFailed()
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
              .ThrowsAsync(new InvalidOperationException("Simulated failure"));

        // 24 h expiration; received 25 h ago → the next failure is past the budget → failed
        var opts = new MailQueueOptions { MessageExpirationHours = 24 };
        var sut = CreateProcessor(queueOpts: opts, graphClient: client);
        await EnqueueMessageAsync("msg-failed", retryCount: 4, receivedAt: DateTime.UtcNow.AddHours(-25));

        await sut.ProcessBatchAsync();

        var failedDir = Path.Combine(_tempDir, "failed");
        Directory.GetFiles(failedDir, "*.meta.json").Should().HaveCount(1);

        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.GetFiles(queueDir, "*").Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessMessage_AfterTransientPhase_UsesSteadyInterval()
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("still down"));
        // RetryCount 7 (beyond the 6 transient retries) → next gap is the steady interval (900 s)
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions
            {
                TransientRetryCount = 6, TransientRetryIntervalSeconds = 300,
                RetryIntervalSeconds = 900, MessageExpirationHours = 24,
            },
            graphClient: client);
        var metaPath = await EnqueueMessageAsync("msg-steady", retryCount: 7,
            nextRetryAt: DateTime.UtcNow.AddMinutes(-1));

        var before = DateTime.UtcNow;
        await sut.ProcessBatchAsync();

        var meta = JsonSerializer.Deserialize<MailMetadata>(await File.ReadAllTextAsync(metaPath))!;
        meta.RetryCount.Should().Be(8);
        meta.NextRetryAt.Should().NotBeNull();
        meta.NextRetryAt!.Value.Should().BeCloseTo(before.AddSeconds(900), TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task ProcessMessage_TransientPhase_UsesTransientInterval()
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("transient"));
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions
            {
                TransientRetryCount = 6, TransientRetryIntervalSeconds = 300,
                RetryIntervalSeconds = 900, MessageExpirationHours = 24,
            },
            graphClient: client);
        var metaPath = await EnqueueMessageAsync("msg-transient"); // first failure → retryCount 1

        var before = DateTime.UtcNow;
        await sut.ProcessBatchAsync();

        var meta = JsonSerializer.Deserialize<MailMetadata>(await File.ReadAllTextAsync(metaPath))!;
        meta.RetryCount.Should().Be(1);
        meta.NextRetryAt!.Value.Should().BeCloseTo(before.AddSeconds(300), TimeSpan.FromSeconds(15));
    }

    // =========================================================================
    // Manual retry (sent back from the failed folder in the ConfigTool)
    // =========================================================================

    /// <summary>Marks a queued message the way the ConfigTool's "Retry delivery" leaves it.</summary>
    private static async Task MarkRequeuedAsync(string metaPath, DateTime requeuedAt, string user = "admin")
    {
        var meta = JsonSerializer.Deserialize(await File.ReadAllTextAsync(metaPath), MailMetadataJsonContext.Default.MailMetadata)!;
        meta.RequeuedAt = requeuedAt;
        meta.RequeuedBy = user;
        meta.RetryCountAtRequeue = meta.RetryCount;
        await File.WriteAllTextAsync(metaPath, JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata));
    }

    private static IGraphApiClient FailingClient(string error = "still down")
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException(error));
        return client;
    }

    [Fact]
    public async Task ProcessMessage_RequeuedAfterExpiry_GetsAFreshWindowAndTheTransientInterval()
    {
        // Received 3 days ago (far past the 24 h window) with 40 failed attempts, then sent back.
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions
            {
                TransientRetryCount = 6, TransientRetryIntervalSeconds = 300,
                RetryIntervalSeconds = 900, MessageExpirationHours = 24,
            },
            graphClient: FailingClient());
        var metaPath = await EnqueueMessageAsync("msg-requeued", retryCount: 40,
            receivedAt: DateTime.UtcNow.AddDays(-3));
        await MarkRequeuedAsync(metaPath, DateTime.UtcNow);

        var before = DateTime.UtcNow;
        await sut.ProcessBatchAsync();

        // Still queued: the window counts from the retry, not from receipt
        File.Exists(metaPath).Should().BeTrue();
        Directory.GetFiles(Path.Combine(_tempDir, "failed"), "*.meta.json").Should().BeEmpty();

        var meta = JsonSerializer.Deserialize(await File.ReadAllTextAsync(metaPath), MailMetadataJsonContext.Default.MailMetadata)!;
        meta.RetryCount.Should().Be(41, "attempt numbers keep counting");
        meta.RequeueRecorded.Should().BeTrue();
        // First failure after the retry → back in the transient phase (300 s, not 900 s)
        meta.NextRetryAt!.Value.Should().BeCloseTo(before.AddSeconds(300), TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task ProcessMessage_RequeuedWindowExpired_MovesToFailedAgain()
    {
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { MessageExpirationHours = 24 },
            graphClient: FailingClient());
        var metaPath = await EnqueueMessageAsync("msg-requeued-old", retryCount: 10,
            receivedAt: DateTime.UtcNow.AddDays(-3));
        await MarkRequeuedAsync(metaPath, DateTime.UtcNow.AddHours(-25));

        await sut.ProcessBatchAsync();

        File.Exists(metaPath).Should().BeFalse();
        Directory.GetFiles(Path.Combine(_tempDir, "failed"), "*.meta.json").Should().HaveCount(1);
    }

    [Fact]
    public async Task ProcessMessage_Requeued_RecordsTheRetryInTheHistoryOnce()
    {
        var metrics = Substitute.For<IMetricsService>();
        var sut = CreateProcessor(graphClient: FailingClient(), metrics: metrics,
            queueOpts: new MailQueueOptions { MessageExpirationHours = 24, TransientRetryIntervalSeconds = 0, TransientRetryCount = 10 });
        var metaPath = await EnqueueMessageAsync("msg-requeued-trace", retryCount: 3,
            receivedAt: DateTime.UtcNow.AddDays(-2));
        var requeuedAt = DateTime.UtcNow.AddSeconds(-5);
        await MarkRequeuedAsync(metaPath, requeuedAt, user: "marc");

        await sut.ProcessBatchAsync();
        await sut.ProcessBatchAsync();   // second failed attempt: no second "sent back" step

        var requeueSteps = TraceCalls(metrics)
            .SelectMany(c => c.Events.Select(e => (c.Status, e)))
            .Where(x => x.e.Stage == TraceStages.Queue)
            .ToList();
        var step = requeueSteps.Should().ContainSingle().Subject;
        step.Status.Should().Be(TraceStatuses.Queued);
        step.e.Outcome.Should().Be(TraceOutcomes.Info);
        step.e.OccurredAtUtc.Should().Be(requeuedAt);
        step.e.Detail.Should().Contain("marc");
    }

    // =========================================================================
    // Permanent vs. transient Graph rejections
    // =========================================================================

    [Fact]
    public async Task ProcessMessage_PermanentGraphRejection_FailsImmediatelyAndSendsNdr()
    {
        // A permanent rejection (e.g. invalid recipient, 404 mailbox) must not churn
        // through the 24 h retry window — the sender gets the NDR right away.
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new GraphDeliveryException(
                "HTTP 404 ErrorInvalidUser: mailbox not found", isPermanent: true,
                new InvalidOperationException("inner")));
        var notify = Substitute.For<IAdminNotificationService>();
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { MessageExpirationHours = 24 },   // window NOT expired
            graphClient: client, notify: notify);
        await EnqueueMessageAsync("msg-permanent-reject");

        await sut.ProcessBatchAsync();

        Directory.GetFiles(Path.Combine(_tempDir, "failed"), "*.meta.json").Should().HaveCount(1);
        Directory.GetFiles(Path.Combine(_tempDir, "queue"), "*").Should().BeEmpty();
        await notify.Received(1).SendNdrAsync(Arg.Any<MailMetadata>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessMessage_TransientGraphRejection_IsRetriedNotFailed()
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new GraphDeliveryException(
                "HTTP 503 ServiceUnavailable", isPermanent: false,
                new InvalidOperationException("inner")));
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { MessageExpirationHours = 24 },
            graphClient: client);
        var metaPath = await EnqueueMessageAsync("msg-transient-reject");

        await sut.ProcessBatchAsync();

        File.Exists(metaPath).Should().BeTrue("a transient rejection stays on the retry schedule");
        var meta = JsonSerializer.Deserialize<MailMetadata>(await File.ReadAllTextAsync(metaPath))!;
        meta.RetryCount.Should().Be(1);
        meta.NextRetryAt.Should().NotBeNull();
    }

    [Fact]
    public async Task ProcessMessage_NotificationMetaFailsPermanently_NoNdrForTheNdr()
    {
        // Loop guard: a failed NDR/notification must not generate an NDR for itself,
        // but the admin delivery-failure notification still fires.
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("still down"));
        var notify = Substitute.For<IAdminNotificationService>();
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { MessageExpirationHours = 0 },   // give up immediately
            graphClient: client, notify: notify);
        await EnqueueMessageAsync("msg-ndr-loop", isNotification: true);

        await sut.ProcessBatchAsync();

        Directory.GetFiles(Path.Combine(_tempDir, "failed"), "*.meta.json").Should().HaveCount(1);
        await notify.DidNotReceive().SendNdrAsync(Arg.Any<MailMetadata>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await notify.Received(1).NotifyEmailDeliveryFailedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // =========================================================================
    // Back-off window
    // =========================================================================

    [Fact]
    public async Task ProcessMessage_BackoffNotElapsed_SkipsMessage()
    {
        var client = Substitute.For<IGraphApiClient>();
        var sut = CreateProcessor(graphClient: client);

        // Back-off window expires far in the future
        await EnqueueMessageAsync("msg-backoff", retryCount: 1, nextRetryAt: DateTime.UtcNow.AddHours(1));

        await sut.ProcessBatchAsync();

        await client.DidNotReceive().SendAsync(
            Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    // =========================================================================
    // Missing EML
    // =========================================================================

    [Fact]
    public async Task ProcessMessage_MissingEmlFile_MovesToFailed()
    {
        var sut = CreateProcessor();

        // Write only the meta.json, no .eml
        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.CreateDirectory(queueDir);
        var meta = new MailMetadata
        {
            MessageId = "msg-noeml",
            From = "s@example.com",
            To = ["r@example.com"],
            Status = "queued"
        };
        await File.WriteAllTextAsync(
            Path.Combine(queueDir, "msg-noeml.meta.json"),
            JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata));

        await sut.ProcessBatchAsync();

        var failedDir = Path.Combine(_tempDir, "failed");
        Directory.GetFiles(failedDir, "*.meta.json").Should().HaveCount(1);
        Directory.GetFiles(queueDir, "*").Should().BeEmpty();
    }

    // =========================================================================
    // Orphaned EML cleanup
    // =========================================================================

    [Fact]
    public async Task ProcessMessage_MetaNamesAnotherMessageId_IsQuarantinedAndTheOtherFileIsNotTouched()
    {
        // Every path of a queued message is built from its id. A meta file whose id points
        // somewhere else ("..\secret") must not make the service read, send or delete that file.
        var graphClient = SucceedingClient();
        var sut = CreateProcessor(graphClient: graphClient);

        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.CreateDirectory(queueDir);
        var outside = Path.Combine(_tempDir, "secret.eml");
        await File.WriteAllTextAsync(outside, "Subject: not yours\r\n\r\n");

        foreach (var sentAt in new DateTime?[] { null, DateTime.UtcNow })
        {
            var name = sentAt is null ? "planted-a" : "planted-b";
            var meta = new MailMetadata
            {
                MessageId = Path.Combine("..", "secret"),
                From = "s@example.com",
                To = ["r@example.com"],
                Status = "queued",
                SentAt = sentAt,   // the "already delivered" branch deletes the .eml it is pointed at
            };
            await File.WriteAllTextAsync(
                Path.Combine(queueDir, $"{name}.meta.json"),
                JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata));
        }

        await sut.ProcessBatchAsync();

        File.Exists(outside).Should().BeTrue("a file outside the message must never be touched");
        await graphClient.DidNotReceiveWithAnyArgs().SendAsync(default!, default!, default!, default!, default);
        Directory.GetFiles(queueDir, "*").Should().BeEmpty();

        var failedDir = Path.Combine(_tempDir, "failed");
        var failedMeta = Path.Combine(failedDir, "planted-a.meta.json");
        File.Exists(failedMeta).Should().BeTrue();
        File.Exists(Path.Combine(failedDir, "planted-b.meta.json")).Should().BeTrue();
        var stored = JsonSerializer.Deserialize(
            await File.ReadAllTextAsync(failedMeta), MailMetadataJsonContext.Default.MailMetadata)!;
        stored.MessageId.Should().Be("planted-a");
        stored.LastError.Should().Contain("different message id");
    }

    [Fact]
    public async Task CleanupOrphanedEmls_StaleTempFile_IsRemovedAndAFreshOneIsKept()
    {
        var sut = CreateProcessor();
        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.CreateDirectory(queueDir);

        var stale = Path.Combine(queueDir, "a.eml.x1y2z3.tmp");
        var fresh = Path.Combine(queueDir, "b.eml.q9w8e7.tmp");
        await File.WriteAllTextAsync(stale, "partial");
        await File.WriteAllTextAsync(fresh, "partial");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-2));

        await sut.Retention.CleanupOrphanedEmlsAsync();

        File.Exists(stale).Should().BeFalse();
        File.Exists(fresh).Should().BeTrue("a write may still be in progress");
    }

    [Fact]
    public async Task CleanupOrphanedEmls_EmlWithoutMeta_MovesToFailed()
    {
        var sut = CreateProcessor();
        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.CreateDirectory(queueDir);

        // Write only an .eml, no matching .meta.json; back-date it past the grace period
        var orphanPath = Path.Combine(queueDir, "orphan.eml");
        await File.WriteAllTextAsync(orphanPath, "Subject: Orphan\r\n\r\nBody");
        File.SetCreationTimeUtc(orphanPath, DateTime.UtcNow.AddMinutes(-10));

        await sut.Retention.CleanupOrphanedEmlsAsync();

        var failedDir = Path.Combine(_tempDir, "failed");
        File.Exists(Path.Combine(failedDir, "orphan.eml")).Should().BeTrue();
        File.Exists(Path.Combine(failedDir, "orphan.meta.json")).Should().BeTrue();
        Directory.GetFiles(queueDir, "*").Should().BeEmpty();
    }

    [Fact]
    public async Task CleanupOrphanedEmls_FreshOrphan_IsLeftForTheNextPass()
    {
        // The cleanup now also runs hourly: an .eml younger than the grace period may be
        // a message whose meta rename is still in flight — it must not be quarantined.
        var sut = CreateProcessor();
        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.CreateDirectory(queueDir);
        var orphanPath = Path.Combine(queueDir, "fresh-orphan.eml");
        await File.WriteAllTextAsync(orphanPath, "Subject: Fresh\r\n\r\nBody");

        await sut.Retention.CleanupOrphanedEmlsAsync();

        File.Exists(orphanPath).Should().BeTrue("orphans inside the grace period are left alone");
    }

    [Fact]
    public async Task CleanupOrphanedEmls_EmlWithMatchingMeta_IsNotTouched()
    {
        var sut = CreateProcessor();
        await EnqueueMessageAsync("msg-complete");

        await sut.Retention.CleanupOrphanedEmlsAsync();

        // Both files must remain in queue – the pair is complete
        var queueDir = Path.Combine(_tempDir, "queue");
        File.Exists(Path.Combine(queueDir, "msg-complete.eml")).Should().BeTrue();
        File.Exists(Path.Combine(queueDir, "msg-complete.meta.json")).Should().BeTrue();
    }

    // =========================================================================
    // Corrupt files
    // =========================================================================

    [Fact]
    public async Task ProcessBatch_CorruptMetaFile_MovesToFailed()
    {
        var sut = CreateProcessor();
        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.CreateDirectory(queueDir);

        // Write invalid JSON as the meta file
        await File.WriteAllTextAsync(Path.Combine(queueDir, "msg-corrupt.meta.json"), "{ not valid json }}}");
        await File.WriteAllTextAsync(Path.Combine(queueDir, "msg-corrupt.eml"), "Subject: Corrupt\r\n\r\nBody");

        await sut.ProcessBatchAsync();

        var failedDir = Path.Combine(_tempDir, "failed");
        File.Exists(Path.Combine(failedDir, "msg-corrupt.meta.json")).Should().BeTrue();
        File.Exists(Path.Combine(failedDir, "msg-corrupt.eml")).Should().BeTrue();
        Directory.GetFiles(queueDir, "*").Should().BeEmpty();
    }

    // =========================================================================
    // Quarantine paths must not be silent (the SMTP client already got 250 OK)
    // =========================================================================

    [Fact]
    public async Task ProcessBatch_CorruptMetaFile_NotifiesAdmin()
    {
        // Regression: quarantining used to be log-only — the mail vanished without
        // any NDR or admin notification.
        var notify = Substitute.For<IAdminNotificationService>();
        var sut = CreateProcessor(notify: notify);
        var queueDir = Path.Combine(_tempDir, "queue");
        Directory.CreateDirectory(queueDir);
        await File.WriteAllTextAsync(Path.Combine(queueDir, "msg-corrupt-notify.meta.json"), "{ not json }}}");
        await File.WriteAllTextAsync(Path.Combine(queueDir, "msg-corrupt-notify.eml"), "Subject: X\r\n\r\nBody");

        await sut.ProcessBatchAsync();

        await notify.Received(1).NotifyEmailDeliveryFailedAsync(
            "msg-corrupt-notify", Arg.Is<string>(s => s != null && s.Contains("Corrupt")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessMessage_EmlMissing_SendsNdrAndNotifiesAdmin()
    {
        var notify = Substitute.For<IAdminNotificationService>();
        var sut = CreateProcessor(notify: notify);
        await EnqueueMessageAsync("msg-noeml-notify");
        File.Delete(Path.Combine(_tempDir, "queue", "msg-noeml-notify.eml"));

        await sut.ProcessBatchAsync();

        await notify.Received(1).NotifyEmailDeliveryFailedAsync(
            "msg-noeml-notify", Arg.Any<string>(), Arg.Any<CancellationToken>());
        await notify.Received(1).SendNdrAsync(
            Arg.Is<MailMetadata>(m => m != null && m.MessageId == "msg-noeml-notify"), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // =========================================================================
    // FIFO ordering
    // =========================================================================

    // =========================================================================
    // Throttled mailbox — hold back its other messages
    // =========================================================================

    private static GraphDeliveryException Throttled() => new(
        "HTTP 503 ErrorDirectoryConcurrencyLimit: \"Directory Concurrency Limit Reached\"",
        isPermanent: false, errorCode: "ErrorDirectoryConcurrencyLimit", isThrottled: true);

    /// <summary>Client that fails every send from <paramref name="throttledSender"/> as throttled and records all attempts.</summary>
    private static IGraphApiClient ThrottlingClient(string throttledSender, List<string> attempts, Exception? failure = null)
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                lock (attempts) attempts.Add(ci.ArgAt<string>(3));   // deliveries run in parallel
                return ci.ArgAt<string>(1) == throttledSender
                    ? Task.FromException<GraphDeliveryResult>(failure ?? Throttled())
                    : Task.FromResult(SendOk);
            });
        return client;
    }

    private async Task EnqueueInOrderAsync(params (string Id, string From)[] messages)
    {
        var queueDir = Path.Combine(_tempDir, "queue");
        for (var i = 0; i < messages.Length; i++)
        {
            await EnqueueMessageAsync(messages[i].Id, from: messages[i].From);
            File.SetCreationTimeUtc(Path.Combine(queueDir, $"{messages[i].Id}.eml"),
                DateTime.UtcNow.AddMinutes(-10 + i));
        }
    }

    private MailMetadata ReadQueuedMeta(string messageId) =>
        JsonSerializer.Deserialize(
            File.ReadAllText(Path.Combine(_tempDir, "queue", $"{messageId}.meta.json")),
            MailMetadataJsonContext.Default.MailMetadata)!;

    [Fact]
    public async Task ProcessBatch_ThrottledMailbox_HoldsItsOtherMessages_OtherSendersStillDelivered()
    {
        // Regression: Exchange throttled one sender mailbox for hours; every one of its
        // messages was tried in turn, hammering the saturated mailbox and stalling all other senders.
        var attempts = new List<string>();
        var sut = CreateProcessor(graphClient: ThrottlingClient("busy@example.com", attempts));
        await EnqueueInOrderAsync(
            ("busy-1", "busy@example.com"),
            ("busy-2", "busy@example.com"),
            ("other-1", "other@example.com"),
            ("busy-3", "busy@example.com"));

        await sut.ProcessBatchAsync();

        attempts.Should().BeEquivalentTo(["busy-1", "other-1"], "one throttled attempt holds the rest of that mailbox");
        File.Exists(Path.Combine(_tempDir, "queue", "other-1.meta.json")).Should().BeFalse("the other sender is delivered");
        ReadQueuedMeta("busy-1").RetryCount.Should().Be(1);
        foreach (var held in new[] { "busy-2", "busy-3" })
        {
            var meta = ReadQueuedMeta(held);
            meta.RetryCount.Should().Be(0, "a held message was never attempted and keeps its full retry budget");
            meta.NextRetryAt.Should().BeNull();
        }
    }

    [Fact]
    public async Task ProcessBatch_ThrottledMailbox_StaysHeldOnTheNextTick()
    {
        var attempts = new List<string>();
        var sut = CreateProcessor(graphClient: ThrottlingClient("busy@example.com", attempts));
        await EnqueueInOrderAsync(("busy-1", "busy@example.com"), ("busy-2", "busy@example.com"));

        await sut.ProcessBatchAsync();
        await sut.ProcessBatchAsync();

        attempts.Should().Equal("busy-1");
    }

    [Fact]
    public async Task ProcessBatch_HoldElapsed_NextMessageGoesOutAsProbe()
    {
        // The hold lasts exactly as long as the failed message's own retry interval — zero here.
        var attempts = new List<string>();
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { TransientRetryIntervalSeconds = 0 },
            graphClient: ThrottlingClient("busy@example.com", attempts));
        await EnqueueInOrderAsync(("busy-1", "busy@example.com"), ("busy-2", "busy@example.com"));

        await sut.ProcessBatchAsync();

        attempts.Should().Equal("busy-1", "busy-2");
    }

    [Fact]
    public async Task ProcessBatch_HeldMailbox_ExpiredMessageStillGetsItsFinalAttempt()
    {
        // A mailbox throttled for the whole expiration window must not keep mail from its NDR.
        var attempts = new List<string>();
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { MessageExpirationHours = 24 },
            graphClient: ThrottlingClient("busy@example.com", attempts));
        await EnqueueInOrderAsync(("busy-1", "busy@example.com"));
        await EnqueueMessageAsync("busy-expired", from: "busy@example.com",
            receivedAt: DateTime.UtcNow.AddHours(-25));
        File.SetCreationTimeUtc(Path.Combine(_tempDir, "queue", "busy-expired.eml"), DateTime.UtcNow);

        await sut.ProcessBatchAsync();

        attempts.Should().Equal("busy-1", "busy-expired");
        File.Exists(Path.Combine(_tempDir, "queue", "busy-expired.meta.json")).Should().BeFalse("it expired and left for the NDR");
        Directory.GetFiles(Path.Combine(_tempDir, "failed"), "*.meta.json").Should().HaveCount(1);
    }

    [Fact]
    public async Task ProcessBatch_NonThrottledFailure_DoesNotHoldTheMailbox()
    {
        // Only throttling says something about the mailbox — any other failure is the message's own.
        var attempts = new List<string>();
        var sut = CreateProcessor(graphClient: ThrottlingClient("busy@example.com", attempts,
            new GraphDeliveryException("HTTP 500 InternalServerError", isPermanent: false)));
        await EnqueueInOrderAsync(("fail-1", "busy@example.com"), ("fail-2", "busy@example.com"));

        await sut.ProcessBatchAsync();

        attempts.Should().Equal("fail-1", "fail-2");
    }

    [Fact]
    public async Task ProcessBatch_ThrottledMailboxRecovered_AllItsMessagesAreDelivered()
    {
        var attempts = new List<string>();
        var throttle = true;
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                attempts.Add(ci.ArgAt<string>(3));
                return throttle
                    ? Task.FromException<GraphDeliveryResult>(Throttled())
                    : Task.FromResult(SendOk);
            });
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { TransientRetryIntervalSeconds = 0 },
            graphClient: client);
        await EnqueueInOrderAsync(("busy-1", "busy@example.com"));

        await sut.ProcessBatchAsync();           // throttled → held (hold elapses immediately)
        throttle = false;
        await EnqueueInOrderAsync(("busy-2", "busy@example.com"), ("busy-3", "busy@example.com"));
        await sut.ProcessBatchAsync();           // probe succeeds → hold lifted for the rest

        attempts.Should().Equal("busy-1", "busy-1", "busy-2", "busy-3");
        Directory.GetFiles(Path.Combine(_tempDir, "queue")).Should().BeEmpty();
    }

    // =========================================================================
    // Server Retry-After takes precedence over the retry schedule
    // =========================================================================

    private static GraphDeliveryException MailboxInfoStale(TimeSpan retryAfter) => new(
        "HTTP 503 MailboxInfoStale: \"Mailbox info is stale.\"",
        isPermanent: false, errorCode: "MailboxInfoStale", isThrottled: true, retryAfter: retryAfter);

    private static readonly MailQueueOptions DefaultSchedule = new()
    {
        TransientRetryCount = 6, TransientRetryIntervalSeconds = 300,
        RetryIntervalSeconds = 900, MessageExpirationHours = 24,
    };

    [Fact]
    public async Task ProcessMessage_ServerSentRetryAfter_RetriesThenNotOnTheSchedule()
    {
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new GraphDeliveryException("HTTP 500 InternalServerError", isPermanent: false,
                retryAfter: TimeSpan.FromSeconds(20)));
        var sut = CreateProcessor(queueOpts: DefaultSchedule, graphClient: client);
        var metaPath = await EnqueueMessageAsync("msg-retry-after", retryCount: 7,
            nextRetryAt: DateTime.UtcNow.AddMinutes(-1));

        var before = DateTime.UtcNow;
        await sut.ProcessBatchAsync();

        var meta = JsonSerializer.Deserialize<MailMetadata>(await File.ReadAllTextAsync(metaPath))!;
        meta.RetryCount.Should().Be(8);
        meta.NextRetryAt!.Value.Should().BeCloseTo(before.AddSeconds(20), TimeSpan.FromSeconds(5),
            "the server's Retry-After wins over the 900 s steady interval, on every attempt");
    }

    [Fact]
    public async Task ProcessBatch_UnavailableMailboxWithRetryAfter_HoldEndsWhenTheServerSaid()
    {
        // Regression (incident 2026-10-12): Exchange answered 503 MailboxInfoStale with
        // Retry-After 5; the mailbox was held for the 5-min transient interval instead and two
        // dozen messages were delivered late. Retry-After 0 makes the hold end at once here.
        var attempts = new List<string>();
        var sut = CreateProcessor(queueOpts: DefaultSchedule,
            graphClient: ThrottlingClient("busy@example.com", attempts, MailboxInfoStale(TimeSpan.Zero)));
        await EnqueueInOrderAsync(("busy-1", "busy@example.com"), ("busy-2", "busy@example.com"));

        var before = DateTime.UtcNow;
        await sut.ProcessBatchAsync();

        attempts.Should().Equal("busy-1", "busy-2");
        ReadQueuedMeta("busy-1").NextRetryAt!.Value.Should().BeCloseTo(before, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ProcessBatch_UnavailableMailboxWithRetryAfter_OtherMessagesWaitUntilThen()
    {
        var attempts = new List<string>();
        var sut = CreateProcessor(queueOpts: DefaultSchedule,
            graphClient: ThrottlingClient("busy@example.com", attempts, MailboxInfoStale(TimeSpan.FromSeconds(30))));
        await EnqueueInOrderAsync(
            ("busy-1", "busy@example.com"),
            ("busy-2", "busy@example.com"),
            ("other-1", "other@example.com"));

        var before = DateTime.UtcNow;
        await sut.ProcessBatchAsync();

        attempts.Should().BeEquivalentTo(["busy-1", "other-1"], "the mailbox is still held while the server's wait runs");
        ReadQueuedMeta("busy-1").NextRetryAt!.Value.Should().BeCloseTo(before.AddSeconds(30), TimeSpan.FromSeconds(5));
        ReadQueuedMeta("busy-2").RetryCount.Should().Be(0);
    }

    [Theory]
    [InlineData(0, "0s")]
    [InlineData(42, "42s")]
    [InlineData(5 * 60 + 3, "5m 3s")]
    [InlineData(3600, "1h 0m 0s")]
    [InlineData(26 * 3600 + 61, "26h 1m 1s")]      // no day unit — hours stay comparable to MessageExpirationHours
    [InlineData(-5, "0s")]                         // clock adjusted between receipt and send
    public void FormatDelay_RendersCompactDuration(int seconds, string expected)
        => QueueProcessor.FormatDelay(TimeSpan.FromSeconds(seconds)).Should().Be(expected);

    [Fact]
    public async Task ProcessBatch_DeliversMessagesInArrivalOrder_NotFilenameOrder()
    {
        // Regression: enumeration by GUID filename is random order — "zzz" queued first
        // must be sent before "aaa" queued later.
        var deliveredOrder = new List<string>();
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ci => { deliveredOrder.Add(ci.ArgAt<string>(3)); return Task.FromResult(SendOk); });
        var sut = CreateProcessor(graphClient: client);

        await EnqueueMessageAsync("zzz-first");
        await EnqueueMessageAsync("aaa-second");
        var queueDir = Path.Combine(_tempDir, "queue");
        File.SetCreationTimeUtc(Path.Combine(queueDir, "zzz-first.eml"), DateTime.UtcNow.AddMinutes(-10));
        File.SetCreationTimeUtc(Path.Combine(queueDir, "aaa-second.eml"), DateTime.UtcNow.AddMinutes(-5));

        await sut.ProcessBatchAsync();

        deliveredOrder.Should().Equal("zzz-first", "aaa-second");
    }

    // =========================================================================
    // Parallel delivery — one at a time per mailbox
    // =========================================================================

    /// <summary>
    /// Client whose sends wait until <paramref name="release"/> completes and that records how many
    /// run at the same time, overall and per sender mailbox.
    /// </summary>
    private sealed class ConcurrencyProbe
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<string, int> _perMailbox = new(StringComparer.OrdinalIgnoreCase);
        private int _running;

        public int MaxRunning { get; private set; }
        public int MaxPerMailbox { get; private set; }
        public List<string> Started { get; } = [];
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Saturated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int SaturateAt { get; init; } = int.MaxValue;

        public IGraphApiClient Client()
        {
            var client = Substitute.For<IGraphApiClient>();
            client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                    Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
                .Returns(ci => SendAsync(ci.ArgAt<string>(1), ci.ArgAt<string>(3)));
            return client;
        }

        private async Task<GraphDeliveryResult> SendAsync(string mailbox, string messageId)
        {
            lock (_lock)
            {
                Started.Add(messageId);
                _running++;
                MaxRunning = Math.Max(MaxRunning, _running);
                _perMailbox[mailbox] = _perMailbox.GetValueOrDefault(mailbox) + 1;
                MaxPerMailbox = Math.Max(MaxPerMailbox, _perMailbox[mailbox]);
                if (_running >= SaturateAt) Saturated.TrySetResult();
            }
            await Release.Task;
            lock (_lock)
            {
                _running--;
                _perMailbox[mailbox]--;
            }
            return SendOk;
        }
    }

    [Fact]
    public async Task ProcessBatch_TwoSenders_AreDeliveredAtTheSameTime()
    {
        // Regression: the queue sent strictly one message after the other — at most one message per
        // Graph round trip, and one slow upload held up every other sender.
        var probe = new ConcurrencyProbe { SaturateAt = 2 };
        var sut = CreateProcessor(graphClient: probe.Client());
        await EnqueueInOrderAsync(("a-1", "a@example.com"), ("b-1", "b@example.com"));

        var pass = sut.ProcessBatchAsync();
        await probe.Saturated.Task.WaitAsync(TimeSpan.FromSeconds(10));
        probe.Release.SetResult();
        await pass;

        probe.MaxRunning.Should().Be(2);
        Directory.GetFiles(Path.Combine(_tempDir, "queue")).Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessBatch_SameSender_NeverTwoAtOnceAndInArrivalOrder()
    {
        var probe = new ConcurrencyProbe();
        probe.Release.SetResult();
        var sut = CreateProcessor(graphClient: probe.Client());
        await EnqueueInOrderAsync(("s-1", "same@example.com"), ("s-2", "same@example.com"), ("s-3", "same@example.com"));

        await sut.ProcessBatchAsync();

        probe.MaxPerMailbox.Should().Be(1, "Exchange's per-mailbox limits see one request at a time from us");
        probe.Started.Should().Equal("s-1", "s-2", "s-3");
    }

    [Fact]
    public async Task ProcessBatch_MoreSendersThanWorkers_ConcurrencyCappedAtMaxParallelSends()
    {
        var probe = new ConcurrencyProbe { SaturateAt = 2 };
        var sut = CreateProcessor(graphClient: probe.Client());
        sut.MaxParallelSends = 2;
        await EnqueueInOrderAsync(
            ("m-1", "one@example.com"), ("m-2", "two@example.com"), ("m-3", "three@example.com"),
            ("m-4", "four@example.com"), ("m-5", "five@example.com"));

        var pass = sut.ProcessBatchAsync();
        await probe.Saturated.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(100);                    // room for a third start, if the cap failed
        probe.MaxRunning.Should().Be(2);
        probe.Release.SetResult();
        await pass;

        probe.Started.Should().HaveCount(5);
        probe.MaxRunning.Should().Be(2);
    }

    [Fact]
    public async Task ProcessBatch_RetryDueAtOnce_AttemptedOncePerPass()
    {
        // A failure whose retry is due immediately must not be retried in a tight loop.
        var attempts = new List<string>();
        var sut = CreateProcessor(
            queueOpts: new MailQueueOptions { TransientRetryIntervalSeconds = 0 },
            graphClient: ThrottlingClient("busy@example.com", attempts,
                new GraphDeliveryException("HTTP 500 InternalServerError", isPermanent: false)));
        await EnqueueInOrderAsync(("fail-1", "busy@example.com"));

        await sut.ProcessBatchAsync();

        attempts.Should().Equal("fail-1");
    }

    [Fact]
    public async Task ProcessBatch_MessageRemovedSinceListing_SkippedWithoutQuarantine()
    {
        // The index still lists a message an operator removed meanwhile: not a damaged message.
        var notify = Substitute.For<IAdminNotificationService>();
        var queueDir = Path.Combine(_tempDir, "queue");
        var client = ClientDoing(_ =>
        {
            File.Delete(Path.Combine(queueDir, "same-2.meta.json"));
            File.Delete(Path.Combine(queueDir, "same-2.eml"));
            return Task.FromResult(SendOk);
        });
        var sut = CreateProcessor(graphClient: client, notify: notify);
        await EnqueueInOrderAsync(("same-1", "same@example.com"), ("same-2", "same@example.com"));

        await sut.ProcessBatchAsync();

        await SendCalls(client, 1);
        Directory.GetFiles(Path.Combine(_tempDir, "failed")).Should().BeEmpty();
        await notify.DidNotReceive().NotifyEmailDeliveryFailedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_MessageQueued_DeliveredWithoutWaitingForThePollingInterval()
    {
        // Regression: new mail waited for the next polling tick (median 4 s queue latency).
        var wake = new QueueWakeSignal();
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = ClientDoing(_ => { delivered.TrySetResult(); return Task.FromResult(SendOk); });
        var queueOpts = new MailQueueOptions { MailDir = _tempDir, PollingIntervalSeconds = 3600 };
        var sut = CreateProcessor(queueOpts: queueOpts, graphClient: client, wake: wake);
        var writer = new MailQueueWriter(Monitor(queueOpts), NullLogger<MailQueueWriter>.Instance, wake);

        await sut.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(200);                // the first full look at the (empty) queue is done
            await writer.WriteAsync("sender@example.com", ["rcpt@example.com"], "127.0.0.1",
                "Subject: Test\r\n\r\nHello"u8.ToArray());

            await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await sut.StopAsync(CancellationToken.None);
        }
    }

    // =========================================================================
    // Sent Items copy
    // =========================================================================

    [Fact]
    public async Task ProcessMessage_RelayedMail_IsSavedToSentItems()
    {
        var client = SucceedingClient();
        var sut = CreateProcessor(graphClient: client);
        await EnqueueMessageAsync("msg-relayed");

        await sut.ProcessBatchAsync();

        await client.Received(1).SendAsync(
            Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), "msg-relayed",
            Arg.Is(true), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessMessage_RelayRoute_TellsTheGraphClientItIsAlreadyRelaying()
    {
        // Regression: the flag was never passed, so the client could not tell a relay send from a
        // direct one. A SendAs rejection then looked like a header-fidelity problem — the message
        // was resent identically, and the Error log naming the permission to grant never appeared,
        // which is the operator's only notification channel for it.
        var client = SucceedingClient();
        var router = Substitute.For<ISenderRouter>();
        router.Resolve(Arg.Any<string>())
              .Returns(new SenderRoute("relay@corp.com", true, null, false, "sender is a mail-enabled group"));
        var sut = CreateProcessor(graphClient: client, router: router);
        await EnqueueMessageAsync("msg-group");

        await sut.ProcessBatchAsync();

        await client.Received(1).SendAsync(
            Arg.Any<byte[]>(), "relay@corp.com", Arg.Any<IReadOnlyList<string>>(), "msg-group",
            Arg.Any<bool>(), Arg.Any<string?>(), Arg.Is(true), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessMessage_DirectRoute_DoesNotClaimToBeRelaying()
        // Otherwise a rejected Sender header on an ordinary mailbox would stop degrading to a
        // send without it, and be misreported as a missing Exchange permission instead.
        => await AssertDirectSendNotFlaggedAsRelayAsync();

    private async Task AssertDirectSendNotFlaggedAsRelayAsync()
    {
        var client = SucceedingClient();
        var sut = CreateProcessor(graphClient: client);
        await EnqueueMessageAsync("msg-direct");

        await sut.ProcessBatchAsync();

        await client.Received(1).SendAsync(
            Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), "msg-direct",
            Arg.Any<bool>(), Arg.Any<string?>(), Arg.Is(false), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessMessage_NotificationMail_IsNotSavedToSentItems()
    {
        // NDRs and admin notifications travel through the same queue; a copy of each one
        // in the sender mailbox's Sent Items would only be noise.
        var client = SucceedingClient();
        var sut = CreateProcessor(graphClient: client);
        await EnqueueMessageAsync("msg-ndr", isNotification: true);

        await sut.ProcessBatchAsync();

        await client.Received(1).SendAsync(
            Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), "msg-ndr",
            Arg.Is(false), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    // =========================================================================
    // Failed-email retention cleanup
    // =========================================================================

    [Fact]
    public void CleanupFailedEmails_ExpiredFile_DeletesBothFiles()
    {
        var sut = CreateProcessor(queueOpts: new MailQueueOptions { FailedEmailRetentionDays = 30 });
        var failedDir = Path.Combine(_tempDir, "failed");
        var metaPath = Path.Combine(failedDir, "old.meta.json");
        var emlPath = Path.Combine(failedDir, "old.eml");
        File.WriteAllText(metaPath, "{}");
        File.WriteAllText(emlPath, "data");
        File.SetLastWriteTimeUtc(metaPath, DateTime.UtcNow.AddDays(-31));

        sut.Retention.CleanupFailedEmails();

        File.Exists(metaPath).Should().BeFalse();
        File.Exists(emlPath).Should().BeFalse();
    }

    [Fact]
    public void CleanupFailedEmails_FileWithinRetention_IsKept()
    {
        var sut = CreateProcessor(queueOpts: new MailQueueOptions { FailedEmailRetentionDays = 30 });
        var metaPath = Path.Combine(_tempDir, "failed", "recent.meta.json");
        File.WriteAllText(metaPath, "{}");

        sut.Retention.CleanupFailedEmails();

        File.Exists(metaPath).Should().BeTrue();
    }

    [Fact]
    public void CleanupFailedEmails_RetentionZero_KeepsEverything()
    {
        var sut = CreateProcessor(queueOpts: new MailQueueOptions { FailedEmailRetentionDays = 0 });
        var metaPath = Path.Combine(_tempDir, "failed", "ancient.meta.json");
        File.WriteAllText(metaPath, "{}");
        File.SetLastWriteTimeUtc(metaPath, DateTime.UtcNow.AddYears(-1));

        sut.Retention.CleanupFailedEmails();

        File.Exists(metaPath).Should().BeTrue("0 disables the failed-mail cleanup (keep forever)");
    }

    // =========================================================================
    // Sent-email retention cleanup
    // =========================================================================

    [Fact]
    public async Task CleanupSentEmails_ArchiveDisabled_DoesNothing()
    {
        var sut = CreateProcessor(queueOpts: new MailQueueOptions { ArchiveSentEmails = false });
        var sentDir = Path.Combine(_tempDir, "sent");
        Directory.CreateDirectory(sentDir);

        await File.WriteAllTextAsync(Path.Combine(sentDir, "old.meta.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(sentDir, "old.eml"), "data");

        await sut.Retention.CleanupSentEmailsAsync();

        // Nothing deleted – archiving is off
        File.Exists(Path.Combine(sentDir, "old.meta.json")).Should().BeTrue();
    }

    [Fact]
    public async Task CleanupSentEmails_FileWithinRetention_IsKept()
    {
        var opts = new MailQueueOptions { ArchiveSentEmails = true, SentEmailRetentionDays = 7 };
        var sut = CreateProcessor(queueOpts: opts);

        var sentDir = Path.Combine(_tempDir, "sent");
        var metaPath = Path.Combine(sentDir, "recent.meta.json");
        await File.WriteAllTextAsync(metaPath, "{}");
        // mtime = now → well within 7-day window, no manipulation needed

        await sut.Retention.CleanupSentEmailsAsync();

        File.Exists(metaPath).Should().BeTrue();
    }

    [Fact]
    public async Task CleanupSentEmails_ExpiredFile_DeletesBothFiles()
    {
        var opts = new MailQueueOptions { ArchiveSentEmails = true, SentEmailRetentionDays = 7 };
        var sut = CreateProcessor(queueOpts: opts);

        var sentDir = Path.Combine(_tempDir, "sent");
        var metaPath = Path.Combine(sentDir, "old.meta.json");
        var emlPath = Path.Combine(sentDir, "old.eml");
        await File.WriteAllTextAsync(metaPath, "{}");
        await File.WriteAllTextAsync(emlPath, "data");

        // Back-date the modification time beyond the retention window
        var expired = DateTime.UtcNow.AddDays(-8);
        File.SetLastWriteTimeUtc(metaPath, expired);

        await sut.Retention.CleanupSentEmailsAsync();

        File.Exists(metaPath).Should().BeFalse();
        File.Exists(emlPath).Should().BeFalse();
    }

    // =========================================================================
    // Message history (Messages page timeline)
    // =========================================================================

    private static List<(string? Status, int? Attempts, IReadOnlyList<MessageTraceEvent> Events)> TraceCalls(IMetricsService metrics)
        => [.. metrics.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IMetricsService.RecordTraceAsync))
            .Select(c => c.GetArguments())
            .Select(a => ((string?)a[1], (int?)a[2], (IReadOnlyList<MessageTraceEvent>)a[3]!))];

    [Fact]
    public async Task Trace_FirstTryDelivery_RecordsSentWithOneAttempt()
    {
        var metrics = Substitute.For<IMetricsService>();
        var sut = CreateProcessor(metrics: metrics);
        await EnqueueMessageAsync("msg-trace-ok");

        await sut.ProcessBatchAsync();

        var call = TraceCalls(metrics).Should().ContainSingle().Subject;
        call.Status.Should().Be(TraceStatuses.Sent);
        call.Attempts.Should().Be(1);
        call.Events.Should().ContainSingle().Which.Summary.Should().Be("Delivered to Exchange Online");
    }

    [Fact]
    public async Task Trace_FailedAttempt_RecordsRetryWithErrorAndNextAttempt()
    {
        var metrics = Substitute.For<IMetricsService>();
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new GraphDeliveryException("HTTP 503 ServiceUnavailable", isPermanent: false));
        var sut = CreateProcessor(graphClient: client, metrics: metrics);
        await EnqueueMessageAsync("msg-trace-retry");

        await sut.ProcessBatchAsync();

        var call = TraceCalls(metrics).Should().ContainSingle().Subject;
        call.Status.Should().Be(TraceStatuses.Queued);
        call.Attempts.Should().Be(1);
        var step = call.Events.Should().ContainSingle().Subject;
        step.Outcome.Should().Be(TraceOutcomes.Retry);
        step.Summary.Should().Be("Attempt 1 failed");
        step.Attempt.Should().Be(1);
        step.Detail.Should().StartWith("HTTP 503 ServiceUnavailable · next attempt in ");
    }

    [Fact]
    public async Task Trace_DeliveryAfterRetries_NamesTheAttempt()
    {
        var metrics = Substitute.For<IMetricsService>();
        var sut = CreateProcessor(metrics: metrics);
        await EnqueueMessageAsync("msg-trace-late", retryCount: 3, receivedAt: DateTime.UtcNow.AddMinutes(-40));

        await sut.ProcessBatchAsync();

        var call = TraceCalls(metrics).Should().ContainSingle().Subject;
        call.Status.Should().Be(TraceStatuses.Sent);
        call.Attempts.Should().Be(4);
        call.Events.Single().Summary.Should().Be("Delivered to Exchange Online on attempt 4");
    }

    [Fact]
    public async Task Trace_PermanentRejection_RecordsTheAttemptAndTheGiveUp()
    {
        var metrics = Substitute.For<IMetricsService>();
        var client = Substitute.For<IGraphApiClient>();
        client.SendAsync(Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new GraphDeliveryException("HTTP 404 ErrorInvalidUser", isPermanent: true));
        var sut = CreateProcessor(graphClient: client, metrics: metrics);
        await EnqueueMessageAsync("msg-trace-perm");

        await sut.ProcessBatchAsync();

        var calls = TraceCalls(metrics);
        calls.Should().HaveCount(2);
        calls[0].Events.Single().Outcome.Should().Be(TraceOutcomes.Failed);
        calls[1].Status.Should().Be(TraceStatuses.Failed);
        calls[1].Events.Single().Summary.Should().Be("Given up, moved to the failed folder");
        calls[1].Events.Single().Detail.Should().Contain("rejected the message permanently").And.Contain("ErrorInvalidUser");
    }

    [Fact]
    public async Task Trace_FailingWrite_NeverChangesDelivery()
    {
        var metrics = Substitute.For<IMetricsService>();
        metrics.RecordTraceAsync(Arg.Any<MessageTraceHeader>(), Arg.Any<string?>(), Arg.Any<int?>(),
                Arg.Any<IReadOnlyList<MessageTraceEvent>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("metrics db locked"));
        var client = SucceedingClient();
        var sut = CreateProcessor(graphClient: client, metrics: metrics);
        await EnqueueMessageAsync("msg-trace-throws");

        await sut.ProcessBatchAsync();

        Directory.GetFiles(Path.Combine(_tempDir, "queue"), "*").Should().BeEmpty("the message was delivered and completed");
    }
}
