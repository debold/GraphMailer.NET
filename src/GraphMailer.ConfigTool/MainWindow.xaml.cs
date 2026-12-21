using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.ConfigTool.Views;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Backup;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Infrastructure.Encryption;

namespace GraphMailer.ConfigTool;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "WPF owns the Window lifetime; the config file watcher is disposed when the window closes.")]
public partial class MainWindow : Window
{
    // Help page (relative to the bundled help\ folder) for the currently shown screen;
    // opened by the toolbar help icon / F1. Set by NavigateTo.
    private string _currentHelpPage = "index.html";
    private RadioButton? _currentNavItem;
    private bool _navCollapsed;
    private bool _isDirty;
    private bool _suppressDirty;
    private bool _pagesInitialized;
    private bool _restartRequired;
    private bool _serviceWasRunning;
    private uint _lastServicePid;
    // Restart badge state: visible while the restart-relevant config on disk differs
    // from the config the running service loaded at its last (re)start.
    private string _serviceSnapshot = "";
    private string _diskSnapshot = "";
    // Forces the restart badge regardless of the snapshot diff — set after a restore
    // (which replaces the whole config, so the running service is always out of date).
    private bool _restartForced;
    private readonly DispatcherTimer _statusTimer;
    private FileSystemWatcher? _configWatcher;
    private readonly DispatcherTimer _configReloadDebounce;

    private readonly ConfigService _configService;
    private readonly IConfigBackupService _backupService;
    private ConfigDocument _currentDoc;

    // Pages — config pages are created eagerly in constructor; others lazily on first navigation
    private StatusPage? _statusPage;
    private AboutPage? _aboutPage;
    private SmtpPage _smtpPage = null!;
    private AccessControlPage _accessPage = null!;
    private IpFilteringPage _ipFilteringPage = null!;
    private MalwareScanPage _malwareScanPage = null!;
    private MessageRulesPage _messageRulesPage = null!;
    private GraphApiPage _graphApiPage = null!;
    private MailQueuePage _queuePage = null!;
    private MonitoringPage _monitoringPage = null!;
    private NotificationsPage _notificationsPage = null!;
    private BackupPage _backupPage = null!;
    /// <summary>The ten settings pages in navigation order, for load, check and collect loops.</summary>
    private ISettingsPage[] _settingsPages = [];
    private MetricsPage? _metricsPage;
    private MessagesPage? _messagesPage;
    private LogPage? _logPage;
    private RecommendationsPage? _recommendationsPage;

