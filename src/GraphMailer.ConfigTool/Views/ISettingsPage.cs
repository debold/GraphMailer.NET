using GraphMailer.Service.Infrastructure.Config;

namespace GraphMailer.ConfigTool.Views;

/// <summary>
/// A page that edits part of <see cref="ConfigDocument"/>. The main window keeps one list of
/// these and loads, checks and collects them in a loop, so a new settings page is added in one
/// place instead of in every save and reload path.
/// </summary>
internal interface ISettingsPage
{
    /// <summary>Shows the values of <paramref name="doc"/>.</summary>
    void LoadFrom(ConfigDocument doc);

    /// <summary>Writes the values on the page into <paramref name="doc"/>.</summary>
    void CollectTo(ConfigDocument doc);

    /// <summary>
    /// The message to show when the page holds input that must not be saved, or null. Checked
    /// for every page, opened or not: the numeric-field highlighting only sees pages in the
    /// visual tree.
    /// </summary>
    string? SaveBlocker => null;
}
