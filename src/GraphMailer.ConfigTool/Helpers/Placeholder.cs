using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Placeholder text for an empty <see cref="TextBox"/> or <see cref="PasswordBox"/> (WPF has
/// none built in). Every free-text field gets one, with an example where the format matters.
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
        if (d is TextBox text)
        {
            text.TextChanged -= Refresh;
            text.TextChanged += Refresh;
        }
        else if (d is PasswordBox pw)
        {
            pw.PasswordChanged -= Refresh;
            pw.PasswordChanged += Refresh;
        }
        else return;
        var box = (Control)d;
        box.Loaded -= Refresh;
        box.Loaded += Refresh;
        box.IsVisibleChanged -= VisibleChanged;
        box.IsVisibleChanged += VisibleChanged;
        if (box.IsLoaded) Update(box);
    }

    private static void Refresh(object sender, RoutedEventArgs e) => Update((Control)sender);

    private static void VisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        Update((Control)sender);

    private static bool IsEmpty(Control box) => box switch
    {
        TextBox t => string.IsNullOrEmpty(t.Text),
        PasswordBox p => p.Password.Length == 0,
        _ => false,
    };

    private static void Update(Control box)
    {
        var layer = AdornerLayer.GetAdornerLayer(box);
        if (layer is null) return;
        var existing = layer.GetAdorners(box)?.OfType<PlaceholderAdorner>().FirstOrDefault();
        var show = box.IsVisible && IsEmpty(box) && !string.IsNullOrEmpty(GetText(box));
        if (show && existing is null) layer.Add(new PlaceholderAdorner(box));
        else if (!show && existing is not null) layer.Remove(existing);
        else existing?.InvalidateVisual();
    }

    private sealed class PlaceholderAdorner : Adorner
    {
        private readonly Control _box;

        public PlaceholderAdorner(Control box) : base(box)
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
