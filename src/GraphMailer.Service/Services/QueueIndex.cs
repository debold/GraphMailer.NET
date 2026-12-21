using System.Text.Json;

namespace GraphMailer.Service.Services;

/// <summary>
/// In-memory picture of <c>mail/queue/</c> for <see cref="QueueProcessor"/>: which messages are
/// queued, in which order, and when each one is due next.
///
/// The files stay the only source of truth. The index only remembers what it read from them,
/// keyed by the meta file's last write time and length, so a full <see cref="Synchronize"/> is one
/// directory listing: a meta file is read again only when it has changed. Before the index, every
/// polling tick looked up the creation time of every .eml and read meta files until enough
/// messages were due, which with a backlog of thousands of messages in back-off meant reading all
/// of them every few seconds.
///
/// Changes that do not come from the service itself (the ConfigTool sending a failed message
/// back, an operator deleting files) are picked up by the next <see cref="Synchronize"/>.
/// Thread-safe: delivery workers refresh entries while the dispatcher reads them.
/// </summary>
internal sealed class QueueIndex
{
    private const string MetaSuffix = ".meta.json";
    private const string EmlSuffix = ".eml";

    /// <summary>What the index knows about one queued message.</summary>
    /// <param name="Id">Message id (the file name without extension).</param>
    /// <param name="Order">Receipt time: creation time of the .eml, else of the meta file.</param>
    /// <param name="MetaWriteUtc">Last write time of the meta file when it was read.</param>
    /// <param name="MetaLength">Length of the meta file when it was read.</param>
    /// <param name="Readable">The meta file could be read and parsed.</param>
    /// <param name="From">Envelope sender (empty when not readable).</param>
    /// <param name="NextRetryAt">Next attempt after a failure (UTC), null when due now.</param>
    /// <param name="ExpirationStart">Start of the expiration window (receipt or manual retry).</param>
    /// <param name="Delivered">Graph accepted the message already; only the cleanup is left.</param>
    internal sealed record Entry(
        string Id, DateTime Order, DateTime MetaWriteUtc, long MetaLength, bool Readable,
        string From, DateTime? NextRetryAt, DateTime ExpirationStart, bool Delivered)
    {
        /// <summary>Due for processing at <paramref name="nowUtc"/>.</summary>
        public bool IsDue(DateTime nowUtc) =>
            !Readable || Delivered || NextRetryAt is not { } next || next <= nowUtc;
    }

    private static readonly Comparer<Entry> ByOrder = Comparer<Entry>.Create((a, b) =>
    {
        var byTime = a.Order.CompareTo(b.Order);
        return byTime != 0 ? byTime : string.CompareOrdinal(a.Id, b.Id);
    });

    private readonly string _queuePath;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedSet<Entry> _ordered = new(ByOrder);

    public QueueIndex(string queuePath) => _queuePath = queuePath;

    /// <summary>Number of queued messages.</summary>
    public int Count
    {
        get { lock (_lock) return _byId.Count; }
    }

    /// <summary>All queued messages in arrival order (a snapshot).</summary>
    public Entry[] InOrder()
    {
        lock (_lock) return [.. _ordered];
    }

    /// <summary>
    /// The earliest point after <paramref name="nowUtc"/> at which a message in back-off becomes
    /// due, or null when none is waiting.
    /// </summary>
    public DateTime? NextRetryAfter(DateTime nowUtc)
    {
        DateTime? earliest = null;
        lock (_lock)
        {
            foreach (var entry in _byId.Values)
            {
                if (entry.NextRetryAt is { } next && next > nowUtc && (earliest is null || next < earliest))
                    earliest = next;
            }
        }
        return earliest;
    }

