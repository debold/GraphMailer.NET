namespace GraphMailer.Service.Infrastructure.Security;

/// <summary>
/// How long "capture the next password" stays open. While it is, anyone who knows the user name
/// signs in with any password, so the window has an end: the ConfigTool stamps it when the
/// option is switched on, and the service stops honouring the flag — and clears it — afterwards.
/// </summary>
internal static class PasswordCapturePolicy
{
    /// <summary>Window the ConfigTool opens when capture is switched on.</summary>
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(60);

    /// <summary>
    /// Window given to a capture that was already switched on when the installation was
    /// upgraded to the first version with an end time: long enough for a device that only
    /// sends once a day, short enough that a forgotten flag does not stay open for good.
    /// </summary>
    internal static readonly TimeSpan UpgradeGrace = TimeSpan.FromHours(24);

    /// <summary>
    /// Fallback start of the window for a flag without an end time (a hand-edited file): the
    /// moment this process first looked, so that such a flag is bounded as well.
    /// </summary>
    private static readonly DateTimeOffset FirstSeen = DateTimeOffset.UtcNow;

    /// <summary>When the capture for a user ends; null when capture is not switched on.</summary>
    internal static DateTimeOffset? EndsAt(bool captureNextPassword, DateTimeOffset? expiresAt)
        => captureNextPassword ? expiresAt ?? FirstSeen + Window : null;

    /// <summary>True while the service still accepts and stores the next password.</summary>
    internal static bool IsOpen(bool captureNextPassword, DateTimeOffset? expiresAt, DateTimeOffset now)
        => EndsAt(captureNextPassword, expiresAt) is { } end && now < end;

    /// <summary>True when capture is switched on but its window has passed.</summary>
    internal static bool IsExpired(bool captureNextPassword, DateTimeOffset? expiresAt, DateTimeOffset now)
        => captureNextPassword && !IsOpen(captureNextPassword, expiresAt, now);
}
