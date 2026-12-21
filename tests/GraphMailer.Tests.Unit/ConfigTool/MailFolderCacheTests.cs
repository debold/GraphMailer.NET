using System.Text.Json;
using GraphMailer.ConfigTool.Data;
using GraphMailer.ConfigTool.Services;
using GraphMailer.Service.Services;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// Tests for <see cref="MailFolderCache"/>: the Messages page's 5 s refresh must re-read only the
/// sidecars that are new or changed, and still see every change, deletion and message file.
/// </summary>
public sealed class MailFolderCacheTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "mailfolder-cache-tests-" + Guid.NewGuid().ToString("N"));

    public MailFolderCacheTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private string MetaPath(string id) => Path.Combine(_dir, $"{id}.meta.json");

    private void WriteMeta(string id, string subject = "s", string status = "sent")
        => File.WriteAllText(MetaPath(id), JsonSerializer.Serialize(new MailMetadata
        {
            MessageId = id,
            Subject = subject,
            Status = status,
            ReceivedAt = DateTime.UtcNow,
        }));

    private List<MessageRow> Read(MailFolderCache cache, out MailFolderReadStats stats)
        => cache.Read([_dir], out stats);

    [Fact]
    public void Read_SecondTimeWithoutChanges_ParsesNothing()
    {
        for (int i = 0; i < 20; i++) WriteMeta($"m{i}");
        var cache = new MailFolderCache();

        Read(cache, out var first).Should().HaveCount(20);
        Read(cache, out var second).Should().HaveCount(20);

        first.Parsed.Should().Be(20);
        second.Files.Should().Be(20);
        second.Parsed.Should().Be(0, "unchanged sidecars come from the cache, which is the point of it");
    }

    [Fact]
    public void Read_NewSidecar_IsTheOnlyOneParsed()
    {
        WriteMeta("old");
        var cache = new MailFolderCache();
        Read(cache, out _);

        WriteMeta("new");
        var rows = Read(cache, out var stats);

        rows.Select(r => r.MessageId).Should().BeEquivalentTo(["old", "new"]);
        stats.Parsed.Should().Be(1);
    }

    [Fact]
    public void Read_ChangedSidecar_IsReadAgain()
    {
        WriteMeta("m1", status: "queued");
        var cache = new MailFolderCache();
        Read(cache, out _).Single().Status.Should().Be("queued");

        // A retry rewrites the sidecar; size and time both move, either one is enough to notice.
        WriteMeta("m1", subject: "changed subject", status: "failed");
        File.SetLastWriteTimeUtc(MetaPath("m1"), DateTime.UtcNow.AddMinutes(1));

        var row = Read(cache, out var stats).Single();
        row.Status.Should().Be("failed", "a queued message that failed must not keep its old state");
        row.Subject.Should().Be("changed subject");
        stats.Parsed.Should().Be(1);
    }

    [Fact]
    public void Read_DeletedSidecar_DropsOut()
    {
        WriteMeta("stays");
        WriteMeta("goes");
        var cache = new MailFolderCache();
        Read(cache, out _);

        File.Delete(MetaPath("goes"));

        Read(cache, out _).Select(r => r.MessageId).Should().Equal("stays");
        cache.Count.Should().Be(1, "deleted messages must not pile up in the cache");
    }

    [Fact]
    public void Read_MessageFileRemovedLater_LosesItsPath()
    {
        WriteMeta("m1");
        var eml = Path.Combine(_dir, "m1.eml");
        File.WriteAllText(eml, "Subject: x\r\n\r\nbody");
        var cache = new MailFolderCache();
        Read(cache, out _).Single().EmlPath.Should().Be(eml);

        File.Delete(eml);

        Read(cache, out var stats).Single().EmlPath.Should().BeNull(
            "the envelope icon follows the folder, even though the sidecar itself came from the cache");
        stats.Parsed.Should().Be(0);
    }

    [Fact]
    public void Read_CorruptSidecar_IsSkippedAndTriedAgain()
    {
        File.WriteAllText(MetaPath("m1"), "{ not json");
        var cache = new MailFolderCache();
        Read(cache, out _).Should().BeEmpty();

        WriteMeta("m1");
        File.SetLastWriteTimeUtc(MetaPath("m1"), DateTime.UtcNow.AddMinutes(1));

        Read(cache, out _).Should().ContainSingle("a sidecar caught mid-write shows up once it is complete");
    }

    [Fact]
    public void Read_OtherFilesInTheFolder_AreIgnored()
    {
        WriteMeta("m1");
        File.WriteAllText(Path.Combine(_dir, "m1.eml.tmp"), "partial");
        File.WriteAllText(Path.Combine(_dir, "readme.txt"), "x");

        Read(new MailFolderCache(), out var stats).Should().ContainSingle();
        stats.Files.Should().Be(1);
    }

    [Fact]
    public void Read_ManySidecars_AllArrive()
    {
        // Parsed in parallel on a cold cache; every one must still end up in the result exactly once.
        for (int i = 0; i < 300; i++) WriteMeta($"m{i:D3}");

        var rows = Read(new MailFolderCache(), out var stats);

        rows.Select(r => r.MessageId).Should().OnlyHaveUniqueItems().And.HaveCount(300);
        stats.Parsed.Should().Be(300);
    }

    [Fact]
    public void Read_MissingFolder_ReturnsEmpty()
    {
        new MailFolderCache().Read([Path.Combine(_dir, "nope")], out var stats).Should().BeEmpty();
        stats.Files.Should().Be(0);
    }
}
