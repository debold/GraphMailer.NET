using System.Reflection;
using FluentAssertions;
using GraphMailer.ConfigTool;
using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The title-bar search opens a page and scrolls to a setting by name. A renamed control would
/// otherwise leave a suggestion that leads nowhere, so every sidebar entry and every anchor of the
/// index must exist. x:Name elements compile to fields, so no WPF window is needed.
/// </summary>
public sealed class SettingsIndexTests
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    [Fact]
    public void Every_entry_opens_an_existing_sidebar_entry()
    {
        foreach (var e in SettingsIndex.All)
            typeof(MainWindow).GetField(e.NavItem, Fields).Should()
                .NotBeNull($"'{e.Title}' opens sidebar entry '{e.NavItem}', which must exist in MainWindow.xaml");
    }

    [Fact]
    public void Every_anchor_exists_on_its_page()
    {
        foreach (var e in SettingsIndex.All.Where(e => e.Anchor is not null))
        {
            e.Page.Should().NotBeNull($"'{e.Title}' has an anchor, so it needs its page");
            e.Page!.GetField(e.Anchor!, Fields).Should()
                .NotBeNull($"'{e.Title}' scrolls to '{e.Anchor}', which must exist on {e.Page.Name}");
        }
    }

    [Fact]
    public void Titles_are_unique_per_page()
        => SettingsIndex.All.GroupBy(e => (e.PageTitle, e.Title)).Where(g => g.Count() > 1)
            .Select(g => g.Key).Should().BeEmpty();

    [Fact]
    public void Search_finds_settings_by_title_and_description()
    {
        SettingsIndex.Search("timeout").Should().NotBeEmpty();
        SettingsIndex.Search("backup").Should().Contain(e => e.PageTitle.Contains("Backup"));
    }

    [Fact]
    public void Pages_rank_before_settings_with_the_same_score()
        => SettingsIndex.Search("Message Rules")[0].Anchor.Should().BeNull();

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("zzzzqqq")]
    public void Empty_or_unknown_query_finds_nothing(string query)
        => SettingsIndex.Search(query).Should().BeEmpty();

    [Fact]
    public void Search_respects_the_limit()
        => SettingsIndex.Search("e", max: 3).Should().HaveCountLessThanOrEqualTo(3);
}
