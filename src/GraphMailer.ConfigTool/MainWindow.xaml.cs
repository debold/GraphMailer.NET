using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.ConfigTool.Views;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Backup;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Infrastructure.Encryption;
using GraphMailer.Service.Infrastructure.Security;
using GraphMailer.Service.Services.Advisor;
using GraphMailer.Service.Services.UpdateCheck;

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
                "This configuration was saved by a newer version of GraphMailer. It is shown, but settings that " +
                "the newer version added cannot be edited here.\n\nUpdate GraphMailer on this server to edit them.",
                "Configuration is from a newer version", MessageBoxButton.OK, MessageBoxImage.Warning);
        else if (migration.Migrated)
            new MigrationInfoDialog(migration.From, migration.To, migration.BackupPath!).ShowDialog();

        _currentDoc = LoadConfig();
        // Assume the running service uses the config currently on disk
        _diskSnapshot = _serviceSnapshot = MakeRestartSnapshot(_currentDoc);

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

    // ── Recommendations ─────────────────────────────────────────────────────────

    /// <summary>
    /// Re-evaluates the shared recommendation catalog and updates the sidebar count badge (and
    /// the page, when it is the one on screen).
    ///
    /// Deliberately evaluated against the *persisted* document, not the live form state: that
    /// keeps the badge in step with what the running service and the emailed report see, and
    /// avoids re-running the rules on every keystroke. A tip therefore clears on Save, not on
    /// toggling its checkbox.
    /// </summary>
    private void RefreshRecommendations()
    {
        if (!_pagesInitialized) return;

        var summary = LoadRecommendations();
        var byTarget = summary.OpenByTarget();
        _openByTarget = byTarget;

        // Aggregate badge on the Recommendations entry: open count, coloured by the most-severe
        // open hint anywhere (High wins). "done" and "hidden" are not something to act on.
        if (summary.Open.Count > 0)
            RecommendationBadgeStyle.Apply(
                NavRecommendationsBadge, NavRecommendationsBadgeText,
                summary.Open.Count, summary.Open.Min(r => r.Severity));
        else
            NavRecommendationsBadge.Visibility = Visibility.Collapsed;

        // Per-page count badges, coloured by the worst open hint on that page.
        foreach (var (target, badge, text) in NavRecommendationBadges)
        {
            if (byTarget.TryGetValue(target, out var agg))
                RecommendationBadgeStyle.Apply(badge, text, agg.Count, agg.MaxSeverity);
            else
                badge.Visibility = Visibility.Collapsed;
        }

        // Setup-incomplete marker: Graph has no recommendations until it is configured, so a
        // distinct red dot (not the amber recommendation palette) flags the missing setup.
        var graphConfigured = !string.IsNullOrWhiteSpace(_currentDoc.GraphApi.TenantId)
                           && !string.IsNullOrWhiteSpace(_currentDoc.GraphApi.ClientId);
        NavGraphApiSetupBadge.Visibility = graphConfigured ? Visibility.Collapsed : Visibility.Visible;
        UpdateNavGroupBadges();

        // Hand every config page the open hints that target it so it can badge the owning card;
        // each card badge links back to the Recommendations page.
        _smtpPage.ApplyRecommendations(OpenFor(summary, RecommendationTarget.ServersAndTls), OpenRecommendationsPage);
        _accessPage.ApplyRecommendations(OpenFor(summary, RecommendationTarget.AccessControl), OpenRecommendationsPage);
        _graphApiPage.ApplyRecommendations(OpenFor(summary, RecommendationTarget.GraphApi), OpenRecommendationsPage);
        _monitoringPage.ApplyRecommendations(OpenFor(summary, RecommendationTarget.Monitoring), OpenRecommendationsPage);
        _notificationsPage.ApplyRecommendations(OpenFor(summary, RecommendationTarget.Notifications), OpenRecommendationsPage);
        _backupPage.ApplyRecommendations(OpenFor(summary, RecommendationTarget.BackupAndRestore), OpenRecommendationsPage);
        _malwareScanPage.ApplyRecommendations(OpenFor(summary, RecommendationTarget.MalwareScan), OpenRecommendationsPage);

        _recommendationsPage?.Refresh();
    }

    /// <summary>Opens the Recommendations page — the target of the per-card badge links.</summary>
    private void OpenRecommendationsPage()
        => NavRecommendations_Click(this, new RoutedEventArgs());

    /// <summary>The open hints that a single ConfigTool page is responsible for fixing.</summary>
    private static IReadOnlyList<Recommendation> OpenFor(RecommendationSummary summary, RecommendationTarget target)
        => [.. summary.Open.Where(r => r.Target == target)];

    /// <summary>Sidebar count badges keyed by the page they represent — the one place the wiring lives.</summary>
    private IEnumerable<(RecommendationTarget Target, Border Badge, TextBlock Text)> NavRecommendationBadges =>
    [
        (RecommendationTarget.ServersAndTls, NavSmtpRecBadge, NavSmtpRecBadgeText),
        (RecommendationTarget.AccessControl, NavAccessRecBadge, NavAccessRecBadgeText),
        (RecommendationTarget.GraphApi, NavGraphApiRecBadge, NavGraphApiRecBadgeText),
        (RecommendationTarget.Monitoring, NavMonitoringRecBadge, NavMonitoringRecBadgeText),
        (RecommendationTarget.Notifications, NavNotificationsRecBadge, NavNotificationsRecBadgeText),
        (RecommendationTarget.BackupAndRestore, NavBackupRecBadge, NavBackupRecBadgeText),
        (RecommendationTarget.MalwareScan, NavMalwareScanRecBadge, NavMalwareScanRecBadgeText),
    ];

    private StatusPage CreateStatusPage()
    {
        var page = new StatusPage(() => _currentDoc);
        page.ServiceAccountChanged += RefreshRecommendations;
        return page;
    }

    private RecommendationSummary LoadRecommendations()
        => RecommendationEngine.Evaluate(
            RecommendationInput.FromConfigDocument(
                _currentDoc, firewallRuleCoversPublic: _smtpPage.FirewallRule?.CoversPublic,
                serviceAccount: ServiceAccount.Read()),
            _currentDoc.Recommendations.Dismissed);

    /// <summary>
    /// Hides or restores a single recommendation. Written straight through to disk instead of
    /// going via the Save button: this is a display preference, and a full save would also
    /// persist whatever the user has half-edited on other pages.
    /// </summary>
    private void SetRecommendationDismissed(string id, bool dismissed)
    {
        var ids = _currentDoc.Recommendations.Dismissed;
        if (dismissed && !ids.Contains(id, StringComparer.OrdinalIgnoreCase))
            ids.Add(id);
        else if (!dismissed)
            ids.RemoveAll(existing => string.Equals(existing, id, StringComparison.OrdinalIgnoreCase));

        try
        {
            _configService.UpdateDismissedRecommendations(ids);
        }
        catch (Exception ex)
        {
            // Keep the in-memory change so the UI stays consistent; the next Save persists it.
            ConfigToolLog.Error("MainWindow", ex, "Could not persist the dismissed recommendations");
            AppMessage.Show(
                DescribeException(ex) + "\n\nYour choice applies for now and is stored with the next save.",
                "Choice could not be saved", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        RefreshRecommendations();
    }

    /// <summary>
    /// Opens the ConfigTool page that holds the setting behind a recommendation and scrolls to the
    /// card with that setting.
    /// </summary>
    private void NavigateToRecommendationTarget(string recommendationId, RecommendationTarget target)
    {
        // Raise the sidebar entry's own click so the jump runs the same handler as a real click.
        // The target → entry mapping lives in RecommendationNavigation, where a unit test checks
        // that every target resolves to an existing entry.
        if (FindName(RecommendationNavigation.NavItemName(target)) is not ButtonBase navItem)
        {
            ConfigToolLog.Info("Recommendations", $"Recommendation target {target} has no sidebar entry");
            return;
        }

        navItem.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, navItem));

        // The config pages are created once and reused, so the page keeps its scroll position
        // from the last visit. Scroll once the page is laid out in the host.
        if (PageHost.Content is FrameworkElement page)
        {
            var anchor = RecommendationNavigation.AnchorName(recommendationId);
            Dispatcher.InvokeAsync(() => SettingReveal.Reveal(page, anchor), DispatcherPriority.Loaded);
        }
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

    // ── Service status ────────────────────────────────────────────────────

    private async void RefreshServiceStatus()
    {
        // sc.exe can block while the SCM is busy (e.g. a wedged service in
        // STOP_PENDING) — keep the spawn off the UI thread.
        var state = await Task.Run(QueryServiceState);
        ApplyServiceState(state);
    }

    private static (string Label, string Sub, string DotBrushKey, uint Pid) QueryServiceState()
    {
        try
        {
            var (state, _, pid) = ServiceControl.Query();
            return state switch
            {
                "RUNNING"          => ("Service running",   "GraphMailer",                  "SystemFillColorSuccessBrush", pid),
                "STOPPED"          => ("Service stopped",   "Start it on the Status page",   "SystemFillColorCriticalBrush", 0u),
                "START_PENDING"    => ("Service starting…", "",                             "SystemFillColorCautionBrush", 0u),
                "STOP_PENDING"     => ("Service stopping…", "",                             "SystemFillColorCautionBrush", 0u),
                "Not Installed"    => ("Not installed",     "Install it on the Status page", "SystemFillColorNeutralBrush", 0u),
                "Pending Deletion" => ("Pending deletion",  "Removed after the next restart",    "SystemFillColorNeutralBrush", 0u),
                _                  => ("Unknown",           "The service state could not be read",        "SystemFillColorNeutralBrush", 0u),
            };
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("MainWindow", ex, "Service status query failed");
            return ("Error", ex.Message, "SystemFillColorNeutralBrush", 0);
        }
    }

    private void ApplyServiceState((string Label, string Sub, string DotBrushKey, uint Pid) state)
    {
        bool isNowRunning = state.Label == "Service running";
        bool isDefinitive = isNowRunning
            || state.Label is "Service stopped" or "Not installed" or "Pending deletion";

        // Transient results (pending states, sc.exe errors) must not touch the
        // restart bookkeeping: a single failed poll between two RUNNING polls
        // would otherwise look like a completed restart.
        if (isDefinitive)
        {
            if (_restartRequired && isNowRunning)
            {
                // Slow restart: STOPPED state was observed between polls.
                // Fast restart: STOPPED was missed but the PID changed while running.
                if (!_serviceWasRunning ||
                    (state.Pid != 0 && _lastServicePid != 0 && state.Pid != _lastServicePid))
                    OnServiceRestartDetected();
            }

            _serviceWasRunning = isNowRunning;
            _lastServicePid = isNowRunning && state.Pid != 0 ? state.Pid : 0;
        }

        ServiceStatusText.Text = state.Label;
        ServiceSinceText.Text = state.Sub;
        ServiceStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, state.DotBrushKey);

        RefreshUpdateBadge();
    }

    /// <summary>
    /// Shows the green update pill in the sidebar header while data\update-status.json
    /// reports a newer release (written by the service's weekly update check).
    /// Piggybacks on the 5s status poller — the read is a tiny local file.
    /// </summary>
    private void RefreshUpdateBadge()
    {
        var status = UpdateCheckStatus.TryLoad(UpdateCheckStatus.StatusFilePath);
        if (status is { UpdateAvailable: true, LatestVersion: not null })
        {
            UpdateBadgeText.Text = $"↑ {status.LatestVersion}";
            UpdateBadge.ToolTip =
                $"Update available: {status.LatestVersion} (installed: {BuildInfo.FileVersion}).\n" +
                "Click for details on the About page.";
            UpdateBadge.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateBadge.Visibility = Visibility.Collapsed;
        }
    }

    // ── Navigation handlers ──────────────────────────────────────────────────

    private void UpdateBadge_Click(object s, RoutedEventArgs e) => NavAbout_Click(s, e);

    private void NavStatus_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavStatus, "Status", "monitoring/status.html", () => _statusPage ??= CreateStatusPage());

    private void NavRecommendations_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavRecommendations, "Recommendations", "monitoring/recommendations.html",
            () => _recommendationsPage ??= new RecommendationsPage(
                LoadRecommendations, SetRecommendationDismissed, NavigateToRecommendationTarget));

    /// <summary>
    /// A group entry: the click has already opened or closed the group. With the pane collapsed
    /// to icons there is no room for the sub-pages, so the pane opens first and the group's open
    /// sub-page (or its first one) is shown.
    /// </summary>
    private void NavGroup_Click(object s, RoutedEventArgs e)
    {
        if (s is not NavGroupItem group) return;
        if (!_navCollapsed) return;
        SetNavCollapsed(false);
        group.IsChecked = true;
        if (!group.IsChildSelected
            && NavGroups.First(g => g.Group == group).Children.Children.OfType<RadioButton>().FirstOrDefault() is { } first)
            first.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, first));
    }

    private void NavSmtpListeners_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavSmtpListeners, "Listeners", "configuration/listeners.html", () => _smtpPage.Show(SmtpSection.Listeners));

    private void NavSmtpCertificate_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavSmtpCertificate, "Certificate", "configuration/certificate.html", () => _smtpPage.Show(SmtpSection.Certificate));

    private void NavAccessUsers_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavAccessUsers, "SMTP users", "configuration/smtp-users.html", () => _accessPage.Show(AccessSection.Users));

    private void NavAccessSenders_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavAccessSenders, "Sender lists", "configuration/sender-lists.html", () => _accessPage.Show(AccessSection.Senders));

    private void NavAccessRecipients_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavAccessRecipients, "Recipient lists", "configuration/sender-lists.html", () => _accessPage.Show(AccessSection.Recipients));

    private void NavAccessValidation_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavAccessValidation, "Sender validation", "configuration/sender-validation.html", () => _accessPage.Show(AccessSection.Validation));

    private void NavAccessRouting_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavAccessRouting, "Sender routing", "configuration/sender-routing.html", () => _accessPage.Show(AccessSection.Routing));

    private void NavBrand_Click(object s, RoutedEventArgs e) => HomepageLink.Open(HomepageLink.Placement.Nav);

    private void NavAbout_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavAbout, "About", "reference/about.html", () => _aboutPage ??= new AboutPage(
            () => (_currentDoc.MailQueue.MailDir, _currentDoc.Backup.Directory)));

    private void NavIpFiltering_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavIpFiltering, "IP filtering", "configuration/ip-filtering.html", () => _ipFilteringPage!);

    private void NavMalwareScan_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavMalwareScan, "Malware scan", "configuration/malware-scan.html", () => _malwareScanPage!);

    private void NavMessageRules_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavMessageRules, "Message rules", "configuration/message-rules.html", () => _messageRulesPage!);

    private void NavGraphApi_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavGraphApi, "Graph API", "configuration/graph-api.html", () => _graphApiPage!);

    private void NavQueue_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavQueue, "Mail queue", "configuration/mail-queue.html", () => _queuePage!);

    private void NavMonitoring_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavMonitoring, "Monitoring", "configuration/monitoring.html", () => _monitoringPage!);

    private void NavNotifications_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavNotifications, "Notifications", "configuration/notifications.html", () => _notificationsPage!);

    private void NavBackup_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavBackup, "Backup & restore", "configuration/backup-restore.html", () => _backupPage!);

    private void NavMetrics_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavMetrics, "Metrics", "monitoring/metrics.html", () => _metricsPage ??= new MetricsPage(() => _currentDoc.MailQueue.MailDir));

    private void NavMessages_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavMessages, "Messages", "monitoring/messages.html", () => _messagesPage ??= new MessagesPage(
            () => (_currentDoc.MailQueue.MailDir, _currentDoc.MailQueue.ArchiveSentEmails),
            () => AppPaths.DataDir,
            () => _currentDoc.Metrics.Enabled));

    private void NavLogs_Click(object s, RoutedEventArgs e)
        => NavigateTo(NavLogs, "Logs", "monitoring/logs.html",
            () => _logPage ??= new LogPage(AddIpFromLog));

    /// <summary>
    /// Puts an address the operator picked out of a log entry onto an IP filter list. Switching to
    /// the IP Filtering page first is the point of doing this here rather than inside the log page:
    /// the entry is added to the in-memory document and is not saved yet, so the operator has to
    /// see the list — and the unsaved-changes marker — to know what still needs confirming.
    /// </summary>
    private void AddIpFromLog(string ipAddress, bool blacklist)
    {
        NavIpFiltering_Click(this, new RoutedEventArgs());
        _ipFilteringPage.AddFromLog(ipAddress, blacklist);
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
        if (NumericField.SubtreeHasErrors(this))
        {
            AppMessage.Show(
                "Some fields have invalid values. They are marked in red.\nCorrect them, then save again.",
                "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_backupPage.HasValidationErrors)
        {
            AppMessage.Show(
                "The Backup & restore page has invalid settings. They are marked in red there.\nCorrect them, then save again.",
                "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Checked separately from NumericField.SubtreeHasErrors: that walks the visual tree, and
        // a page the user never opened is not in it.
        if (_malwareScanPage.HasValidationErrors)
        {
            AppMessage.Show(
                "The Malware scan page has a value outside its allowed range. It is marked in red there.\nCorrect it, then save again.",
                "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_messageRulesPage.HasValidationErrors)
        {
            AppMessage.Show(
                "The Message rules page has a value outside its allowed range. It is marked in red there.\nCorrect it, then save again.",
                "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Collect changes from all open pages into _currentDoc
        _smtpPage.CollectTo(_currentDoc);
        _accessPage.CollectTo(_currentDoc);
        _ipFilteringPage.CollectTo(_currentDoc);
        _malwareScanPage.CollectTo(_currentDoc);
        _messageRulesPage.CollectTo(_currentDoc);
        _graphApiPage.CollectTo(_currentDoc);
        _queuePage.CollectTo(_currentDoc);
        _monitoringPage.CollectTo(_currentDoc);
        _notificationsPage.CollectTo(_currentDoc);
        _backupPage.CollectTo(_currentDoc);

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
        _diskSnapshot = MakeRestartSnapshot(_currentDoc);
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
        _diskSnapshot = MakeRestartSnapshot(_currentDoc);
        UpdateRestartBadge();

        _suppressDirty = true;
        try
        {
            _smtpPage.LoadFrom(_currentDoc);
            _accessPage.LoadFrom(_currentDoc);
            _ipFilteringPage.LoadFrom(_currentDoc);
            _malwareScanPage.LoadFrom(_currentDoc);
            _messageRulesPage.LoadFrom(_currentDoc);
            _graphApiPage.LoadFrom(_currentDoc);
            _queuePage.LoadFrom(_currentDoc);
            _monitoringPage.LoadFrom(_currentDoc);
            _notificationsPage.LoadFrom(_currentDoc);
            _backupPage.LoadFrom(_currentDoc);
        }
        catch { _suppressDirty = false; throw; }

        UpdateNavBadges();
        RefreshRecommendations();
        // Keep _suppressDirty = true past WPF's Render pass so deferred DataGrid
        // CheckBox Checked events don't re-show the "Unsaved Changes" badge.
        Dispatcher.InvokeAsync(() => { _suppressDirty = false; ClearDirty(); }, DispatcherPriority.Loaded);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>Intro line under each page title (design rule: one or two short sentences).</summary>
    private static readonly Dictionary<string, string> PageIntros = new()
    {
        ["Status"] = "Service state, today's mail traffic and the health of every component.",
        ["Recommendations"] = "Suggestions that make this installation safer or easier to run.",
        ["Listeners"] = "The SMTP ports devices and applications connect to, and the limits of a session.",
        ["Certificate"] = "The TLS certificate the listeners use to encrypt mail traffic.",
        ["SMTP users"] = "Accounts that devices and applications sign in with to send mail over SMTP.",
        ["Sender lists"] = "Which sender addresses may send, and which are always rejected.",
        ["Recipient lists"] = "Which recipients mail may go to, and which are always rejected.",
        ["Sender validation"] = "Check senders against the Microsoft 365 tenant while the SMTP session is still open.",
        ["Sender routing"] = "Send as distribution groups, public folders and mail users, which have no mailbox of their own.",
        ["IP filtering"] = "Allow or block client addresses before an SMTP session starts.",
        ["Malware scan"] = "Scan mail with the antivirus product of this server before it is accepted.",
        ["Message rules"] = "Change, redirect or reject messages that match conditions.",
        ["Graph API"] = "The Entra app registration GraphMailer uses to deliver mail through Microsoft 365.",
        ["Mail queue"] = "Where messages wait for delivery and how often delivery is retried.",
        ["Monitoring"] = "Logging, health checks, update check and telemetry.",
        ["Notifications"] = "Who is told about failures, and the delivery reports senders receive.",
        ["Backup & restore"] = "Scheduled backups of the configuration and restoring an earlier one.",
        ["Metrics"] = "Mail volume, delivery times and errors over time.",
        ["Messages"] = "Every message received, with the full path from SMTP to Microsoft 365.",
        ["Logs"] = "The service log, filterable by level and text.",
        ["About"] = "Version and updates, help, the folders GraphMailer works in and the software it builds on.",
    };

    private readonly Stack<RadioButton> _history = new();

    /// <summary>The sidebar groups with sub-pages and the panels that hold their entries.</summary>
    private (NavGroupItem Group, Panel Children)[] NavGroups =>
    [
        (NavReception, NavReceptionChildren),
        (NavPolicy, NavPolicyChildren),
        (NavDelivery, NavDeliveryChildren),
        (NavOperations, NavOperationsChildren),
        (NavActivity, NavActivityChildren),
    ];

    /// <summary>Which group sums up the recommendations of which pages.</summary>
    private (NavGroupItem Group, Border Badge, TextBlock Text, RecommendationTarget[] Targets)[] NavGroupRecommendationBadges =>
    [
        (NavReception, NavReceptionRecBadge, NavReceptionRecBadgeText, [RecommendationTarget.ServersAndTls]),
        (NavPolicy, NavPolicyRecBadge, NavPolicyRecBadgeText, [RecommendationTarget.AccessControl, RecommendationTarget.MalwareScan]),
        (NavDelivery, NavDeliveryRecBadge, NavDeliveryRecBadgeText, [RecommendationTarget.GraphApi, RecommendationTarget.MailQueue]),
        (NavOperations, NavOperationsRecBadge, NavOperationsRecBadgeText,
            [RecommendationTarget.Monitoring, RecommendationTarget.Notifications, RecommendationTarget.BackupAndRestore]),
        (NavActivity, NavActivityRecBadge, NavActivityRecBadgeText, []),
    ];

    private IReadOnlyDictionary<RecommendationTarget, (int Count, RecommendationSeverity MaxSeverity)> _openByTarget =
        new Dictionary<RecommendationTarget, (int, RecommendationSeverity)>();

    /// <summary>
    /// While a group is closed, its entry stands in for its pages: it shows their recommendation
    /// count and a red dot when one of them has a critical marker (an undecryptable secret, Graph
    /// not set up). An open group shows nothing itself; its pages show their own badges.
    /// </summary>
    private void UpdateNavGroupBadges()
    {
        if (!_pagesInitialized) return;
        foreach (var (group, badge, text, targets) in NavGroupRecommendationBadges)
        {
            var open = group.IsChecked == true;
            var hits = targets.Where(_openByTarget.ContainsKey).Select(t => _openByTarget[t]).ToList();
            if (open || hits.Count == 0) badge.Visibility = Visibility.Collapsed;
            else RecommendationBadgeStyle.Apply(badge, text, hits.Sum(h => h.Count), hits.Min(h => h.MaxSeverity));

            var children = NavGroups.First(g => g.Group == group).Children;
            var critical = VisualTreeWalk.Descendants<System.Windows.Shapes.Ellipse>(children).Any(d => d.Visibility == Visibility.Visible)
                           || (children.Children.Contains(NavGraphApi) && NavGraphApiSetupBadge.Visibility == Visibility.Visible);
            if (FindName(group.Name + "Alert") is UIElement alert)
                alert.Visibility = !open && critical ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void NavigateTo(RadioButton navItem, string title, string helpPage, Func<UserControl> pageFactory)
    {
        // Remember where we came from for the title-bar back button.
        if (_currentNavItem is not null && _currentNavItem != navItem)
            _history.Push(_currentNavItem);
        _currentNavItem = navItem;
        BackButton.IsEnabled = _history.Count > 0;

        // The nav items form one RadioButton group: checking this one unchecks the previous.
        navItem.IsChecked = true;
        // A sub-page keeps its group open and, while the group is closed, marks the group.
        foreach (var (group, children) in NavGroups)
        {
            var inGroup = children.Children.Contains(navItem);
            group.IsChildSelected = inGroup;
            if (inGroup && !_navCollapsed) group.IsChecked = true;
        }
        PageTitleText.Text = title;
        var parent = NavGroups.FirstOrDefault(g => g.Children.Children.Contains(navItem)).Group;
        PageParentText.Text = parent is null ? "" : NavTitle(parent);
        PageParentPanel.Visibility = parent is null ? Visibility.Collapsed : Visibility.Visible;
        PageIntroText.Text = PageIntros.GetValueOrDefault(title, "");
        PageIntroText.Visibility = PageIntroText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _currentHelpPage = helpPage;
        _suppressDirty = true;
        try { PageHost.Content = pageFactory(); }
        catch { _suppressDirty = false; throw; }
        // Reset only after WPF has completed the layout/binding pass so that
        // deferred DataGrid CheckBox Checked events (from TwoWay bindings) don't
        // trigger a false "unsaved changes" on first navigation.
        Dispatcher.InvokeAsync(() => _suppressDirty = false, DispatcherPriority.Loaded);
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

    // ── Title bar ────────────────────────────────────────────────────────────

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_history.Count == 0) return;
        var target = _history.Pop();
        _currentNavItem = null;   // the jump back must not push the page we leave
        target.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, target));
        BackButton.IsEnabled = _history.Count > 0;
    }

    /// <summary>Collapses the navigation pane to its icons (and back), like the NavigationView hamburger.</summary>
    private void PaneToggle_Click(object sender, RoutedEventArgs e) => SetNavCollapsed(!_navCollapsed);

    internal void SetNavCollapsed(bool collapsed)
    {
        _navCollapsed = collapsed;
        NavColumn.Width = new GridLength((double)FindResource(collapsed ? "Layout.NavCompactWidth" : "Layout.NavWidth"));
        PaneToggleButton.ToolTip = collapsed ? "Expand navigation" : "Collapse navigation";
        var hidden = collapsed ? Visibility.Collapsed : Visibility.Visible;
        // Sub-pages need the labels to be told apart: the collapsed pane folds the groups.
        if (collapsed)
            foreach (var (group, _) in NavGroups) group.IsChecked = false;
        foreach (var item in VisualTreeWalk.Descendants<ToggleButton>(NavPane))
        {
            // Label and badges of an entry sit in one inner panel, so hiding it never touches
            // the badges' own Visibility (set by the recommendation and setup updaters).
            if (NavLabel(item) is not { } label) continue;
            label.Visibility = hidden;
            item.ToolTip = collapsed ? NavTitle(item) : null;
        }
        foreach (var label in VisualTreeWalk.Descendants<TextBlock>(NavPane).Where(t => t.Style == FindResource("Nav.GroupLabel")))
            label.Visibility = hidden;
        ServiceStatusTexts.Visibility = hidden;
        NavBrand.Visibility = hidden;
    }

    // ── Keyboard ─────────────────────────────────────────────────────────────
    // The window has four regions in reading order: title bar (search), navigation pane, page,
    // save bar. Tab enters the navigation pane once, at the open page's entry; the arrow keys
    // move inside it. F6 / Shift+F6 jump between the regions (as in Explorer), Ctrl+S saves,
    // Ctrl+F goes to the settings search, Alt+Left goes back.

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.S when mods == ModifierKeys.Control:
                if (SaveBar.IsVisible && SaveButton.IsVisible && SaveButton.IsEnabled)
                    Save_Click(SaveButton, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.F when mods == ModifierKeys.Control:
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                break;
            case Key.Left when mods == ModifierKeys.Alt:
                if (BackButton.IsEnabled) Back_Click(BackButton, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.F5 when mods == ModifierKeys.None:
                // The page's own "Refresh" button (Logs, IP filtering, Malware scan, …), if it has one.
                if (PageHost.Content is DependencyObject page
                    && VisualTreeWalk.Descendants<AppBarButton>(page).FirstOrDefault(b => b.Label == "Refresh" && b.IsVisible && b.IsEnabled) is { } refresh)
                    refresh.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, refresh));
                e.Handled = true;
                break;
            case Key.F6 when mods is ModifierKeys.None or ModifierKeys.Shift:
                FocusNextRegion(backwards: mods == ModifierKeys.Shift);
                e.Handled = true;
                break;
        }
    }

    private void FocusNextRegion(bool backwards)
    {
        var regions = new List<(UIElement Region, Func<bool> Enter)>
        {
            (SearchBox, () => SearchBox.Focus()),
            (NavPane, () => CurrentNavEntry()?.Focus() == true),
            (PageHost, () => PageHost.Content is UIElement page && page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))),
            (SaveBar, () => SaveBar.IsVisible && SaveBar.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))),
        };
        var count = regions.Count;
        var current = regions.FindIndex(r => r.Region.IsKeyboardFocusWithin);
        var start = current >= 0 ? current : backwards ? 0 : -1;
        for (var step = 1; step <= count; step++)
        {
            var next = ((start + (backwards ? -step : step)) % count + count) % count;
            if (regions[next].Enter()) return;
        }
    }

    /// <summary>The navigation entry of the open page (or the first entry).</summary>
    private ButtonBase? CurrentNavEntry()
        => NavEntries().FirstOrDefault(b => b is RadioButton { IsChecked: true }) ?? NavEntries().FirstOrDefault();

    /// <summary>Visible, enabled entries of the navigation pane, top to bottom.</summary>
    private IEnumerable<ButtonBase> NavEntries()
        => VisualTreeWalk.Descendants<ButtonBase>(NavPane).Where(b => b.IsVisible && b.IsEnabled && b.Focusable);

    /// <summary>
    /// Inside the navigation pane: Up/Down move between entries (the pane scrolls along), Home/End
    /// jump to the first/last, Enter opens the entry like Space. The scroll viewer would otherwise
    /// take the arrow keys for scrolling.
    /// </summary>
    private void NavPane_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is not ButtonBase focused || Keyboard.Modifiers != ModifierKeys.None) return;
        var entries = NavEntries().ToList();
        var index = entries.IndexOf(focused);
        if (index < 0) return;
        ButtonBase? target = e.Key switch
        {
            Key.Down => entries[Math.Min(index + 1, entries.Count - 1)],
            Key.Up => entries[Math.Max(index - 1, 0)],
            Key.Home => entries[0],
            Key.End => entries[^1],
            _ => null,
        };
        if (target is not null)
        {
            target.Focus();
            target.BringIntoView();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            focused.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, focused));
            e.Handled = true;
        }
    }

    /// <summary>
    /// The navigation pane is one Tab stop ("roving tab stop"): only one entry is a tab stop, the
    /// open page's entry or the one last focused with the arrow keys. Tab into the pane lands
    /// there, the next Tab leaves the pane. KeyboardNavigation "Once" alone does not do this for
    /// the pane's nested scroll area.
    /// </summary>
    private void TrackNavTabStop()
    {
        NavPane.AddHandler(UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.NewFocus is ButtonBase entry && IsInside(entry, NavPane)) SetNavTabStop(entry);
        }));
        NavPane.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is RadioButton entry) SetNavTabStop(entry);
        }));
        // Group entries expand and collapse: keep exactly one visible tab stop.
        NavPane.LayoutUpdated += (_, _) =>
        {
            if (!NavEntries().Any(b => KeyboardNavigation.GetIsTabStop(b)) && CurrentNavEntry() is { } current)
                SetNavTabStop(current);
        };
        Loaded += (_, _) => { if (CurrentNavEntry() is { } current) SetNavTabStop(current); };
    }

    private void SetNavTabStop(ButtonBase keep)
    {
        foreach (var entry in VisualTreeWalk.Descendants<ButtonBase>(NavPane))
        {
            var isStop = ReferenceEquals(entry, keep);
            if (KeyboardNavigation.GetIsTabStop(entry) != isStop) KeyboardNavigation.SetIsTabStop(entry, isStop);
        }
    }

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (DependencyObject? d = element; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (ReferenceEquals(d, container)) return true;
        return false;
    }

    /// <summary>Opens the page behind the sidebar entry named <paramref name="navName"/> (e.g. "NavSmtp").</summary>
    internal void OpenNavItem(string navName)
    {
        if (FindName(navName) is ButtonBase item)
            item.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, item));
    }

    /// <summary>The inner panel of a nav entry that holds its label and badges.</summary>
    private static Panel? NavLabel(ContentControl item) =>
        (item.Content as Panel)?.Children.OfType<Panel>().FirstOrDefault(p => Equals(p.Tag, "NavLabel"));

    /// <summary>The page title shown by a nav entry.</summary>
    private static string? NavTitle(ContentControl item) =>
        NavLabel(item)?.Children.OfType<TextBlock>().LastOrDefault()?.Text;

    // ── Title-bar search ────────────────────────────────────────────────────
    // Suggestions come from SettingsIndex while typing; choosing one opens its page and, for a
    // setting, scrolls to its card and highlights it (SettingReveal).

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = SearchBox.Text.Trim();
        if (q.Length == 0)
        {
            SearchPopup.IsOpen = false;
            return;
        }
        var hits = SettingsIndex.Search(q);
        SearchResults.ItemsSource = hits;
        SearchResults.SelectedIndex = hits.Count > 0 ? 0 : -1;
        SearchResults.Visibility = hits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchEmpty.Visibility = hits.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        SearchPopup.IsOpen = SearchBox.IsKeyboardFocusWithin;
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var count = SearchResults.Items.Count;
        switch (e.Key)
        {
            case Key.Down when SearchPopup.IsOpen && count > 0:
                SearchResults.SelectedIndex = (SearchResults.SelectedIndex + 1) % count;
                e.Handled = true;
                break;
            case Key.Up when SearchPopup.IsOpen && count > 0:
                SearchResults.SelectedIndex = (SearchResults.SelectedIndex - 1 + count) % count;
                e.Handled = true;
                break;
            case Key.Enter:
                if (SearchResults.SelectedItem is SettingEntry entry) OpenSearchResult(entry);
                e.Handled = true;
                break;
            case Key.Escape when SearchPopup.IsOpen:
                SearchPopup.IsOpen = false;
                e.Handled = true;
                break;
            case Key.Escape:
                SearchBox.Clear();
                e.Handled = true;
                break;
        }
    }

    private void SearchBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // A click on a suggestion does not take the focus (the list is not focusable), so this
        // only closes the flyout when the user moves on to something else.
        SearchPopup.IsOpen = false;
    }

    private void SearchResults_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(SearchResults, source) is ListBoxItem { DataContext: SettingEntry entry })
            OpenSearchResult(entry);
    }

    private void OpenSearchResult(SettingEntry entry)
    {
        SearchPopup.IsOpen = false;
        if (FindName(entry.NavItem) is not ButtonBase navItem)
        {
            ConfigToolLog.Info("Search", $"Search entry {entry.Title} has no sidebar entry {entry.NavItem}");
            return;
        }
        navItem.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, navItem));

        if (entry.Anchor is { } anchor && PageHost.Content is FrameworkElement page)
            Dispatcher.InvokeAsync(() => SettingReveal.Reveal(page, anchor), DispatcherPriority.Loaded);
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

    private void UpdateRestartBadge()
    {
        _restartRequired = _restartForced || _diskSnapshot != _serviceSnapshot;
        RestartBadge.Visibility = _restartRequired ? Visibility.Visible : Visibility.Collapsed;
        UpdateSaveBar();
    }

    private void OnServiceRestartDetected()
    {
        // The service has (re)started and now runs the config saved on disk.
        _restartForced = false;
        _serviceSnapshot = _diskSnapshot;
        UpdateRestartBadge();
    }

    /// <summary>
    /// Called after a backup is restored: reloads the UI from the new config and forces
    /// the restart badge — a restore replaces the entire configuration, so the running
    /// service is always out of date until it is restarted.
    /// </summary>
    private void OnConfigRestored()
    {
        ReloadPagesFromDisk();
        _restartForced = true;
        UpdateRestartBadge();
    }

    /// <summary>
    /// Returns a fingerprint of all settings that require a service restart when changed.
    /// The log level is deliberately absent: graphmailer.json is loaded with
    /// reloadOnChange and Serilog.Settings.Configuration hot-swaps the minimum level.
    /// </summary>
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

    private static string MakeRestartSnapshot(ConfigDocument doc) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            doc.Smtp.Banner,
            doc.Smtp.MaxSizeBytes,
            // The SMTP timeouts are applied when the listeners are built at service startup.
            doc.Smtp.IdleTimeoutSeconds,
            doc.Smtp.SessionTimeoutSeconds,
            doc.Certificate.StoreLocation,
            doc.Certificate.StoreName,
            doc.Certificate.SubjectName,
            doc.Certificate.Issuer,
            doc.Certificate.FailClosed,
            doc.MailQueue.MailDir,
            doc.MailQueue.PollingIntervalSeconds,
            // The log file sinks are built once at service startup.
            doc.Logging.RetentionDays,
            doc.Logging.ErrorRetentionDays,
            Servers = doc.Servers
                .Select(e => new { e.Enabled, e.Port, e.Mode, e.AuthMode, e.Name })
                .OrderBy(e => e.Port).ThenBy(e => e.Name)
                .ToArray(),
        });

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
