using System.Text.Json;
using GraphMailer.ConfigTool.Data;
using GraphMailer.ConfigTool.Services;
using GraphMailer.Service.Services;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// Tests for <see cref="FailedMailRequeue"/>: "Retry delivery" on the Messages page moves a failed
/// message back to the queue in a state the service delivers on its next tick, and never touches
/// a message it cannot send back safely.
/// </summary>
public sealed class FailedMailRequeueTests : IDisposable
{
    private readonly string _mailDir =
        Path.Combine(Path.GetTempPath(), "requeue-tests-" + Guid.NewGuid().ToString("N"));

    private string FailedDir => Path.Combine(_mailDir, "failed");
    private string QueueDir => Path.Combine(_mailDir, "queue");

    public FailedMailRequeueTests()
    {
        Directory.CreateDirectory(FailedDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_mailDir))
            Directory.Delete(_mailDir, recursive: true);
    }

    private MessageRow WriteFailed(string id, DateTime? sentAt = null, int retryCount = 12)
    {
        var meta = new MailMetadata
        {
            MessageId = id,
            From = "app@example.com",
            To = ["rcpt@example.com"],
            Subject = "Report " + id,
            ReceivedAt = DateTime.UtcNow.AddDays(-2),
            RetryCount = retryCount,
            Status = "failed",
            LastError = "ErrorSendAsDenied",
            LastAttemptAt = DateTime.UtcNow.AddDays(-1),
            SentAt = sentAt,
        };
        var eml = Path.Combine(FailedDir, $"{id}.eml");
        File.WriteAllText(Path.Combine(FailedDir, $"{id}.meta.json"),
            JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata));
        File.WriteAllText(eml, "Subject: Report\r\n\r\nBody");
        File.SetCreationTimeUtc(eml, DateTime.UtcNow.AddDays(-2));

        return new MessageRow { MessageId = id, Subject = meta.Subject, Status = "failed", EmlPath = eml };
    }

    private MailMetadata ReadQueued(string id) => JsonSerializer.Deserialize(
        File.ReadAllText(Path.Combine(QueueDir, $"{id}.meta.json")), MailMetadataJsonContext.Default.MailMetadata)!;

    [Fact]
    public void Requeue_FailedMessage_MovesBothFilesToTheQueue()
    {
        var row = WriteFailed("m1");

        var result = FailedMailRequeue.Requeue([row], "marc", DateTime.UtcNow);

        result.Requeued.Should().Be(1);
        result.Problems.Should().BeEmpty();
        File.Exists(Path.Combine(QueueDir, "m1.eml")).Should().BeTrue();
        File.Exists(Path.Combine(QueueDir, "m1.meta.json")).Should().BeTrue();
        Directory.GetFiles(FailedDir).Should().BeEmpty();
        Directory.GetFiles(QueueDir, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public void Requeue_ResetsTheSidecarForAnImmediateAttempt()
    {
        var row = WriteFailed("m2", retryCount: 12);
        var now = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

        FailedMailRequeue.Requeue([row], "marc", now);

        var meta = ReadQueued("m2");
        meta.Status.Should().Be("queued");
        meta.NextRetryAt.Should().BeNull();
        meta.RequeuedAt.Should().Be(now);
        meta.RequeuedBy.Should().Be("marc");
        meta.RetryCountAtRequeue.Should().Be(12);
        meta.RetryCount.Should().Be(12, "attempt numbers keep counting");
        meta.RequeueRecorded.Should().BeFalse("the service writes the step to the history");
        meta.LastError.Should().Be("ErrorSendAsDenied", "the previous error stays visible until the next attempt");
    }

    [Fact]
    public void Requeue_GivesTheMessageFileAFreshCreationTime()
    {
        // The queue is ordered by it, and the orphan cleanup skips files younger than 5 minutes.
        var row = WriteFailed("m3");
        var now = DateTime.UtcNow;

        FailedMailRequeue.Requeue([row], "marc", now);

        File.GetCreationTimeUtc(Path.Combine(QueueDir, "m3.eml")).Should().BeCloseTo(now, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Requeue_AlreadyDelivered_StaysInFailed()
    {
        var row = WriteFailed("m4", sentAt: DateTime.UtcNow.AddHours(-1));

        var result = FailedMailRequeue.Requeue([row], "marc", DateTime.UtcNow);

        result.Requeued.Should().Be(0);
        result.Problems.Should().ContainSingle().Which.Should().Contain("already delivered");
        File.Exists(row.EmlPath).Should().BeTrue();
        Directory.Exists(QueueDir).Should().BeFalse();
    }

    [Fact]
    public void Requeue_SameIdAlreadyQueued_StaysInFailed()
    {
        var row = WriteFailed("m5");
        Directory.CreateDirectory(QueueDir);
        File.WriteAllText(Path.Combine(QueueDir, "m5.meta.json"), "{}");

        var result = FailedMailRequeue.Requeue([row], "marc", DateTime.UtcNow);

        result.Requeued.Should().Be(0);
        result.Problems.Should().ContainSingle().Which.Should().Contain("already in the queue");
        File.Exists(row.EmlPath).Should().BeTrue();
        File.Exists(Path.Combine(FailedDir, "m5.meta.json")).Should().BeTrue();
    }

    [Fact]
    public void Requeue_FilesGone_IsReportedNotThrown()
    {
        var row = WriteFailed("m6");
        File.Delete(row.EmlPath!);

        var result = FailedMailRequeue.Requeue([row], "marc", DateTime.UtcNow);

        result.Requeued.Should().Be(0);
        result.Problems.Should().ContainSingle().Which.Should().Contain("no longer in the failed folder");
    }

    [Fact]
    public void Requeue_SeveralMessages_ReportsEachOneThatStayed()
    {
        var ok1 = WriteFailed("a");
        var ok2 = WriteFailed("b");
        var delivered = WriteFailed("c", sentAt: DateTime.UtcNow);

        var result = FailedMailRequeue.Requeue([ok1, delivered, ok2], "marc", DateTime.UtcNow);

        result.Requeued.Should().Be(2);
        result.Problems.Should().ContainSingle().Which.Should().Contain("Report c");
    }

    [Theory]
    [InlineData("failed", "failed", true)]
    [InlineData("queued", "queue", false)]      // already queued
    [InlineData("sent", "sent", false)]         // delivered
    [InlineData("failed", "sent", false)]       // status and folder disagree: leave it alone
    public void CanRetry_OnlyFailedMessagesInTheFailedFolder(string status, string folder, bool expected)
    {
        var row = new MessageRow
        {
            MessageId = "x",
            Status = status,
            EmlPath = Path.Combine(_mailDir, folder, "x.eml"),
        };

        FailedMailRequeue.CanRetry(row).Should().Be(expected);
    }

    [Fact]
    public void CanRetry_WithoutMessageFile_IsFalse()
    {
        // Only the recorded facts are left: nothing to deliver
        FailedMailRequeue.CanRetry(new MessageRow { MessageId = "x", Status = "failed", EmlPath = null })
            .Should().BeFalse();
    }
}
