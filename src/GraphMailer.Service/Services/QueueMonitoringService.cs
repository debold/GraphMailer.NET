using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GraphMailer.Service.Services;

/// <summary>What keeps mail from leaving the queue, as reported by <see cref="QueueMonitoringService"/>.</summary>
internal enum QueueProblem
{
    /// <summary>The queue processing loop has shown no sign of life for <see cref="QueueMonitoringService.StallThreshold"/>.</summary>
    ProcessingStopped,

    /// <summary>The oldest queued message has waited longer than <see cref="QueueMonitoringOptions.MaxMessageAgeMinutes"/>.</summary>
    MailWaiting,
}

/// <summary>
/// Watches the mail queue from outside the queue processor: a processing loop that has stopped,
/// and mail that has waited too long. Both leave the service looking healthy while nothing is
/// delivered. Whether a finding becomes an email is decided centrally by
/// <see cref="IAdminNotificationService"/>.
/// </summary>
internal sealed class QueueMonitoringService : BackgroundService
{
    /// <summary>
    /// No sign of life for this long means the loop has stopped. Longer than the longest legitimate
    /// gap: one send may take up to 15 minutes (a large attachment uploaded in slices).
    /// </summary>
    internal static readonly TimeSpan StallThreshold = TimeSpan.FromMinutes(20);

    private readonly IAdminNotificationService _notify;
    private readonly IOptionsMonitor<QueueMonitoringOptions> _monOpts;
    private readonly IOptionsMonitor<MailQueueOptions> _queueOpts;
    private readonly QueueActivity _activity;
    private readonly ILogger<QueueMonitoringService> _logger;
    private QueueProblem? _logged;

    public QueueMonitoringService(
        IAdminNotificationService notify,
        IOptionsMonitor<QueueMonitoringOptions> monOpts,
        IOptionsMonitor<MailQueueOptions> queueOpts,
        QueueActivity activity,
        ILogger<QueueMonitoringService> logger)
    {
        _notify = notify;
        _monOpts = monOpts;
        _queueOpts = queueOpts;
        _activity = activity;
        _logger = logger;
    }

    /// <summary>Guards against a hand-edited 0/negative interval turning into an invalid timer period.</summary>
    internal static TimeSpan Interval(int minutes) => TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 1440));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = _monOpts.CurrentValue;
        _logger.LogInformation("[QueueMonitor] Started (enabled: {Enabled}, interval: {Min}min, max wait: {MaxAge}min)",
            opts.Enabled, opts.CheckIntervalMinutes, opts.MaxMessageAgeMinutes);

        // Runs even while disabled so switching it on takes effect without a restart.
        using var timer = new PeriodicTimer(Interval(opts.CheckIntervalMinutes));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var current = _monOpts.CurrentValue;
                timer.Period = Interval(current.CheckIntervalMinutes);
                if (!current.Enabled) continue;

                await CheckAsync(current, DateTime.UtcNow, stoppingToken);
            }
        }
        catch (OperationCanceledException) { }

        _logger.LogInformation("[QueueMonitor] Stopped");
    }

    // internal so unit tests can drive single checks without the timer
    internal async Task CheckAsync(QueueMonitoringOptions opts, DateTime nowUtc, CancellationToken ct)
    {
        try
        {
            var (problem, detail) = Evaluate(opts, nowUtc);
            if (problem is { } p)
            {
                if (_logged != p)
                    _logger.LogError("[QueueMonitor] {Problem}: {Detail}", Describe(p), detail);
                _logged = p;
                await _notify.NotifyQueueStalledAsync(p, detail, ct);
            }
            else
            {
                if (_logged is not null)
                    _logger.LogInformation("[QueueMonitor] Mail queue is moving again");
                _logged = null;
                // Reported on every healthy check: the alert store knows whether anything was raised,
                // so an alert that predates a restart still gets its recovery mail.
                await _notify.NotifyQueueRecoveredAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[QueueMonitor] Queue check failed");
        }
    }

    private (QueueProblem? Problem, string Detail) Evaluate(QueueMonitoringOptions opts, DateTime nowUtc)
    {
        var silence = nowUtc - _activity.LastBeatUtc;
        if (silence >= StallThreshold)
            return (QueueProblem.ProcessingStopped,
                $"No queue activity for {FormatMinutes(silence)}.");

        if (opts.MaxMessageAgeMinutes <= 0) return (null, string.Empty);

        var queueDir = Path.Combine(AppPaths.ResolveMailDir(_queueOpts.CurrentValue.MailDir), "queue");
        if (!Directory.Exists(queueDir)) return (null, string.Empty);

        // The .eml creation time is the receipt time (written once, never rewritten). Enumerating
        // file info reads it from the directory listing without opening any file.
        var limit = TimeSpan.FromMinutes(opts.MaxMessageAgeMinutes);
        var waiting = 0;
        var oldest = TimeSpan.Zero;
        foreach (var file in new DirectoryInfo(queueDir).EnumerateFiles("*.eml"))
        {
            var age = nowUtc - file.CreationTimeUtc;
            if (age <= limit) continue;
            waiting++;
            if (age > oldest) oldest = age;
        }

        return waiting == 0
            ? (null, string.Empty)
            : (QueueProblem.MailWaiting,
               $"{waiting} message(s) waiting longer than {opts.MaxMessageAgeMinutes} minutes, the oldest for {FormatMinutes(oldest)}.");
    }

    private static string Describe(QueueProblem problem) => problem switch
    {
        QueueProblem.ProcessingStopped => "Mail queue processing has stopped",
        _ => "Mail is waiting in the queue too long",
    };

    private static string FormatMinutes(TimeSpan span) =>
        span.TotalHours >= 2 ? $"{span.TotalHours:F0} hours" : $"{span.TotalMinutes:F0} minutes";
}
