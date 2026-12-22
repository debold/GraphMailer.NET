using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.ConfigTool;

/// <summary>Main window: keyboard regions, shortcuts and the navigation pane's Tab stop.</summary>
public partial class MainWindow
{
    // ── Keyboard ─────────────────────────────────────────────────────────────
    // The window has four regions in reading order: title bar (search), navigation pane, page,
    // save bar. Tab enters the navigation pane once, at the open page's entry; the arrow keys
    // move inside it. F6 / Shift+F6 jump between the regions (as in Explorer), Ctrl+S saves,
    // Ctrl+F goes to the settings search, Alt+Left goes back.

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.S when mods == ModifierKeys.Control:
                if (SaveBar.IsVisible && SaveButton.IsVisible && SaveButton.IsEnabled)
                    Save_Click(SaveButton, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.F when mods == ModifierKeys.Control:
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                break;
            case Key.Left when mods == ModifierKeys.Alt:
                if (BackButton.IsEnabled)
                {
                    Back_Click(BackButton, new RoutedEventArgs());
                    FocusPageWhenShown();
                }
                e.Handled = true;
                break;
            case Key.F5 when mods == ModifierKeys.None:
                // The page's own "Refresh" button (Logs, IP filtering, Malware scan, …), if it has one.
                if (PageHost.Content is DependencyObject page
                    && VisualTreeWalk.Descendants<AppBarButton>(page).FirstOrDefault(b => b.Label == "Refresh" && b.IsVisible && b.IsEnabled) is { } refresh)
                    refresh.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, refresh));
                e.Handled = true;
                break;
            case Key.F6 when mods is ModifierKeys.None or ModifierKeys.Shift:
                FocusNextRegion(backwards: mods == ModifierKeys.Shift);
                e.Handled = true;
                break;
        }
    }

    private void FocusNextRegion(bool backwards)
    {
        var regions = new List<(UIElement Region, Func<bool> Enter)>
        {
            (SearchBox, () => SearchBox.Focus()),
            (NavPane, () => CurrentNavEntry()?.Focus() == true),
            (PageHost, () => PageHost.Content is UIElement page && page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))),
            (SaveBar, () => SaveBar.IsVisible && SaveBar.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))),
        };
        var count = regions.Count;
        var current = regions.FindIndex(r => r.Region.IsKeyboardFocusWithin);
        var start = current >= 0 ? current : backwards ? 0 : -1;
        for (var step = 1; step <= count; step++)
        {
            var next = ((start + (backwards ? -step : step)) % count + count) % count;
            if (regions[next].Enter()) return;
        }
    }

    /// <summary>The navigation entry of the open page (or the first entry).</summary>
    private ButtonBase? CurrentNavEntry()
        => NavEntries().FirstOrDefault(b => b is RadioButton { IsChecked: true }) ?? NavEntries().FirstOrDefault();

    /// <summary>Visible, enabled entries of the navigation pane, top to bottom.</summary>
    private IEnumerable<ButtonBase> NavEntries()
        => VisualTreeWalk.Descendants<ButtonBase>(NavPane).Where(b => b.IsVisible && b.IsEnabled && b.Focusable);

    /// <summary>
    /// Inside the navigation pane: Up/Down move between entries (the pane scrolls along), Home/End
    /// jump to the first/last, Enter opens the entry like Space. The scroll viewer would otherwise
    /// take the arrow keys for scrolling.
    /// </summary>
    private void NavPane_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is not ButtonBase focused || Keyboard.Modifiers != ModifierKeys.None) return;
        var entries = NavEntries().ToList();
        var index = entries.IndexOf(focused);
        if (index < 0) return;
        ButtonBase? target = e.Key switch
        {
            Key.Down => entries[Math.Min(index + 1, entries.Count - 1)],
            Key.Up => entries[Math.Max(index - 1, 0)],
            Key.Home => entries[0],
            Key.End => entries[^1],
            _ => null,
        };
        if (target is not null)
        {
            target.Focus();
            target.BringIntoView();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            // A group entry toggles in ToggleButton.OnClick, which a raised Click event skips:
            // toggle it here, as Space does.
            if (focused is ToggleButton { } toggle and not RadioButton)
                toggle.IsChecked = toggle.IsChecked != true;
            focused.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, focused));
            e.Handled = true;
        }
    }

    /// <summary>After Back the old focus target is gone: put the focus on the page that is shown now.</summary>
    private void FocusPageWhenShown()
        => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (PageHost.Content is UIElement page && !page.IsKeyboardFocusWithin)
                page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        });

    /// <summary>
    /// The navigation pane is one Tab stop ("roving tab stop"): only one entry is a tab stop, the
    /// open page's entry or the one last focused with the arrow keys. Tab into the pane lands
    /// there, the next Tab leaves the pane. KeyboardNavigation "Once" alone does not do this for
    /// the pane's nested scroll area.
    /// </summary>
    private void TrackNavTabStop()
    {
        NavPane.AddHandler(UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.NewFocus is ButtonBase entry && IsInside(entry, NavPane)) SetNavTabStop(entry);
        }));
        // Leaving the pane: the Tab stop goes back to the open page's entry (not About or the
        // brand link that was focused last).
        NavPane.AddHandler(UIElement.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.NewFocus is DependencyObject next && IsInside(next, NavPane)) return;
            if (CurrentNavEntry() is { } current) SetNavTabStop(current);
        }));
        NavPane.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is RadioButton entry) SetNavTabStop(entry);
        }));
        // Group entries expand and collapse: keep exactly one visible tab stop.
        NavPane.LayoutUpdated += (_, _) =>
        {
            if (!NavEntries().Any(b => KeyboardNavigation.GetIsTabStop(b)) && CurrentNavEntry() is { } current)
                SetNavTabStop(current);
        };
        Loaded += (_, _) => { if (CurrentNavEntry() is { } current) SetNavTabStop(current); };
    }

    private void SetNavTabStop(ButtonBase keep)
    {
        foreach (var entry in VisualTreeWalk.Descendants<ButtonBase>(NavPane))
        {
            var isStop = ReferenceEquals(entry, keep);
            if (KeyboardNavigation.GetIsTabStop(entry) != isStop) KeyboardNavigation.SetIsTabStop(entry, isStop);
        }
    }

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (DependencyObject? d = element; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (ReferenceEquals(d, container)) return true;
        return false;
    }
}
