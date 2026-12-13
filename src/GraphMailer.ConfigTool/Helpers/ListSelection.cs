using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Selection helpers for the lists (Card.List + DataGrid.InCard): the select-all box in the
/// header of the check column, and the rows a command acts on.
/// </summary>
public static class ListSelection
{
    /// <summary>
    /// Set on the CheckBox in the header of a list's check column: a click selects every row or
    /// none, and the box follows the selection (checked = all, empty = none, filled = some).
    /// </summary>
    public static readonly DependencyProperty SelectsAllProperty = DependencyProperty.RegisterAttached(
        "SelectsAll", typeof(bool), typeof(ListSelection), new PropertyMetadata(false, OnSelectsAllChanged));

    public static bool GetSelectsAll(DependencyObject d) => (bool)d.GetValue(SelectsAllProperty);
    public static void SetSelectsAll(DependencyObject d, bool value) => d.SetValue(SelectsAllProperty, value);

    private static void OnSelectsAllChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not CheckBox box || e.NewValue is not true) return;
        box.IsThreeState = false;   // the user only toggles all/none; "some" is set from code
        box.Click += (_, _) =>
        {
            if (Grid(box) is not { } grid) return;
            if (grid.SelectedItems.Count == grid.Items.Count) grid.UnselectAll();
            else grid.SelectAll();
        };
        box.Loaded += (_, _) =>
        {
            if (Grid(box) is not { } grid) return;
            grid.SelectionChanged -= Sync;
            grid.SelectionChanged += Sync;
            Sync(grid, null);

            void Sync(object? sender, SelectionChangedEventArgs? args)
            {
                var n = grid.SelectedItems.Count;
                box.IsChecked = n == 0 ? false : n == grid.Items.Count ? true : null;
            }
        };
    }

    private static DataGrid? Grid(DependencyObject box) => VisualTreeWalk.Ancestor<DataGrid>(box);

    /// <summary>
    /// The rows a command acts on: the row of a button inside a row (its DataContext), otherwise
    /// every selected row of <paramref name="list"/>.
    /// </summary>
    internal static IReadOnlyList<T> Targets<T>(object sender, Selector list) where T : class
    {
        if (sender is FrameworkElement { DataContext: T row } && sender is not Selector) return [row];
        return list is MultiSelector multi ? [.. multi.SelectedItems.OfType<T>()]
             : list.SelectedItem is T one ? [one] : [];
    }

    /// <summary>The single row an Edit acts on: the button's row, or the only selected row.</summary>
    internal static T? Single<T>(object sender, Selector list) where T : class
        => Targets<T>(sender, list) is [var only] ? only : null;
}
