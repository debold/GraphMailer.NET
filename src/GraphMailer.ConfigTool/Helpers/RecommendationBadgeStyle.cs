using System.Windows;
using System.Windows.Controls;
using GraphMailer.Service.Services.Advisor;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// The single mapping from recommendation severity to a badge component — the sidebar per-page
/// count bubbles, the aggregate count on the Recommendations entry, and the per-card
/// "Recommendation" links on the config pages. The look itself lives in Themes/Components.xaml
/// (Badge.*), so a colour change lands on every badge at once.
///
/// High uses the caution badge, Medium the attention (accent) badge, Low the neutral one.
/// Deliberately not red/green: red is reserved for the setup/error markers (undecryptable
/// secret, Graph not configured).
/// </summary>
internal static class RecommendationBadgeStyle
{
    internal static string StyleKeyFor(RecommendationSeverity severity)
        => severity switch
        {
            RecommendationSeverity.High => "Badge.Warning",
            RecommendationSeverity.Medium => "Badge.Info",
            _ => "Badge.Neutral",
        };

    /// <summary>
    /// Drives one sidebar count badge (a <see cref="Border"/> wrapping a <see cref="TextBlock"/>):
    /// hidden when <paramref name="count"/> is zero, otherwise the count in the colour of the
    /// most-severe open hint it represents. Identical styling to the per-card badges.
    /// </summary>
    internal static void Apply(Border badge, TextBlock text, int count, RecommendationSeverity maxSeverity)
    {
        if (count <= 0)
        {
            badge.Visibility = Visibility.Collapsed;
            return;
        }

        Paint(badge, text, maxSeverity);
        text.Text = count.ToString();
        badge.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Drives a per-card "Recommendation" badge from the open hints that belong to that card: hidden
    /// when the list is empty, otherwise shown in the colour of the most-severe hint. Unlike the
    /// count bubbles in the navigation, the card badge keeps its static label (a clickable link to
    /// the Recommendations page) — repeating the sidebar's number on the very page it points at tells
    /// the operator nothing new. Lets a config page map "recommendation id → card badge" in a single
    /// line; <paramref name="text"/> is recoloured but its <c>Text</c> is left untouched.
    /// </summary>
    internal static void ApplyLabel(Border badge, TextBlock text, IReadOnlyCollection<Recommendation> recommendations)
    {
        if (recommendations.Count == 0)
        {
            badge.Visibility = Visibility.Collapsed;
            return;
        }

        Paint(badge, text, recommendations.Min(r => r.Severity));
        badge.Visibility = Visibility.Visible;
    }

    private static void Paint(Border badge, TextBlock text, RecommendationSeverity severity)
    {
        badge.SetResourceReference(FrameworkElement.StyleProperty, StyleKeyFor(severity));
        // The colours come from the style; drop anything set locally in XAML.
        badge.ClearValue(Border.BackgroundProperty);
        badge.ClearValue(Border.BorderBrushProperty);
        text.ClearValue(TextBlock.ForegroundProperty);
    }
}
