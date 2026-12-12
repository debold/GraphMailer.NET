using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// The one field for secrets (passwords, client secret): a PasswordBox with an eye button at
/// its right edge that shows the text in plain while pressed on. Placeholder shows when empty.
/// Read and write <see cref="Password"/>; <see cref="PasswordChanged"/> fires on every change.
/// Template: Components.xaml (docs/design/configtool-ui.md, Password field).
/// </summary>
[TemplatePart(Name = "PART_PasswordBox", Type = typeof(PasswordBox))]
[TemplatePart(Name = "PART_TextBox", Type = typeof(TextBox))]
public class PasswordField : Control
{
    static PasswordField()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(PasswordField),
            new FrameworkPropertyMetadata(typeof(PasswordField)));
        // Focus goes to the inner box, never to the frame.
        IsTabStopProperty.OverrideMetadata(typeof(PasswordField), new FrameworkPropertyMetadata(false));
    }

    public static readonly DependencyProperty PasswordProperty = DependencyProperty.Register(
        nameof(Password), typeof(string), typeof(PasswordField),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnPasswordChanged));

    public static readonly DependencyProperty IsRevealedProperty = DependencyProperty.Register(
        nameof(IsRevealed), typeof(bool), typeof(PasswordField),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsRevealedChanged));

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(PasswordField), new FrameworkPropertyMetadata(null));

    public static readonly RoutedEvent PasswordChangedEvent = EventManager.RegisterRoutedEvent(
        nameof(PasswordChanged), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(PasswordField));

    private PasswordBox? _box;
    private TextBox? _text;
    private bool _syncing;

    public string Password
    {
        get => (string)GetValue(PasswordProperty);
        set => SetValue(PasswordProperty, value ?? "");
    }

    /// <summary>True while the secret is shown in plain text (the eye button is on).</summary>
    public bool IsRevealed
    {
        get => (bool)GetValue(IsRevealedProperty);
        set => SetValue(IsRevealedProperty, value);
    }

    public string? Placeholder
    {
        get => (string?)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    public event RoutedEventHandler PasswordChanged
    {
        add => AddHandler(PasswordChangedEvent, value);
        remove => RemoveHandler(PasswordChangedEvent, value);
    }

    public override void OnApplyTemplate()
    {
        if (_box is not null) _box.PasswordChanged -= Box_PasswordChanged;
        if (_text is not null) _text.TextChanged -= Text_TextChanged;
        base.OnApplyTemplate();
        _box = GetTemplateChild("PART_PasswordBox") as PasswordBox;
        _text = GetTemplateChild("PART_TextBox") as TextBox;
        Sync();
        if (_box is not null) _box.PasswordChanged += Box_PasswordChanged;
        if (_text is not null) _text.TextChanged += Text_TextChanged;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (ReferenceEquals(e.NewFocus, this)) FocusInput();
    }

    /// <summary>Moves the keyboard focus into whichever box is showing, caret at the end.</summary>
    public void FocusInput()
    {
        if (IsRevealed && _text is not null)
        {
            _text.Focus();
            _text.CaretIndex = _text.Text.Length;
        }
        else _box?.Focus();
    }

    private static void OnPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var field = (PasswordField)d;
        field.Sync();
        field.RaiseEvent(new RoutedEventArgs(PasswordChangedEvent, field));
    }

    private static void OnIsRevealedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var field = (PasswordField)d;
        if (field.IsKeyboardFocusWithin) field.Dispatcher.BeginInvoke(field.FocusInput);
    }

    private void Box_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_syncing) Password = _box!.Password;
    }

    private void Text_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_syncing) Password = _text!.Text;
    }

    private void Sync()
    {
        _syncing = true;
        try
        {
            if (_box is not null && _box.Password != Password) _box.Password = Password;
            if (_text is not null && _text.Text != Password) _text.Text = Password;
        }
        finally { _syncing = false; }
    }
}
