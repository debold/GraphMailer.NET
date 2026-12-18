using System.Globalization;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Wording for the "capture the next password" state of a user: capture is only open for a
/// limited time, and the list says until when.
/// </summary>
internal static class CaptureWindowText
{
    /// <summary>Text of the capture button in the users list.</summary>
    internal static string Label(bool capturing, DateTimeOffset? expiresAt, DateTimeOffset now)
    {
        if (!capturing) return "Capture";
        if (expiresAt is not { } end) return "Capturing…";
        return now >= end ? "Capture ended" : $"Capturing until {Clock(end, now)}";
    }

    /// <summary>Tooltip of the capture button.</summary>
    internal static string Tooltip(bool capturing, DateTimeOffset? expiresAt, DateTimeOffset now, TimeSpan window)
    {
        if (!capturing)
            return "Activate capture mode: the next SMTP sign-in by this user sets the password. " +
                   $"Capture stays open for {(int)window.TotalMinutes} minutes.";

        if (expiresAt is not { } end)
            return "Capture mode active \u2013 the next SMTP sign-in sets this user's password. " +
                   $"It stays open for {(int)window.TotalMinutes} minutes after saving. Click to cancel.";

        return now >= end
            ? "The capture window has ended without a sign-in. The service no longer accepts a new password for this user. Click to switch capture off, then on again to reopen it."
            : $"Capture mode active until {Clock(end, now)} \u2013 until then ANY password is accepted for this user and stored. Click to cancel.";
    }

    /// <summary>Local time of day, with the date when it is not today.</summary>
    private static string Clock(DateTimeOffset end, DateTimeOffset now)
    {
        var local = end.ToLocalTime();
        return local.Date == now.ToLocalTime().Date
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }
}
