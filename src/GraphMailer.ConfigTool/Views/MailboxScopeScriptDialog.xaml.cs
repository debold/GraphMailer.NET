using System.IO;
using System.Windows;
using System.Windows.Controls;
using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Services;
using Microsoft.Win32;

namespace GraphMailer.ConfigTool.Views;

/// <summary>
/// Shows the Exchange Online PowerShell script that limits the app registration to the sending
/// mailboxes (<see cref="MailboxScopeScriptGenerator"/>), and lets the admin copy or save it.
/// Nothing is executed here.
/// </summary>
public partial class MailboxScopeScriptDialog : ContentDialogWindow
{
    private readonly string _clientId;
    private readonly string _version;

    internal MailboxScopeScriptDialog(string clientId, string version)
    {
        _clientId = clientId;
        _version = version;
        InitializeComponent();
        Regenerate();
    }

    private void ScopeGroup_TextChanged(object sender, TextChangedEventArgs e) => Regenerate();

    private void Regenerate()
    {
        // TextChanged fires during InitializeComponent, before the script box exists.
        if (ScriptBox is null) return;
        ScriptBox.Text = MailboxScopeScriptGenerator.Generate(_clientId, ScopeGroup.Text, _version, DateTime.UtcNow);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ScriptBox.Text);
            ActionStatus.Text = "Copied to clipboard.";
        }
        catch (Exception ex)
        {
            ActionStatus.Text = $"Could not copy: {ex.Message}";
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            FileName = "GraphMailer-Limit-Mailboxes.ps1",
            Filter = "PowerShell script (*.ps1)|*.ps1|All files (*.*)|*.*",
            DefaultExt = ".ps1",
        };

        if (dlg.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllText(dlg.FileName, ScriptBox.Text);
            ActionStatus.Text = $"Saved to {Path.GetFileName(dlg.FileName)}.";
        }
        catch (Exception ex)
        {
            ActionStatus.Text = $"Could not save: {ex.Message}";
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
