namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Reads the two connection-limit fields of the SMTP page (<c>Smtp.MaxConnections</c> and
/// <c>Smtp.MaxConnectionsPerIp</c>). The range mirrors the service's SmtpOptionsValidator, so
/// nothing the page saves can fail validation and keep the listeners down.
/// </summary>
internal static class SmtpConnectionLimitInput
{
    internal const int DefaultTotal = 200;
    internal const int DefaultPerIp = 50;
    internal const int Max = 10_000;

    /// <summary>
    /// A value outside the range, or not a number, falls back to its default. 0 means "no
    /// limit" and is kept. A per-address limit above the total is lowered to it: it could never
    /// be reached, and showing it would suggest otherwise.
    /// </summary>
    internal static (int Total, int PerIp) Parse(string? totalText, string? perIpText)
    {
        var total = int.TryParse(totalText, out var t) && t is >= 0 and <= Max ? t : DefaultTotal;
        var perIp = int.TryParse(perIpText, out var p) && p is >= 0 and <= Max ? p : DefaultPerIp;
        if (total > 0 && perIp > total)
            perIp = total;
        return (total, perIp);
    }
}
