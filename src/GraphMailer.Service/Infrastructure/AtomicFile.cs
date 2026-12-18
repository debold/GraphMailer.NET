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
                stream.Write(content);
            File.Move(temp, path, overwrite);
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
            File.Move(temp, path, overwrite);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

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
