using System.Windows;
using System.Windows.Controls;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Hides the less important columns of a list when it gets too narrow for them (smallest window
/// 960 × 680), so the stretching columns keep their minimum width instead of breaking text
/// letter by letter. Usage: <c>h:DataGridFit.IsEnabled="True"</c> on the DataGrid and
/// <c>h:DataGridFit.HideBelow="760"</c> on a column: it shows only while the grid is at least that
/// wide. Columns without HideBelow are left alone, so a page can still hide them itself.
/// </summary>
internal static class DataGridFit
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(DataGridFit), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    public static readonly DependencyProperty HideBelowProperty = DependencyProperty.RegisterAttached(
        "HideBelow", typeof(double), typeof(DataGridFit), new PropertyMetadata(0.0));

    public static double GetHideBelow(DependencyObject d) => (double)d.GetValue(HideBelowProperty);
    public static void SetHideBelow(DependencyObject d, double value) => d.SetValue(HideBelowProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid) return;
        grid.SizeChanged -= Grid_SizeChanged;
        if ((bool)e.NewValue) grid.SizeChanged += Grid_SizeChanged;
    }

    private static void Grid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        Apply((DataGrid)sender, e.NewSize.Width);
    }

    /// <summary>Shows or hides every column with a HideBelow width for a grid this wide.</summary>
    internal static void Apply(DataGrid grid, double width)
    {
        foreach (var column in grid.Columns)
        {
            var hideBelow = GetHideBelow(column);
            if (hideBelow <= 0) continue;
            column.Visibility = width >= hideBelow ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
