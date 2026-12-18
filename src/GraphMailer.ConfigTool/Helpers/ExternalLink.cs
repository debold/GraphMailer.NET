using System.Diagnostics;
using System.IO;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Opens web pages, help pages and folders from the ConfigTool without handing them the
/// ConfigTool's administrator rights.
///
/// <para>
/// The ConfigTool runs elevated. Started directly, the browser it opens inherits that: an
/// elevated browser showing a web page — the Entra sign-in, a release page — is a far bigger
/// target than the same page in the user's ordinary browser. Passing the target to the
/// already-running Windows shell (<c>explorer.exe &lt;target&gt;</c>) makes the shell open it, with
/// the rights of the signed-in user.
/// </para>
/// </summary>
internal static class ExternalLink
{
    /// <summary>The longest target explorer.exe passes on unchanged.</summary>
    internal const int MaxShellTargetLength = 259;

    /// <summary>
    /// Opens <paramref name="target"/> (an http/https address, a file or a folder). Throws what
    /// <see cref="Process.Start(ProcessStartInfo)"/> throws; callers already report that.
    /// </summary>
    internal static void Open(string target)
    {
        using var process = Process.Start(
            BuildStartInfo(target, Environment.IsPrivilegedProcess, FindExplorer()));
    }

    /// <summary>
    /// The start command for <paramref name="target"/>. Split from <see cref="Open"/> so the
    /// decision is testable without starting anything.
    /// </summary>
    /// <param name="elevated">Whether this process runs with administrator rights.</param>
    /// <param name="explorerPath">Full path of explorer.exe, or null when it was not found.</param>
    internal static ProcessStartInfo BuildStartInfo(string target, bool elevated, string? explorerPath)
    {
        if (elevated && explorerPath is not null && CanGoThroughShell(target))
            return new ProcessStartInfo(explorerPath, $"\"{target}\"") { UseShellExecute = false };

        // Not elevated (nothing to drop), or a target the shell's command line cannot carry:
        // open it directly, as before.
        return new ProcessStartInfo(target) { UseShellExecute = true };
    }

    /// <summary>
    /// explorer.exe reads its command line itself: a quote ends the argument and a comma separates
    /// its own switches, so a target containing either would be cut short or misread. Only web
    /// addresses and plain paths are passed on.
    /// </summary>
    internal static bool CanGoThroughShell(string target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Contains('"') || target.Contains(','))
            return false;

        // explorer.exe cuts its argument to MAX_PATH - 1 characters (measured on Windows 11: a
        // 260-character URL arrives with 259). Sign-in addresses are far longer, so a longer target
        // is opened directly rather than truncated.
        if (target.Length > MaxShellTargetLength)
            return false;

        if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
            return uri.Scheme is "https" or "http" || (uri.IsFile && Path.IsPathFullyQualified(target));

        return false;
    }

    private static string? FindExplorer()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        return File.Exists(path) ? path : null;
    }
}
