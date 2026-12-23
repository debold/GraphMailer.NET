using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
        EventManager.RegisterClassHandler(typeof(DataGrid), UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus));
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
    /// Keeps the keyboard focus in a list while its rows are replaced (the 5-second refresh of
    /// Logs and Messages): a new ItemsSource throws away the focused cell, and the focus would
    /// fall back to the window, where the arrow keys do nothing. Wrap the whole refresh,
    /// selection restore included: <c>using var keep = ListKeyboard.KeepFocus(grid);</c>
    /// </summary>
    internal static IDisposable KeepFocus(DataGrid grid) => new FocusKeeper(grid);

    private sealed class FocusKeeper(DataGrid grid) : IDisposable
    {
        private readonly bool _hadFocus = grid.IsKeyboardFocusWithin;
        private readonly int _column = grid.CurrentCell.Column?.DisplayIndex ?? 0;

        public void Dispose()
        {
            if (!_hadFocus) return;
            // At this point WPF may still report the old, discarded cell as focused; the focus
            // only falls to the window during the next layout. Lay out now, then check whether
            // the focused cell still belongs to a live row, and again once the refresh settled.
            grid.UpdateLayout();
            Restore();
            grid.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, Restore);
        }

        private void Restore()
        {
            if (!grid.IsVisible || FocusIsLive(grid)) return;
            FocusCell(grid, _column);
        }
    }

    /// <summary>True if the focused element is the grid or sits in a row the grid still shows.</summary>
    private static bool FocusIsLive(DataGrid grid)
    {
        if (Keyboard.FocusedElement is not DependencyObject focused) return false;
        if (ReferenceEquals(focused, grid)) return true;
        if (focused is not Visual visual || !grid.IsAncestorOf(visual)) return false;
        if (VisualTreeWalk.Ancestor<DataGridRow>(focused) is not { } row) return true;   // header, scroll bar
        return ReferenceEquals(grid.ItemContainerGenerator.ContainerFromItem(row.Item), row);
    }

    /// <summary>Focuses the cell of the selected (else first) row in the given column.</summary>
    private static void FocusCell(DataGrid grid, int column)
    {
        var item = grid.SelectedItem ?? (grid.Items.Count > 0 ? grid.Items[0] : null);
        var col = grid.Columns.FirstOrDefault(c => c.DisplayIndex == column && c.Visibility == Visibility.Visible)
                  ?? grid.Columns.Where(c => c.Visibility == Visibility.Visible).OrderBy(c => c.DisplayIndex).FirstOrDefault();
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
    }

    /// <summary>
    /// The list itself is the Tab stop (TabNavigation None in the implicit style, so a refresh
    /// cannot leave a remembered but discarded cell behind that makes Tab skip the list). When
    /// the list gets the focus, it goes on to the current or selected cell.
    /// </summary>
    private static void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not DataGrid grid || !ReferenceEquals(e.NewFocus, grid)) return;
        var column = grid.CurrentCell.Column?.DisplayIndex ?? 0;
        grid.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (ReferenceEquals(Keyboard.FocusedElement, grid)) FocusCell(grid, column);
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
