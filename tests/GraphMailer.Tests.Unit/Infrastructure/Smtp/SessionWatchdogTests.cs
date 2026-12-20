using GraphMailer.Service.Infrastructure.Smtp;

namespace GraphMailer.Tests.Unit.Infrastructure.Smtp;

/// <summary>
/// The decision behind the SMTP idle and session timeouts. The idle limit only counts between
/// commands; the session limit always counts and wins when both are reached.
/// </summary>
public sealed class SessionWatchdogTests
{
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(300);
    private static readonly TimeSpan Session = TimeSpan.FromSeconds(600);

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void Evaluate_FreshSession_DueAtTheIdleLimit()
    {
        SessionWatchdog.Evaluate(S(0), S(0), busy: false, Idle, Session)
            .Should().Be(((SessionLimit?)null, S(300)));
    }

    [Fact]
    public void Evaluate_IdleSinceLastCommand_ExpiresOnIdle()
    {
        // The customer case: HELO and MAIL FROM, then the client waits.
        SessionWatchdog.Evaluate(S(310), S(10), busy: false, Idle, Session)
            .Expired.Should().Be(SessionLimit.Idle);
    }

    [Fact]
    public void Evaluate_RecentCommand_DueAtIdleFromThatCommand()
    {
        SessionWatchdog.Evaluate(S(100), S(80), busy: false, Idle, Session)
            .Should().Be(((SessionLimit?)null, S(280)));
    }

    [Fact]
    public void Evaluate_CommandRunning_IdleDoesNotCount()
    {
        // A long DATA upload: no command for longer than the idle limit, but the client is busy.
        SessionWatchdog.Evaluate(S(500), S(10), busy: true, Idle, Session)
            .Should().Be(((SessionLimit?)null, S(100)));
    }

    [Fact]
    public void Evaluate_SessionLimitReached_ExpiresOnSessionEvenWhenBusy()
    {
        SessionWatchdog.Evaluate(S(600), S(599), busy: true, Idle, Session)
            .Expired.Should().Be(SessionLimit.Session);
    }

    [Fact]
    public void Evaluate_IdleWouldOutlastTheSession_DueAtTheSessionLimit()
    {
        SessionWatchdog.Evaluate(S(450), S(440), busy: false, Idle, Session)
            .Should().Be(((SessionLimit?)null, S(150)));
    }

    [Fact]
    public async Task Watchdog_NoActivity_FiresIdleOnce()
    {
        var fired = new List<(SessionLimit, bool)>();
        using var sut = new SessionWatchdog(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30),
            (l, b) => { lock (fired) fired.Add((l, b)); });

        await Task.Delay(600);

        lock (fired) fired.Should().Equal((SessionLimit.Idle, false));
    }

    [Fact]
    public async Task Watchdog_Busy_IgnoresIdleAndFiresSessionLimit()
    {
        var fired = new List<(SessionLimit, bool)>();
        using var sut = new SessionWatchdog(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(400),
            (l, b) => { lock (fired) fired.Add((l, b)); });
        sut.CommandStarted();

        await Task.Delay(200);
        lock (fired) fired.Should().BeEmpty("a running command is not idle");

        await Task.Delay(600);
        lock (fired) fired.Should().Equal((SessionLimit.Session, true));
    }

    [Fact]
    public async Task Watchdog_Disposed_NeverFires()
    {
        var fired = 0;
        var sut = new SessionWatchdog(TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(30),
            (_, _) => Interlocked.Increment(ref fired));
        sut.Dispose();

        await Task.Delay(300);

        fired.Should().Be(0);
    }
}
