using System.Windows;
using System.Windows.Controls;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// A small (i) button that opens a TeachingTip-like popup with a title and the explanation
/// (<see cref="ContentControl.Content"/>). Long explanations live here instead of on the page,
/// which keeps a one-line description (docs/design/configtool-ui.md, TeachingTip).
/// The popup closes with its X, Escape or a click elsewhere. Template: Components.xaml.
/// </summary>
public class InfoTip : ContentControl
{
    static InfoTip() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(InfoTip), new FrameworkPropertyMetadata(typeof(InfoTip)));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(InfoTip), new FrameworkPropertyMetadata(""));

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen), typeof(bool), typeof(InfoTip),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Close") is Button close) close.Click += (_, _) => IsOpen = false;
    }
}
