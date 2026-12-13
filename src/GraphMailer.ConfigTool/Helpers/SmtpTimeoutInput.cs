namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Reads the two SMTP timeout fields of the SMTP page (<c>Smtp.IdleTimeoutSeconds</c> and
/// <c>Smtp.SessionTimeoutSeconds</c>). The ranges mirror the service's SmtpOptionsValidator,
/// which refuses a value outside them and would keep every listener down, so nothing the page
/// saves can fail validation.
/// </summary>
internal static class SmtpTimeoutInput
{
    internal const int DefaultIdleSeconds = 300;
    internal const int DefaultSessionSeconds = 600;

    /// <summary>
    /// A value outside its range, or not a number, falls back to its default. A session timeout
    /// below the idle timeout is raised to it: a waiting client would otherwise always hit the
    /// session limit first, and the validator refuses that combination.
    /// </summary>
    internal static (int Idle, int Session) Parse(string? idleText, string? sessionText)
    {
        var idle = int.TryParse(idleText, out var i) && i is >= 30 and <= 3600 ? i : DefaultIdleSeconds;
        var session = int.TryParse(sessionText, out var s) && s is >= 60 and <= 7200 ? s : DefaultSessionSeconds;
        return (idle, Math.Max(session, idle));
    }
}
