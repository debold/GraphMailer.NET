using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// One settings row like the Windows Settings app / Community Toolkit SettingsCard: icon,
/// header and a short description on the left, the control (<see cref="ContentControl.Content"/>)
/// on the right. Long explanations do not belong here (they go into a TeachingTip later).
/// When the row is too narrow for header and control side by side (small window), the
/// control moves under the description, as the Toolkit card does (<see cref="IsWrapped"/>).
/// Template: implicit style in Themes/Components.xaml.
/// </summary>
public class SettingsCard : ContentControl
{
    /// <summary>Room the header and description keep before the control wraps (column MinWidth in the template).</summary>
    private const double HeaderMinWidth = 200;
    /// <summary>Icon column (20 px glyph + 16 margin) and the gap before the control.</summary>
    private const double IconWidth = 36, ContentGap = 16;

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

    private static readonly DependencyPropertyKey IsWrappedPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsWrapped), typeof(bool), typeof(SettingsCard), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty IsWrappedProperty = IsWrappedPropertyKey.DependencyProperty;

    /// <summary>True while the control sits under the description because the row is too narrow.</summary>
    public bool IsWrapped => (bool)GetValue(IsWrappedProperty);

    private FrameworkElement? _content;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _content = GetTemplateChild("PART_Content") as FrameworkElement;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (sizeInfo.WidthChanged) UpdateWrap(sizeInfo.NewSize.Width);
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (IsLoaded) UpdateWrap(ActualWidth);
    }

    /// <summary>
    /// Wraps when the control's natural width does not fit next to the header's minimum. The
    /// natural width does not depend on where the control sits, so the decision is stable.
    /// </summary>
    private void UpdateWrap(double width)
    {
        if (_content is null || Content is null || width <= 0) return;
        _content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var natural = _content.DesiredSize.Width - _content.Margin.Left - _content.Margin.Right;
        var room = width - Padding.Left - Padding.Right - BorderThickness.Left - BorderThickness.Right
                   - (Icon is null ? 0 : IconWidth) - HeaderMinWidth - ContentGap;
        if (natural > room != IsWrapped) SetValue(IsWrappedPropertyKey, natural > room);
        // The probe above measured without limits: lay the control out again in its real slot.
        _content.InvalidateMeasure();
    }
}
