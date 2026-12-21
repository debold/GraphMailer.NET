namespace GraphMailer.Service.Services;

/// <summary>
/// Last sign of life of the queue processing loop, for <see cref="QueueMonitoringService"/>.
/// The service process can keep running while the loop has stopped (an unexpected error before
/// the loop, a send that never returns); without this the queue would stand still unnoticed.
/// </summary>
internal sealed class QueueActivity
{
    private long _lastBeatTicks = DateTime.UtcNow.Ticks;

    /// <summary>When the loop last started a pass or finished a message (UTC).</summary>
    public DateTime LastBeatUtc => new(Interlocked.Read(ref _lastBeatTicks), DateTimeKind.Utc);

    public void Beat() => Beat(DateTime.UtcNow);

    internal void Beat(DateTime atUtc) => Interlocked.Exchange(ref _lastBeatTicks, atUtc.Ticks);
}
