using System.Windows;
using System.Windows.Media;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>Walks the visual tree below or above an element.</summary>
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

    /// <summary>The nearest element of type <typeparamref name="T"/> at or above <paramref name="start"/>.</summary>
    internal static T? Ancestor<T>(DependencyObject? start) where T : DependencyObject
    {
        for (var node = start; node is not null;
             node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is T match) return match;
        return null;
    }
}
