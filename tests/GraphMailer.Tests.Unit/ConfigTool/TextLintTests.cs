using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// Keeps the wording rules of docs/design/ui-texts.md alive: one word per concept (glossary) and
/// a maximum length per kind of text, so a new text neither brings back a retired term nor
/// outgrows its place at the smallest window size.
/// </summary>
public sealed partial class TextLintTests
{
    private static string ConfigToolDir([CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "src", "GraphMailer.ConfigTool"));

    private static IEnumerable<string> ViewXaml()
    {
        var dir = ConfigToolDir();
        return Directory.GetFiles(Path.Combine(dir, "Views"), "*.xaml").Append(Path.Combine(dir, "MainWindow.xaml"));
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    [GeneratedRegex("""<(?<tag>[\w:.]+)\b(?<attrs>[^>]*)>""", RegexOptions.Singleline)]
    private static partial Regex Tag();

    [GeneratedRegex("""\s(?<attr>[\w:.]+)="(?<value>[^"{][^"]*)\x22""")]
    private static partial Regex LiteralAttribute();

    [GeneratedRegex("""Style="\{StaticResource (?<style>[\w.]+)\}\x22""")]
    private static partial Regex StyleAttribute();

    [GeneratedRegex(""">(?<text>[^<>{}]*[A-Za-z]{3}[^<>{}]*)<""")]
    private static partial Regex ElementText();

    private static readonly HashSet<string> TextAttributes =
    [
        "Content", "Header", "Text", "Title", "ToolTip", "Description", "Label", "Message", "Caption",
        "h:Placeholder.Text",
    ];

    private sealed record Limit(string Kind, int Max, string Tags, string Attribute, string Styles = ".*");

    /// <summary>First match wins. Lengths are characters of the text as the user reads it.</summary>
    private static readonly Limit[] Limits =
    [
        new("button", 30, "c:AppBarButton", "Label"),
        new("button", 30, "Button|CheckBox", "Content"),
        new("option", 45, "RadioButton|ComboBoxItem", "Content"),
        new("card header", 55, "c:SettingsCard|Expander", "Header"),
        new("card description", 130, "c:SettingsCard", "Description"),
        new("field name", 45, "TextBlock", "Text", @"Text\.FieldLabel"),
        new("heading", 45, "TextBlock", "Text", @"Text\.SectionHeader.*|Text\.CardTitle|Text\.ChartTitle|Text\.PageHeading"),
        new("column header", 22, @"DataGrid\w+Column", "Header"),
        new("tile title", 30, "c:StatusTile", "Title"),
        new("tile caption", 36, "c:StatusTile", "Caption"),
        new("dialog title", 55, "c:ContentDialogWindow|Window", "Title"),
        new("tab", 30, "TabItem", "Header"),
        new("menu item", 36, "MenuItem", "Header"),
        new("placeholder", 48, ".*", "h:Placeholder.Text"),
        new("message title", 60, "c:InfoBar|c:InfoTip", "Title"),
        new("message text", 160, "c:InfoBar", "Message"),
        new("tooltip", 120, ".*", "ToolTip"),
        new("explanation", 220, "TextBlock", "Text",
            @"Text\.FieldHint.*|Text\.Caption|Text\.SectionDescription|Text\.Body|Text\.Secondary|Text\.ListEmpty"),
    ];

    /// <summary>Texts that are knowingly longer; each one is listed in docs/design/ui-texts.md.</summary>
    private static readonly string[] LengthExceptions =
    [
        // Explains which senders the switch lets through; due to become an info popup.
        "Distribution groups, mail-enabled security groups and Microsoft 365 groups are synced",
    ];

    [Fact]
    public void Texts_fit_the_length_of_their_kind()
    {
        var found = new List<string>();
        foreach (var file in ViewXaml())
        {
            var xaml = File.ReadAllText(file);
            foreach (Match tag in Tag().Matches(xaml))
            {
                var name = tag.Groups["tag"].Value;
                var style = StyleAttribute().Match(tag.Value).Groups["style"].Value;
                foreach (Match a in LiteralAttribute().Matches(tag.Groups["attrs"].Value))
                {
                    var text = WebUtility.HtmlDecode(a.Groups["value"].Value);
                    var limit = Limits.FirstOrDefault(l => l.Attribute == a.Groups["attr"].Value
                        && Regex.IsMatch(name, $"^(?:{l.Tags})$") && Regex.IsMatch(style, $"^(?:{l.Styles})$"));
                    if (limit is null || text.Length <= limit.Max) continue;
                    if (LengthExceptions.Any(x => text.StartsWith(x, StringComparison.Ordinal))) continue;
                    found.Add($"{Path.GetFileName(file)}:{LineOf(xaml, tag.Index)} {limit.Kind} has {text.Length} of {limit.Max} characters: {text}");
                }
            }
        }
        found.Should().BeEmpty("every text must fit its place at the smallest window size (docs/design/ui-texts.md)");
    }

    /// <summary>Retired wording and what to write instead.</summary>
    private static readonly (Regex Term, string Instead)[] Retired =
    [
        (new(@"\b(white|black)list", RegexOptions.IgnoreCase), "allowed / blocked"),
        (new(@"\bConfig ?Tool\b"), "Configuration Tool"),
        (new(@"\bmails\b", RegexOptions.IgnoreCase), "messages"),
        (new(@"\be-mail", RegexOptions.IgnoreCase), "email"),
        (new(@"\bNDRs?\b"), "non-delivery report"),
        (new(@"\bthis (machine|computer)\b", RegexOptions.IgnoreCase), "this server"),
        (new(@"\blog ?in\b", RegexOptions.IgnoreCase), "sign in / sign-in"),
        (new(@"\(s\)"), "a real singular and plural (Plural.Of)"),
        (new(@"\bplease\b", RegexOptions.IgnoreCase), "nothing"),
        (new(@"\bsuccessfully\b", RegexOptions.IgnoreCase), "nothing"),
        (new(@"\b(e\.g|i\.e)\."), "for example / that is"),
        (new(@"\.\.\."), "the single character …"),
        (new(@"\s[—–]\s"), "a period, colon or comma"),
        (new("→"), "words"),
    ];

    /// <summary>
    /// Code lines that keep a retired form on purpose: identifiers, the health check texts that
    /// <c>HealthSummary</c> parses, the log file, and the plain-text result list of the rule tester.
    /// </summary>
    private static readonly (string File, string Fragment)[] CodeExceptions =
    [
        ("App.xaml.cs", "GraphMailer.ConfigTool"),
        ("SettingsIndex.cs", "listGrid\""),
        ("HealthSummary.cs", " — "),
        ("HealthSummary.cs", "secret(s) decryptable"),
        ("StatusPage.xaml.cs", "secret(s) decryptable"),
        ("StatusPage.xaml.cs", " — expires "),
        ("StatusPage.xaml.cs", " — re-run the Entra setup "),
        ("MessageTimeline.cs", ":HH:mm} – {"),
        ("EntraSetupService.cs", "login.microsoftonline.com"),
        ("EntraSetupService.cs", "GraphMailer Entra Authentication – "),
        ("RuleTesterWindow.xaml.cs", "→"),
    ];

    [GeneratedRegex("""
        "(?<text>(?:[^"\\]|\\.)*)"
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex StringLiteral();

    [Fact]
    public void Views_use_the_glossary()
    {
        var found = new List<string>();
        foreach (var file in ViewXaml())
        {
            var xaml = File.ReadAllText(file);
            var texts = LiteralAttribute().Matches(xaml).Where(a => TextAttributes.Contains(a.Groups["attr"].Value))
                .Select(a => (a.Index, Text: a.Groups["value"].Value))
                .Concat(ElementText().Matches(xaml).Select(m => (m.Index, Text: m.Groups["text"].Value)));
            foreach (var (index, raw) in texts)
            {
                var text = WebUtility.HtmlDecode(raw).Trim();
                foreach (var (term, instead) in Retired)
                    if (term.IsMatch(text))
                        found.Add($"{Path.GetFileName(file)}:{LineOf(xaml, index)} '{term.Match(text).Value.Trim()}', write {instead}: {text}");
            }
        }
        found.Should().BeEmpty("the glossary in docs/design/ui-texts.md names one word per concept");
    }

    [Fact]
    public void Code_texts_use_the_glossary()
    {
        var dir = ConfigToolDir();
        var files = Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
        var found = new List<string>();
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var lines = File.ReadAllLines(file);
            var inLogCall = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith('*')) continue;
                // The log file is for support, not part of the interface. Skip a log call up to
                // the end of its statement.
                if (line.Contains("ConfigToolLog.", StringComparison.Ordinal)) inLogCall = true;
                if (inLogCall)
                {
                    if (line.TrimEnd().EndsWith(';')) inLogCall = false;
                    continue;
                }
                if (CodeExceptions.Any(x => x.File == name && line.Contains(x.Fragment, StringComparison.Ordinal))) continue;
                foreach (Match literal in StringLiteral().Matches(line))
                    foreach (var (term, instead) in Retired)
                        if (term.IsMatch(literal.Groups["text"].Value))
                            found.Add($"{Path.GetRelativePath(dir, file)}:{i + 1} '{term.Match(literal.Groups["text"].Value).Value.Trim()}', write {instead}: {literal.Value}");
            }
        }
        found.Should().BeEmpty("the glossary in docs/design/ui-texts.md names one word per concept");
    }
}
