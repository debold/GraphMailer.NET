using System.Text.Json;
using GraphMailer.Service.Services;

namespace GraphMailer.Tests.Unit.Services;

public sealed class QueueIndexTests : IDisposable
{
    private readonly string _queueDir =
        Path.Combine(Path.GetTempPath(), "queueindex-tests-" + Guid.NewGuid().ToString("N"));

    public QueueIndexTests() => Directory.CreateDirectory(_queueDir);

    public void Dispose()
    {
        if (Directory.Exists(_queueDir))
            Directory.Delete(_queueDir, recursive: true);
    }

    private string MetaPath(string id) => Path.Combine(_queueDir, $"{id}.meta.json");

    private void Enqueue(string id, DateTime? createdUtc = null, DateTime? nextRetryAt = null,
        DateTime? sentAt = null, string from = "sender@example.com")
    {
        var meta = new MailMetadata
        {
            MessageId = id, From = from, To = ["rcpt@example.com"], ReceivedAt = DateTime.UtcNow,
            NextRetryAt = nextRetryAt, SentAt = sentAt,
        };
        File.WriteAllText(MetaPath(id), JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata));
        var eml = Path.Combine(_queueDir, $"{id}.eml");
        File.WriteAllText(eml, "Subject: Test\r\n\r\nHello");
        if (createdUtc is { } created) File.SetCreationTimeUtc(eml, created);
    }

    [Fact]
    public void Synchronize_OrdersMessagesByEmlCreationTime()
    {
        Enqueue("zzz", createdUtc: DateTime.UtcNow.AddMinutes(-10));
        Enqueue("aaa", createdUtc: DateTime.UtcNow.AddMinutes(-5));
        var sut = new QueueIndex(_queueDir);

        sut.Synchronize();

        sut.InOrder().Select(e => e.Id).Should().Equal("zzz", "aaa");
    }

    [Fact]
    public void Synchronize_ReadsSenderRetryAndDeliveredState()
    {
        var retry = DateTime.UtcNow.AddMinutes(5);
        Enqueue("waiting", nextRetryAt: retry, from: "a@example.com");
        Enqueue("delivered", sentAt: DateTime.UtcNow);
        var sut = new QueueIndex(_queueDir);

        sut.Synchronize();

        var entries = sut.InOrder().ToDictionary(e => e.Id);
        entries["waiting"].From.Should().Be("a@example.com");
        entries["waiting"].IsDue(DateTime.UtcNow).Should().BeFalse();
        entries["waiting"].IsDue(retry).Should().BeTrue();
        entries["delivered"].Delivered.Should().BeTrue();
        entries["delivered"].IsDue(DateTime.UtcNow).Should().BeTrue("only the cleanup is left, and that is due now");
    }

    [Fact]
    public void Synchronize_UnchangedMetaFile_IsNotReadAgain()
    {
        Enqueue("msg");
        var sut = new QueueIndex(_queueDir);
        sut.Synchronize();

        // Held open without sharing: a second read would fail and mark the entry unreadable.
        using (new FileStream(MetaPath("msg"), FileMode.Open, FileAccess.Read, FileShare.None))
            sut.Synchronize();

        sut.InOrder().Single().Readable.Should().BeTrue();
    }

    [Fact]
    public void Synchronize_ChangedMetaFile_IsReadAgain()
    {
        Enqueue("msg");
        var sut = new QueueIndex(_queueDir);
        sut.Synchronize();
        var retry = DateTime.UtcNow.AddHours(1);

        Enqueue("msg", nextRetryAt: retry);
        File.SetLastWriteTimeUtc(MetaPath("msg"), DateTime.UtcNow.AddSeconds(5));   // coarse clocks
        sut.Synchronize();

        sut.InOrder().Single().NextRetryAt.Should().Be(retry);
    }

    [Fact]
    public void Synchronize_RemovedMessage_IsDropped()
    {
        Enqueue("gone");
        Enqueue("stays");
        var sut = new QueueIndex(_queueDir);
        sut.Synchronize();

        File.Delete(MetaPath("gone"));
        sut.Synchronize();

        sut.InOrder().Select(e => e.Id).Should().Equal("stays");
    }

    [Fact]
    public void Synchronize_CorruptMetaFile_StaysDueAsUnreadable()
    {
        File.WriteAllText(MetaPath("broken"), "{ not json");
        var sut = new QueueIndex(_queueDir);

        sut.Synchronize();

        var entry = sut.InOrder().Single();
        entry.Readable.Should().BeFalse();
        entry.IsDue(DateTime.UtcNow).Should().BeTrue("the delivery attempt quarantines it");
    }

    [Fact]
    public void Refresh_NewMessage_IsAddedWithoutAFullListing()
    {
        var sut = new QueueIndex(_queueDir);
        sut.Synchronize();
        Enqueue("new");

        sut.Refresh("new");

        sut.InOrder().Select(e => e.Id).Should().Equal("new");
    }

    [Fact]
    public void Refresh_FilesGone_DropsTheEntry()
    {
        Enqueue("done");
        var sut = new QueueIndex(_queueDir);
        sut.Synchronize();
        File.Delete(MetaPath("done"));

        sut.Refresh("done");

        sut.Count.Should().Be(0);
    }

    [Fact]
    public void NextRetryAfter_ReturnsTheEarliestFutureRetry()
    {
        var now = DateTime.UtcNow;
        Enqueue("later", nextRetryAt: now.AddMinutes(10));
        Enqueue("sooner", nextRetryAt: now.AddMinutes(2));
        Enqueue("overdue", nextRetryAt: now.AddMinutes(-1));
        var sut = new QueueIndex(_queueDir);
        sut.Synchronize();

        sut.NextRetryAfter(now).Should().Be(now.AddMinutes(2));
    }
}
