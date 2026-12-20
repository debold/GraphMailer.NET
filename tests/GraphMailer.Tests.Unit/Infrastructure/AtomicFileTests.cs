using System.Text;
using GraphMailer.Service.Infrastructure;

namespace GraphMailer.Tests.Unit.Infrastructure;

/// <summary>
/// Every file the service replaces in place goes through AtomicFile. What matters besides the
/// content arriving intact: the temporary file is one nobody could have prepared, and none is
/// left behind.
/// </summary>
public sealed class AtomicFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gm-atomic-" + Guid.NewGuid().ToString("N"));

    public AtomicFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort */ }
    }

    private string Target => Path.Combine(_dir, "state.json");

    [Fact]
    public void WriteAllText_ReplacesTheFileAndLeavesNoTempFile()
    {
        File.WriteAllText(Target, "old");

        AtomicFile.WriteAllText(Target, "new");

        File.ReadAllText(Target).Should().Be("new");
        Directory.GetFiles(_dir).Should().Equal(Target);
    }

    [Fact]
    public void WriteAllText_DefaultEncoding_WritesNoByteOrderMark()
    {
        AtomicFile.WriteAllText(Target, "ä");

        File.ReadAllBytes(Target).Should().Equal(0xC3, 0xA4);
    }

    [Fact]
    public void WriteAllText_EncodingWithPreamble_WritesIt()
    {
        // graphmailer.json has always been written with a BOM; keep the file byte-compatible.
        AtomicFile.WriteAllText(Target, "x", Encoding.UTF8);

        File.ReadAllBytes(Target).Should().Equal(0xEF, 0xBB, 0xBF, (byte)'x');
    }

    [Fact]
    public void WriteAllText_OverwriteFalseAndTargetExists_ThrowsAndCleansUp()
    {
        File.WriteAllText(Target, "old");

        var act = () => AtomicFile.WriteAllText(Target, "new", overwrite: false);

        act.Should().Throw<IOException>();
        File.ReadAllText(Target).Should().Be("old");
        Directory.GetFiles(_dir).Should().Equal(Target);
    }

    [Fact]
    public void TempPathFor_IsDifferentEveryTimeAndStaysNextToTheTarget()
    {
        var names = Enumerable.Range(0, 50).Select(_ => AtomicFile.TempPathFor(Target)).ToList();

        names.Should().OnlyHaveUniqueItems();
        names.Should().OnlyContain(n => Path.GetDirectoryName(n) == _dir);
        names.Should().OnlyContain(n => n.StartsWith(Target + ".", StringComparison.Ordinal)
                                     && n.EndsWith(AtomicFile.TempSuffix, StringComparison.Ordinal));
    }

    [Fact]
    public void WriteAllText_FileWaitingUnderTheFixedTempName_IsLeftAlone()
    {
        var planted = Target + ".tmp";
        File.WriteAllText(planted, "planted");

        AtomicFile.WriteAllText(Target, "new");

        File.ReadAllText(planted).Should().Be("planted");
        File.ReadAllText(Target).Should().Be("new");
    }

    [Fact]
    public async Task WriteTempAsync_ThenCommit_MovesTheFileIntoPlace()
    {
        var temp = await AtomicFile.WriteTempAsync(Target, AtomicFile.Utf8("body"));

        File.Exists(Target).Should().BeFalse("nothing is visible under the final name before the commit");
        AtomicFile.Commit(temp, Target, overwrite: false);

        File.ReadAllText(Target).Should().Be("body");
        File.Exists(temp).Should().BeFalse();
    }

    [Fact]
    public async Task WriteAllBytesAsync_WritesTheContent()
    {
        await AtomicFile.WriteAllBytesAsync(Target, new byte[] { 1, 2, 3 });

        File.ReadAllBytes(Target).Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task WriteAllText_TargetBrieflyHeldByAnotherProcess_SucceedsAfterItIsReleased()
    {
        // A virus scanner or backup agent holding the queue's meta file for a moment must not make
        // the write fail — right after a delivery that failure would look like an undelivered message.
        var path = Path.Combine(_dir, "held.json");
        File.WriteAllText(path, "old");
        var holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        _ = Task.Run(async () => { await Task.Delay(120); await holder.DisposeAsync(); });

        AtomicFile.WriteAllText(path, "new");

        File.ReadAllText(path).Should().Be("new");
    }
}
