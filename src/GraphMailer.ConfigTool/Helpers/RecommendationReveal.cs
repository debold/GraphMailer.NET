using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Brings the setting behind a recommendation into view once its page is shown: the card holding
/// the anchor (see <see cref="RecommendationNavigation.AnchorName"/>) is scrolled to the top of the
/// page and its border lights up briefly, so the eye finds it on a long page.
/// </summary>
internal static class RecommendationReveal
{
    /// <summary>Gap above the card, so it does not stick to the page edge.</summary>
    private const double TopGap = 12;

    /// <summary>
    /// Scrolls <paramref name="page"/> to the card that holds <paramref name="anchorName"/>.
    /// Without an anchor, or when it cannot be found, the page is scrolled to the top: a reused
    /// page would otherwise open wherever it was left.
    /// </summary>
    internal static void Reveal(FrameworkElement page, string? anchorName)
    {
        var anchor = anchorName is null ? null : page.FindName(anchorName) as FrameworkElement;
        if (anchor is null)
        {
            if (anchorName is not null)
                ConfigToolLog.Info("Recommendations", $"Anchor {anchorName} not found on {page.GetType().Name}");
            FindDescendant<ScrollViewer>(page)?.ScrollToTop();
            return;
        }

        if (page is IRevealsRecommendationAnchor host)
            host.PrepareReveal(anchorName!);

        // An expanded section only has its size after a layout pass.
        page.UpdateLayout();

        // The badge itself is collapsed once a recommendation is done or hidden; the card around
        // it is always laid out, so scroll to the card.
        var card = FindCard(anchor);
        var target = (FrameworkElement?)card ?? anchor;
        var scroller = FindAncestor<ScrollViewer>(target);
        if (scroller is null)
        {
            target.BringIntoView();
        }
        else
        {
            var top = target.TransformToAncestor(scroller).Transform(new Point(0, 0)).Y;
            scroller.ScrollToVerticalOffset(Math.Max(0, scroller.VerticalOffset + top - TopGap));
        }

        if (card is not null)
            Highlight(card);
    }

    /// <summary>The nearest ancestor using the shared <c>Card</c> style.</summary>
    private static Border? FindCard(DependencyObject start)
    {
        var cardStyle = Application.Current?.TryFindResource("Card") as Style;
        if (cardStyle is null) return null;

        for (var node = VisualTreeHelper.GetParent(start); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is Border b && ReferenceEquals(b.Style, cardStyle))
                return b;
        }
        return null;
    }

    /// <summary>
    /// Shows the card's border in the accent colour and fades it back. Animates a brush of its
    /// own and clears it afterwards, so the card returns to its style's border.
    /// </summary>
    private static void Highlight(Border card)
    {
        var accent = (Application.Current?.TryFindResource("AccentBrush") as SolidColorBrush)?.Color
                     ?? Color.FromRgb(0x00, 0x78, 0xD4);
        var normal = (card.BorderBrush as SolidColorBrush)?.Color ?? Colors.LightGray;

        // Colour only, not a thicker border: that would shift the card's content by a pixel.
        var brush = new SolidColorBrush(accent);
        card.BorderBrush = brush;

        var fade = new ColorAnimation(accent, normal, TimeSpan.FromMilliseconds(900))
        {
            BeginTime = TimeSpan.FromMilliseconds(1600),
        };
        fade.Completed += (_, _) => card.ClearValue(Border.BorderBrushProperty);
        brush.BeginAnimation(SolidColorBrush.ColorProperty, fade);
    }

    private static T? FindAncestor<T>(DependencyObject start) where T : DependencyObject
    {
        for (var node = VisualTreeHelper.GetParent(start); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is T match) return match;
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }
}
