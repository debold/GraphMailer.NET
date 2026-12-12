using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Attached behavior for numeric-only TextBox fields.
/// Usage in XAML:
///   xmlns:h="clr-namespace:GraphMailer.ConfigTool.Helpers"
///   &lt;TextBox h:NumericField.Min="1" .../>
///   &lt;TextBox h:NumericField.Min="1" h:NumericField.Max="100" .../>
///
/// When focus leaves a field whose current value is invalid the text is
/// automatically reverted to the last accepted valid value.
///
/// Like the WinUI NumberBox the value also steps by one with the arrow keys, the mouse wheel
/// (while the field has focus) and the spin buttons of the NumberBox style (Controls.xaml),
/// which raise <see cref="StepUp"/> and <see cref="StepDown"/>. Steps stay within Min/Max.
/// </summary>
public static class NumericField
{
    // ── Attached properties ───────────────────────────────────────────────

    public static readonly DependencyProperty MinProperty =
        DependencyProperty.RegisterAttached("Min", typeof(int), typeof(NumericField),
            new PropertyMetadata(int.MinValue, OnMinChanged));

    public static readonly DependencyProperty MaxProperty =
        DependencyProperty.RegisterAttached("Max", typeof(int), typeof(NumericField),
            new PropertyMetadata(int.MaxValue, OnMaxChanged));

    /// <summary>Read-only: true when the current value violates Min/Max.</summary>
    public static readonly DependencyProperty HasErrorProperty =
        DependencyProperty.RegisterAttached("HasError", typeof(bool), typeof(NumericField),
            new PropertyMetadata(false));

    public static int GetMin(DependencyObject d) => (int)d.GetValue(MinProperty);
    public static void SetMin(DependencyObject d, int v) => d.SetValue(MinProperty, v);

    public static int GetMax(DependencyObject d) => (int)d.GetValue(MaxProperty);
    public static void SetMax(DependencyObject d, int v) => d.SetValue(MaxProperty, v);

    public static bool GetHasError(DependencyObject d) => (bool)d.GetValue(HasErrorProperty);
    private static void SetHasError(DependencyObject d, bool v) => d.SetValue(HasErrorProperty, v);

    /// <summary>Raised by the NumberBox spin buttons; the target is the TextBox.</summary>
    public static readonly RoutedCommand StepUp = new(nameof(StepUp), typeof(NumericField));

    /// <summary>Raised by the NumberBox spin buttons; the target is the TextBox.</summary>
    public static readonly RoutedCommand StepDown = new(nameof(StepDown), typeof(NumericField));

    static NumericField()
    {
        CommandManager.RegisterClassCommandBinding(typeof(TextBox),
            new CommandBinding(StepUp, (s, _) => Step((TextBox)s, +1), (s, e) => e.CanExecute = CanStep(s)));
        CommandManager.RegisterClassCommandBinding(typeof(TextBox),
            new CommandBinding(StepDown, (s, _) => Step((TextBox)s, -1), (s, e) => e.CanExecute = CanStep(s)));
    }

    private static bool CanStep(object sender)
        => sender is TextBox { IsEnabled: true, IsReadOnly: false } tb && _attached.Contains(tb);

    /// <summary>Adds <paramref name="delta"/> to the value, clamped to Min/Max.</summary>
    internal static void Step(TextBox tb, int delta)
    {
        var min = GetMin(tb);
        var max = GetMax(tb);
        long value = int.TryParse(tb.Text.Trim(), out var current)
            ? (long)current + delta
            : min == int.MinValue ? 0 : min;
        value = Math.Clamp(value, min, max);
        tb.Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        tb.CaretIndex = tb.Text.Length;
    }

    // ── Last-valid tracking ───────────────────────────────────────────────

    // Weak reference so we don't prevent GC of removed TextBoxes
    private static readonly ConditionalWeakTable<TextBox, StrongBox<string>> _lastValid = new();

    // ── Attachment ────────────────────────────────────────────────────────

    private static readonly HashSet<TextBox> _attached = [];

    private static void OnMinChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox tb) return;
        Attach(tb);
        tb.Loaded += (_, _) => Validate(tb);
    }

    private static void OnMaxChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBox tb && _attached.Contains(tb))
            Validate(tb);
    }

    private static void Attach(TextBox tb)
    {
        if (!_attached.Add(tb)) return;
        tb.PreviewTextInput += OnPreviewTextInput;
        DataObject.AddPastingHandler(tb, OnPasting);
        tb.TextChanged += OnTextChanged;
        tb.LostFocus += OnLostFocus;
        tb.PreviewKeyDown += OnPreviewKeyDown;
        tb.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb || tb.IsReadOnly) return;
        if (e.Key == Key.Up) { Step(tb, +1); e.Handled = true; }
        else if (e.Key == Key.Down) { Step(tb, -1); e.Handled = true; }
    }

    // Only with focus: a page that scrolls under the pointer must not change values on its way.
    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not TextBox { IsKeyboardFocusWithin: true, IsReadOnly: false } tb) return;
        Step(tb, e.Delta > 0 ? +1 : -1);
        e.Handled = true;
    }

    // ── Handlers ──────────────────────────────────────────────────────────

    private static void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        => e.Handled = !e.Text.All(char.IsDigit);

    private static void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetDataPresent(typeof(string)))
        {
            var text = (string)e.DataObject.GetData(typeof(string))!;
            if (!text.All(char.IsDigit)) e.CancelCommand();
        }
        else e.CancelCommand();
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox tb) Validate(tb);
    }

    private static void OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox tb || !GetHasError(tb)) return;
        if (_lastValid.TryGetValue(tb, out var box) && box.Value is not null)
        {
            tb.Text = box.Value;
            tb.CaretIndex = tb.Text.Length;
        }
    }

    // ── Validation ────────────────────────────────────────────────────────

    internal static void Validate(TextBox tb)
    {
        var text = tb.Text.Trim();
        var min = GetMin(tb);
        var max = GetMax(tb);

        bool valid = int.TryParse(text, out var value)
            && (min == int.MinValue || value >= min)
            && (max == int.MaxValue || value <= max);

        if (valid)
            _lastValid.GetOrCreateValue(tb).Value = text;

        SetHasError(tb, !valid);

        var dangerBrush = tb.TryFindResource("DangerBrush") as Brush;
        var normalBrush = tb.TryFindResource("BorderBrush") as Brush;

        if (dangerBrush is not null && normalBrush is not null)
            tb.BorderBrush = valid ? normalBrush : dangerBrush;
    }

    // ── Helper: scan a subtree for any field with HasError = true ─────────

    /// <summary>
    /// Returns true if any descendant TextBox in <paramref name="root"/>
    /// has a NumericField validation error.
    /// </summary>
    public static bool SubtreeHasErrors(DependencyObject root)
    {
        if (GetHasError(root)) return true;

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (SubtreeHasErrors(child)) return true;
        }
        return false;
    }
}
