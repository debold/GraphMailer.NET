using System.Diagnostics;
using System.Text.Json;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GraphMailer.Service.Services;

/// <summary>
/// Background service that delivers the on-disk mail queue via the Graph API client.
///
/// Processing rules:
///   - Keeps an in-memory index of the queue folder (<see cref="QueueIndex"/>), woken at once for
///     each newly queued message and listing the folder again every
///     <see cref="MailQueueOptions.PollingIntervalSeconds"/>.
///   - Delivers in arrival order, up to <see cref="MaxParallelSends"/> messages at a time and at
///     most one per sender mailbox (see <see cref="DispatchAsync"/>).
///   - Skips messages whose <see cref="MailMetadata.NextRetryAt"/> is still in the future.
///   - On success: deletes both files (or archives to mail/sent/ if configured).
///   - On failure: increments RetryCount and schedules the next attempt — at the server's
///     Retry-After when it sent one, otherwise the transient interval for the first few retries,
///     then the steady interval (see <see cref="RetrySchedule"/>).
///   - Throttled or unavailable in Exchange Online (429/503/504, mailbox concurrency limits):
///     additionally holds back every other message through the same mailbox until that retry —
///     other senders go on.
///   - After <see cref="MailQueueOptions.MessageExpirationHours"/> since receipt: moves to mail/failed/.
///   - When Graph API credentials are not configured the batch is silently skipped.
/// </summary>
internal sealed class QueueProcessor : BackgroundService
{
    // One hung send must not stall the queue forever. Generous on purpose: a large
    // attachment goes through an upload session whose individual slice requests have
    // the SDK's own HTTP timeout, but the whole upload can legitimately take minutes.
    private static readonly TimeSpan SendTimeout = TimeSpan.FromMinutes(15);

