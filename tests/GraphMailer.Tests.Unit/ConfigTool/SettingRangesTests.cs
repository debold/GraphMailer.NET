using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The allowed range of a number setting is written three times: as <c>NumericField.Min/Max</c>
/// on the field, in the card's description and in the help. The default appears in the field's
/// placeholder text and in the help too. This test reads all of them from the files and compares,
/// so the help cannot promise a range or default the Configuration Tool does not have.
/// </summary>
public sealed partial class SettingRangesTests
{
    private static string RepoRoot([CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    /// <summary>Which help pages document the settings of which view.</summary>
    private static readonly Dictionary<string, string[]> HelpPages = new()
    {
        ["AccessControlPage"] = ["smtp-users", "sender-validation", "sender-lists", "sender-routing"],
        ["BackupPage"] = ["backup-restore"],
        ["GraphApiPage"] = ["graph-api"],
        ["IpFilteringPage"] = ["ip-filtering"],
        ["MailQueuePage"] = ["mail-queue"],
        ["MalwareScanPage"] = ["malware-scan"],
        ["MessageRulesPage"] = ["message-rules"],
        ["MonitoringPage"] = ["monitoring"],
        ["NotificationsPage"] = ["notifications"],
        ["SmtpPage"] = ["listeners", "certificate"],
    };

    /// <summary>Hour fields of a time of day: the help documents the time as HH:mm, not a range.</summary>
    private static readonly HashSet<string> Exempt = ["HourBox", "ReportHourBox"];

    // A self-closing card (an expander header) has no body; the (?<!/) keeps it from swallowing the next card.
    [GeneratedRegex("""<c:SettingsCard\b(?<attrs>[^>]*)(?<!/)>(?<body>.*?)</c:SettingsCard>""", RegexOptions.Singleline)]
    private static partial Regex Card();

    [GeneratedRegex("""<TextBox\b(?<attrs>[^>]*?h:NumericField\.Min="[^"]*"[^>]*?)/?>""", RegexOptions.Singleline)]
    private static partial Regex NumberBox();

    [GeneratedRegex("""(\d[\d,]*) to (\d[\d,]*)""")]
    private static partial Regex RangeInWords();

    private static string? Attr(string attrs, string name)
    {
        var m = Regex.Match(attrs, "(?<![\\w.:])" + Regex.Escape(name) + "=\"(?<v>[^\"]*)\"");
        return m.Success ? WebUtility.HtmlDecode(m.Groups["v"].Value) : null;
    }

    private sealed record NumberSetting(string View, string Name, string Header, string? Description, string Min, string Max, string? Default);

    private static IEnumerable<NumberSetting> NumberSettings()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(RepoRoot(), "src", "GraphMailer.ConfigTool", "Views"), "*Page.xaml"))
        {
            var view = Path.GetFileNameWithoutExtension(file);
            foreach (Match card in Card().Matches(File.ReadAllText(file)))
            {
                var body = card.Groups["body"].Value;
                if (body.Contains("<c:SettingsCard", StringComparison.Ordinal)) continue;
                var box = NumberBox().Match(body);
                if (!box.Success) continue;
                var a = box.Groups["attrs"].Value;
                var header = Attr(card.Groups["attrs"].Value, "Header");
                if (header is null) continue;
                yield return new NumberSetting(view, Attr(a, "x:Name") ?? "?", header,
                    Attr(card.Groups["attrs"].Value, "Description"),
                    Attr(a, "h:NumericField.Min")!, Attr(a, "h:NumericField.Max")!, Attr(a, "Text"));
            }
        }
    }

    /// <summary>One help table row, keyed by its column headers, or one ### section.</summary>
    private sealed record HelpEntry(string Name, string? Default, string? Range, string Text);

    private static List<HelpEntry> HelpEntries(string page)
    {
        var entries = new List<HelpEntry>();
        var lines = File.ReadAllLines(Path.Combine(RepoRoot(), "docs", "help", "configuration", page + ".md"));
        string[]? header = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                var text = string.Join(' ', lines.Skip(i + 1).TakeWhile(l => !l.StartsWith('#')));
                entries.Add(new HelpEntry(line[4..].Trim(), null, null, text));
            }
            if (!line.StartsWith('|')) { header = null; continue; }
            if (line.StartsWith("|---", StringComparison.Ordinal)) continue;
            var cells = line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
            if (header is null) { header = [.. cells.Select(c => c.ToLowerInvariant())]; continue; }
            string? Col(string name) => Array.IndexOf(header, name) is var k and >= 0 && k < cells.Length ? cells[k] : null;
            entries.Add(new HelpEntry(cells[0], DefaultValue(Col("default")), Col("range"), string.Join(' ', cells)));
        }
        return entries;
    }

    /// <summary>The value of a Default cell: <c>`1440` (daily)</c> gives 1440.</summary>
    private static string? DefaultValue(string? cell)
        => cell is null ? null : cell.StartsWith('`') && cell.IndexOf('`', 1) is var end and > 0 ? cell[1..end] : cell;

    private static bool Matches(HelpEntry e, NumberSetting s)
    {
        var range = $"{s.Min}–{s.Max}";
        var rangeOk = e.Range is not null
            ? e.Range == range
            : e.Text.Contains(range, StringComparison.Ordinal) || e.Text.Contains($"{s.Min} to {s.Max}", StringComparison.Ordinal);
        var defaultOk = s.Default is null
            || (e.Default is not null ? e.Default == s.Default
                : e.Range is not null || !e.Text.Contains("Default **", StringComparison.Ordinal)
                  || e.Text.Contains($"Default **{s.Default}", StringComparison.Ordinal));
        return rangeOk && defaultOk;
    }

    [Fact]
    public void Number_settings_match_their_help()
    {
        var settings = NumberSettings().Where(s => HelpPages.ContainsKey(s.View) && !Exempt.Contains(s.Name)).ToList();
        settings.Should().HaveCountGreaterThan(30, "the scan must find the number fields, or it checks nothing");

        var problems = new List<string>();
        foreach (var s in settings)
        {
            var entries = HelpPages[s.View].SelectMany(HelpEntries).Where(e => e.Name == s.Header).ToList();
            if (entries.Count == 0)
                problems.Add($"{s.View} {s.Name} '{s.Header}': no help row or ### section with this name");
            else if (!entries.Any(e => Matches(e, s)))
                problems.Add($"{s.View} {s.Name} '{s.Header}': help does not say range {s.Min}–{s.Max}" +
                             (s.Default is null ? "" : $" and default {s.Default}"));
        }
        problems.Should().BeEmpty("the help documents each number setting with the Configuration Tool's range and default");
    }

    [Fact]
    public void Card_descriptions_name_the_field_range()
    {
        var problems = NumberSettings()
            .Where(s => s.Description is not null && RangeInWords().IsMatch(s.Description))
            .Where(s => !RangeInWords().Matches(s.Description!)
                .Any(m => m.Groups[1].Value.Replace(",", "", StringComparison.Ordinal) == s.Min
                       && m.Groups[2].Value.Replace(",", "", StringComparison.Ordinal) == s.Max))
            .Select(s => $"{s.View} {s.Name}: description says '{RangeInWords().Match(s.Description!).Value}', field allows {s.Min} to {s.Max}")
            .ToList();
        problems.Should().BeEmpty("a description that states a range states the one the field enforces");
    }
}
