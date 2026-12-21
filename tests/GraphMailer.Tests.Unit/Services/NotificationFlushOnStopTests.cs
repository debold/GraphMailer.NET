using GraphMailer.Service.Services;
using NSubstitute;

namespace GraphMailer.Tests.Unit.Services;

public sealed class NotificationFlushOnStopTests
{
    [Fact]
    public async Task StopAsync_ServiceStops_SendsWaitingBatches()
    {
        var notify = Substitute.For<IAdminNotificationService>();
        var sut = new NotificationFlushOnStop(notify);

        await sut.StartAsync(CancellationToken.None);
        await notify.DidNotReceive().FlushPendingAsync(Arg.Any<CancellationToken>());
        await sut.StopAsync(CancellationToken.None);

        await notify.Received(1).FlushPendingAsync(Arg.Any<CancellationToken>());
    }
}
