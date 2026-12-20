using System.Windows;
using GraphMailer.ConfigTool.Views;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Drop-in replacement for <see cref="MessageBox.Show(string, string, MessageBoxButton, MessageBoxImage)"/>
/// that shows <see cref="MessageDialog"/>, so messages use the app's look instead of the
/// system box. Falls back to the system box if the app's resources are not available
/// (e.g. a crash during start-up), so an error can always be reported.
/// </summary>
internal static class AppMessage
{
    internal static MessageBoxResult Show(string message, string caption = "",
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None,
        MessageBoxResult defaultResult = MessageBoxResult.None, MessageLabels? labels = null)
        => Show(null, message, caption, buttons, image, defaultResult, labels);

    internal static MessageBoxResult Show(Window? owner, string message, string caption = "",
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None,
        MessageBoxResult defaultResult = MessageBoxResult.None, MessageLabels? labels = null)
    {
        MessageDialog dialog;
        try
        {
            dialog = Create(owner, message, caption, buttons, image, defaultResult, labels);
        }
        catch (Exception)
        {
            return owner is null
                ? MessageBox.Show(message, caption, buttons, image, defaultResult)
                : MessageBox.Show(owner, message, caption, buttons, image, defaultResult);
        }

        dialog.ShowDialog();
        return dialog.Result;
    }

    /// <summary>Builds the dialog without showing it (also used by the screenshot tool).</summary>
    internal static MessageDialog Create(Window? owner, string message, string caption,
        MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult = MessageBoxResult.None,
        MessageLabels? labels = null)
    {
        var dialog = new MessageDialog(message, caption, buttons, image, defaultResult, labels);
        owner ??= Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                  ?? Application.Current?.MainWindow;
        if (owner is not null && owner != dialog && owner.IsVisible)
            dialog.Owner = owner;
        else
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dialog;
    }
}

/// <summary>
/// Button texts for a question, so the buttons repeat the verb of the question ("Discard" /
/// "Cancel") instead of "Yes" / "No". A text left out keeps the standard one. The results stay
/// those of the button set: <paramref name="Yes"/> also names the OK button.
/// </summary>
internal sealed record MessageLabels(string? Yes = null, string? No = null, string? Cancel = null);
