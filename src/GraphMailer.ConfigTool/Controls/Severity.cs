namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// The one severity scale of the app, shared by <see cref="InfoBar"/> and <see cref="StatusBadge"/>
/// (WinUI: InfoBarSeverity / InfoBadge styles). Colours per value live in Themes/Components.xaml.
/// </summary>
public enum Severity
{
    Neutral,
    Informational,
    Success,
    Warning,
    Critical,
}