    /// <summary>
    /// Brings the index in line with the queue folder: one directory listing, meta files read only
    /// when they are new or have changed, entries of removed files dropped.
    /// </summary>
    public void Synchronize()
    {
        var metas = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        var emlCreated = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        // FileInfo objects from an enumeration carry their times and length from the listing
        // itself, so this costs no further file system call per message.
        foreach (var file in new DirectoryInfo(_queuePath).EnumerateFiles())
        {
            var name = file.Name;
            if (name.EndsWith(MetaSuffix, StringComparison.OrdinalIgnoreCase))
                metas[name[..^MetaSuffix.Length]] = file;
            else if (name.EndsWith(EmlSuffix, StringComparison.OrdinalIgnoreCase))
                emlCreated[name[..^EmlSuffix.Length]] = file.CreationTimeUtc;
        }

        Dictionary<string, Entry> current;
        lock (_lock) current = new Dictionary<string, Entry>(_byId, StringComparer.OrdinalIgnoreCase);

        var fresh = new List<Entry>();
        foreach (var (id, meta) in metas)
        {
            var order = emlCreated.TryGetValue(id, out var created) ? created : meta.CreationTimeUtc;
            if (current.TryGetValue(id, out var known)
                && known.MetaWriteUtc == meta.LastWriteTimeUtc && known.MetaLength == meta.Length)
            {
                if (known.Order != order) fresh.Add(known with { Order = order });
                continue;
            }
            fresh.Add(Read(id, meta.FullName, order, meta.LastWriteTimeUtc, meta.Length));
        }

        lock (_lock)
        {
            // Only entries this listing could have seen: a message queued while the folder was
            // being listed was added by Refresh in the meantime and must stay.
            foreach (var (id, seen) in current)
            {
                if (!metas.ContainsKey(id) && _byId.TryGetValue(id, out var now) && ReferenceEquals(now, seen))
                    RemoveLocked(id);
            }
            foreach (var entry in fresh)
                SetLocked(entry);
        }
    }

    /// <summary>
    /// Re-reads one message after the service has changed its files (or just queued it): adds,
    /// updates or drops its entry. Cheaper than a full <see cref="Synchronize"/>.
    /// </summary>
    public void Refresh(string id)
    {
        var metaPath = Path.Combine(_queuePath, id + MetaSuffix);
        var meta = new FileInfo(metaPath);
        if (!meta.Exists)
        {
            Remove(id);
            return;
        }

        lock (_lock)
        {
            if (_byId.TryGetValue(id, out var known)
                && known.MetaWriteUtc == meta.LastWriteTimeUtc && known.MetaLength == meta.Length)
                return;
        }

        var eml = new FileInfo(Path.Combine(_queuePath, id + EmlSuffix));
        var order = eml.Exists ? eml.CreationTimeUtc : meta.CreationTimeUtc;
        var entry = Read(id, metaPath, order, meta.LastWriteTimeUtc, meta.Length);
        lock (_lock) SetLocked(entry);
    }

    /// <summary>Forgets a message.</summary>
    public void Remove(string id)
    {
        lock (_lock) RemoveLocked(id);
    }

    private static Entry Read(string id, string metaPath, DateTime order, DateTime writeUtc, long length)
    {
        try
        {
            var meta = JsonSerializer.Deserialize(File.ReadAllText(metaPath), MailMetadataJsonContext.Default.MailMetadata);
            if (meta is not null)
                return new Entry(id, order, writeUtc, length, Readable: true, meta.From, meta.NextRetryAt,
                    QueueProcessor.ExpirationStart(meta), Delivered: meta.SentAt.HasValue);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable now: the entry stays due, and the delivery attempt reads the file itself
            // (and quarantines it when it is really damaged). A write time of MinValue makes the
            // next pass read it again.
            writeUtc = DateTime.MinValue;
        }
        return new Entry(id, order, writeUtc, length, Readable: false, string.Empty, null, default, Delivered: false);
    }

    private void SetLocked(Entry entry)
    {
        RemoveLocked(entry.Id);
        _byId[entry.Id] = entry;
        _ordered.Add(entry);
    }

    private void RemoveLocked(string id)
    {
        if (_byId.Remove(id, out var old))
            _ordered.Remove(old);
    }
}
