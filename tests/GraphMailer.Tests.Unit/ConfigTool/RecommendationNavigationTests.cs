using System.Reflection;
using FluentAssertions;
using GraphMailer.ConfigTool;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Services.Advisor;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// Every recommendation links to the ConfigTool page holding its setting. A target without a
/// sidebar mapping made the link a silent no-op (the Malware Scan recommendations did exactly
/// that), so each target must resolve to a sidebar entry that really exists in MainWindow.xaml.
/// The link also scrolls to the card holding the setting, so every recommendation needs an anchor
/// that exists on its page — a reused page otherwise opens wherever it was last scrolled to.
/// </summary>
public sealed class RecommendationNavigationTests
{
    [Fact]
    public void Every_target_maps_to_an_existing_sidebar_entry()
    {
        foreach (var target in Enum.GetValues<RecommendationTarget>())
        {
            var name = RecommendationNavigation.NavItemName(target);

            // x:Name elements compile to fields on the window class, so the entry can be
            // checked without creating a WPF window.
            var field = typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            field.Should().NotBeNull($"{target} maps to sidebar entry '{name}', which must exist in MainWindow.xaml");
        }
    }

    [Fact]
    public void Every_recommendation_has_an_anchor_on_its_target_page()
    {
        // Evaluate reports every rule of the catalogue, whatever its state, so this walks them all.
        foreach (var r in RecommendationEngine.Evaluate(new RecommendationInput()).All)
        {
            var anchor = RecommendationNavigation.AnchorName(r.Id);
            anchor.Should().NotBeNull($"recommendation '{r.Id}' needs an anchor, or its link opens the page at the top");

            var page = RecommendationNavigation.PageType(r.Target);
            var field = page.GetField(anchor!, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            field.Should().NotBeNull($"'{r.Id}' scrolls to '{anchor}', which must exist on {page.Name}");
        }
    }

    [Fact]
    public void Every_target_has_a_page()
    {
        foreach (var target in Enum.GetValues<RecommendationTarget>())
            RecommendationNavigation.PageType(target).Should().BeAssignableTo<System.Windows.Controls.UserControl>();
    }

    [Fact]
    public void Unknown_recommendation_has_no_anchor()
        => RecommendationNavigation.AnchorName("no-such-recommendation").Should().BeNull();

    [Fact]
    public void Targets_map_to_distinct_sidebar_entries()
    {
        var names = Enum.GetValues<RecommendationTarget>().Select(RecommendationNavigation.NavItemName).ToList();

        names.Should().OnlyHaveUniqueItems();
    }
}