    /// <summary>
    /// How long a send already in flight may still run once the service is asked to stop. Graph
    /// sendMail is not idempotent: a request cut off mid-flight may still have been accepted, and
    /// the message would go out a second time after the restart. Well inside the host's 30-second
    /// shutdown timeout; new attempts stop at once.
    /// </summary>
    internal TimeSpan ShutdownSendGrace { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Deliveries at the same time, each through a different mailbox. Graph allows four concurrent
    /// requests per mailbox and app, Exchange Online about 30 messages per minute per mailbox;
    /// one request per mailbox stays well inside both, and four workers lift the ceiling of a
    /// sequential queue (one message per Graph round trip) without loading the tenant. Every
    /// worker can hold one message in memory, so large attachments cost up to four times as much.
    /// </summary>
    internal int MaxParallelSends { get; set; } = 4;

    private readonly IOptionsMonitor<MailQueueOptions> _options;
    private readonly IOptionsMonitor<GraphApiOptions> _graphOptions;
    private readonly IGraphApiClient _graphClient;
    private readonly ISenderRouter _senderRouter;
    private readonly IMetricsService _metrics;
    private readonly IAdminNotificationService _notify;
    private readonly BlockedMessageRecorder _blockedRecorder;
    private readonly QueueActivity _activity;
    private readonly ILogger<QueueProcessor> _logger;

    private readonly string _queuePath;
    private readonly string _sentPath;
    private readonly string _failedPath;
    private readonly QueueIndex _index;
    private readonly QueueWakeSignal _wakeSignal;

    // Guards _throttledMailboxes and _deliveredPendingCleanup: the delivery workers run in parallel.
    private readonly Lock _stateLock = new();

    // Mailboxes Exchange Online is currently throttling or cannot serve (Graph user key → hold).
    // One such attempt holds back every queued message through that mailbox until the failed
    // message's own next retry: the condition is per mailbox, so the others would fail the same
    // way, add load to a mailbox that may already be saturated, and keep a delivery worker busy
    // for nothing. In-memory only — after a restart the first attempt simply
    // re-learns it. Guarded by _stateLock.
    private readonly Dictionary<string, MailboxHold> _throttledMailboxes = new(StringComparer.OrdinalIgnoreCase);

    // Messages Graph has accepted whose queue files could not be completed yet (the SentAt marker
    // or the cleanup failed: disk full, a scanner holding the file). The files on disk would make
    // them look undelivered; this set keeps them from being sent again for as long as the process
    // runs. An entry is dropped once the files are gone. Guarded by _stateLock.
    private readonly HashSet<string> _deliveredPendingCleanup = new(StringComparer.OrdinalIgnoreCase);

    // Next attempt of messages whose new retry time could not be written to their meta file (disk
    // full, a scanner holding the file). Without it the old, already elapsed NextRetryAt on disk
    // would send such a message again on every polling tick. Lost on restart, which only costs one
    // early attempt. Guarded by _stateLock.
    private readonly Dictionary<string, DateTime> _retryNotBefore = new(StringComparer.OrdinalIgnoreCase);

    // A hold that keeps being renewed for this long is no longer a blip: from here on the operator
    // gets one Warning pointing at the usual causes (other clients loading the mailbox, an
    // Exchange Online incident). Shorter holds stay a single first-hold warning.
    internal static readonly TimeSpan PersistentHoldThreshold = TimeSpan.FromMinutes(15);

    /// <param name="Until">Hold ends (UTC) — the failed message's next retry.</param>
    /// <param name="Since">First failure of this uninterrupted hold (UTC).</param>
    /// <param name="PersistenceReported">The persistent-hold warning has been logged.</param>
    private readonly record struct MailboxHold(DateTime Until, DateTime Since, bool PersistenceReported);

    public QueueProcessor(
        IOptionsMonitor<MailQueueOptions> options,
        IOptionsMonitor<GraphApiOptions> graphOptions,
        IGraphApiClient graphClient,
        ISenderRouter senderRouter,
        IMetricsService metrics,
        IAdminNotificationService notify,
        BlockedMessageRecorder blockedRecorder,
        QueueActivity activity,
        ILogger<QueueProcessor> logger,
        QueueWakeSignal? wakeSignal = null)
    {
        _wakeSignal = wakeSignal ?? new QueueWakeSignal();
        _options = options;
        _graphOptions = graphOptions;
        _graphClient = graphClient;
        _senderRouter = senderRouter;
        _metrics = metrics;
        _notify = notify;
        _blockedRecorder = blockedRecorder;
        _activity = activity;
        _logger = logger;

        var opts = options.CurrentValue;
        var mailDir = AppPaths.ResolveMailDir(opts.MailDir);
        _queuePath = Path.Combine(mailDir, "queue");
        _sentPath = Path.Combine(mailDir, "sent");
        _failedPath = Path.Combine(mailDir, "failed");

        Directory.CreateDirectory(_queuePath);
        Directory.CreateDirectory(_sentPath);
        Directory.CreateDirectory(_failedPath);
        _index = new QueueIndex(_queuePath);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "[QueueProcessor] Started: up to {Workers} deliveries at a time (one per mailbox), queue folder checked every {Interval}s",
            MaxParallelSends, _options.CurrentValue.PollingIntervalSeconds);

        try
        {
            await CleanupOrphanedEmlsAsync(stoppingToken);
            await CleanupSentEmailsAsync(stoppingToken);   // honour retention policy on startup
            CleanupFailedEmails(stoppingToken);
            _blockedRecorder.CleanupExpiredRecords(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            // Startup housekeeping is best-effort — queue processing must start regardless.
            _logger.LogError(ex, "[QueueProcessor] Startup cleanup failed — continuing with queue processing");
        }

        using var cleanupTimer = new PeriodicTimer(TimeSpan.FromHours(1));

        async Task CleanupLoop()
        {
            try
            {
                while (await cleanupTimer.WaitForNextTickAsync(stoppingToken))
                {
                    try
                    {
                        await CleanupSentEmailsAsync(stoppingToken);
                        CleanupFailedEmails(stoppingToken);
                        _blockedRecorder.CleanupExpiredRecords(stoppingToken);
                        await CleanupOrphanedEmlsAsync(stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "[QueueProcessor] Retention cleanup failed — retrying on the next cycle");
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        await Task.WhenAll(DispatchAsync(attemptBudget: null, stoppingToken), CleanupLoop());

        _logger.LogInformation("[QueueProcessor] Stopped");
    }

    /// <summary>
    /// Runs one pass the way the service delivers, without the timers: reads the queue folder,
    /// then starts messages until <see cref="MailQueueOptions.BatchSize"/> have been attempted or
    /// nothing more is due, and returns once every started delivery has finished. internal so
    /// that unit tests can drive the queue step by step.
    /// </summary>
    internal Task ProcessBatchAsync(CancellationToken ct = default)
        => DispatchAsync(attemptBudget: _options.CurrentValue.BatchSize, ct);

    /// <summary>A delivery in flight: which message, and the mailbox it occupies.</summary>
    private readonly record struct Delivery(string MessageId, string MailboxKey);

    /// <summary>
    /// Starts deliveries in arrival order, up to <see cref="MaxParallelSends"/> at a time and never
    /// two through the same mailbox: messages of one sender still leave in the order they came,
    /// and Exchange's per-mailbox limits see one request at a time from us. A slow message (a large
    /// upload, a mailbox that answers slowly) no longer holds up every other sender.
    ///
    /// With <paramref name="attemptBudget"/> null this runs until <paramref name="ct"/> stops the
    /// service: it wakes for a newly queued message (<see cref="QueueWakeSignal"/>), a finished
    /// delivery, the next retry that falls due, and every polling interval for a full look at the
    /// queue folder, which picks up changes made outside the service. After a stop it starts
    /// nothing new and waits for the deliveries in flight (each has its shutdown grace).
    /// </summary>
    private async Task DispatchAsync(int? attemptBudget, CancellationToken ct)
    {
        var continuous = attemptBudget is null;
        var running = new Dictionary<Task<bool>, Delivery>();
        var busyMailboxes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Messages handled since the last full look: attempted, or turned down by the worker (back-off
        // or a mailbox hold it saw and the index did not yet). Not offered again until then, so a
        // message that fails with a retry due at once cannot spin — one attempt per polling interval.
        var turnedDown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var attempted = 0;
        OperationCanceledException? cutShort = null;
        var nextSync = DateTime.MinValue;
        var synchronizedOnce = false;

        try
        {
            while (true)
            {
                _activity.Beat();   // the queue monitor's sign of life: every wake, every finished delivery
                var opts = _options.CurrentValue;
                var configured = _graphOptions.CurrentValue.IsConfigured;
                var now = DateTime.UtcNow;

                if (!configured && !continuous)
                {
                    _logger.LogDebug("[QueueProcessor] Graph API not configured – skipping batch");
                    return;
                }

                if (!ct.IsCancellationRequested && (continuous ? now >= nextSync : !synchronizedOnce))
                {
                    nextSync = now.AddSeconds(Math.Max(1, opts.PollingIntervalSeconds));
                    synchronizedOnce = true;
                    turnedDown.Clear();
                    try
                    {
                        // Without Graph settings nothing is delivered; the folder is read once they arrive.
                        if (configured) _index.Synchronize();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogError(ex,
                            "[QueueProcessor] Cannot read the queue folder — trying again in {Interval}s",
                            opts.PollingIntervalSeconds);
                    }
                }

                // Newly queued messages: add them without listing the whole folder.
                while (_wakeSignal.TryTake(out var queuedId))
                    RefreshIndex(queuedId);

                if (configured && !ct.IsCancellationRequested)
                {
                    var budgetLeft = attemptBudget is { } budget ? budget - attempted - running.Count : int.MaxValue;
                    List<Delivery> picks;
                    try
                    {
                        picks = PickDeliveries(now, Math.Min(MaxParallelSends - running.Count, budgetLeft),
                            busyMailboxes, running.Values, turnedDown, opts);
                    }
                    catch (Exception ex)
                    {
                        // Never let one bad entry end delivery for the rest of the process lifetime.
                        _logger.LogError(ex,
                            "[QueueProcessor] Choosing the next messages to deliver failed — trying again in {Interval}s",
                            opts.PollingIntervalSeconds);
                        picks = [];
                        if (!continuous && running.Count == 0) return;
                    }
                    foreach (var delivery in picks)
                    {
                        busyMailboxes.Add(delivery.MailboxKey);
                        running.Add(ProcessMessageAsync(
                            Path.Combine(_queuePath, delivery.MessageId + ".meta.json"), opts, ct), delivery);
                    }
                }

                if (running.Count == 0 && (!continuous || ct.IsCancellationRequested))
                {
                    // A single pass reports a send the stop cut short to its caller.
                    if (!continuous && cutShort is not null) throw cutShort;
                    return;
                }

                await WaitForWorkAsync(running.Keys, continuous, nextSync, ct);

                foreach (var (task, delivery) in running.Where(r => r.Key.IsCompleted).ToList())
                {
                    running.Remove(task);
                    busyMailboxes.Remove(delivery.MailboxKey);
                    turnedDown.Add(delivery.MessageId);
                    try
                    {
                        if (await task) attempted++;
                    }
                    catch (OperationCanceledException oce) when (ct.IsCancellationRequested) { cutShort = oce; }
                    catch (Exception ex)
                    {
                        // One faulted delivery (an IO error around the queue files) must not end queue
                        // processing: the message is offered again after the next full look.
                        _logger.LogError(ex,
                            "[QueueProcessor] Processing {MessageId} failed — trying again on the next pass",
                            delivery.MessageId);
                    }
                    RefreshIndex(delivery.MessageId);
                }
            }
        }
        finally
        {
            // Only reached with deliveries in flight when something above threw: never leave a
            // send running unobserved while the service shuts down.
            if (running.Count > 0)
            {
                try { await Task.WhenAll(running.Keys); }
                catch (Exception) { /* logged by the delivery itself */ }
            }
        }
    }

    /// <summary>
    /// The next messages to start, in arrival order: due, not already in flight or turned down,
    /// and through a mailbox that is neither busy with another of our deliveries nor held after a
    /// throttled attempt (an expired message still gets its final attempt).
    /// </summary>
    private List<Delivery> PickDeliveries(
        DateTime nowUtc, int slots, HashSet<string> busyMailboxes, IEnumerable<Delivery> inFlight,
        HashSet<string> turnedDown, MailQueueOptions opts)
    {
        var picks = new List<Delivery>();
        if (slots <= 0) return picks;

        var inFlightIds = new HashSet<string>(inFlight.Select(d => d.MessageId), StringComparer.OrdinalIgnoreCase);
        var pickedMailboxes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keyBySender = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in _index.InOrder())
        {
            if (!entry.IsDue(nowUtc) || inFlightIds.Contains(entry.Id) || turnedDown.Contains(entry.Id))
                continue;

            string mailboxKey;
            if (!entry.Readable || entry.Delivered || IsDeliveredPendingCleanup(entry.Id))
            {
                // Nothing is sent: a damaged file is quarantined, a delivered one cleaned up.
                mailboxKey = "\0" + entry.Id;
            }
            else
            {
                if (!keyBySender.TryGetValue(entry.From, out var key))
                    keyBySender[entry.From] = key = _senderRouter.Resolve(entry.From).GraphUserKey;
                mailboxKey = key;
                if (busyMailboxes.Contains(mailboxKey) || pickedMailboxes.Contains(mailboxKey))
                    continue;
                if (IsMailboxHeld(mailboxKey, out _)
                    && !RetrySchedule.HasExpired(entry.ExpirationStart, nowUtc, opts.MessageExpirationHours))
                    continue;
            }

            pickedMailboxes.Add(mailboxKey);
            picks.Add(new Delivery(entry.Id, mailboxKey));
            if (picks.Count >= slots) break;
        }
        return picks;
    }

    /// <summary>
    /// Waits until a delivery finishes or, when running continuously, until a message is queued,
    /// a retry or a mailbox hold falls due, or the next full look at the queue folder is due.
    /// </summary>
    private async Task WaitForWorkAsync(
        IEnumerable<Task<bool>> deliveries, bool continuous, DateTime nextSyncUtc, CancellationToken ct)
    {
        var waits = new List<Task>(deliveries);
        if (!continuous)
        {
            await Task.WhenAny(waits);
            return;
        }

        if (ct.IsCancellationRequested)
        {
            // Stopping: only the deliveries in flight are left to wait for.
            await Task.WhenAny(waits);
            return;
        }

        var now = DateTime.UtcNow;
        var wakeAt = nextSyncUtc;
        if (_index.NextRetryAfter(now) is { } retry && retry < wakeAt) wakeAt = retry;
        if (NextHoldEnd(now) is { } holdEnd && holdEnd < wakeAt) wakeAt = holdEnd;
        var delay = wakeAt - now;
        if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;

        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        waits.Add(_wakeSignal.WaitAsync(waitCts.Token));
        waits.Add(Task.Delay(delay, waitCts.Token));
        await Task.WhenAny(waits);
        await waitCts.CancelAsync();
    }

    /// <summary>Updates the index entry of one message; a failure here only delays it to the next full look.</summary>
    private void RefreshIndex(string messageId)
    {
        try
        {
            _index.Refresh(messageId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "[QueueProcessor] Could not re-read the queue files of {MessageId}", messageId);
        }
    }

    /// <summary>
    /// Processes one queued message. Returns <see langword="true"/> when the message was
    /// actually attempted (delivered, failed, or quarantined) and <see langword="false"/>
    /// when it was skipped because its back-off window has not yet elapsed.
    /// </summary>
    private async Task<bool> ProcessMessageAsync(string metaPath, MailQueueOptions opts, CancellationToken ct)
    {
        MailMetadata meta;
        try
        {
            var json = await File.ReadAllTextAsync(metaPath, ct);
            meta = JsonSerializer.Deserialize(json, MailMetadataJsonContext.Default.MailMetadata)
                   ?? throw new InvalidOperationException("Deserialized MailMetadata is null");
        }
        catch (FileNotFoundException)
        {
            // Gone since the queue was last listed: delivered and cleaned up, or deleted or sent
            // elsewhere by an operator. Nothing to do — this is not a damaged message.
            _logger.LogDebug("[QueueProcessor] {File} is no longer in the queue — skipping",
                Path.GetFileName(metaPath));
            return false;
        }
        catch (Exception ex)
        {
            // Meta file is corrupt or unreadable – derive MessageId from the filename and quarantine.
            var messageId = Path.GetFileName(metaPath).Replace(".meta.json", string.Empty);
            _logger.LogError(ex,
                "[QueueProcessor] Corrupt or unreadable meta file for {MessageId}, moving to failed",
                messageId);

            var syntheticMeta = new MailMetadata
            {
                MessageId = messageId,
                Status = "failed",
                LastAttemptAt = DateTime.UtcNow,
                LastError = $"Corrupt or unreadable meta file: {ex.Message}",
            };
            var orphanEml = Path.Combine(_queuePath, $"{messageId}.eml");
            await QuarantineAsync(metaPath, File.Exists(orphanEml) ? orphanEml : null, syntheticMeta,
                syntheticMeta.LastError);
            return true;
        }

        // The file name is the identity of a queued message; the id inside the file only repeats
        // it. Every path below is built from that id, so one that disagrees with the file name —
        // or carries path characters — would point the service at a file outside this message
        // ("..\..\other" reads, sends and deletes somebody else's .eml). The writer always
        // produces matching names, so a mismatch is a damaged or planted file: quarantine it
        // under the name it actually has.
        var fileId = Path.GetFileName(metaPath)[..^".meta.json".Length];
        if (!string.Equals(meta.MessageId, fileId, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogError(
                "[QueueProcessor] Meta file {File} names a different message id ({MessageId}) — moving to failed without sending",
                Path.GetFileName(metaPath), meta.MessageId);
            var claimedId = meta.MessageId;
            meta.MessageId = fileId;
            meta.LastAttemptAt = DateTime.UtcNow;
            meta.LastError = $"Meta file names a different message id ('{claimedId}') than its file name";
            var ownEml = Path.Combine(_queuePath, $"{fileId}.eml");
            await QuarantineAsync(metaPath, File.Exists(ownEml) ? ownEml : null, meta, meta.LastError);
            return true;
        }

        // Idempotency guard: SentAt set means Graph already accepted this message on an
        // earlier attempt, but the process was interrupted (crash, shutdown) before the
        // queue files were removed. Finish the cleanup — never send again: Graph sendMail
        // is not idempotent and a re-send duplicates the mail at the recipient.
        if (meta.SentAt.HasValue || IsDeliveredPendingCleanup(meta.MessageId))
        {
            if (meta.SentAt.HasValue)
                _logger.LogWarning(
                    "[QueueProcessor] {MessageId} was already delivered at {SentAt:yyyy-MM-dd HH:mm:ss zzz} — completing interrupted cleanup without re-sending",
                    meta.MessageId, ToLocal(meta.SentAt.Value));
            else
                _logger.LogWarning(
                    "[QueueProcessor] {MessageId} was already delivered, but its queue files could not be updated — completing the cleanup without re-sending",
                    meta.MessageId);
            meta.SentAt ??= DateTime.UtcNow;
            var deliveredEml = Path.Combine(_queuePath, $"{meta.MessageId}.eml");
            await CompleteDeliveredAsync(deliveredEml, metaPath, meta, opts);
            return true;
        }

        // Sent back from the failed folder in the ConfigTool: record it once in the history, so the
        // timeline shows why a given-up message is being delivered again.
        if (meta.RequeuedAt is { } requeuedAt && !meta.RequeueRecorded)
        {
            _logger.LogInformation(
                "[QueueProcessor] {MessageId} was sent back to the queue by {User} at {RequeuedAt:yyyy-MM-dd HH:mm:ss zzz} — delivering again, expires {Hours}h from then",
                meta.MessageId, string.IsNullOrEmpty(meta.RequeuedBy) ? "an operator" : meta.RequeuedBy,
                ToLocal(requeuedAt), opts.MessageExpirationHours);
            await TraceAsync(meta, TraceStatuses.Queued, meta.RetryCount, sizeBytes: 0,
                new MessageTraceEvent(requeuedAt, TraceStages.Queue, TraceOutcomes.Info,
                    "Sent back to the queue for another try",
                    (string.IsNullOrEmpty(meta.RequeuedBy) ? "In the ConfigTool" : $"By {meta.RequeuedBy} in the ConfigTool")
                    + $" · gives up again {opts.MessageExpirationHours} hours later"));
            meta.RequeueRecorded = true;
            await WriteMetaAtomicAsync(metaPath, meta);
        }

        // A retry time that only lives in memory because the meta file could not be updated.
        DateTime notBefore;
        bool hasNotBefore;
        lock (_stateLock) hasNotBefore = _retryNotBefore.TryGetValue(meta.MessageId, out notBefore);
        if (hasNotBefore)
        {
            if (notBefore > DateTime.UtcNow)
            {
                _logger.LogDebug("[QueueProcessor] {MessageId} back-off not elapsed (next: {Next:yyyy-MM-dd HH:mm:ss zzz}, not saved to disk), skipping",
                    meta.MessageId, ToLocal(notBefore));
                return false;
            }
            lock (_stateLock) _retryNotBefore.Remove(meta.MessageId);
        }

        // Honour exponential back-off window
        if (meta.NextRetryAt.HasValue && meta.NextRetryAt.Value > DateTime.UtcNow)
        {
            _logger.LogDebug("[QueueProcessor] {MessageId} back-off not elapsed (next: {Next:yyyy-MM-dd HH:mm:ss zzz}), skipping",
                meta.MessageId, ToLocal(meta.NextRetryAt.Value));
            return false;
        }

        // Graph's /users/{key}/sendMail accepts only a real mailbox as user key. The router
        // turns the envelope sender into one: the resolved object id for a tenant mailbox
        // (so secondary proxyAddresses work as senders), or the relay mailbox for senders
        // that own no mailbox at all — groups, public folders, mail users.
        // Resolved outside the try so the failure path can classify by how we routed.
        var route = _senderRouter.Resolve(meta.From);

        // Hold back while Exchange throttles the mailbox this message goes through. An expired
        // message still gets its final attempt, so a mailbox that stays saturated for the whole
        // expiration window cannot keep mail from ever reaching the NDR.
        if (IsMailboxHeld(route.GraphUserKey, out var heldUntil)
            && !RetrySchedule.HasExpired(ExpirationStart(meta), DateTime.UtcNow, opts.MessageExpirationHours))
        {
            _logger.LogDebug(
                "[QueueProcessor] {MessageId} held back — mailbox {Mailbox} is held until {Until:yyyy-MM-dd HH:mm:ss zzz}",
                meta.MessageId, route.GraphUserKey, ToLocal(heldUntil));
            return false;
        }

        var emlPath = Path.Combine(_queuePath, $"{meta.MessageId}.eml");
        if (!File.Exists(emlPath))
        {
            _logger.LogWarning("[QueueProcessor] EML file missing for {MessageId}, moving to failed",
                meta.MessageId);
            meta.LastAttemptAt = DateTime.UtcNow;
            meta.LastError = "EML file missing from queue directory";
            await QuarantineAsync(metaPath, emlPath: null, meta, meta.LastError);
            return true;
        }

        _logger.LogDebug("[QueueProcessor] Processing {MessageId} | From: {From} | Subject: {Subject} (attempt {Attempt})",
            meta.MessageId, meta.From, meta.Subject, meta.RetryCount + 1);

        byte[] emlBytes;
        try
        {
            emlBytes = await File.ReadAllBytesAsync(emlPath, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[QueueProcessor] Cannot read EML for {MessageId}, moving to failed",
                meta.MessageId);
            meta.LastAttemptAt = DateTime.UtcNow;
            meta.LastError = $"Cannot read EML file: {ex.Message}";
            await QuarantineAsync(metaPath, emlPath, meta, meta.LastError);
            return true;
        }

        try
        {
            if (route.GraphUserKey != meta.From)
                _logger.LogDebug(
                    "[QueueProcessor] {MessageId}: sender {From} sent through {UserKey} ({Reason})",
                    meta.MessageId, meta.From, route.GraphUserKey, route.Reason);

            var sw = Stopwatch.StartNew();
            // Not linked to the shutdown token: a stop gives the send in flight ShutdownSendGrace
            // to finish instead of cutting the request off (see ShutdownSendGrace).
            using var sendCts = new CancellationTokenSource(SendTimeout);
            using var shutdownRegistration = ct.Register(() => sendCts.CancelAfter(ShutdownSendGrace));
            GraphDeliveryResult delivery;
            try
            {
                // Relayed SMTP mail gets a Sent Items copy so the sender finds it in their
                // mailbox; service-generated mail (NDRs, admin notifications) does not — and
                // neither does a send through the relay mailbox, which is not the sender's.
                delivery = await _graphClient.SendAsync(
                    emlBytes, route.GraphUserKey, meta.To, meta.MessageId,
                    !meta.IsNotification && !route.IsRelay,
                    route.FallbackRelayMailbox, route.IsRelay, sendCts.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Stopping, and the send did not finish within the grace period.
                _logger.LogWarning(
                    "[QueueProcessor] {MessageId}: the service stopped while the message was being sent — it is sent again after the restart. " +
                    "If Microsoft 365 had already accepted it, the recipient gets it twice",
                    meta.MessageId);
                throw;
            }
            catch (OperationCanceledException)
            {
                // The per-send timeout fired (not a shutdown) — surface it as an
                // ordinary transient failure so the message follows the retry schedule.
                throw new TimeoutException(
                    $"Graph send timed out after {SendTimeout.TotalMinutes:0} minutes");
            }
            sw.Stop();

            // The direct attempt found no mailbox and the relay saved it — remember that, so
            // the next message from this sender skips the doomed first request.
            if (delivery.Relayed && !route.IsRelay)
                _senderRouter.MarkMailboxUnavailable(meta.From);

            if (EndHold(route.GraphUserKey) is { } endedHold)
                _logger.LogInformation(
                    "[QueueProcessor] Mailbox {Mailbox} accepts mail again after {HeldFor} — its held-back messages resume",
                    route.GraphUserKey, FormatDelay(DateTime.UtcNow - endedHold.Since));

            // Delivered: record when, and drop the retry schedule left over from
            // earlier failed attempts (LastAttemptAt/LastError stay as history).
            meta.SentAt = DateTime.UtcNow;
            meta.NextRetryAt = null;
            lock (_stateLock) _deliveredPendingCleanup.Add(meta.MessageId);

            // Commit phase — Graph has accepted the message; from here on it must never
            // be sent again. Persist the SentAt marker first (a crash mid-commit is then
            // caught by the idempotency guard above) and run every remaining step without
            // the shutdown token: a stop between send and cleanup must not leave the
            // message looking undelivered (it would be re-sent on the next start).
            try
            {
                try
                {
                    await WriteMetaAtomicAsync(metaPath, meta);
                }
                catch (Exception markerEx)
                {
                    // Not fatal: the in-memory set above already keeps this process from sending
                    // it again, and the cleanup below removes the queue files.
                    _logger.LogWarning(markerEx,
                        "[QueueProcessor] {MessageId} was delivered, but the queue file could not be marked as sent: {Error}",
                        meta.MessageId, markerEx.Message);
                }

                _logger.LogInformation("[QueueProcessor] Delivered {MessageId} | From: {From} | To: {Recipients} | Subject: {Subject}",
                    meta.MessageId, meta.From, string.Join(", ", meta.To), meta.Subject);

                // A late delivery closes the story the earlier "failed (attempt n)" warnings
                // started: how long the recipient waited and what held the message up.
                if (meta.RetryCount > 0)
                    _logger.LogInformation(
                        "[QueueProcessor] {MessageId} delivered on attempt {Attempt}, {Delay} after receipt (last error: {LastError})",
                        meta.MessageId, meta.RetryCount + 1,
                        FormatDelay(meta.SentAt.Value - meta.ReceivedAt), meta.LastError);

                try
                {
                    await _metrics.RecordEmailSentAsync(new SentEmailEvent
                    {
                        From = meta.From,
                        To = meta.To,
                        MessageId = meta.MessageId,
                        Subject = meta.Subject,
                        SizeBytes = emlBytes.Length,
                        DurationMs = (int)sw.ElapsedMilliseconds,
                        RetryCount = meta.RetryCount,
                        DeliveryVariant = delivery.Variant,
                        QueueLatencyMs = (long)Math.Max(0, (meta.SentAt.Value - meta.ReceivedAt).TotalMilliseconds),
                        AttachmentCount = delivery.AttachmentCount,
                        AttachmentBytes = delivery.AttachmentBytes,
                    }, CancellationToken.None);
                }
                catch (Exception mex)
                {
                    _logger.LogWarning(mex,
                        "[QueueProcessor] Failed to record sent-mail metrics for {MessageId}: {Error}",
                        meta.MessageId, mex.Message);
                }

                await TraceAsync(meta, TraceStatuses.Sent, meta.RetryCount + 1, emlBytes.Length,
                    new MessageTraceEvent(meta.SentAt.Value, TraceStages.Graph, TraceOutcomes.Ok,
                        meta.RetryCount == 0
                            ? "Delivered to Exchange Online"
                            : $"Delivered to Exchange Online on attempt {meta.RetryCount + 1}",
                        DescribeDelivery(delivery, route, sw.ElapsedMilliseconds),
                        meta.RetryCount + 1));

                await CompleteDeliveredAsync(emlPath, metaPath, meta, opts);
            }
            catch (Exception commitEx)
            {
                // The message IS delivered — never schedule a retry here. The SentAt marker,
                // or failing that the in-memory set, makes a later pass finish the cleanup
                // instead of re-sending.
                _logger.LogError(commitEx,
                    "[QueueProcessor] Post-delivery cleanup failed for {MessageId} — will be completed on a later pass (no re-send)",
                    meta.MessageId);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // our shutdown token — let the polling loop handle clean exit
        }
        catch (Exception ex)
        {
            var now = DateTime.UtcNow;
            meta.RetryCount++;
            meta.LastAttemptAt = now;
            meta.LastError = ex.Message;

            // Permanent Graph rejections (invalid recipient, sender mailbox not found,
            // request too large, hybrid MailboxNotEnabledForRESTAPI) can never succeed on
            // retry — fail fast so the sender gets the NDR now, not after the expiration
            // window. Everything else follows the time-based give-up: retried until
            // MessageExpirationHours have elapsed since receipt (Exchange-style).
            var permanentRejection = ex is GraphDeliveryException { IsPermanent: true }
                                     || IsHopelessSendAs(ex, route);

            // The server's Retry-After, when it sent one, decides the next attempt — for this
            // message and for the mailbox hold alike. Our own schedule is only the fallback.
            var serverRetryAfter = (ex as GraphDeliveryException)?.RetryAfter;
            var nextAttempt = RetrySchedule.NextAttemptUtc(
                meta.RetryCount - meta.RetryCountAtRequeue, opts, now, ExpirationStart(meta), serverRetryAfter);

            if (!permanentRejection && ex is GraphDeliveryException { IsThrottled: true } throttled)
                HoldMailbox(route.GraphUserKey, throttled, nextAttempt, now);

            var attemptEvent = new MessageTraceEvent(now, TraceStages.Graph, TraceOutcomes.Retry,
                $"Attempt {meta.RetryCount} failed", ex.Message, meta.RetryCount);

            if (permanentRejection || RetrySchedule.HasExpired(ExpirationStart(meta), now, opts.MessageExpirationHours))
            {
                await TraceAsync(meta, status: null, meta.RetryCount, emlBytes.Length,
                    attemptEvent with { Outcome = TraceOutcomes.Failed });

                if (permanentRejection)
                    _logger.LogError(ex,
                        "[QueueProcessor] {MessageId} permanently rejected by Graph API — failing immediately without further retries",
                        meta.MessageId);
                else
                    _logger.LogError(ex,
                        "[QueueProcessor] {MessageId} permanently failed after {Hours}h ({Attempts} attempt(s)), moving to failed",
                        meta.MessageId, opts.MessageExpirationHours, meta.RetryCount);
                await QuarantineAsync(metaPath, emlPath, meta, ex.Message, permanentRejection,
                    traceDetail: permanentRejection
                        ? $"Microsoft 365 rejected the message permanently: {ex.Message}"
                        : $"Still not delivered after {opts.MessageExpirationHours} hours ({meta.RetryCount} attempts): {ex.Message}");
            }
            else
            {
                // Server's Retry-After, else two-phase interval (fast transient retries, then steady).
                meta.NextRetryAt = nextAttempt;
                meta.Status = "queued";

                await TraceAsync(meta, TraceStatuses.Queued, meta.RetryCount, emlBytes.Length,
                    attemptEvent with
                    {
                        Detail = $"{ex.Message} · next attempt in {FormatDelay(nextAttempt - now)}" +
                                 (serverRetryAfter is not null ? " (Retry-After from Microsoft 365)" : string.Empty),
                    });

                // A classified Graph rejection carries everything that matters in its message
                // (status, code, request id) and GraphApiClient has logged it already — its stack
                // trace, with the SDK's retry attempts nested inside, only buries that line.
                if (ex is GraphDeliveryException)
                    _logger.LogWarning(
                        "[QueueProcessor] {MessageId} failed (attempt {Attempt}), retry after {RetryAt:yyyy-MM-dd HH:mm:ss zzz} ({RetryBasis}): {Error}",
                        meta.MessageId, meta.RetryCount, ToLocal(meta.NextRetryAt.Value),
                        serverRetryAfter is { } wait ? $"Retry-After {FormatDelay(wait)} requested by the server" : "retry schedule",
                        ex.Message);
                else
                    _logger.LogWarning(ex,
                        "[QueueProcessor] {MessageId} failed (attempt {Attempt}), retry after {RetryAt:yyyy-MM-dd HH:mm:ss zzz}",
                        meta.MessageId, meta.RetryCount, ToLocal(meta.NextRetryAt.Value));

                try
                {
                    await WriteMetaAtomicAsync(metaPath, meta);
                }
                catch (Exception writeEx) when (writeEx is IOException or UnauthorizedAccessException)
                {
                    // The attempt counts, but the file still holds the old retry time. Keep the
                    // new one in memory so the message waits as scheduled instead of going to
                    // Graph again on every tick, and let the rest of the batch go on.
                    lock (_stateLock) _retryNotBefore[meta.MessageId] = nextAttempt;
                    _logger.LogError(writeEx,
                        "[QueueProcessor] Could not save the retry time of {MessageId} — keeping it in memory until {RetryAt:yyyy-MM-dd HH:mm:ss zzz}",
                        meta.MessageId, ToLocal(nextAttempt));
                }
            }
        }

        return true;
    }

    /// <summary>
    /// A SendAs denial normally stays retryable: it usually means the operator has just granted
    /// the permission and Exchange has not replicated it yet, which takes up to an hour. That
    /// reasoning only holds for a sender something vouched for — one the directory knows, one a
    /// route names, or one sender validation let through. When nothing did, the relay mailbox was
    /// a guess at an address no part of the tenant recognises, and no amount of waiting will make
    /// Exchange allow it. Failing now beats occupying the queue for a day.
    /// </summary>
    private static bool IsHopelessSendAs(Exception ex, SenderRoute route)
        => route.RelayUnvouched
           && ex is GraphDeliveryException gde
           && GraphApiClient.IsSendAsRejection(gde.ErrorCode);

    /// <summary>
    /// Where the expiration window starts: at receipt, or when an operator last sent the message
    /// back from the failed folder (a manual retry gets the full window again).
    /// </summary>
    internal static DateTime ExpirationStart(MailMetadata meta) => meta.RequeuedAt ?? meta.ReceivedAt;

    /// <summary>True while <paramref name="mailbox"/> is held back after a throttled attempt.</summary>
    private bool IsMailboxHeld(string mailbox, out DateTime heldUntil)
    {
        MailboxHold hold;
        lock (_stateLock)
        {
            if (!_throttledMailboxes.TryGetValue(mailbox, out hold))
            {
                heldUntil = default;
                return false;
            }
        }

        // Hold elapsed: the next message goes out as a probe. The entry stays until a delivery
        // succeeds, so the recovery is logged once and a failed probe renews the hold quietly.
        heldUntil = hold.Until;
        return heldUntil > DateTime.UtcNow;
    }

    /// <summary>Lifts the hold on <paramref name="mailbox"/> after a delivery went through; returns the ended hold.</summary>
    private MailboxHold? EndHold(string mailbox)
    {
        lock (_stateLock)
            return _throttledMailboxes.Remove(mailbox, out var hold) ? hold : null;
    }

    /// <summary>The earliest end of a mailbox hold after <paramref name="nowUtc"/>, if any.</summary>
    private DateTime? NextHoldEnd(DateTime nowUtc)
    {
        lock (_stateLock)
        {
            DateTime? earliest = null;
            foreach (var hold in _throttledMailboxes.Values)
            {
                if (hold.Until > nowUtc && (earliest is null || hold.Until < earliest))
                    earliest = hold.Until;
            }
            return earliest;
        }
    }

    /// <summary>Graph accepted the message, but its queue files could not be completed yet.</summary>
    private bool IsDeliveredPendingCleanup(string messageId)
    {
        lock (_stateLock) return _deliveredPendingCleanup.Contains(messageId);
    }

    /// <summary>
    /// Holds back all messages through <paramref name="mailbox"/> until <paramref name="until"/>.
    /// The first hold is the operator's signal that the problem is the mailbox, not GraphMailer or
    /// the message — hence a Warning with the error code, worded by what Exchange reported: rate
    /// limiting, or a mailbox that is briefly unavailable (which says nothing about load). Renewals
    /// after a failed probe are Debug — the failed attempt itself is already logged — until the
    /// hold has lasted <see cref="PersistentHoldThreshold"/>; that gets one Warning naming the
    /// usual causes.
    /// </summary>
    private void HoldMailbox(string mailbox, GraphDeliveryException failure, DateTime until, DateTime nowUtc)
    {
        lock (_stateLock) HoldMailboxLocked(mailbox, failure, until, nowUtc);
    }

    private void HoldMailboxLocked(string mailbox, GraphDeliveryException failure, DateTime until, DateTime nowUtc)
    {
        if (!_throttledMailboxes.TryGetValue(mailbox, out var hold))
        {
            _throttledMailboxes[mailbox] = new MailboxHold(until, nowUtc, PersistenceReported: false);
            if (failure.IsRateLimited)
                _logger.LogWarning(
                    "[QueueProcessor] Mailbox {Mailbox} is throttled by Exchange Online ({ErrorCode}) — holding all its queued messages until {Until:yyyy-MM-dd HH:mm:ss zzz}; other senders are not affected",
                    mailbox, failure.ErrorCode, ToLocal(until));
            else
                _logger.LogWarning(
                    "[QueueProcessor] Mailbox {Mailbox} is temporarily unavailable in Exchange Online ({ErrorCode}) — holding all its queued messages until {Until:yyyy-MM-dd HH:mm:ss zzz}; other senders are not affected",
                    mailbox, failure.ErrorCode, ToLocal(until));
            return;
        }

        var persistent = !hold.PersistenceReported && nowUtc - hold.Since >= PersistentHoldThreshold;
        _throttledMailboxes[mailbox] = hold with { Until = until, PersistenceReported = hold.PersistenceReported || persistent };

        if (persistent)
            _logger.LogWarning(
                "[QueueProcessor] Mailbox {Mailbox} has not accepted mail for {HeldFor} ({ErrorCode}) — holding its messages until {Until:yyyy-MM-dd HH:mm:ss zzz}. " +
                "Usual causes: other clients or apps loading this mailbox, or an Exchange Online incident (check Service health)",
                mailbox, FormatDelay(nowUtc - hold.Since), failure.ErrorCode, ToLocal(until));
        else
            _logger.LogDebug(
                "[QueueProcessor] Mailbox {Mailbox} still not accepting mail ({ErrorCode}) — holding its messages until {Until:yyyy-MM-dd HH:mm:ss zzz}",
                mailbox, failure.ErrorCode, ToLocal(until));
    }

    /// <summary>
    /// Adds delivery steps to the message's timeline. The list entry is created here when the
    /// message was queued before tracing existed or by the service itself (NDRs, notifications).
    /// The metrics service swallows its own errors; this guard covers anything around it.
    /// </summary>
    private async Task TraceAsync(
        MailMetadata meta, string? status, int attempts, long sizeBytes, params MessageTraceEvent[] events)
    {
        try
        {
            await _metrics.RecordTraceAsync(new MessageTraceHeader
            {
                MessageId = meta.MessageId,
                ReceivedAtUtc = meta.ReceivedAt == default ? DateTime.UtcNow : meta.ReceivedAt,
                From = meta.From,
                To = meta.To,
                Subject = meta.Subject,
                ClientIp = meta.ClientIp,
                SizeBytes = sizeBytes,
            }, status, attempts, events, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[QueueProcessor] Failed to record the message trace for {MessageId}", meta.MessageId);
        }
    }

    /// <summary>Second timeline line of a delivery: how the message went out.</summary>
    private static string DescribeDelivery(GraphDeliveryResult delivery, SenderRoute route, long elapsedMs)
    {
        var parts = new List<string>
        {
            delivery.Variant == GraphDeliveryResult.VariantDraftUpload ? "large attachments uploaded separately" : "sendMail",
            $"{elapsedMs / 1000.0:0.0} s",
        };
        if (delivery.Relayed || route.IsRelay)
            parts.Add($"sent through the relay mailbox {(route.IsRelay ? route.GraphUserKey : route.FallbackRelayMailbox)}");
        return string.Join(" · ", parts);
    }

    /// <summary>Queue delay for the log, e.g. <c>1h 12m 5s</c>; leading zero units are left out.</summary>
    internal static string FormatDelay(TimeSpan delay)
    {
        if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;   // clock adjusted between receipt and send

        var hours = (long)delay.TotalHours;
        if (hours > 0) return $"{hours}h {delay.Minutes}m {delay.Seconds}s";
        if (delay.Minutes > 0) return $"{delay.Minutes}m {delay.Seconds}s";
        return $"{delay.Seconds}s";
    }

    // Queue timestamps are stored in UTC; log lines carry local time with offset, so render
    // them the same way — a UTC "retry after" next to a local log timestamp reads as the past.
    private static DateTimeOffset ToLocal(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToLocalTime();

    /// <summary>
    /// Takes a delivered message out of the queue for good. The archive copy is the first choice;
    /// when it cannot be written (disk full, a file held by another process) the queue files are
    /// deleted without it — a missing archive copy is far better than a duplicate at the
    /// recipient. Only if even that fails do the files stay, and the in-memory set keeps the
    /// message from being sent again until the next pass cleans up.
    /// </summary>
    private async Task CompleteDeliveredAsync(string emlPath, string metaPath, MailMetadata meta, MailQueueOptions opts)
    {
        try
        {
            await ArchiveOrDeleteAsync(emlPath, metaPath, meta, opts);
        }
        catch (Exception ex) when (opts.ArchiveSentEmails)
        {
            _logger.LogWarning(ex,
                "[QueueProcessor] {MessageId} was delivered, but its archive copy could not be written ({Error}) — removing it from the queue without one",
                meta.MessageId, ex.Message);
            File.Delete(metaPath);
            File.Delete(emlPath);
        }

        lock (_stateLock) _deliveredPendingCleanup.Remove(meta.MessageId);
    }

    /// <summary>
    /// Removes a delivered message from the queue (or archives it to mail/sent/).
    /// Runs in the post-delivery commit phase, so it is deliberately not cancellable
    /// and re-entrant: an earlier interrupted commit may already have moved the .eml.
    /// </summary>
    private async Task ArchiveOrDeleteAsync(
        string emlPath, string metaPath, MailMetadata meta, MailQueueOptions opts)
    {
        if (opts.ArchiveSentEmails)
        {
            meta.Status = "sent";
            var archivedJson = JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata);
            var destEml = Path.Combine(_sentPath, Path.GetFileName(emlPath));
            var destMeta = Path.Combine(_sentPath, Path.GetFileName(metaPath));

            await AtomicFile.WriteAllTextAsync(destMeta, archivedJson);
            if (File.Exists(emlPath))
                File.Move(emlPath, destEml, overwrite: true);
            File.Delete(metaPath);
        }
        else
        {
            // File.Delete is a no-op for missing files — safe on a resumed commit.
            File.Delete(emlPath);
            File.Delete(metaPath);
        }
    }

    /// <summary>
    /// Writes the meta file atomically (temp + rename), matching MailQueueWriter's
    /// pattern: a crash mid-write must never leave a corrupt meta behind (a corrupt
    /// meta quarantines the message). Deliberately not cancellable — meta updates
    /// are tiny and must complete once started.
    /// </summary>
    private static async Task WriteMetaAtomicAsync(string metaPath, MailMetadata meta)
    {
        var json = JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata);
        await AtomicFile.WriteAllTextAsync(metaPath, json);
    }

    /// <summary>
    /// Moves a message to mail/failed/ and raises the failure signals. The SMTP client
    /// already received 250 OK, so a quarantine must never be silent: the operator gets
    /// a delivery-failed notification and, when the sender is known, an NDR — exactly
    /// like a permanently failed delivery. NDRs/notifications themselves are exempt
    /// from the NDR (loop guard); the admin notification remains their operator signal.
    /// </summary>
    private async Task QuarantineAsync(
        string metaPath, string? emlPath, MailMetadata meta, string reason,
        bool permanentRejection = false, string? traceDetail = null)
    {
        // Not cancellable once started: the move takes the message out of the queue, so a stop
        // between the move and the NDR would leave a given-up message nobody is ever told about.
        // Every step is short; a restart re-runs nothing here.
        await MoveToFailedAsync(metaPath, emlPath, meta);
        try
        {
            await _metrics.RecordEmailFailedAsync(meta.MessageId, reason, meta.From, meta.Subject,
                retryCount: meta.RetryCount, permanent: permanentRejection, ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[QueueProcessor] Failed to record the failed-mail metrics for {MessageId}", meta.MessageId);
        }
        // The timeline may say more than the reason: the NDR and the admin notification below
        // keep the exact wording they always had.
        await TraceAsync(meta, TraceStatuses.Failed, meta.RetryCount, sizeBytes: 0,
            new MessageTraceEvent(DateTime.UtcNow, TraceStages.Queue, TraceOutcomes.Failed,
                "Given up, moved to the failed folder", traceDetail ?? reason));
        try
        {
            await _notify.NotifyEmailDeliveryFailedAsync(meta.MessageId, reason, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[QueueProcessor] Could not raise the delivery-failed notification for {MessageId}", meta.MessageId);
        }
        if (!meta.IsNotification)
        {
            try
            {
                await _notify.SendNdrAsync(meta, reason, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "[QueueProcessor] Could not create the non-delivery report for {MessageId} — the sender is not told that it failed",
                    meta.MessageId);
            }
        }
    }

    private async Task MoveToFailedAsync(string metaPath, string? emlPath, MailMetadata meta)
    {
        meta.Status = "failed";
        meta.NextRetryAt = null;   // permanently failed — no further attempts are scheduled
        var failedJson = JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata);
        var destMeta = Path.Combine(_failedPath, Path.GetFileName(metaPath));

        await AtomicFile.WriteAllTextAsync(destMeta, failedJson);

        if (emlPath is not null && File.Exists(emlPath))
        {
            var destEml = Path.Combine(_failedPath, Path.GetFileName(emlPath));
            File.Move(emlPath, destEml, overwrite: true);
        }

        File.Delete(metaPath);
    }

    /// <summary>
    /// Runs once at startup. Moves any .eml file that has no matching .meta.json
    /// to mail/failed/ so it does not silently accumulate in the queue directory.
    /// This can happen if the service crashed between writing the .eml and the .meta.json.
    /// </summary>
    /// <summary>
    /// Deletes file pairs from mail/sent/ that have exceeded the configured retention period.
    /// Runs on startup and then every hour. No-op when ArchiveSentEmails is false.
    /// </summary>
    internal Task CleanupSentEmailsAsync(CancellationToken ct = default)
    {
        var opts = _options.CurrentValue;
        if (!opts.ArchiveSentEmails) return Task.CompletedTask;

        var cutoff = DateTime.UtcNow.AddDays(-opts.SentEmailRetentionDays);
        var deleted = 0;

        foreach (var metaPath in Directory.GetFiles(_sentPath, "*.meta.json"))
        {
            if (ct.IsCancellationRequested) break;

            if (File.GetLastWriteTimeUtc(metaPath) < cutoff)
            {
                var messageId = Path.GetFileNameWithoutExtension(metaPath).Replace(".meta", string.Empty);
                var emlPath = Path.Combine(_sentPath, $"{messageId}.eml");

                File.Delete(metaPath);
                if (File.Exists(emlPath)) File.Delete(emlPath);

                _logger.LogDebug("[QueueProcessor] Retention: deleted {MessageId} from sent/", messageId);
                deleted++;
            }
        }

        if (deleted > 0)
            _logger.LogInformation(
                "[QueueProcessor] Retention cleanup: deleted {Count} sent email(s) older than {Days} day(s)",
                deleted, opts.SentEmailRetentionDays);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Deletes file pairs from mail/failed/ that have exceeded FailedEmailRetentionDays.
    /// 0 disables the cleanup (keep forever). Runs on startup and then hourly —
    /// without it, permanently failed mail accumulates unbounded.
    /// </summary>
    internal void CleanupFailedEmails(CancellationToken ct = default)
    {
        var retentionDays = _options.CurrentValue.FailedEmailRetentionDays;
        if (retentionDays <= 0) return;

        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        var deleted = 0;

        foreach (var metaPath in Directory.GetFiles(_failedPath, "*.meta.json"))
        {
            if (ct.IsCancellationRequested) break;

            if (File.GetLastWriteTimeUtc(metaPath) < cutoff)
            {
                var messageId = Path.GetFileNameWithoutExtension(metaPath).Replace(".meta", string.Empty);
                var emlPath = Path.Combine(_failedPath, $"{messageId}.eml");

                File.Delete(metaPath);
                if (File.Exists(emlPath)) File.Delete(emlPath);

                _logger.LogDebug("[QueueProcessor] Retention: deleted {MessageId} from failed/", messageId);
                deleted++;
            }
        }

        if (deleted > 0)
            _logger.LogInformation(
                "[QueueProcessor] Retention cleanup: deleted {Count} failed email(s) older than {Days} day(s)",
                deleted, retentionDays);
    }

    internal async Task CleanupOrphanedEmlsAsync(CancellationToken ct = default)
    {
        // Grace period: the queue writer renames the .eml before the .meta.json, so a
        // scan running exactly between the two renames would see a healthy message as
        // an orphan. Anything younger than this is left for the next pass (the cleanup
        // now runs hourly, no longer only at startup).
        var graceCutoff = DateTime.UtcNow.AddMinutes(-5);

        // Temporary files of a write that never finished (crash, power loss). Their names are
        // random, so nothing would ever overwrite them — remove the ones clearly abandoned.
        var staleTempCutoff = DateTime.UtcNow.AddDays(-1);
        foreach (var tempPath in Directory.GetFiles(_queuePath, "*" + AtomicFile.TempSuffix))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(tempPath) < staleTempCutoff)
                    File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* next pass */ }
        }

        var emlFiles = Directory.GetFiles(_queuePath, "*.eml");

        foreach (var emlPath in emlFiles)
        {
            if (ct.IsCancellationRequested) break;

            var messageId = Path.GetFileNameWithoutExtension(emlPath);
            var metaPath = Path.Combine(_queuePath, $"{messageId}.meta.json");

            if (!File.Exists(metaPath) && File.GetCreationTimeUtc(emlPath) < graceCutoff)
            {
                _logger.LogWarning(
                    "[QueueProcessor] Orphaned EML found (no matching meta): {MessageId}, moving to failed",
                    messageId);

                var destEml = Path.Combine(_failedPath, Path.GetFileName(emlPath));
                File.Move(emlPath, destEml, overwrite: true);

                // Write a minimal meta so the failed/ folder stays consistent
                var meta = new MailMetadata
                {
                    MessageId = messageId,
                    Status = "failed",
                    ReceivedAt = DateTime.UtcNow,
                    LastAttemptAt = DateTime.UtcNow,
                    LastError = "Orphaned EML without matching meta file (service possibly crashed mid-write)",
                };
                var destMeta = Path.Combine(_failedPath, $"{messageId}.meta.json");
                await File.WriteAllTextAsync(
                    destMeta,
                    JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata),
                    ct);
            }
        }
    }
}
