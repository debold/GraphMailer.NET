using System.Diagnostics;
using System.IO;
using System.Text.Json;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Services;

namespace GraphMailer.ConfigTool.Data;

/// <summary>Display row for one message in the Messages page DataGrid.</summary>
public sealed class MessageRow
{
    public string MessageId { get; init; } = string.Empty;
    public DateTime ReceivedAt { get; init; }
    public string From { get; init; } = string.Empty;
    public string To { get; init; } = string.Empty;
    public string Subject { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;

    /// <summary>Delivery attempts that failed (for a delivered message: before the one that worked).</summary>
    public int FailedAttempts { get; init; }

    /// <summary>
    /// The service recorded this message's full history (version 1.6.0 and later). False for
    /// messages known only from their <c>.meta.json</c>, whose timeline is pieced together.
    /// </summary>
    public bool HasTrace { get; init; }

    /// <summary>Message size in bytes, when known.</summary>
    public long SizeBytes { get; init; }

    /// <summary>Delivered, but only after at least one failed attempt.</summary>
    public bool IsSentLate => Status == "sent" && FailedAttempts > 0;

    /// <summary>Status pill — capitalised label plus its colours.</summary>
    public string StatusLabel => Status switch
    {
        "" => "—",
        "sent" when IsSentLate => "Sent late",
        _ => char.ToUpperInvariant(Status[0]) + Status[1..],
    };

    /// <summary>
    /// Colour of the status pill (variant C lists: only what needs a look is coloured).
    /// Delivered mail stays neutral, waiting or late is a warning, a refusal is critical.
    /// </summary>
    public Controls.Severity StatusSeverity => Status switch
    {
        "sent" when IsSentLate => Controls.Severity.Warning,
        "sent" => Controls.Severity.Neutral,
        "failed" or "rejected" or "discarded" => Controls.Severity.Critical,
        "queued" => Controls.Severity.Informational,
        _ => Controls.Severity.Neutral,
    };

    /// <summary>
    /// Number of delivery attempts so far. For queued/failed messages this is the failed-attempt
    /// count; for sent messages the successful attempt is included (first-try = "1"). Retries are
    /// now time-bounded (no fixed maximum), so this is a plain count.
    /// </summary>
    public string Attempts { get; init; } = string.Empty;
    public DateTime? LastAttemptAt { get; init; }
    public string LastError { get; init; } = string.Empty;
    public DateTime? NextRetryAt { get; init; }
    public DateTime? SentAt { get; init; }
    public string ClientIp { get; init; } = string.Empty;
    public string SmtpMessageId { get; init; } = string.Empty;

    /// <summary>Full path of the message file (.eml) when it is still on disk; null otherwise.</summary>
    public string? EmlPath { get; init; }

    /// <summary>Shown as the envelope in the list: the message itself, not only its facts, is available.</summary>
    public bool HasFile => EmlPath is not null;

    /// <summary>
    /// Free-text search across every displayed field, including the ones only the details panel
    /// shows. Blank search matches everything.
    /// </summary>
    public bool Matches(string search)
    {
        if (string.IsNullOrWhiteSpace(search)) return true;

        var term = search.Trim();
        return Contains(From) || Contains(To) || Contains(Subject) || Contains(StatusLabel)
            || Contains(LastError) || Contains(ClientIp) || Contains(SmtpMessageId)
            || Contains(MessageId) || Contains(ReceivedAt.ToString("yyyy-MM-dd HH:mm:ss"));

        bool Contains(string value) => value.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What a screen reader says for the row: the visible columns, not the type name.</summary>
    public override string ToString()
        => $"{StatusLabel}, {ReceivedAt:yyyy-MM-dd HH:mm:ss}, from {From}, to {To}, {Subject}";
}

/// <param name="Rows">Matching rows, newest first.</param>
/// <param name="Total">Messages in the folder(s) — what <paramref name="Rows"/> was drawn from.</param>
/// <param name="HasMore">More messages exist than the limit allowed.</param>
internal sealed record MailFolderResult(List<MessageRow> Rows, int Total, bool HasMore);

/// <summary>What one <see cref="MailFolderCache.Read"/> did, for the timing line in the ConfigTool log.</summary>
/// <param name="Files">Sidecars found in the folders.</param>
/// <param name="Parsed">Sidecars read from disk this time; the rest came from the cache.</param>
/// <param name="Elapsed">Wall time of the whole read.</param>
internal readonly record struct MailFolderReadStats(int Files, int Parsed, TimeSpan Elapsed);

/// <summary>
/// Reads the *.meta.json files the service writes next to each queued/failed/archived
/// message (see MailQueueWriter / QueueProcessor) and maps them to display rows.
/// Corrupt or mid-write files are skipped — the next refresh picks them up.
/// </summary>
/// <remarks>
/// Stateless convenience wrappers around a throw-away <see cref="MailFolderCache"/>. The Messages
/// page keeps one cache for its lifetime instead, so its 5 s refresh does not read every sidecar again.
/// </remarks>
internal static class MailFolderReader
{
    /// <summary>
    /// Rows added per page. The limit exists for the DataGrid, not for the disk: every
    /// <c>*.meta.json</c> in the folder is read and parsed before sorting, so a higher limit costs
    /// almost nothing beyond holding the rows.
    /// </summary>
    internal const int PageSize = 500;

    /// <summary>Kept for the page's "newest N" wording; the page size is the same number.</summary>
    internal const int MaxEntries = PageSize;

    /// <summary>
    /// Merges several folders into one newest-first list for the "All" view. The limit is
    /// applied to the merged result, so the newest messages win no matter which folder
    /// they sit in — capping per folder first would drop newer entries of a busy folder
    /// in favour of older ones from a quiet one.
    /// </summary>
    internal static MailFolderResult ReadFolders(int limit, string? search, params string[] directories)
        => Page(new MailFolderCache().Read(directories, out _), limit, search);

    internal static MailFolderResult ReadFolder(string directory, int limit, string? search)
        => ReadFolders(limit, search, directory);

    /// <summary>
    /// Sorts, filters and cuts to the page. The search runs over the whole folder rather than the
    /// page, since all rows are parsed anyway — a search that only saw the newest 500 would miss
    /// exactly the older message the user is looking for.
    /// </summary>
    private static MailFolderResult Page(List<MessageRow> rows, int limit, string? search)
    {
        var ordered = rows.OrderByDescending(r => r.ReceivedAt);

        var matching = string.IsNullOrWhiteSpace(search)
            ? ordered.ToList()
            : ordered.Where(r => r.Matches(search)).ToList();

        return new MailFolderResult(
            [.. matching.Take(limit)],
            rows.Count,
            matching.Count > limit);
    }
}

/// <summary>
/// Reads the mail folders and remembers every parsed sidecar, keyed by path, size and last write
/// time. Only new or changed sidecars are read again, so the Messages page's 5 s refresh costs one
/// directory listing per folder instead of opening thousands of files.
/// </summary>
/// <remarks>
/// <para>Why it matters: with the sent archive on, a busy server keeps thousands of messages in
/// <c>mail\sent\</c>. Opening each sidecar on a cold file cache, with the virus scanner checking
/// every open, took 10–15 s for about 3,000 messages before anything showed up.</para>
/// <para>The first read parses the sidecars in parallel, because the time goes into waiting for
/// the disk and the scanner, not into the CPU. Whether a message's <c>.eml</c> still exists comes
/// from the same directory listing, not from one <c>File.Exists</c> per message. The listing
/// also supplies size and last write time, so checking the cache costs no extra disk access.</para>
/// <para>A sidecar that cannot be parsed (being written, corrupt) is not cached and is tried
/// again on the next read. Thread-safe, though the page never reads concurrently.</para>
/// </remarks>
internal sealed class MailFolderCache
{
    private const string MetaSuffix = ".meta.json";
    private const string EmlSuffix = ".eml";

    // Enough to keep a disk and the scanner busy; more only adds contention on a small server.
    private static readonly int Parallelism = Math.Clamp(Environment.ProcessorCount, 2, 8);

    private readonly object _gate = new();
    private Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Entry(DateTime LastWriteUtc, long Length, MailMetadata Meta);

    /// <summary>Sidecars currently remembered.</summary>
    internal int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    /// <summary>All messages in <paramref name="directories"/>, unsorted.</summary>
    internal List<MessageRow> Read(IReadOnlyList<string> directories, out MailFolderReadStats stats)
    {
        lock (_gate)
        {
            var watch = Stopwatch.StartNew();
            var next = new Dictionary<string, Entry>(_entries.Count, StringComparer.OrdinalIgnoreCase);
            var found = new List<(FileInfo Meta, string? EmlPath)>();
            var misses = new List<int>();

            foreach (var directory in directories)
                List(directory, found);

            for (int i = 0; i < found.Count; i++)
            {
                var file = found[i].Meta;
                if (_entries.TryGetValue(file.FullName, out var cached)
                    && cached.LastWriteUtc == file.LastWriteTimeUtc && cached.Length == file.Length)
                    next[file.FullName] = cached;
                else
                    misses.Add(i);
            }

            // Parsed outside the dictionary: each slot is written by exactly one iteration.
            var parsed = new Entry?[misses.Count];
            Parallel.For(0, misses.Count, new ParallelOptions { MaxDegreeOfParallelism = Parallelism },
                k => parsed[k] = Parse(found[misses[k]].Meta));

            for (int k = 0; k < misses.Count; k++)
            {
                if (parsed[k] is { } entry)
                    next[found[misses[k]].Meta.FullName] = entry;
            }

            // Sidecars that disappeared (delivered, cleaned up) drop out with the old dictionary.
            _entries = next;

            var rows = new List<MessageRow>(found.Count);
            foreach (var (meta, emlPath) in found)
            {
                if (next.TryGetValue(meta.FullName, out var entry))
                    rows.Add(ToRow(entry.Meta, emlPath));
            }

            stats = new MailFolderReadStats(found.Count, misses.Count, watch.Elapsed);
            return rows;
        }
    }

    /// <summary>
    /// Adds the folder's sidecars to <paramref name="found"/>, each with its message file when
    /// that is on disk. One listing serves both, so no file is opened here.
    /// </summary>
    private static void List(string directory, List<(FileInfo Meta, string? EmlPath)> found)
    {
        if (!Directory.Exists(directory)) return;

        var metas = new List<FileInfo>();
        var emls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
            {
                if (file.Name.EndsWith(MetaSuffix, StringComparison.OrdinalIgnoreCase))
                    metas.Add(file);
                else if (file.Name.EndsWith(EmlSuffix, StringComparison.OrdinalIgnoreCase))
                    emls.Add(file.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Folder removed or locked mid-listing: show what was listed, the next refresh retries
        }

        foreach (var meta in metas)
        {
            var eml = MailPairLocator.EmlPathFor(meta.FullName);
            found.Add((meta, eml is not null && emls.Contains(eml) ? eml : null));
        }
    }

    private static Entry? Parse(FileInfo file)
    {
        try
        {
            var meta = JsonSerializer.Deserialize<MailMetadata>(File.ReadAllText(file.FullName));
            return meta is null ? null : new Entry(file.LastWriteTimeUtc, file.Length, meta);
        }
        catch
        {
            // corrupt or currently being written — skip silently, not cached, tried again next time
            return null;
        }
    }

    private static MessageRow ToRow(MailMetadata meta, string? emlPath)
    {
        // RetryCount counts FAILED attempts; for a delivered message the
        // successful attempt is part of the story (first-try delivery = "1").
        var attemptsUsed = meta.Status == "sent" ? meta.RetryCount + 1 : meta.RetryCount;

        return new MessageRow
        {
            MessageId = meta.MessageId,
            ReceivedAt = meta.ReceivedAt.ToLocalTime(),
            From = meta.From,
            To = string.Join(", ", meta.To),
            Subject = meta.Subject,
            Status = meta.Status,
            Attempts = attemptsUsed.ToString(),
            FailedAttempts = meta.RetryCount,
            LastAttemptAt = meta.LastAttemptAt?.ToLocalTime(),
            LastError = meta.LastError ?? string.Empty,
            NextRetryAt = meta.NextRetryAt?.ToLocalTime(),
            SentAt = meta.SentAt?.ToLocalTime(),
            ClientIp = meta.ClientIp,
            SmtpMessageId = meta.SmtpMessageId,
            EmlPath = emlPath,
        };
    }
}
