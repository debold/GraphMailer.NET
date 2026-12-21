using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.ConfigTool.Views;
using GraphMailer.Service.Infrastructure.Security;
using GraphMailer.Service.Services.Advisor;

namespace GraphMailer.ConfigTool;

/// <summary>Main window: the recommendation badges on the sidebar and the Recommendations page.</summary>
public partial class MainWindow
{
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
}
