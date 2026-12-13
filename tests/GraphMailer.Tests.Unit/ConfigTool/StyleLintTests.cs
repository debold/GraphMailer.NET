using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The ConfigTool takes its whole look from Themes/*.xaml (docs/design/configtool-ui.md: no inline
/// styles, no own colours). Views and the main window may place things (Margin, Width, Grid
/// rows), but colours, fonts, corners, borders and padding come from a style, and code-behind
/// uses theme resources instead of colour literals. This test keeps it that way.
/// </summary>
public sealed partial class StyleLintTests
{
    private static string ConfigToolDir([CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "src", "GraphMailer.ConfigTool"));

    private static IEnumerable<string> ViewXaml()
    {
        var dir = ConfigToolDir();
        return Directory.GetFiles(Path.Combine(dir, "Views"), "*.xaml").Append(Path.Combine(dir, "MainWindow.xaml"));
    }

    private static IEnumerable<string> CodeFiles()
    {
        var dir = ConfigToolDir();
        return Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    [GeneratedRegex("""<(?<tag>[\w:.]+)\b[^>]*>""", RegexOptions.Singleline)]
    private static partial Regex Tag();

    [GeneratedRegex("""\s(?<attr>Foreground|Background|BorderBrush|Fill|Stroke|FontSize|FontWeight|FontFamily|FontStyle|CornerRadius|BorderThickness|Padding|Opacity)="(?<value>[^"{][^"]*)"(?=[\s/>])""")]
    private static partial Regex LiteralLookAttribute();

    [Fact]
    public void Views_take_colours_fonts_and_shapes_from_styles()
    {
        var found = new List<string>();
        foreach (var file in ViewXaml())
        {
            var text = File.ReadAllText(file);
            foreach (Match tag in Tag().Matches(text))
            {
                // WindowChrome is window behaviour, not look.
                if (tag.Groups["tag"].Value == "WindowChrome") continue;
                foreach (Match a in LiteralLookAttribute().Matches(tag.Value))
                    found.Add($"{Path.GetFileName(file)}:{LineOf(text, tag.Index)} {a.Groups["attr"].Value}=\"{a.Groups["value"].Value}\"");
            }
        }
        found.Should().BeEmpty("colours, fonts, corners, borders and padding belong in a style in Themes/*.xaml");
    }

    [GeneratedRegex("""Color\.FromRgb\s*\(|Color\.FromArgb\s*\(\s*\d+\s*,\s*\d+\s*,\s*\d+\s*,\s*\d+\s*\)|"#[0-9A-Fa-f]{6,8}"|Brushes\.(?!Transparent\b)[A-Z]\w*|Colors\.(?!Transparent\b)[A-Z]\w*|FontSize\s*=\s*\d""")]
    private static partial Regex LiteralLookInCode();

    [Fact]
    public void Code_uses_theme_resources_instead_of_literal_colours_and_font_sizes()
    {
        var found = new List<string>();
        foreach (var file in CodeFiles())
        {
            var text = File.ReadAllText(file);
            foreach (Match m in LiteralLookInCode().Matches(text))
            {
                var lineStart = text.LastIndexOf('\n', m.Index) + 1;
                if (text.AsSpan(lineStart, m.Index - lineStart).TrimStart().StartsWith("//")) continue;
                found.Add($"{Path.GetRelativePath(ConfigToolDir(), file)}:{LineOf(text, m.Index)} {m.Value}");
            }
        }
        found.Should().BeEmpty("colours and font sizes come from the Fluent theme or a style (FindResource / SetResourceReference)");
    }

    [Fact]
    public void The_legacy_dictionary_stays_gone()
        => File.Exists(Path.Combine(ConfigToolDir(), "Themes", "Legacy.xaml")).Should().BeFalse();

    [GeneratedRegex("""x:Key="(?<key>[^"]+)"[^>]*>""")]
    private static partial Regex ResourceKey();

    [GeneratedRegex("""\{StaticResource (?<key>[^}\s]+)\}""")]
    private static partial Regex StaticReference();

    /// <summary>
    /// A StaticResource inside a theme dictionary only sees keys defined above it (and in the
    /// dictionaries merged before it). A reference to a key further down fails when the style is
    /// first used, which breaks every window, so it is caught here instead.
    /// </summary>
    [Fact]
    public void Theme_resources_are_defined_before_they_are_used()
    {
        var found = new List<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(ConfigToolDir(), "Themes"), "*.xaml"))
        {
            // Comments blanked out (line breaks kept): usage examples in them are not references.
            var text = Regex.Replace(File.ReadAllText(file), "<!--.*?-->",
                c => Regex.Replace(c.Value, "[^\n]", " "), RegexOptions.Singleline);
            var definedAt = new Dictionary<string, int>();
            foreach (Match k in ResourceKey().Matches(text))
                definedAt.TryAdd(k.Groups["key"].Value, k.Index);
            foreach (Match r in StaticReference().Matches(text))
                if (definedAt.TryGetValue(r.Groups["key"].Value, out var at) && at > r.Index)
                    found.Add($"{Path.GetFileName(file)}:{LineOf(text, r.Index)} {r.Groups["key"].Value}");
        }
        found.Should().BeEmpty("a StaticResource must come after the key it names");
    }
}
