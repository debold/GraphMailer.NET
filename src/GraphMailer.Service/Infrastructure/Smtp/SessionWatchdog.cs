using System.Diagnostics;

namespace GraphMailer.Service.Infrastructure.Smtp;

/// <summary>Which limit ended a session.</summary>
internal enum SessionLimit
{
    /// <summary>No command from the client for <c>Smtp.IdleTimeoutSeconds</c>.</summary>
    Idle,
    /// <summary>The session lasted <c>Smtp.SessionTimeoutSeconds</c> in total.</summary>
    Session,
}

/// <summary>
/// Enforces the idle and the total session timeout of one SMTP session.
///
/// GraphMailer does this itself instead of leaving it to the SmtpServer library, because the
/// library ends a session badly: on its idle timeout it answers <c>221</c> (the reply to QUIT)
/// instead of <c>421</c>, and on its session limit it sends nothing at all — the client only sees
/// the connection drop. RFC 5321 (3.8) asks a server that closes on its own to send <c>421</c>,
/// which a client treats as a temporary failure and retries. The library's own limits stay
/// configured, a little later than these, as a backstop.
///
/// The idle limit only runs between commands: while a command executes — above all DATA, which
/// receives the message — the client is not idle, and only the session limit applies.
/// </summary>
internal sealed class SessionWatchdog : IDisposable
{
    private readonly object _gate = new();
    private readonly TimeSpan _idle;
    private readonly TimeSpan _session;
    private readonly Action<SessionLimit, bool> _onExpired;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Timer _timer;
    private TimeSpan _lastActivity;
    private bool _busy;
    private bool _done;

    /// <param name="onExpired">Called once, on a timer thread, with the limit that was reached and
    /// whether a command was executing at that moment.</param>
    /// <param name="startBusy">True when the idle clock must not run until the first command (an
    /// implicit-TLS listener, whose handshake comes first).</param>
    public SessionWatchdog(TimeSpan idle, TimeSpan session, Action<SessionLimit, bool> onExpired, bool startBusy = false)
    {
        _idle = idle;
        _session = session;
        _onExpired = onExpired;
        _busy = startBusy;
        _timer = new Timer(_ => OnTimer(), null, Timeout.Infinite, Timeout.Infinite);
        lock (_gate) Reschedule();
    }

    /// <summary>A command starts executing (the idle clock stops).</summary>
    public void CommandStarted() => Touch(busy: true);

    /// <summary>A command finished, or was refused with an error reply (the idle clock restarts).</summary>
    public void CommandFinished() => Touch(busy: false);

    private void Touch(bool busy)
    {
        lock (_gate)
        {
            if (_done) return;
            _busy = busy;
            _lastActivity = _clock.Elapsed;
            Reschedule();
        }
    }

    private void OnTimer()
    {
        SessionLimit limit;
        bool busy;
        lock (_gate)
        {
            if (_done) return;
            var (expired, due) = Evaluate(_clock.Elapsed, _lastActivity, _busy, _idle, _session);
            if (expired is null)
            {
                // Fired early (activity raced the timer): wait for the remaining time.
                _timer.Change(due, Timeout.InfiniteTimeSpan);
                return;
            }
            _done = true;
            limit = expired.Value;
            busy = _busy;
        }
        _onExpired(limit, busy);
    }

    private void Reschedule()
    {
        var (_, due) = Evaluate(_clock.Elapsed, _lastActivity, _busy, _idle, _session);
        _timer.Change(due, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Decides, at <paramref name="elapsed"/> since the session started, whether a limit is
    /// reached — the session limit wins when both are — and otherwise how long until the next
    /// one can be.
    /// </summary>
    internal static (SessionLimit? Expired, TimeSpan Due) Evaluate(
        TimeSpan elapsed, TimeSpan lastActivity, bool busy, TimeSpan idle, TimeSpan session)
    {
        if (elapsed >= session)
            return (SessionLimit.Session, TimeSpan.Zero);

        var untilSession = session - elapsed;
        if (busy)
            return (null, untilSession);

        var idleFor = elapsed - lastActivity;
        if (idleFor >= idle)
            return (SessionLimit.Idle, TimeSpan.Zero);

        var untilIdle = idle - idleFor;
        return (null, untilIdle < untilSession ? untilIdle : untilSession);
    }

    /// <summary>Stops the watchdog; the callback no longer runs.</summary>
    public void Dispose()
    {
        lock (_gate) _done = true;
        _timer.Dispose();   // safe to call more than once
    }
}
