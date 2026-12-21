using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// Keeps the accessibility rules of docs/design/configtool-ui.md ("Keyboard and screen readers"):
/// everything that reacts to a click is a control the keyboard can reach, and error texts are
/// announced to screen readers.
/// </summary>
public sealed partial class AccessibilityLintTests
{
    private static string ConfigToolDir([CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "src", "GraphMailer.ConfigTool"));

    private static IEnumerable<string> ViewXaml()
    {
        var dir = ConfigToolDir();
        return Directory.GetFiles(Path.Combine(dir, "Views"), "*.xaml").Append(Path.Combine(dir, "MainWindow.xaml"));
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    [GeneratedRegex("""<(?<tag>[\w:.]+)\b[^>]*\s(?<evt>(Preview)?Mouse(Left|Right)?Button(Up|Down)|MouseDown|MouseUp)="[^"]*"[^>]*>""", RegexOptions.Singleline)]
    private static partial Regex MouseClickHandler();

    // Elements that cannot take keyboard focus: a click handler on them is a mouse-only button.
    private static readonly HashSet<string> NonControls =
    [
        "Border", "TextBlock", "Grid", "StackPanel", "DockPanel", "WrapPanel", "Canvas",
        "Image", "Path", "Ellipse", "Rectangle", "Run", "Viewbox", "ContentPresenter",
    ];

    [Fact]
    public void Clickable_things_are_controls_the_keyboard_can_reach()
    {
        var found = new List<string>();
        foreach (var file in ViewXaml())
        {
            var text = File.ReadAllText(file);
            foreach (Match m in MouseClickHandler().Matches(text))
                if (NonControls.Contains(m.Groups["tag"].Value))
                    found.Add($"{Path.GetFileName(file)}:{LineOf(text, m.Index)} <{m.Groups["tag"].Value} {m.Groups["evt"].Value}=…>");
        }
        found.Should().BeEmpty("a clickable badge or text is wrapped in a Button (Style Button.Bare) with a Click handler, so Tab, Enter and screen readers reach it");
    }

    [Fact]
    public void Field_errors_are_announced()
    {
        var components = File.ReadAllText(Path.Combine(ConfigToolDir(), "Themes", "Components.xaml"));
        var start = components.IndexOf("x:Key=\"Text.FieldError\"", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        var end = components.IndexOf("</Style>", start, StringComparison.Ordinal);
        components[start..end].Should().Contain("AutomationProperties.LiveSetting",
            "a validation message that appears next to a field must reach a screen reader");
    }

    [Fact]
    public void The_app_registers_automatic_screen_reader_names()
    {
        File.ReadAllText(Path.Combine(ConfigToolDir(), "App.xaml.cs"))
            .Should().Contain("AccessibleNames.Register()");
    }

    [Theory]
    [InlineData("2, Recommendations", "Recommendations, 2")]
    [InlineData("Status", "Status")]
    [InlineData("1, Mail reception", "Mail reception, 1")]
    [InlineData("Listeners, 3 open", "Listeners, 3 open")]
    public void Count_badges_are_read_after_the_label(string visible, string expected)
        => GraphMailer.ConfigTool.Helpers.AccessibleNames.CountLast(visible).Should().Be(expected);

    [Theory]
    [InlineData("\uE894", true)]
    [InlineData(" \uE711 ", true)]
    [InlineData("Help", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Icon_glyphs_are_not_names(string? text, bool expected)
        => GraphMailer.ConfigTool.Helpers.AccessibleNames.IsGlyph(text).Should().Be(expected);
}