    public MainWindow()
    {
        InitializeComponent();
        TrackNavTabStop();
        foreach (var (group, _) in NavGroups)
        {
            group.Checked += (_, _) => UpdateNavGroupBadges();
            group.Unchecked += (_, _) => UpdateNavGroupBadges();
        }
        ClampToWorkArea();
        RestorePlacement();

        // Initialise ConfigService using the same Data Protection key ring as the service
        var configPath = AppPaths.ConfigFilePath;
        var configProtector = DataProtectionExtensions.BuildConfigProtector();
        _configService = new ConfigService(configPath, configProtector);
        _backupService = new ConfigBackupService(configProtector, configPath);

        // Migrate the config schema before loading (backs up the original; no-op when current).
        var migration = ConfigMigrator.MigrateFile(configPath, protector: configProtector);
        if (migration.Incompatible)
            AppMessage.Show(
                "A newer version of GraphMailer saved this configuration. It is shown, but cannot be saved here, so no setting is lost.\n\nInstall that version again to make changes.",
                "Configuration is from a newer version", MessageBoxButton.OK, MessageBoxImage.Warning);
        else if (migration.Migrated)
            new MigrationInfoDialog(migration.From, migration.To, migration.BackupPath!).ShowDialog();

        _currentDoc = LoadConfig();
        // Assume the running service uses the config currently on disk
        _diskSnapshot = _serviceSnapshot = RestartSnapshot.Of(_currentDoc);

        // Debounce timer: FSW fires multiple events per write; wait 800ms after last event
        _configReloadDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _configReloadDebounce.Tick += (_, _) =>
        {
            _configReloadDebounce.Stop();
            OnConfigFileChanged();
        };

        // Create all config pages eagerly so CollectTo always works,
        // even for pages the user never navigates to.
        // _suppressDirty prevents TextChanged / SelectionChanged events from
        // marking the form dirty during the initial LoadFrom calls.
        _suppressDirty = true;
        try
        {
            _smtpPage = new SmtpPage(MarkDirty); _smtpPage.LoadFrom(_currentDoc);
            _smtpPage.FirewallRuleChanged += RefreshRecommendations;
            _smtpPage.LoadFirewallRule();
            _accessPage = new AccessControlPage(
                MarkDirty,
                () => { try { return _configService.Load(); } catch { return null; } },
                () => _serviceWasRunning);
            _accessPage.LoadFrom(_currentDoc);
            _ipFilteringPage = new IpFilteringPage(MarkDirty); _ipFilteringPage.LoadFrom(_currentDoc);
            _malwareScanPage = new MalwareScanPage(
                MarkDirty,
                () => _currentDoc.MailQueue.MailDir,
                // Live rows, so a user added on the Access Control page can be exempted
                // straight away without saving in between.
                () => _accessPage.ConfiguredUsernames);
            _malwareScanPage.LoadFrom(_currentDoc);
            // Data dir, not mail dir: the per-rule hit counts come from metrics.db.
            // Live listener ports, so the rule tester offers a port a message could arrive on.
            _messageRulesPage = new MessageRulesPage(
                MarkDirty, () => AppPaths.DataDir, () => _smtpPage.ConfiguredListenerPorts);
            _messageRulesPage.LoadFrom(_currentDoc);
            // Live subject prefix, so the test mail uses the prefix currently typed on the
            // Notifications page (created further below — the callback null-checks and the
            // page's own LoadFrom value covers the window before that).
            _graphApiPage = new GraphApiPage(
                MarkDirty, b => _suppressDirty = b, () => _notificationsPage?.CurrentSubjectPrefix,
                () => _accessPage.SenderValidationOn, () => _accessPage.EnableSenderValidation(),
                () => _accessPage.AcceptMailboxlessSendersOn);
            _graphApiPage.LoadFrom(_currentDoc);
            _queuePage = new MailQueuePage(MarkDirty); _queuePage.LoadFrom(_currentDoc);
            _monitoringPage = new MonitoringPage(MarkDirty); _monitoringPage.LoadFrom(_currentDoc);
            // The sender address (Notifications page) and the emailed-backups toggle
            // (Backup page) validate against each other — wired via lazy callbacks so
            // each page always sees the other's LIVE state. Construction order matters:
            // the Backup page's callback runs during its LoadFrom below, when the
            // Notifications page already exists; the reverse callback null-checks.
            _notificationsPage = new NotificationsPage(MarkDirty, () => _backupPage?.IsEmailBackupEnabled == true);
            _notificationsPage.LoadFrom(_currentDoc);
            _backupPage = new BackupPage(MarkDirty, _backupService, OnConfigRestored, () => _notificationsPage.HasSenderAddress);
            _backupPage.LoadFrom(_currentDoc);

            // Navigation order: the first page with a save blocker is the one reported.
            _settingsPages =
            [
                _smtpPage, _accessPage, _ipFilteringPage, _malwareScanPage, _messageRulesPage,
                _graphApiPage, _queuePage, _monitoringPage, _notificationsPage, _backupPage,
            ];
        }
        finally
        {
            _suppressDirty = false;
        }

        _pagesInitialized = true;
        UpdateNavBadges();
        RefreshRecommendations();

        // No config file yet → defaults are in memory but not on disk; prompt the user to save.
        if (!_configService.FileExists)
            MarkDirty();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _statusTimer.Tick += (_, _) => RefreshServiceStatus();
        _statusTimer.Start();
        RefreshServiceStatus();

        // Watch config file for external changes (e.g. service capturing a password)
        StartConfigWatcher(AppPaths.ConfigFilePath);

        // Start on Status page
        NavigateTo(NavStatus, "Status", "monitoring/status.html", () => _statusPage ??= CreateStatusPage());
    }

