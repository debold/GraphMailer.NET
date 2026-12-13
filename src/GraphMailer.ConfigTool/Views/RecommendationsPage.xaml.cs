using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Services.Advisor;

namespace GraphMailer.ConfigTool.Views;

/// <summary>
/// Lists the hints from the shared <see cref="RecommendationEngine"/> for this installation in
/// three collapsible sections — <b>Open</b> (expanded), <b>Done</b> and <b>Hidden</b>. Showing the
/// satisfied ones rather than dropping them turns the page into a record of what was suggested and
/// already handled, instead of a list that silently shrinks as settings are fixed.
///
/// The page holds no state of its own: it asks the owner (MainWindow) for the current split on
/// every refresh, and reports hide/restore back through a callback that persists the decision.
/// </summary>
public partial class RecommendationsPage : UserControl
{
    private readonly Func<RecommendationSummary> _load;
    private readonly Action<string, bool> _setDismissed;
    private readonly Action<string, RecommendationTarget> _navigate;

    internal RecommendationsPage(
        Func<RecommendationSummary> load,
        Action<string, bool> setDismissed,
        Action<string, RecommendationTarget> navigate)
    {
        _load = load;
        _setDismissed = setDismissed;
        _navigate = navigate;
        InitializeComponent();
        Refresh();
    }

    /// <summary>Re-reads the recommendations and rebuilds all three sections.</summary>
    internal void Refresh()
    {
        var summary = _load();

        SummaryBar.Title = summary.Open.Count switch
        {
            0 when summary.All.Count == 0 => "Nothing to suggest yet.",
            0 => "Nothing left to do.",
            1 => "1 open suggestion.",
            _ => $"{summary.Open.Count} open suggestions.",
        };
        SummaryBar.Severity = summary.Open.Count == 0 && summary.All.Count > 0 ? Severity.Success : Severity.Informational;
        SummaryBar.Message = summary.All.Count == 0
            ? "Finish the Graph API setup and configure a listener, then this page fills in."
            : "Suggestions, not problems: they do not affect the health status. Only open ones go into the report email.";

        OpenList.ItemsSource = summary.Open.Select(RecommendationItem.From).ToList();
        OpenCount.Text = summary.Open.Count.ToString();
        OpenSection.Visibility = summary.Open.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        DoneList.ItemsSource = summary.Done.Select(RecommendationItem.From).ToList();
        DoneCount.Text = summary.Done.Count.ToString();
        DoneSection.Visibility = summary.Done.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        HiddenList.ItemsSource = summary.Dismissed.Select(RecommendationItem.From).ToList();
        HiddenCount.Text = summary.Dismissed.Count.ToString();
        HiddenSection.Visibility = summary.Dismissed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // A section with nothing in it is a header that can never tell the user anything.
        ClosedSection.Visibility = summary.Done.Count + summary.Dismissed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GoToSetting_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is RecommendationItem item)
            _navigate(item.Id, item.Target);
    }

    private void ToggleDismiss_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not RecommendationItem item) return;
        _setDismissed(item.Id, !item.IsDismissed);
        Refresh();
    }

    /// <summary>One rendered row. Plain properties: the lists are rebuilt on every change, so
    /// there is nothing to notify about.</summary>
    internal sealed class RecommendationItem
    {
        public required string Id { get; init; }
        public required RecommendationTarget Target { get; init; }
        public required string Title { get; init; }
        /// <summary>The description while open, the short satisfied line once done.</summary>
        public required string Body { get; init; }
        /// <summary>The argument for acting.</summary>
        public required string Impact { get; init; }
        public required string TargetHint { get; init; }
        public required Geometry Icon { get; init; }
        public required string SeverityLabel { get; init; }
        public Severity Severity { get; init; }
        public required string DismissLabel { get; init; }
        /// <summary>A done suggestion needs no button: hiding it would change nothing.</summary>
        public Visibility DismissVisibility { get; init; }
        public bool IsDismissed { get; init; }

        internal static RecommendationItem From(Recommendation r)
        {
            var isDone = r.State == RecommendationState.Done;

            return new RecommendationItem
            {
                Id = r.Id,
                Target = r.Target,
                Title = r.Title,
                // A satisfied suggestion keeps its imperative title but drops the argument for it.
                Body = isDone ? r.DoneSummary : r.Detail,
                Impact = r.Impact,
                TargetHint = $"{DescribeCategory(r.Category)} · {r.TargetPageName}",
                Icon = CategoryIcon(r.Category),
                SeverityLabel = r.SeverityLabel,
                // Same mapping as the navigation badges: High = caution, the rest informational.
                Severity = r.Severity switch
                {
                    RecommendationSeverity.High => Severity.Warning,
                    RecommendationSeverity.Medium => Severity.Informational,
                    _ => Severity.Neutral,
                },
                DismissLabel = r.State == RecommendationState.Dismissed ? "Show again" : "Hide",
                DismissVisibility = isDone ? Visibility.Collapsed : Visibility.Visible,
                IsDismissed = r.State == RecommendationState.Dismissed,
            };
        }

        private static Geometry CategoryIcon(RecommendationCategory category)
            => (Geometry)Application.Current.FindResource(category switch
            {
                RecommendationCategory.Security => "Icon.Lock",
                RecommendationCategory.Reliability => "Icon.ShieldCheck",
                RecommendationCategory.Operations => "Icon.Monitoring",
                _ => "Icon.Info",
            });

        private static string DescribeCategory(RecommendationCategory category) => category switch
        {
            RecommendationCategory.Security => "Security",
            RecommendationCategory.Reliability => "Reliability",
            RecommendationCategory.Operations => "Operations",
            RecommendationCategory.Product => "Product",
            _ => category.ToString(),
        };
    }
}
