using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// The one search field of the app (WinUI AutoSuggestBox look): a text box with a magnifier at
/// its right edge and, while it holds text, a clear button left of it. Esc clears it too.
/// <see cref="TextChanged"/> fires on every change. Template: Components.xaml
/// (docs/design/configtool-ui.md, Search field).
/// </summary>
[TemplatePart(Name = "PART_TextBox", Type = typeof(TextBox))]
[TemplatePart(Name = "PART_Clear", Type = typeof(ButtonBase))]
public class SearchField : Control
{
    static SearchField()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(SearchField),
            new FrameworkPropertyMetadata(typeof(SearchField)));
        IsTabStopProperty.OverrideMetadata(typeof(SearchField), new FrameworkPropertyMetadata(false));
    }

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(SearchField),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextChanged));

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(SearchField), new FrameworkPropertyMetadata("Search"));

    private static readonly DependencyPropertyKey HasTextPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(HasText), typeof(bool), typeof(SearchField), new FrameworkPropertyMetadata(false));
    public static readonly DependencyProperty HasTextProperty = HasTextPropertyKey.DependencyProperty;

    public static readonly RoutedEvent TextChangedEvent = EventManager.RegisterRoutedEvent(
        nameof(TextChanged), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SearchField));

    private TextBox? _box;
    private ButtonBase? _clear;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value ?? "");
    }

    public string? Placeholder
    {
        get => (string?)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    /// <summary>True while the field holds text: shows the clear button.</summary>
    public bool HasText => (bool)GetValue(HasTextProperty);

    public event RoutedEventHandler TextChanged
    {
        add => AddHandler(TextChangedEvent, value);
        remove => RemoveHandler(TextChangedEvent, value);
    }

    public override void OnApplyTemplate()
    {
        if (_box is not null) _box.TextChanged -= Box_TextChanged;
        if (_clear is not null) _clear.Click -= Clear_Click;
        base.OnApplyTemplate();
        _box = GetTemplateChild("PART_TextBox") as TextBox;
        _clear = GetTemplateChild("PART_Clear") as ButtonBase;
        if (_box is not null)
        {
            _box.Text = Text;
            _box.TextChanged += Box_TextChanged;
        }
        if (_clear is not null) _clear.Click += Clear_Click;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (ReferenceEquals(e.NewFocus, this)) FocusInput();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && HasText)
        {
            Clear();
            e.Handled = true;
        }
    }

    /// <summary>Empties the field and puts the caret into it.</summary>
    public void Clear()
    {
        Text = "";
        FocusInput();
    }

    /// <summary>Moves the keyboard focus into the text box, caret at the end.</summary>
    public void FocusInput()
    {
        if (_box is null) return;
        _box.Focus();
        _box.CaretIndex = _box.Text.Length;
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var field = (SearchField)d;
        var text = (string)e.NewValue ?? "";
        field.SetValue(HasTextPropertyKey, text.Length > 0);
        if (field._box is not null && field._box.Text != text) field._box.Text = text;
        field.RaiseEvent(new RoutedEventArgs(TextChangedEvent, field));
    }

    private void Box_TextChanged(object sender, TextChangedEventArgs e)
    {
        e.Handled = true;   // the field raises its own TextChanged
        if (Text != _box!.Text) Text = _box.Text;
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => Clear();
}
