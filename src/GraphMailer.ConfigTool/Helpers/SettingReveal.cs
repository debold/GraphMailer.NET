using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GraphMailer.ConfigTool.Controls;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Shows one setting found by the title-bar search: opens the expanders around it, scrolls its
/// card to the top of the page and tints the card briefly, so the eye finds it.
/// </summary>
internal static class SettingReveal
{
    private const double TopGap = 12;

    internal static void Reveal(FrameworkElement page, string anchorName)
    {
        if (page.FindName(anchorName) is not FrameworkElement anchor)
        {
            ConfigToolLog.Info("Search", $"Anchor {anchorName} not found on {page.GetType().Name}");
            return;
        }

        // Open every collapsed group the setting sits in.
        foreach (var expander in Ancestors(anchor).OfType<Expander>())
            expander.IsExpanded = true;
        page.UpdateLayout();

        var card = Ancestors(anchor).OfType<SettingsCard>().FirstOrDefault()
                   ?? (Ancestors(anchor).OfType<Expander>().FirstOrDefault()?.Header as SettingsCard);
        var target = (FrameworkElement?)Ancestors(anchor).OfType<Expander>().FirstOrDefault(e => ReferenceEquals(e.Header, card))
                     ?? card ?? anchor;

        var scroller = Ancestors(target).OfType<ScrollViewer>().FirstOrDefault();
        if (scroller is null) target.BringIntoView();
        else
        {
            var top = target.TransformToAncestor(scroller).Transform(new Point(0, 0)).Y;
            scroller.ScrollToVerticalOffset(Math.Max(0, scroller.VerticalOffset + top - TopGap));
        }

        if (card is not null) Highlight(card);
    }

    /// <summary>Visual parents, falling back to logical ones (collapsed expander content).</summary>
    private static IEnumerable<DependencyObject> Ancestors(DependencyObject start)
    {
        var node = start;
        while (true)
        {
            node = (node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : null)
                   ?? LogicalTreeHelper.GetParent(node);
            if (node is null) yield break;
            yield return node;
        }
    }

    /// <summary>Tints the card in the accent colour and fades back to its own background.</summary>
    private static void Highlight(SettingsCard card)
    {
        var accent = (Application.Current?.TryFindResource("AccentFillColorDefaultBrush") as SolidColorBrush)?.Color
                     ?? Color.FromRgb(0x00, 0x5F, 0xB8);
        var tint = Color.FromArgb(0x30, accent.R, accent.G, accent.B);
        var normal = (card.Background as SolidColorBrush)?.Color ?? Colors.Transparent;

        var brush = new SolidColorBrush(tint);
        card.Background = brush;
        var fade = new ColorAnimation(tint, normal, TimeSpan.FromMilliseconds(900))
        {
            BeginTime = TimeSpan.FromMilliseconds(1400),
        };
        fade.Completed += (_, _) => card.ClearValue(Control.BackgroundProperty);
        brush.BeginAnimation(SolidColorBrush.ColorProperty, fade);
    }
}
