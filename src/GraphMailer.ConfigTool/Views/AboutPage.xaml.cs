using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Services.UpdateCheck;
using static GraphMailer.ConfigTool.Helpers.ServiceControl;

namespace GraphMailer.ConfigTool.Views;

/// <summary>
/// Version and software update, help and project links, the folders GraphMailer works in and
/// the third-party components it ships with (several need their notice shown, e.g. the
/// Fluent UI System Icons).
/// </summary>
public partial class AboutPage : UserControl
{
    /// <summary>A shipped third-party component, as listed on the page.</summary>
    internal sealed record ThirdPartyItem(string Name, string Owner, string License, string Url);

    internal static readonly IReadOnlyList<ThirdPartyItem> ThirdPartyItems =
    [
        new(".NET, ASP.NET Core Data Protection, Microsoft.Data.Sqlite", "Microsoft and .NET Foundation", "MIT", "https://github.com/dotnet"),
        new("Fluent UI System Icons", "Microsoft", "MIT", "https://github.com/microsoft/fluentui-system-icons"),
        new("Microsoft Graph SDK, Azure Identity, MSAL.NET", "Microsoft", "MIT", "https://github.com/microsoftgraph/msgraph-sdk-dotnet"),
        new("Application Insights SDK", "Microsoft", "MIT", "https://github.com/microsoft/ApplicationInsights-dotnet"),
        new("MimeKit", "Jeffrey Stedfast", "MIT", "https://github.com/jstedfast/MimeKit"),
        new("SmtpServer", "Cain O'Sullivan", "MIT", "https://github.com/cosullivan/SmtpServer"),
        new("Serilog", "Serilog Contributors", "Apache 2.0", "https://github.com/serilog/serilog"),
        new("SkiaSharp", "Microsoft", "MIT", "https://github.com/mono/SkiaSharp"),
        new("SQLite", "D. Richard Hipp", "Public domain", "https://sqlite.org"),
    ];

    private readonly DispatcherTimer _timer;

    /// <summary>
    /// Always assigned through <see cref="GitHubUpdateChecker.SafeReleaseUrl"/> — never the raw
    /// stored value. The service already filters the URL before writing the status file; this is
    /// the check at the sink, next to the ShellExecute call that would act on it.
    /// </summary>
    private string? _releaseUrl;

    /// <summary>The configured mail and backup folders; empty or null means the default.</summary>
    private readonly Func<(string? MailDir, string? BackupsDir)> _folders;

