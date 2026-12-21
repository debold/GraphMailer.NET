using System.Reflection;
using GraphMailer.ConfigTool;
using GraphMailer.ConfigTool.Views;
using GraphMailer.Service.Infrastructure.Config;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The main window loads, checks and saves every settings page through <see cref="ISettingsPage"/>.
/// A page that edits the configuration without implementing it would never be saved.
/// </summary>
public sealed class SettingsPageTests
{
    private static readonly Type[] Views = [.. typeof(ISettingsPage).Assembly.GetTypes()
        .Where(t => t.Namespace == typeof(ISettingsPage).Namespace && t.IsClass)];

    private static bool HasMethod(Type t, string name)
        => t.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
            [typeof(ConfigDocument)]) is not null;

    [Fact]
    public void Every_view_that_loads_and_collects_the_config_is_a_settings_page()
    {
        Views.Where(t => HasMethod(t, "LoadFrom") && HasMethod(t, "CollectTo"))
            .Where(t => !typeof(ISettingsPage).IsAssignableFrom(t))
            .Select(t => t.Name)
            .Should().BeEmpty();
    }

    [Fact]
    public void The_main_window_holds_every_settings_page()
    {
        var pageTypes = Views.Where(typeof(ISettingsPage).IsAssignableFrom).ToList();
        var fieldTypes = typeof(MainWindow).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Select(f => f.FieldType).ToHashSet();

        pageTypes.Should().HaveCount(10);
        pageTypes.Where(t => !fieldTypes.Contains(t)).Select(t => t.Name).Should().BeEmpty();
    }
}
