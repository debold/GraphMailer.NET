using GraphMailer.Service.Infrastructure.Security;

namespace GraphMailer.Service.Services;

/// <summary>
/// Switches "capture the next password" off again for users whose window passed without a
/// sign-in, so the flag does not stay in the configuration (and in the ConfigTool) for good.
/// The flag is already ignored from the moment the window ends; this only tidies up and says so.
/// </summary>
internal sealed class PasswordCaptureExpiryService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly IPasswordCaptureService _capture;
    private readonly TimeProvider _clock;

    public PasswordCaptureExpiryService(IPasswordCaptureService capture, TimeProvider? clock = null)
    {
        _capture = capture;
        _clock = clock ?? TimeProvider.System;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(Interval, _clock);
            do
            {
                // Logs its own failures and never throws.
                await _capture.ExpireStaleAsync(_clock.GetUtcNow());
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}
