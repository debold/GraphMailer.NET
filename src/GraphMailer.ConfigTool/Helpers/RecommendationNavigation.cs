using GraphMailer.ConfigTool.Views;
using GraphMailer.Service.Services.Advisor;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Maps a <see cref="RecommendationTarget"/> to the sidebar entry (<c>x:Name</c> in
/// <c>MainWindow.xaml</c>) that opens its page. Clicking a recommendation raises that entry's
/// click, so the jump runs exactly the code a click in the sidebar would.
///
/// Kept as an exhaustive switch expression outside the window so a unit test can walk every
/// target: a new <see cref="RecommendationTarget"/> without a sidebar entry fails the build's
/// tests instead of producing a recommendation whose link silently goes nowhere.
/// </summary>
internal static class RecommendationNavigation
{
    /// <summary>The <c>x:Name</c> of the sidebar entry for <paramref name="target"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The target has no sidebar entry.</exception>
    internal static string NavItemName(RecommendationTarget target) => target switch
    {
        RecommendationTarget.ServersAndTls => "NavSmtpListeners",
        RecommendationTarget.AccessControl => "NavAccessValidation",   // the only Access Control tip is sender validation
        RecommendationTarget.GraphApi => "NavGraphApi",
        RecommendationTarget.MailQueue => "NavQueue",
        RecommendationTarget.Monitoring => "NavMonitoring",
        RecommendationTarget.Notifications => "NavNotifications",
        RecommendationTarget.BackupAndRestore => "NavBackup",
        RecommendationTarget.MalwareScan => "NavMalwareScan",
        _ => throw new ArgumentOutOfRangeException(nameof(target), target, "No sidebar entry for this recommendation target."),
    };

    /// <summary>The page class behind <paramref name="target"/>, for the test that checks every anchor exists.</summary>
    internal static Type PageType(RecommendationTarget target) => target switch
    {
        RecommendationTarget.ServersAndTls => typeof(SmtpPage),
        RecommendationTarget.AccessControl => typeof(AccessControlPage),
        RecommendationTarget.GraphApi => typeof(GraphApiPage),
        RecommendationTarget.MailQueue => typeof(MailQueuePage),
        RecommendationTarget.Monitoring => typeof(MonitoringPage),
        RecommendationTarget.Notifications => typeof(NotificationsPage),
        RecommendationTarget.BackupAndRestore => typeof(BackupPage),
        RecommendationTarget.MalwareScan => typeof(MalwareScanPage),
        _ => throw new ArgumentOutOfRangeException(nameof(target), target, "No page for this recommendation target."),
    };

    /// <summary>
    /// The <c>x:Name</c> of the element on the target page that marks the recommendation's
    /// setting: the badge in the header of the card that holds it. Opening a recommendation
    /// scrolls that card to the top of the page. Without this the page kept wherever it was last
    /// scrolled to, which could be anywhere.
    /// </summary>
    /// <returns>Null for an id without an anchor; the page then opens at the top.</returns>
    internal static string? AnchorName(string recommendationId) => recommendationId switch
    {
        RecommendationIds.TlsListener => "TlsListenerRecBadge",
        RecommendationIds.SenderValidation => "SenderValidationRecBadge",
        RecommendationIds.GraphClientCertificate => "GraphCertRecBadge",
        RecommendationIds.UpdateCheck => "UpdateCheckRecBadge",
        RecommendationIds.Telemetry => "TelemetryRecBadge",
        RecommendationIds.LogLevel => "LogLevelRecBadge",
        RecommendationIds.Ndr => "NdrRecBadge",
        RecommendationIds.AdminNotifications => "AdminNotificationsRecBadge",
        RecommendationIds.CriticalNotifications => "CriticalNotificationsRecBadge",
        RecommendationIds.ConfigBackup => "ConfigBackupRecBadge",
        RecommendationIds.MalwareScanAudit => "ModeRecBadge",
        RecommendationIds.MalwareScanProvider => "ModeRecBadge",
        _ => null,
    };
}

/// <summary>
/// A page whose recommendation anchor can sit in a part the user has to open first, such as the
/// collapsed Manual Configuration section on the Graph API page.
/// </summary>
internal interface IRevealsRecommendationAnchor
{
    /// <summary>Opens whatever hides the setting behind <paramref name="anchorName"/>.</summary>
    void PrepareReveal(string anchorName);
}
