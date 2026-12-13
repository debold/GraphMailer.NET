using System.Diagnostics;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Link to the author's website (MD&gt;_ logo in the navigation and on About). The URL carries
/// UTM parameters because a desktop app sends no referrer: without them a visit from GraphMailer
/// shows up as "direct" in the website's statistics. utm_content tells the two places apart.
/// </summary>
internal static class HomepageLink
{
    internal const string Homepage = "https://www.team-debold.de/";

    /// <summary>Where the link sits in the ConfigTool, sent as utm_content.</summary>
    internal enum Placement { Nav, About }

    internal static string UrlFor(Placement placement) =>
        $"{Homepage}?utm_source=graphmailer&utm_medium=app&utm_campaign=configtool&utm_content={placement.ToString().ToLowerInvariant()}";

    internal static void Open(Placement placement)
    {
        try
        {
            Process.Start(new ProcessStartInfo(UrlFor(placement)) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("HomepageLink", ex, "Could not open the homepage");
        }
    }
}
