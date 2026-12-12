using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// A command in a command bar, like the WinUI AppBarButton: icon and label, no frame until
/// the pointer is over it. With <see cref="SelectionTarget"/> set the button acts on the
/// selected row of that list and is only enabled while a row is selected (Edit, Remove).
/// Template: implicit style in Themes/Components.xaml.
/// </summary>
public class AppBarButton : Button
{
    static AppBarButton() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(AppBarButton), new FrameworkPropertyMetadata(typeof(AppBarButton)));

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(Geometry), typeof(AppBarButton), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(AppBarButton), new FrameworkPropertyMetadata(""));

    public static readonly DependencyProperty SelectionTargetProperty = DependencyProperty.Register(
        nameof(SelectionTarget), typeof(Selector), typeof(AppBarButton),
        new FrameworkPropertyMetadata(null, OnSelectionTargetChanged));

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>The list whose selected row this command acts on; null for list-independent commands.</summary>
    public Selector? SelectionTarget
    {
        get => (Selector?)GetValue(SelectionTargetProperty);
        set => SetValue(SelectionTargetProperty, value);
    }

    private static void OnSelectionTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var button = (AppBarButton)d;
        if (e.OldValue is Selector old) old.SelectionChanged -= button.TargetSelectionChanged;
        if (e.NewValue is Selector target) target.SelectionChanged += button.TargetSelectionChanged;
        button.UpdateEnabled();
    }

    private void TargetSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateEnabled();

    private void UpdateEnabled()
    {
        if (SelectionTarget is { } target) IsEnabled = target.SelectedItem is not null;
    }
}
