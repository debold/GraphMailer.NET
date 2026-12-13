using System.Windows;
using System.Windows.Controls;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// The content column of a page (and of the page header): fills the available width up to
/// <see cref="ColumnMaxWidth"/> and stays left-aligned beyond it, like Windows Settings and
/// the WinUI Gallery. Plain MaxWidth would centre the column once the window is wider.
/// Padding and max width come from the implicit style in Themes/Components.xaml.
/// </summary>
public class PageColumn : Decorator
{
    public static readonly DependencyProperty ColumnMaxWidthProperty = DependencyProperty.Register(
        nameof(ColumnMaxWidth), typeof(double), typeof(PageColumn),
        new FrameworkPropertyMetadata(double.PositiveInfinity,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public double ColumnMaxWidth
    {
        get => (double)GetValue(ColumnMaxWidthProperty);
        set => SetValue(ColumnMaxWidthProperty, value);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is null) return default;
        var width = Math.Min(constraint.Width, ColumnMaxWidth);
        Child.Measure(new Size(width, constraint.Height));
        var desired = Child.DesiredSize;
        return new Size(double.IsInfinity(width) ? desired.Width : Math.Max(width, desired.Width), desired.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child?.Arrange(new Rect(0, 0, Math.Min(arrangeSize.Width, ColumnMaxWidth), arrangeSize.Height));
        return arrangeSize;
    }
}
