using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;

namespace GraphMailer.ConfigTool.Views;

/// <summary>
/// The app's message dialog. Create it through <see cref="Helpers.AppMessage"/>, which takes the
/// same arguments as <see cref="MessageBox.Show(string, string, MessageBoxButton, MessageBoxImage)"/>.
/// </summary>
public partial class MessageDialog : Window
{
    private MessageBoxResult _result;
    private readonly MessageBoxResult _cancelResult;

    internal MessageDialog(string message, string caption, MessageBoxButton buttons, MessageBoxImage image,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        InitializeComponent();

        HeadingText.Text = caption;
        HeadingText.Visibility = string.IsNullOrWhiteSpace(caption) ? Visibility.Collapsed : Visibility.Visible;
        MessageText.Text = message;

        var (iconKey, brushKey) = image switch
        {
            MessageBoxImage.Error => ("Icon.Error", "SystemFillColorCriticalBrush"),
            MessageBoxImage.Warning => ("Icon.Warning", "SystemFillColorCautionBrush"),
            MessageBoxImage.Information => ("Icon.Info", "AccentTextFillColorPrimaryBrush"),
            MessageBoxImage.Question => ("Icon.Help", "AccentTextFillColorPrimaryBrush"),
            _ => (null, null),
        };
        if (iconKey is not null)
        {
            IconGlyph.SetResourceReference(Path.DataProperty, iconKey);
            IconGlyph.SetResourceReference(Shape.FillProperty, brushKey);
            IconGlyph.Visibility = Visibility.Visible;
        }

        // Button order and the Esc result follow the Windows message box.
        (string Label, MessageBoxResult Result)[] set = buttons switch
        {
            MessageBoxButton.OKCancel => [("OK", MessageBoxResult.OK), ("Cancel", MessageBoxResult.Cancel)],
            MessageBoxButton.YesNo => [("Yes", MessageBoxResult.Yes), ("No", MessageBoxResult.No)],
            MessageBoxButton.YesNoCancel => [("Yes", MessageBoxResult.Yes), ("No", MessageBoxResult.No), ("Cancel", MessageBoxResult.Cancel)],
            _ => [("OK", MessageBoxResult.OK)],
        };
        _cancelResult = buttons switch
        {
            MessageBoxButton.YesNo => MessageBoxResult.No,
            MessageBoxButton.OK => MessageBoxResult.OK,
            _ => MessageBoxResult.Cancel,
        };
        _result = _cancelResult;

        // The default button (Enter) is the accent one: the first, unless the caller names another.
        var defaultIndex = Math.Max(0, Array.FindIndex(set, b => b.Result == defaultResult));
        for (int i = 0; i < set.Length; i++)
        {
            var (label, result) = set[i];
            var isDefault = i == defaultIndex;
            var button = new Button
            {
                Content = label,
                IsDefault = isDefault,
                Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
            };
            button.SetResourceReference(StyleProperty, isDefault ? "Button.Primary" : "Button.Secondary");
            if (isDefault) Loaded += (_, _) => button.Focus();
            button.Click += (_, _) => { _result = result; DialogResult = true; };
            ButtonPanel.Children.Add(button);
        }

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            _result = _cancelResult;
            Close();
            e.Handled = true;
        };
    }

    internal MessageBoxResult Result => _result;
}
