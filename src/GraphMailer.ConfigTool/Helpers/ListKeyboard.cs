using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using GraphMailer.ConfigTool.Controls;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Keyboard for every list (DataGrid) in the app, matching its command bar:
/// <list type="bullet">
///   <item>Tab leaves the list instead of walking through every cell (arrow keys move inside).</item>
///   <item>Enter runs the list's "Edit" button, Delete its "Remove" button, when they are enabled.</item>
///   <item>Space adds the current row to the selection or takes it out (multi-select lists).</item>
/// </list>
/// The command bar buttons find their list through <see cref="AppBarButton.SelectionTarget"/>.
/// </summary>
internal static class ListKeyboard
{
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(DataGrid), UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnPreviewKeyDown));
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not DataGrid grid || e.Handled) return;
        if (Keyboard.FocusedElement is DependencyObject focused && VisualTreeWalk.Ancestor<DataGridCell>(focused) is { IsEditing: true })
            return;   // an editable cell keeps Tab and Enter for itself
        var mods = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Tab when mods is ModifierKeys.None or ModifierKeys.Shift:
                // Out of the list as a whole; the next Tab stop is the control after it.
                LeaveGrid(grid, mods == ModifierKeys.Shift);
                e.Handled = true;
                break;
            case Key.Enter when mods == ModifierKeys.None:
                e.Handled = Run(grid, "Edit");
                break;
            case Key.Delete when mods == ModifierKeys.None:
                e.Handled = Run(grid, "Remove");
                break;
            case Key.Space when mods == ModifierKeys.None && grid.SelectionMode == DataGridSelectionMode.Extended
                                && Keyboard.FocusedElement is not (TextBoxBase or ButtonBase):
                if (grid.CurrentItem is { } row)
                {
                    if (grid.SelectedItems.Contains(row)) grid.SelectedItems.Remove(row);
                    else grid.SelectedItems.Add(row);
                    e.Handled = true;
                }
                break;
        }
    }

    /// <summary>Clicks the enabled command bar button with <paramref name="label"/> that acts on <paramref name="grid"/>.</summary>
    /// <summary>
    /// Moves the focus to the Tab stop before or after the list. The DataGrid itself would walk
    /// from cell to cell, and a traversal that starts at the grid enters it again; with its own
    /// navigation switched off for the moment, the grid counts as one element and is skipped.
    /// </summary>
    private static void LeaveGrid(DataGrid grid, bool backwards)
    {
        var mode = KeyboardNavigation.GetTabNavigation(grid);
        var isStop = KeyboardNavigation.GetIsTabStop(grid);
        KeyboardNavigation.SetTabNavigation(grid, KeyboardNavigationMode.None);
        KeyboardNavigation.SetIsTabStop(grid, false);
        try
        {
            grid.MoveFocus(new TraversalRequest(backwards ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
        }
        finally
        {
            KeyboardNavigation.SetTabNavigation(grid, mode);
            KeyboardNavigation.SetIsTabStop(grid, isStop);
        }
    }

    /// <summary>
    /// Replaces a list's rows (the 5-second refresh of Logs and Messages) without losing the
    /// keyboard focus: a new ItemsSource throws away the focused cell, and the focus would fall
    /// back to the window, where the arrow keys do nothing.
    /// </summary>
    internal static void ReplaceRows(DataGrid grid, Action replace)
    {
        var hadFocus = grid.IsKeyboardFocusWithin;
        var column = grid.CurrentCell.Column?.DisplayIndex ?? 0;
        replace();
        if (!hadFocus) return;
        grid.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (grid.IsKeyboardFocusWithin || !grid.IsVisible) return;
            var item = grid.SelectedItem ?? (grid.Items.Count > 0 ? grid.Items[0] : null);
            var col = grid.Columns.FirstOrDefault(c => c.DisplayIndex == column && c.Visibility == Visibility.Visible)
                      ?? grid.Columns.FirstOrDefault(c => c.Visibility == Visibility.Visible);
            if (item is null || col is null)
            {
                grid.Focus();
                return;
            }
            grid.CurrentCell = new DataGridCellInfo(item, col);
            grid.ScrollIntoView(item, col);
            grid.UpdateLayout();
            if (col.GetCellContent(item)?.Parent is DataGridCell cell) cell.Focus();
            else grid.Focus();
        });
    }

    private static bool Run(DataGrid grid, string label)
    {
        var button = AppBarButton.For(grid).FirstOrDefault(b => b.Label == label && b.IsEnabled && b.IsVisible);
        if (button is null) return false;
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        return true;
    }
}
