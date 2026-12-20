using GraphMailer.ConfigTool.Controls;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;

namespace GraphMailer.ConfigTool.Views;

/// <summary>
/// The app's message dialog. Create it through <see cref="Helpers.AppMessage"/>, which takes the
/// same arguments as <see cref="MessageBox.Show(string, string, MessageBoxButton, MessageBoxImage)"/>.
/// </summary>
public partial class MessageDialog : ContentDialogWindow
{
    private MessageBoxResult _result;
    private readonly MessageBoxResult _cancelResult;

    internal MessageDialog(string message, string caption, MessageBoxButton buttons, MessageBoxImage image,
        MessageBoxResult defaultResult = MessageBoxResult.None, Helpers.MessageLabels? labels = null)
    {
        InitializeComponent();

        Title = string.IsNullOrWhiteSpace(caption) ? "GraphMailer" : caption;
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
            MessageBoxButton.OKCancel => [(labels?.Yes ?? "OK", MessageBoxResult.OK), (labels?.Cancel ?? "Cancel", MessageBoxResult.Cancel)],
            MessageBoxButton.YesNo => [(labels?.Yes ?? "Yes", MessageBoxResult.Yes), (labels?.No ?? "No", MessageBoxResult.No)],
            MessageBoxButton.YesNoCancel => [(labels?.Yes ?? "Yes", MessageBoxResult.Yes), (labels?.No ?? "No", MessageBoxResult.No), (labels?.Cancel ?? "Cancel", MessageBoxResult.Cancel)],
            _ => [(labels?.Yes ?? "OK", MessageBoxResult.OK)],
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
            var button = new Button { Content = label, IsDefault = isDefault };
            // the others take the footer's implicit button style (Dialog.Buttons)
            if (isDefault) button.SetResourceReference(StyleProperty, "Dialog.PrimaryButton");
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
