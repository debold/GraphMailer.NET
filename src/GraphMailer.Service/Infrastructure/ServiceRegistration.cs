namespace GraphMailer.Service.Infrastructure;

/// <summary>
/// How the Windows service is registered when it is not installed by the MSI: the
/// <c>--install</c> switch of GraphMailer.exe and the Install button on the Status page both use
/// these values, so neither drifts from the other. The MSI (<c>installer/Package.wxs</c>,
/// <c>ServiceInstall</c> and <c>util:ServiceConfig</c>) sets the same name, display name,
/// description and recovery actions; keep them in step.
/// </summary>
internal static class ServiceRegistration
{
    internal const string Name = "GraphMailer";
    internal const string DisplayName = "GraphMailer SMTP Relay";
    internal const string Description = "Receives mail over SMTP and delivers it through Microsoft Graph.";

    /// <summary>sc.exe arguments that register the service to start automatically.</summary>
    internal static string CreateArguments(string exePath)
        => $"create \"{Name}\" binPath= \"{exePath}\" start= auto DisplayName= \"{DisplayName}\"";

    /// <summary>sc.exe arguments that set the description shown in services.msc.</summary>
    internal static string DescriptionArguments => $"description \"{Name}\" \"{Description}\"";

    /// <summary>
    /// sc.exe arguments for the recovery actions: restart 60 seconds after a crash, up to three
    /// times, failure count reset after a day. Without them a crashed service stays stopped
    /// until someone starts it.
    /// </summary>
    internal static string RecoveryArguments
        => $"failure \"{Name}\" reset= 86400 actions= restart/60000/restart/60000/restart/60000";
}
