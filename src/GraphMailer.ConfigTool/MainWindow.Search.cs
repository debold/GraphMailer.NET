using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.ConfigTool;

/// <summary>Main window: the settings search in the title bar.</summary>
public partial class MainWindow
{
    // ── Title-bar search ────────────────────────────────────────────────────
    // Suggestions come from SettingsIndex while typing; choosing one opens its page and, for a
    // setting, scrolls to its card and highlights it (SettingReveal).

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = SearchBox.Text.Trim();
        if (q.Length == 0)
        {
            SearchPopup.IsOpen = false;
            return;
        }
        var hits = SettingsIndex.Search(q);
        SearchResults.ItemsSource = hits;
        SearchResults.SelectedIndex = hits.Count > 0 ? 0 : -1;
        SearchResults.Visibility = hits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchEmpty.Visibility = hits.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        SearchPopup.IsOpen = SearchBox.IsKeyboardFocusWithin;
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var count = SearchResults.Items.Count;
        switch (e.Key)
        {
            case Key.Down when SearchPopup.IsOpen && count > 0:
                SearchResults.SelectedIndex = (SearchResults.SelectedIndex + 1) % count;
                e.Handled = true;
                break;
            case Key.Up when SearchPopup.IsOpen && count > 0:
                SearchResults.SelectedIndex = (SearchResults.SelectedIndex - 1 + count) % count;
                e.Handled = true;
                break;
            case Key.Enter:
                if (SearchResults.SelectedItem is SettingEntry entry) OpenSearchResult(entry);
                e.Handled = true;
                break;
            case Key.Escape when SearchPopup.IsOpen:
                SearchPopup.IsOpen = false;
                e.Handled = true;
                break;
            case Key.Escape:
                SearchBox.Clear();
                e.Handled = true;
                break;
        }
    }

    private void SearchBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // A click on a suggestion does not take the focus (the list is not focusable), so this
        // only closes the flyout when the user moves on to something else.
        SearchPopup.IsOpen = false;
    }

    private void SearchResults_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(SearchResults, source) is ListBoxItem { DataContext: SettingEntry entry })
            OpenSearchResult(entry);
    }

    private void OpenSearchResult(SettingEntry entry)
    {
        SearchPopup.IsOpen = false;
        if (FindName(entry.NavItem) is not ButtonBase navItem)
        {
            ConfigToolLog.Info("Search", $"Search entry {entry.Title} has no sidebar entry {entry.NavItem}");
            return;
        }
        navItem.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, navItem));

        if (entry.Anchor is { } anchor && PageHost.Content is FrameworkElement page)
            Dispatcher.InvokeAsync(() => SettingReveal.Reveal(page, anchor), DispatcherPriority.Loaded);
    }
}
