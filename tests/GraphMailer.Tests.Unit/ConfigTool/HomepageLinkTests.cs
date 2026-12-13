using FluentAssertions;
using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The homepage link carries UTM parameters so the website's statistics can tell visits from
/// GraphMailer apart, and from which place in the ConfigTool they came.
/// </summary>
public sealed class HomepageLinkTests
{
    [Theory]
    [InlineData("Nav", "nav")]
    [InlineData("About", "about")]
    public void Url_names_source_and_placement(string placement, string content)
    {
        var uri = new Uri(HomepageLink.UrlFor(Enum.Parse<HomepageLink.Placement>(placement)));

        uri.Scheme.Should().Be("https");
        uri.Host.Should().Be("www.team-debold.de");
        uri.Query.Should().Contain("utm_source=graphmailer")
            .And.Contain("utm_medium=app")
            .And.Contain("utm_campaign=configtool")
            .And.EndWith("utm_content=" + content);
    }
}
