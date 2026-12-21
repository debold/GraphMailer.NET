using GraphMailer.Service.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GraphMailer.Service.Infrastructure;

/// <summary>
/// Decides whether the mail folder's drive has room for new mail
/// (<see cref="MailQueueOptions.MinFreeDiskSpaceMb"/>). Below the reserve, new mail is refused
/// with a temporary error, so senders keep it and try again, while the queue can still write
/// retry times, move failed mail and send notifications. Without the reserve a full disk is
/// only noticed when every write fails.
/// <para>
/// The free space is measured at most every <see cref="CacheDuration"/>: it is asked on every
/// MAIL FROM, and the drive query is not free on a busy server.
/// </para>
/// </summary>
internal sealed class QueueStorageGuard
{
    internal static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(10);

    private readonly IOptionsMonitor<MailQueueOptions> _options;
    private readonly ILogger<QueueStorageGuard> _logger;
    private readonly Func<string, long?> _freeBytes;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();

    private long? _cachedFreeBytes;
    private string? _cachedDir;
    private DateTimeOffset _measuredAt = DateTimeOffset.MinValue;
    private bool _refusing;

    public QueueStorageGuard(IOptionsMonitor<MailQueueOptions> options, ILogger<QueueStorageGuard> logger)
        : this(options, logger, MeasureFreeBytes, TimeProvider.System)
    {
    }

    internal QueueStorageGuard(
        IOptionsMonitor<MailQueueOptions> options,
        ILogger<QueueStorageGuard> logger,
        Func<string, long?> freeBytes,
        TimeProvider time)
    {
        _options = options;
        _logger = logger;
        _freeBytes = freeBytes;
        _time = time;
    }

    /// <summary>
    /// <see langword="true"/> when new mail may be accepted. Also true when the check is off
    /// (<c>0</c>) or the free space cannot be measured: a check that fails must not stop mail.
    /// </summary>
    public bool HasRoom(out long freeMb)
    {
        freeMb = -1;
        var opts = _options.CurrentValue;
        if (opts.MinFreeDiskSpaceMb <= 0) return true;

        var mailDir = AppPaths.ResolveMailDir(opts.MailDir);
        long? free;
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (_cachedDir != mailDir || now - _measuredAt >= CacheDuration)
            {
                _cachedFreeBytes = _freeBytes(mailDir);
                _cachedDir = mailDir;
                _measuredAt = now;
            }
            free = _cachedFreeBytes;
        }

        if (free is null) return true;

        freeMb = free.Value / (1024 * 1024);
        var hasRoom = freeMb >= opts.MinFreeDiskSpaceMb;
        LogStateChange(hasRoom, freeMb, opts.MinFreeDiskSpaceMb);
        return hasRoom;
    }

    // The folder is not named: the operator knows it from the configuration, and the path stays
    // out of the log.
    private void LogStateChange(bool hasRoom, long freeMb, int minMb)
    {
        bool changed;
        lock (_lock)
        {
            changed = _refusing == hasRoom;
            _refusing = !hasRoom;
        }
        if (!changed) return;

        if (hasRoom)
            _logger.LogInformation(
                "[QueueStorage] Accepting new mail again: {FreeMb} MB free on the mail folder's drive (reserve {MinMb} MB)",
                freeMb, minMb);
        else
            _logger.LogError(
                "[QueueStorage] Refusing new mail with 452: only {FreeMb} MB free on the mail folder's drive (reserve {MinMb} MB). Free disk space or lower MailQueue.MinFreeDiskSpaceMb",
                freeMb, minMb);
    }

    private static long? MeasureFreeBytes(string mailDir)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(mailDir));
            if (string.IsNullOrEmpty(root)) return null;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
