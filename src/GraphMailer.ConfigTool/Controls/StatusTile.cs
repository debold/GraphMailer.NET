using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// Small tile with icon + title on top and a value below, coloured by <see cref="Severity"/>
/// (stripe on the left and the value). Used for the Today numbers and the System health areas
/// on the Status page, so both rows look the same. <see cref="ValueIcon"/> adds a glyph in front
/// of the value (the health state). Template: implicit style in Themes/Components.xaml; the key
/// "StatusTile.State" is the variant with the smaller state text.
/// </summary>
public class StatusTile : Control
{
    static StatusTile() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(StatusTile), new FrameworkPropertyMetadata(typeof(StatusTile)));

    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
        nameof(Severity), typeof(Severity), typeof(StatusTile), new FrameworkPropertyMetadata(Severity.Neutral));

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(Geometry), typeof(StatusTile), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(StatusTile), new FrameworkPropertyMetadata(string.Empty));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(StatusTile), new FrameworkPropertyMetadata("—"));

    /// <summary>Optional short line under the value (Metrics: "max 2.80 s"); hidden while empty.</summary>
    public static readonly DependencyProperty CaptionProperty = DependencyProperty.Register(
        nameof(Caption), typeof(string), typeof(StatusTile), new FrameworkPropertyMetadata(string.Empty));

    public static readonly DependencyProperty ValueIconProperty = DependencyProperty.Register(
        nameof(ValueIcon), typeof(Geometry), typeof(StatusTile), new FrameworkPropertyMetadata(null));

    public Severity Severity
    {
        get => (Severity)GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value ?? string.Empty);
    }

    public Geometry? ValueIcon
    {
        get => (Geometry?)GetValue(ValueIconProperty);
        set => SetValue(ValueIconProperty, value);
    }
}
