using System.Diagnostics;
using System.Text.RegularExpressions;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Shared sc.exe wrapper for the GraphMailer Windows Service.
/// Single source for service name, sc.exe invocation and queryex parsing —
/// used by both the MainWindow status poller and the StatusPage controls.
/// </summary>
internal static class ServiceControl
{
    public const string ServiceName = GraphMailer.Service.Infrastructure.ServiceRegistration.Name;

    /// <summary>ERROR_SERVICE_REQUEST_TIMEOUT — the service is starting but slow to report ready.</summary>
    public const int ErrorServiceRequestTimeout = 1053;

    /// <summary>ERROR_SERVICE_ALREADY_RUNNING.</summary>
    public const int ErrorServiceAlreadyRunning = 1056;

    /// <summary>ERROR_SERVICE_NOT_ACTIVE — a stop was asked for while it was already stopped.</summary>
    public const int ErrorServiceNotActive = 1062;

    /// <summary>
    /// True when <c>sc stop</c> left the service in the state we wanted. "Already stopped" counts:
    /// for a restart, nothing is wrong with a service that was down to begin with.
    /// </summary>
    public static bool IsStopAccepted(int exitCode)
        => exitCode is 0 or ErrorServiceNotActive;

    /// <summary>
    /// True when <c>sc start</c> did not fail outright. A timeout only means the service is taking
    /// its time, and "already running" is the SCM still holding the previous process on record —
    /// in both cases the actual outcome has to be settled by polling the state, not by the code.
    /// </summary>
    public static bool IsStartAccepted(int exitCode)
        => exitCode is 0 or ErrorServiceRequestTimeout or ErrorServiceAlreadyRunning;

    private static readonly Lazy<System.Text.Encoding> ScOutputEncoding =
        new(() => OemEncoding((int)GetOEMCP()));

    /// <summary>The system's OEM code page: what console programs write, independent of the user's culture.</summary>
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(
        System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern uint GetOEMCP();

    /// <summary>
    /// The encoding of console programs' redirected output for <paramref name="codePage"/> (the
    /// system's OEM code page). .NET knows only UTF-8 and a few others until the code-page provider
    /// is registered. Falls back to UTF-8 when the code page is unknown.
    /// </summary>
    internal static System.Text.Encoding OemEncoding(int codePage)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        try
        {
            return System.Text.Encoding.GetEncoding(codePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return System.Text.Encoding.UTF8;
        }
    }

    private static readonly Regex StateRegex = new(@"STATE\s*:\s*\d+\s+(\w+)", RegexOptions.Compiled);
    private static readonly Regex PidRegex = new(@"PID\s*:\s*(\d+)", RegexOptions.Compiled);

    /// <summary>Runs sc.exe with the given arguments and returns combined stdout+stderr and the exit code.</summary>
    public static (string Output, int ExitCode) RunSc(string args)
    {
        var psi = new ProcessStartInfo("sc.exe", args)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            // sc.exe writes redirected output in the OEM code page (850 on a German system), not
            // UTF-8: read as UTF-8, "unzulässig" in a Windows error text came out as "unzul\uFFFDssig".
            StandardOutputEncoding = ScOutputEncoding.Value,
            StandardErrorEncoding = ScOutputEncoding.Value,
        };
        using var proc = Process.Start(psi)!;
        var output = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return (output, proc.ExitCode);
    }

    /// <summary>
    /// Queries the service via <c>sc queryex</c>.
    /// State is the SCM token (RUNNING, STOPPED, START_PENDING, STOP_PENDING, …)
    /// or "Not Installed" / "Pending Deletion" / "Unknown".
    /// Pid is non-zero only while the service is RUNNING.
    /// </summary>
    public static (string State, bool Exists, uint Pid) Query()
    {
        var (output, exit) = RunSc($"queryex \"{ServiceName}\"");

        if (exit == 1060 || output.Contains("does not exist", StringComparison.OrdinalIgnoreCase))
            return ("Not Installed", false, 0);
        // 1072 = ERROR_SERVICE_MARKED_FOR_DELETE — treat as gone for Install button purposes
        if (exit == 1072 || output.Contains("marked for deletion", StringComparison.OrdinalIgnoreCase))
            return ("Pending Deletion", false, 0);

        var stateMatch = StateRegex.Match(output);
        var state = stateMatch.Success ? stateMatch.Groups[1].Value : "Unknown";

        uint pid = 0;
        if (state == "RUNNING")
        {
            var pidMatch = PidRegex.Match(output);
            if (pidMatch.Success && uint.TryParse(pidMatch.Groups[1].Value, out var parsedPid))
                pid = parsedPid;
        }

        // "Unknown" still counts as existing: the query reached a service entry,
        // only the output was unparseable — don't offer Install in that case.
        return (state, true, pid);
    }
}
