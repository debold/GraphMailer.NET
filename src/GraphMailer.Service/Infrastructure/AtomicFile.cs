using System.Text;

namespace GraphMailer.Service.Infrastructure;

/// <summary>
/// Writes a file through a temporary file and a rename, so a reader never sees a half-written
/// file and a crash mid-write leaves the previous content in place.
///
/// The temporary file gets an unpredictable name and is opened with
/// <see cref="FileMode.CreateNew"/>. Both matter: a fixed name such as <c>target.tmp</c> can be
/// created in advance by another account, and writing into such a file and renaming it keeps
/// that account as the owner of the final file. A name nobody can guess, in a file that must
/// not exist yet, is always created by this process and inherits the directory's permissions.
///
/// The content is flushed to the disk before the rename. NTFS journals the rename but not the
/// data, so without the flush a power loss shortly after the write can leave the final name
/// pointing at an empty or partial file — for the mail queue that is a message the SMTP client
/// already got its 250 for.
/// </summary>
internal static class AtomicFile
{
    /// <summary>Suffix of every temporary file — callers that sweep a folder can rely on it.</summary>
    internal const string TempSuffix = ".tmp";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>A fresh temporary path next to <paramref name="path"/>.</summary>
    internal static string TempPathFor(string path)
        => $"{path}.{Path.GetRandomFileName().Replace(".", string.Empty, StringComparison.Ordinal)}{TempSuffix}";

    /// <summary>Writes <paramref name="content"/> to <paramref name="path"/>, replacing it by default.</summary>
    internal static void WriteAllText(string path, string content, Encoding? encoding = null, bool overwrite = true)
        => WriteAllBytes(path, Prepare(content, encoding), overwrite);

    /// <inheritdoc cref="WriteAllText"/>
    internal static void WriteAllBytes(string path, ReadOnlySpan<byte> content, bool overwrite = true)
    {
        var temp = TempPathFor(path);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }
            MoveWithRetry(temp, path, overwrite);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <inheritdoc cref="WriteAllText"/>
    internal static Task WriteAllTextAsync(
        string path, string content, Encoding? encoding = null, bool overwrite = true, CancellationToken ct = default)
        => WriteAllBytesAsync(path, Prepare(content, encoding), overwrite, ct);

    /// <inheritdoc cref="WriteAllText"/>
    internal static async Task WriteAllBytesAsync(
        string path, ReadOnlyMemory<byte> content, bool overwrite = true, CancellationToken ct = default)
    {
        var temp = await WriteTempAsync(path, content, ct);
        Commit(temp, path, overwrite);
    }

    /// <summary>
    /// First half of a write that spans several files: writes the temporary file and returns its
    /// path. Finish with <see cref="Commit"/>, or remove it with <see cref="TryDelete"/>.
    /// </summary>
    internal static async Task<string> WriteTempAsync(string path, ReadOnlyMemory<byte> content, CancellationToken ct = default)
    {
        var temp = TempPathFor(path);
        try
        {
            await using var stream = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true);
            await stream.WriteAsync(content, ct);
            await stream.FlushAsync(ct);
            stream.Flush(flushToDisk: true);
            return temp;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>Renames a file from <see cref="WriteTempAsync"/> to its final name.</summary>
    internal static void Commit(string temp, string path, bool overwrite = true)
    {
        try
        {
            MoveWithRetry(temp, path, overwrite);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    // Short, bounded: a virus scanner or backup agent that has the target open typically lets go
    // within a few hundred milliseconds. Anything longer is a real error for the caller.
    internal static readonly TimeSpan[] SharingViolationDelays =
        [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500)];

    /// <summary>
    /// The rename, retried a few times when another process has the target open. On Windows,
    /// replacing a file that a scanner, indexer or backup agent holds fails with a sharing
    /// violation; for the queue's meta file such a failure right after a delivery would leave
    /// the message looking undelivered.
    /// </summary>
    private static void MoveWithRetry(string temp, string path, bool overwrite)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temp, path, overwrite);
                return;
            }
            catch (Exception ex) when (IsTransientLock(ex) && attempt < SharingViolationDelays.Length)
            {
                Thread.Sleep(SharingViolationDelays[attempt]);
            }
        }
    }

    /// <summary>
    /// ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION — or access denied, which is what replacing a
    /// file that another process holds open without delete sharing reports. A genuine permission
    /// problem only costs the few short retries before it surfaces as before.
    /// </summary>
    internal static bool IsTransientLock(Exception ex)
        => ex is UnauthorizedAccessException
           || (ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33);

    internal static byte[] Utf8(string content) => Utf8NoBom.GetBytes(content);

    internal static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best-effort cleanup */ }
    }

    private static byte[] Prepare(string content, Encoding? encoding)
    {
        encoding ??= Utf8NoBom;
        var preamble = encoding.GetPreamble();
        var body = encoding.GetBytes(content);
        if (preamble.Length == 0) return body;

        var bytes = new byte[preamble.Length + body.Length];
        preamble.CopyTo(bytes, 0);
        body.CopyTo(bytes, preamble.Length);
        return bytes;
    }
}