    // On screens smaller than the designed window size (low-resolution consoles, RDP
    // sessions) the fixed 1180x860 start size would extend past the screen edge, and a
    // MinWidth/MinHeight larger than the screen would keep the user from ever shrinking
    // it back into view. Clamp both to the work area (screen minus taskbar, in DIUs);
    // combined with WindowStartupLocation=CenterScreen the window is always fully
    // visible. All pages scroll, so a smaller-than-designed window stays usable.
    private void ClampToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        Width = Math.Min(Width, workArea.Width);
        Height = Math.Min(Height, workArea.Height);
    }

    /// <summary>
    /// Reopens the window where it was closed: same size and position, maximized if it was.
    /// Without a usable saved placement the XAML default (centred, clamped above) stays.
    /// </summary>
    private void RestorePlacement()
    {
        var virtualScreen = new Rect(
            SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var placement = WindowPlacementStore.Fit(
            WindowPlacementStore.Load(WindowPlacementStore.DefaultPath), virtualScreen, MinWidth, MinHeight);
        if (placement is null) return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = placement.Left;
        Top = placement.Top;
        Width = placement.Width;
        Height = placement.Height;
        // Maximized after the normal bounds are set: un-maximizing then returns to them, and the
        // window maximizes on the screen it was on.
        if (placement.Maximized)
            WindowState = WindowState.Maximized;
    }

    /// <summary>Remembers size, position and maximized state for the next start.</summary>
    private void SavePlacement()
    {
        // RestoreBounds holds the normal-state bounds while maximized or minimized.
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (bounds.IsEmpty) return;
        WindowPlacementStore.Save(WindowPlacementStore.DefaultPath, new WindowPlacement(
            bounds.Left, bounds.Top, bounds.Width, bounds.Height, WindowState == WindowState.Maximized));
    }

    private ConfigDocument LoadConfig()
    {
        ConfigDocument doc;
        try { doc = _configService.Load(); }
        catch (ConfigLoadException ex)
        {
            ConfigToolLog.Error("MainWindow", ex, "Configuration file could not be read");
            AppMessage.Show(
                $"The default settings are shown instead.\n\n{ex.Message}",
                "Configuration file could not be read", MessageBoxButton.OK, MessageBoxImage.Warning);
            return new ConfigDocument();
        }

        // A single undecryptable secret no longer aborts the load: the rest of the config
        // is loaded and the affected fields are left blank. Warn the operator which ones.
        if (doc.DecryptionFailures.Count > 0)
        {
            var fields = string.Join("\n", doc.DecryptionFailures.Select(f => $"  • {f}"));
            AppMessage.Show(
                $"These stored values could not be read and are shown empty:\n\n{fields}\n\n" +
                "Enter them again and save. This usually happens after the configuration was " +
                "restored on another server.",
                "Some passwords or secrets could not be read", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        return doc;
    }

    /// <summary>
    /// Shows a badge on the nav items whose page still contains an undecryptable secret,
    /// so the operator can find the affected page without opening each one. Driven by the
    /// pages' live marker state, so it clears as soon as a value is re-entered or saved.
    /// </summary>
    private void UpdateNavBadges()
    {
        if (!_pagesInitialized) return;
        NavGraphApiBadge.Visibility = _graphApiPage.HasUndecryptableSecret
            ? Visibility.Visible : Visibility.Collapsed;
        NavAccessBadge.Visibility = _accessPage.HasUndecryptablePassword
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateNavGroupBadges();
    }

    // ── Config file watcher ─────────────────────────────────────────────────────

    private void StartConfigWatcher(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        var file = Path.GetFileName(filePath);
        if (dir is null || file is null || !Directory.Exists(dir)) return;

        _configWatcher = new FileSystemWatcher(dir, file)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        // FSW callbacks arrive on thread-pool — restart debounce on UI thread
        _configWatcher.Changed += (_, _) =>
            Dispatcher.BeginInvoke(() =>
            {
                _configReloadDebounce.Stop();
                _configReloadDebounce.Start();
            });
    }

    private void OnConfigFileChanged()
    {
        // Only act when there are users with capture pending
        if (!_accessPage.HasPendingCaptures) return;

        ConfigDocument freshDoc;
        try { freshDoc = _configService.Load(); }
        catch { return; }  // file may be mid-write; next FSW event will retry

        bool merged = _accessPage.MergeCapturedPasswords(freshDoc);
        if (merged)
        {
            // Update the in-memory doc so a subsequent Save picks up the captured passwords
            _accessPage.CollectTo(_currentDoc);
            // Mark dirty so the user knows there are unsaved in-memory changes
            // (the captured password is in-memory but the rest of the form may differ)
            MarkDirty();
        }
    }

    // ── Toolbar ──────────────────────────────────────────────────────────────

    // Toolbar help icon / F1 → open the bundled help page for the current screen.
    private void Help_Executed(object sender, ExecutedRoutedEventArgs e) => OpenHelp(_currentHelpPage);

    /// <summary>
    /// Opens a help page from the help\ tree bundled next to the EXE (installed layout:
    /// INSTALLFOLDER\help\…). Falls back to the help index, then to a friendly notice when
    /// the help is absent (e.g. a dev build that was not produced by build-installer.ps1).
    /// </summary>
    internal static void OpenHelp(string relativePage)
    {
        try
        {
            var helpDir = Path.Combine(AppContext.BaseDirectory, "help");
            var target = Path.Combine(helpDir, relativePage.Replace('/', Path.DirectorySeparatorChar));

            if (!File.Exists(target))
            {
                var index = Path.Combine(helpDir, "index.html");
                target = File.Exists(index) ? index : null!;
            }

            if (target is null)
            {
                AppMessage.Show(
                    "The help is installed together with GraphMailer. It is also in the Start menu " +
                    "under GraphMailer Help.",
                    "Help not found", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            ExternalLink.Open(target);
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("MainWindow", ex, "Could not open the help");
            AppMessage.Show(ex.Message,
                "Help could not be opened", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        // A configuration from a newer version keeps settings this version does not know, and a
        // save would stamp it with the older schema version: the next update would then migrate
        // it a second time (SMTP password hashes would be hashed again). ConfigService.Save
        // refuses it too; this check only gives the operator the reason up front.
        if (_currentDoc.SchemaVersion > ConfigSchema.Current)
        {
            AppMessage.Show(
                "A newer version of GraphMailer saved this configuration. Saving it here could lose its settings.\n\nInstall that version again to make changes.",
                "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (NumericField.SubtreeHasErrors(this))
        {
            AppMessage.Show(
                "Some fields have invalid values. They are marked in red.\nCorrect them, then save again.",
                "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Checked for every page, not only through NumericField.SubtreeHasErrors: that walks the
        // visual tree, and a page the user never opened is not in it.
        if (_settingsPages.Select(p => p.SaveBlocker).FirstOrDefault(m => m is not null) is { } blocker)
        {
            AppMessage.Show(blocker, "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Collect changes from all pages into _currentDoc
        foreach (var page in _settingsPages)
            page.CollectTo(_currentDoc);

        // Cross-page rule: several features (notifications, NDRs, reports, emailed
        // backups) can only send with a configured sender mailbox — Graph app-only
        // auth has no fallback account. Checked here because the Backup page's email
        // toggle lives outside the Notifications page.
        if (Helpers.SenderAddressRule.Validate(_currentDoc) is { } senderIssue)
        {
            AppMessage.Show(
                senderIssue + "\n\nSet the sender address on the Notifications page, or switch these features off.",
                "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            _configService.Save(_currentDoc);
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("MainWindow", ex, "Failed to save configuration");
            var logPath = TryWriteErrorLog("save-error", ex.ToString());
            AppMessage.Show(
                DescribeException(ex) +
                (logPath is not null ? $"\n\nThe details are in:\n{logPath}" : ""),
                "Configuration could not be saved", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Saving re-encrypts every secret with the current key, so nothing is undecryptable
        // anymore — clear the inline markers and the nav badges.
        _graphApiPage.ClearUndecryptableMarker();
        _accessPage.ClearUndecryptableMarkers();
        UpdateNavBadges();

        // The saved document is the one the rules are evaluated against — a setting the user
        // just fixed drops out of the list here, not when its checkbox was toggled.
        RefreshRecommendations();

        // Badge reflects disk vs. running-service config; reverting a change
        // and saving again clears it without a restart.
        _diskSnapshot = RestartSnapshot.Of(_currentDoc);
        UpdateRestartBadge();

        ClearDirty();
        // Keep the bar up for a moment so the save is visibly confirmed, then let it hide.
        _savedFlash = true;
        SaveButton.Content = "Saved";
        UpdateSaveBar();
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (_, _) => { _savedFlash = false; SaveButton.Content = "Save"; UpdateSaveBar(); t.Stop(); };
        t.Start();
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (!_isDirty) return;
        if (AppMessage.Show("Every change since the last save is lost.", "Discard the changes?",
                MessageBoxButton.YesNo, MessageBoxImage.Question, labels: new MessageLabels("Discard", "Cancel")) != MessageBoxResult.Yes)
            return;

        ReloadPagesFromDisk();
    }

    /// <summary>
    /// Re-reads graphmailer.json from disk and reloads every config page. Used by Discard and
    /// after a restore (which rewrites the file). The restart badge then reflects disk-vs-running.
    /// </summary>
    private void ReloadPagesFromDisk()
    {
        _currentDoc = LoadConfig();
        _diskSnapshot = RestartSnapshot.Of(_currentDoc);
        UpdateRestartBadge();

        _suppressDirty = true;
        try
        {
            foreach (var page in _settingsPages)
                page.LoadFrom(_currentDoc);
        }
        catch { _suppressDirty = false; throw; }

        UpdateNavBadges();
        RefreshRecommendations();
        // Keep _suppressDirty = true past WPF's Render pass so deferred DataGrid
        // CheckBox Checked events don't re-show the "Unsaved Changes" badge.
        Dispatcher.InvokeAsync(() => { _suppressDirty = false; ClearDirty(); }, DispatcherPriority.Loaded);
    }

    private bool _savedFlash;

    /// <summary>The save bar is shown while something is unsaved, a restart is pending, or right after a save.</summary>
    private void UpdateSaveBar()
    {
        var show = _isDirty || _restartRequired || _savedFlash;
        SaveBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.IsEnabled = _isDirty || _savedFlash;
        DiscardButton.IsEnabled = _isDirty;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        // A maximized chrome-less window extends past the screen by its resize border.
        WindowRoot.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaximizeGlyph.SetResourceReference(System.Windows.Shapes.Path.DataProperty,
            WindowState == WindowState.Maximized ? "Icon.Restore" : "Icon.Maximize");
        MaximizeButton.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
    }

    public void MarkDirty()
    {
        if (_suppressDirty) return;
        _isDirty = true;
        UnsavedBadge.Visibility = Visibility.Visible;
        UpdateSaveBar();
        // An edit may have cleared an undecryptable marker (re-entered secret/password).
        UpdateNavBadges();
    }

    private void ClearDirty()
    {
        _isDirty = false;
        UnsavedBadge.Visibility = Visibility.Collapsed;
        UpdateSaveBar();
    }

    /// <summary>
    /// Flattens an exception chain (each inner exception on its own line, with type)
    /// so a "Refer to the inner exception" wrapper actually shows the root cause.
    /// </summary>
    private static string DescribeException(Exception ex)
    {
        var sb = new System.Text.StringBuilder();
        for (var e = ex; e is not null; e = e.InnerException)
            sb.AppendLine($"{e.GetType().Name}: {e.Message}");
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Writes the full exception detail (with stack trace) to a timestamped file under
    /// the logs directory so the operator can share it. Best-effort; returns the path or null.
    /// </summary>
    private static string? TryWriteErrorLog(string prefix, string detail)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            var path = Path.Combine(AppPaths.LogsDir,
                $"configtool-{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            File.WriteAllText(path, $"{DateTime.Now:O}\n\n{detail}\n");
            return path;
        }
        catch
        {
            return null;   // logs dir not writable — the dialog still shows the chain
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_isDirty)
        {
            var result = AppMessage.Show(
                "Changes you do not save are lost.",
                "Save the changes before closing?",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning,
                labels: new MessageLabels("Save", "Don't save"));

            if (result == MessageBoxResult.Yes)
            {
                Save_Click(this, new RoutedEventArgs());
                // If save failed _isDirty will still be true; let the window close anyway.
            }
            else if (result == MessageBoxResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
        }

        base.OnClosing(e);
        if (!e.Cancel)
            SavePlacement();
        _configWatcher?.Dispose();
    }
}
