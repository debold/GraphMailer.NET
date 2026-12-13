using System.Windows;
using System.Windows.Controls;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// Small pill with a short status text ("Running", "Up to date", "Error"). The colours follow
/// <see cref="Severity"/>; the template is the implicit style in Themes/Components.xaml.
/// </summary>
public class StatusBadge : Control
{
    static StatusBadge() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(StatusBadge), new FrameworkPropertyMetadata(typeof(StatusBadge)));

    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
        nameof(Severity), typeof(Severity), typeof(StatusBadge), new FrameworkPropertyMetadata(Severity.Neutral));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(StatusBadge), new FrameworkPropertyMetadata(string.Empty));

    public Severity Severity
    {
        get => (Severity)GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}
