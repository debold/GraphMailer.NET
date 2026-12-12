using System.Windows;
using System.Windows.Media;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>Walks the visual tree below an element.</summary>
internal static class VisualTreeWalk
{
    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
