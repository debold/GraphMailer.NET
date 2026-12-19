namespace GraphMailer.Service.Infrastructure.Security;

/// <summary>How serious a line of the hardening summary is.</summary>
internal enum HardeningSeverity { Information, Warning, Error }

/// <summary>
/// Runs <see cref="AccessHardening"/> over this installation's data directory and key ring and
/// turns the outcome into log lines. Shared by the service (every start) and the ConfigTool
/// (every start, elevated), so whichever runs first after an upgrade repairs the installation.
/// </summary>
internal static class InstallationHardening
{
    /// <summary>
    /// Never throws. Does nothing off Windows and when <c>GRAPHMAILER_DATA_DIR</c> redirects the
    /// data directory: that override exists for development and tests, whose folders are the
    /// developer's own and must keep their permissions.
    /// </summary>
    internal static void Run(Action<HardeningSeverity, string> log)
    {
        if (!OperatingSystem.IsWindows())
            return;

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GRAPHMAILER_DATA_DIR")))
            return;

        try
        {
            var serviceSid = AccessHardening.TryResolveServiceSid();
            Report(AccessHardening.HardenDirectory(AppPaths.BaseDir, serviceSid), log);
            Report(AccessHardening.HardenRegistry(serviceSid), log);
        }
        catch (Exception ex)
        {
            // AccessHardening reports instead of throwing; this is the net under it, because a
            // surprise here must not keep the service from starting.
            log(HardeningSeverity.Error, $"[Hardening] Permissions could not be checked: {ex.Message}");
        }
    }

    /// <summary>
    /// <c>GraphMailer.exe --harden</c>: what setup runs, as SYSTEM, after it registered the
    /// service and before it starts it. The data directory and the key ring then carry their
    /// permissions before the service writes its first file, and they are set by an account that
    /// may set them whatever account the service itself runs under. The outcome goes to
    /// <c>logs\setup.log</c>. Returns 1 when something could not be set; setup carries on
    /// regardless, because the service checks again at every start.
    /// </summary>
    internal static int RunFromSetup()
    {
        var lines = new List<string>();
        var failed = false;
        Run((severity, message) =>
        {
            failed |= severity == HardeningSeverity.Error;
            lines.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{SetupLevel(severity)}] {message}");
        });

        if (lines.Count == 0)
            lines.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [INF] [Hardening] Permissions checked by setup; nothing had to be changed.");

        foreach (var line in lines)
            Console.WriteLine(line);

        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            File.AppendAllLines(Path.Combine(AppPaths.LogsDir, "setup.log"), lines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The console output above is all there is then; setup's own log captures it.
        }

        return failed ? 1 : 0;
    }

    private static string SetupLevel(HardeningSeverity severity) => severity switch
    {
        HardeningSeverity.Error => "ERR",
        HardeningSeverity.Warning => "WRN",
        _ => "INF",
    };

    /// <summary>
    /// Warns when a folder the service uses outside its data directory is open to ordinary
    /// users. Such a folder is never changed: it may be a share or a volume with permissions
    /// somebody chose on purpose.
    /// </summary>
    internal static void WarnAboutExternalDirectory(
        string settingName, string? directory, Action<HardeningSeverity, string> log)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(directory))
            return;

        try
        {
            var full = Path.GetFullPath(directory);
            var baseDir = Path.GetFullPath(AppPaths.BaseDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
                return;

            var broad = AccessHardening.FindBroadAccess(full);
            if (broad.Count > 0)
                log(HardeningSeverity.Warning,
                    $"[Hardening] {settingName} points to '{full}', which is accessible to {string.Join(", ", broad)}. " +
                    "GraphMailer does not change the permissions of folders outside its data directory — " +
                    "restrict this one to SYSTEM and Administrators.");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            // An unusable path is reported where it is used; nothing to add here.
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static void Report(HardeningReport report, Action<HardeningSeverity, string> log)
    {
        if (report.ForeignOwnerCount > 0)
        {
            var more = report.ForeignOwnerCount > report.ForeignOwners.Count
                ? $" (and {report.ForeignOwnerCount - report.ForeignOwners.Count} more)"
                : string.Empty;
            log(HardeningSeverity.Warning,
                $"[Hardening] {report.ForeignOwnerCount} item(s) under '{report.Target}' belonged to an account other than " +
                $"SYSTEM or Administrators and were taken over{more}: {string.Join("; ", report.ForeignOwners)}. " +
                "If any of these accounts is not an administrator, review the configuration and change the stored secrets.");
        }

        foreach (var problem in report.Problems)
            log(HardeningSeverity.Error, $"[Hardening] Permissions not fully restricted — {problem}");

        if (report.Changed && report.Succeeded)
            log(HardeningSeverity.Information,
                $"[Hardening] Access to '{report.Target}' is now restricted to SYSTEM, Administrators and the service account");
    }
}
