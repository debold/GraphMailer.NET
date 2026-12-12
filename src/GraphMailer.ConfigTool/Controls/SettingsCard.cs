using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// One settings row like the Windows Settings app / Community Toolkit SettingsCard: icon,
/// header and a short description on the left, the control (<see cref="ContentControl.Content"/>)
/// on the right. Long explanations do not belong here (they go into a TeachingTip later).
/// Template: implicit style in Themes/Components.xaml.
/// </summary>
public class SettingsCard : ContentControl
{
    static SettingsCard() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(SettingsCard), new FrameworkPropertyMetadata(typeof(SettingsCard)));

    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(object), typeof(SettingsCard), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(object), typeof(SettingsCard), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(Geometry), typeof(SettingsCard), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty IconBrushProperty = DependencyProperty.Register(
        nameof(IconBrush), typeof(Brush), typeof(SettingsCard), new FrameworkPropertyMetadata(null));

    /// <summary>Colour of the icon; null = the normal text colour. Set for a severity glyph.</summary>
    public Brush? IconBrush
    {
        get => (Brush?)GetValue(IconBrushProperty);
        set => SetValue(IconBrushProperty, value);
    }

    public object? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public object? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }
}
