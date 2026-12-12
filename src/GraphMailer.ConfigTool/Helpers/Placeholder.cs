using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Placeholder text for an empty <see cref="TextBox"/> (WPF has none built in).
/// Usage: <c>&lt;TextBox h:Placeholder.Text="Search settings"/&gt;</c>. Drawn as an adorner in the
/// tertiary text colour, so the Fluent template of the box stays untouched.
/// </summary>
internal static class Placeholder
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(Placeholder), new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        box.Loaded -= Refresh;
        box.TextChanged -= Refresh;
        box.Loaded += Refresh;
        box.TextChanged += Refresh;
        if (box.IsLoaded) Update(box);
    }

    private static void Refresh(object sender, RoutedEventArgs e) => Update((TextBox)sender);

    private static void Update(TextBox box)
    {
        var layer = AdornerLayer.GetAdornerLayer(box);
        if (layer is null) return;
        var existing = layer.GetAdorners(box)?.OfType<PlaceholderAdorner>().FirstOrDefault();
        var show = string.IsNullOrEmpty(box.Text) && !string.IsNullOrEmpty(GetText(box));
        if (show && existing is null) layer.Add(new PlaceholderAdorner(box));
        else if (!show && existing is not null) layer.Remove(existing);
        else existing?.InvalidateVisual();
    }

    private sealed class PlaceholderAdorner : Adorner
    {
        private readonly TextBox _box;

        public PlaceholderAdorner(TextBox box) : base(box)
        {
            _box = box;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var text = GetText(_box);
            if (string.IsNullOrEmpty(text)) return;
            var brush = _box.TryFindResource("TextFillColorTertiaryBrush") as Brush ?? Brushes.Gray;
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, _box.FlowDirection,
                new Typeface(_box.FontFamily, _box.FontStyle, FontWeights.Normal, _box.FontStretch),
                _box.FontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(1, _box.ActualWidth - _box.Padding.Left - _box.Padding.Right - 8),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            // Same inset as the text the box would show (border + padding + caret margin).
            var x = _box.BorderThickness.Left + _box.Padding.Left + 2;
            var y = (_box.ActualHeight - ft.Height) / 2;
            dc.DrawText(ft, new Point(x, y));
        }
    }
}
