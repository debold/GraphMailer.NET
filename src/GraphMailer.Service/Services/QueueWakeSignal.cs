using System.Threading.Channels;

namespace GraphMailer.Service.Services;

/// <summary>
/// Tells <see cref="QueueProcessor"/> that a message has just been queued, so it is delivered at
/// once instead of on the next polling tick. Carries the message id, so the queue index can add
/// that one message without listing the whole folder.
/// </summary>
internal sealed class QueueWakeSignal
{
    private readonly Channel<string> _queued = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    /// <summary>Called by the queue writer once both files of <paramref name="messageId"/> are in place.</summary>
    public void MessageQueued(string messageId) => _queued.Writer.TryWrite(messageId);

    /// <summary>Takes the next queued id, if any.</summary>
    public bool TryTake(out string messageId) => _queued.Reader.TryRead(out messageId!);

    /// <summary>Completes when an id is waiting (or <paramref name="ct"/> is cancelled).</summary>
    public Task WaitAsync(CancellationToken ct) => _queued.Reader.WaitToReadAsync(ct).AsTask();
}
