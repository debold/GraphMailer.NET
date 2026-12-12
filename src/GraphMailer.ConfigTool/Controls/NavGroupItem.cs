using System.Windows;
using System.Windows.Controls.Primitives;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// A navigation entry that groups sub-pages, like a NavigationViewItem with MenuItems:
/// clicking it opens or closes the group (<see cref="ToggleButton.IsChecked"/>), and while the
/// group is closed and one of its sub-pages is open it shows the selection bar itself
/// (<see cref="IsChildSelected"/>), so the open page is never hidden from the pane.
/// Template: implicit style in Themes/Components.xaml.
/// </summary>
public class NavGroupItem : ToggleButton
{
    static NavGroupItem() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(NavGroupItem), new FrameworkPropertyMetadata(typeof(NavGroupItem)));

    public static readonly DependencyProperty IsChildSelectedProperty = DependencyProperty.Register(
        nameof(IsChildSelected), typeof(bool), typeof(NavGroupItem), new FrameworkPropertyMetadata(false));

    /// <summary>True while the open page is one of this group's sub-pages.</summary>
    public bool IsChildSelected
    {
        get => (bool)GetValue(IsChildSelectedProperty);
        set => SetValue(IsChildSelectedProperty, value);
    }
}
