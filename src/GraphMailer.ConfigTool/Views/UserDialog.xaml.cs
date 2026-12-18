using GraphMailer.ConfigTool.Helpers;
using GraphMailer.ConfigTool.Controls;
using System.Windows;
using System.Windows.Controls;

namespace GraphMailer.ConfigTool.Views;

/// <summary>
/// Modal dialog for adding or editing an SMTP user.
/// After ShowDialog() == true, read the Result properties.
/// </summary>
public partial class UserDialog : ContentDialogWindow
{
    private readonly bool _isEdit;

    /// <summary>The user's saved password (a hash), kept when the boxes are left empty; null when there is none.</summary>
    private readonly string? _storedPassword;

    // ── Result ────────────────────────────────────────────────────────────
    public bool ResultEnabled { get; private set; }
    public string ResultUsername { get; private set; } = "";
    public string ResultDisplayName { get; private set; } = "";
    /// <summary>The validated password entered by the user. Empty string when capture mode is active.</summary>
    public string ResultPassword { get; private set; } = "";
    /// <summary>When true, the service will capture the password on the next SMTP AUTH.</summary>
    public bool ResultCaptureNextPassword { get; private set; }
    /// <summary>Parsed, validated list of MAIL FROM restrictions. Empty = no restriction.</summary>
    public List<string> ResultFromRestrictions { get; private set; } = [];

    // ── Construction ──────────────────────────────────────────────────────

    /// <param name="existing">Pass an existing UserRow to pre-fill (edit mode); null for add mode.</param>
    public UserDialog(UserRow? existing = null)
    {
        _isEdit = existing is not null;
        InitializeComponent();

        Title = _isEdit ? "Edit User" : "Add User";

        if (existing is not null)
        {
            EnabledBox.IsChecked = existing.Enabled;
            UsernameBox.Text = existing.Username;
            DisplayNameBox.Text = existing.DisplayName;
            if (existing.CaptureNextPassword)
            {
                CaptureBox.IsChecked = true;
                // PasswordPanel hidden via Capture_Changed
            }
            else if (UserPasswordInput.IsStored(existing.NewPassword))
            {
                // Saved passwords are hashes: there is nothing to show. Empty boxes keep it.
                _storedPassword = existing.NewPassword;
                PasswordBox.Placeholder = "Leave empty to keep the current password";
                ConfirmBox.Placeholder = "Leave empty to keep the current password";
            }
            else
            {
                // Entered in this session and not saved yet.
                PasswordBox.Password = existing.NewPassword ?? "";
                ConfirmBox.Password = existing.NewPassword ?? "";
            }
            FromRestrictionsBox.Text = existing.FromRestrictions is { Count: > 0 }
                ? string.Join(", ", existing.FromRestrictions)
                : "";
        }
        else
        {
            EnabledBox.IsChecked = true;
        }

        Validate();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isEdit)
        {
            // In edit mode position cursor at end of username
            UsernameBox.CaretIndex = UsernameBox.Text.Length;
        }
        UsernameBox.Focus();
    }

    // ── Capture toggle ────────────────────────────────────────────────────

    private void Capture_Changed(object sender, RoutedEventArgs e)
    {
        bool capture = CaptureBox.IsChecked == true;
        PasswordPanel.Visibility = capture ? Visibility.Collapsed : Visibility.Visible;
        CaptureHint.Visibility = capture ? Visibility.Visible : Visibility.Collapsed;
        RunValidation();
    }

    // ── Validation ────────────────────────────────────────────────────────

    private void Validate(object? sender = null,
        System.Windows.Controls.TextChangedEventArgs? e = null)
        => RunValidation();

    private void PasswordBox_Changed(object sender, RoutedEventArgs e)
        => RunValidation();

    private void RunValidation()
    {
        var username = UsernameBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(username))
        { ShowError("Username must not be empty."); return; }

        if (CaptureBox.IsChecked != true)
        {
            var problem = UserPasswordInput.Validate(PasswordBox.Password, ConfirmBox.Password, _storedPassword is not null);
            if (problem is not null)
            { ShowError(problem); return; }
        }

        // Validate FromRestrictions — same rules as address/domain patterns
        var rawRestrictions = FromRestrictionsBox.Text.Trim();
        if (!string.IsNullOrEmpty(rawRestrictions))
        {
            var parts = rawRestrictions.Split(',', System.StringSplitOptions.TrimEntries | System.StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                if (!GraphMailer.ConfigTool.Helpers.AddressPatternValidator.IsValidPattern(part))
                {
                    ShowError($"Invalid MAIL FROM pattern: '{part}'.\nAccepted: user@domain.com or @domain.com");
                    return;
                }
            }
        }

        ClearError();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        OkButton.IsEnabled = false;
    }

    private void ClearError()
    {
        ErrorText.Visibility = Visibility.Collapsed;
        OkButton.IsEnabled = true;
    }

    // ── Commit ────────────────────────────────────────────────────────────

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        ResultEnabled = EnabledBox.IsChecked == true;
        ResultUsername = UsernameBox.Text.Trim();
        ResultDisplayName = DisplayNameBox.Text.Trim();
        ResultCaptureNextPassword = CaptureBox.IsChecked == true;
        ResultPassword = ResultCaptureNextPassword
            ? ""
            : UserPasswordInput.Result(PasswordBox.Password, _storedPassword);
        ResultFromRestrictions = FromRestrictionsBox.Text
            .Split(',', System.StringSplitOptions.TrimEntries | System.StringSplitOptions.RemoveEmptyEntries)
            .ToList();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
        => DialogResult = false;
}
