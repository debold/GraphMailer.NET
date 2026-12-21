using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.ConfigTool.Views;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Services.Advisor;

namespace GraphMailer.ConfigTool;

/// <summary>Main window: sidebar navigation, page titles and the title-bar buttons.</summary>
public partial class MainWindow
{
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

    /// <summary>Opens the page behind the sidebar entry named <paramref name="navName"/> (e.g. "NavSmtp").</summary>
    /// <remarks>"NavMessages?Failed" also sets the list filter of the Messages page.</remarks>
    internal void OpenNavItem(string navName)
    {
        var (name, filter) = HealthTargets.Split(navName);
        if (FindName(name) is ButtonBase item)
            item.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, item));
        if (filter is not null && PageHost.Content is MessagesPage messages)
            messages.ShowFolder(filter);
    }

    /// <summary>The inner panel of a nav entry that holds its label and badges.</summary>
    private static Panel? NavLabel(ContentControl item) =>
        (item.Content as Panel)?.Children.OfType<Panel>().FirstOrDefault(p => Equals(p.Tag, "NavLabel"));

    /// <summary>The page title shown by a nav entry.</summary>
    private static string? NavTitle(ContentControl item) =>
        NavLabel(item)?.Children.OfType<TextBlock>().LastOrDefault()?.Text;
}
