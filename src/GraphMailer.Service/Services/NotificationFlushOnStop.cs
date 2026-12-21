using Microsoft.Extensions.Hosting;

namespace GraphMailer.Service.Services;

/// <summary>
/// Sends the batched admin notifications that are still waiting when the service stops. The
/// batches (delivery failures, malware detections) live in memory only; without this, failures
/// reported in the minutes before a restart or update would never reach the operator.
/// </summary>
internal sealed class NotificationFlushOnStop(IAdminNotificationService notify) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => notify.FlushPendingAsync(cancellationToken);
}