    public AboutPage(Func<(string? MailDir, string? BackupsDir)>? folders = null)
    {
        _folders = folders ?? (() => (null, null));
        InitializeComponent();
        ThirdParty.ItemsSource = ThirdPartyItems;
        DirConfig.Text = AppPaths.ConfigDir;
        DirLogs.Text = AppPaths.LogsDir;
        ShowConfiguredFolders();
        UpdateSoftwareUpdateCard();

        // The update result comes from a file the service writes; poll it while the page is shown.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) => UpdateSoftwareUpdateCard();
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue) { ShowConfiguredFolders(); UpdateSoftwareUpdateCard(); _timer.Start(); }
            else _timer.Stop();
        };
    }

    private string MailDir => AppPaths.ResolveMailDir(_folders().MailDir);

    /// <summary>The mail and backup folders can be moved, so they are read again each time the page shows.</summary>
    private void ShowConfiguredFolders()
    {
        DirMail.Text = MailDir;
        DirData.Text = $"{AppPaths.DataDir} · {AppPaths.ResolveBackupsDir(_folders().BackupsDir)}";
    }

    // ── Software update ──────────────────────────────────────────────────

    private void UpdateSoftwareUpdateCard()
    {
        UpdInstalledVersion.Text = BuildInfo.FileVersion;

        var status = UpdateCheckStatus.TryLoad(UpdateCheckStatus.StatusFilePath);
        var pending = File.Exists(UpdateCheckStatus.CheckRequestFilePath);
        _releaseUrl = GitHubUpdateChecker.SafeReleaseUrl(status?.ReleaseUrl);
        UpdReleaseLink.Visibility = string.IsNullOrEmpty(_releaseUrl) ? Visibility.Collapsed : Visibility.Visible;

        if (status?.LatestVersion is null)
        {
            UpdLatestVersion.Text = "—";
            UpdStatusBadge.Visibility = Visibility.Collapsed;
            UpdDetail.Text = pending
                ? "Check requested. Waiting for the service…"
                : status?.LastError is { } err
                    ? $"Last check failed: {err} (checked {LocalTime(status.LastCheckUtc)})"
                    : "No check has run yet. Turn on the weekly update check on the Monitoring page or select Check now.";
            return;
        }

        UpdLatestVersion.Text = status.LatestVersion;
        UpdStatusBadge.Visibility = Visibility.Visible;
        UpdStatusBadge.Text = status.UpdateAvailable ? "Update available" : "Up to date";
        // Same mapping as the navigation badge: an available update is good news, not a warning.
        UpdStatusBadge.Severity = status.UpdateAvailable ? Severity.Success : Severity.Neutral;

        string detail;
        if (status.LastError is { } error)
        {
            detail = $"Last check failed: {error} ({LocalTime(status.LastCheckUtc)}). The previous result is shown.";
        }
        else
        {
            detail = $"Last check: {LocalTime(status.LastCheckUtc)}";
            if (status.NextCheckUtc is { } next)
                detail += $", next check: {LocalTime(next)}";
        }
        if (pending)
            detail += ", check requested…";
        UpdDetail.Text = detail;
    }

    private static string LocalTime(DateTime? utc)
        => utc is { } u ? DateTime.SpecifyKind(u, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";

    private void BtnUpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(UpdateCheckStatus.CheckRequestFilePath)!);
            File.WriteAllText(UpdateCheckStatus.CheckRequestFilePath, DateTime.UtcNow.ToString("O"));
            var state = Query().State;
            UpdDetail.Text = state == "RUNNING"
                ? "Check requested. The result appears here within a few seconds."
                : "Check requested. The service is not running, so the check runs once it starts.";
        }
        catch (Exception ex)
        {
            UpdDetail.Text = $"Could not request a check: {ex.Message}";
        }
    }

    private void UpdReleaseLink_Click(object sender, RoutedEventArgs e)
    {
        // _releaseUrl passed SafeReleaseUrl on assignment — a page in our own GitHub repository,
        // never a local path or a foreign host.
        if (!string.IsNullOrEmpty(_releaseUrl)) Open(_releaseUrl);
    }

    // ── Help, links and folders ──────────────────────────────────────────

    private void OpenHelp_Click(object sender, RoutedEventArgs e) => MainWindow.OpenHelp("index.html");

    /// <summary>The fixed project links: the URL is the button's Tag, set in the XAML.</summary>
    private void Homepage_Click(object sender, RoutedEventArgs e) => HomepageLink.Open(HomepageLink.Placement.About);

    private void OpenLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && url.StartsWith("https://", StringComparison.Ordinal))
            Open(url);
    }

    private void ThirdPartyLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Hyperlink { NavigateUri: { Scheme: "https" } uri }) Open(uri.AbsoluteUri);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = (sender as FrameworkElement)?.Tag switch
        {
            "config" => AppPaths.ConfigDir,
            "logs" => AppPaths.LogsDir,
            "mail" => MailDir,
            "data" => AppPaths.DataDir,
            _ => null,
        };
        if (dir is null) return;
        if (!Directory.Exists(dir))
        {
            AppMessage.Show($"The folder does not exist yet:\n{dir}", "Folder not found",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Open(dir);
    }

    private static void Open(string target)
    {
        try
        {
            ExternalLink.Open(target);
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("AboutPage", ex, $"Could not open {target}");
        }
    }
}
