using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The Status page's health section: eight raw checks become four area tiles, a card per
/// problem with a way out, and a "checks passed" list for the rest.
/// </summary>
public sealed class HealthSummaryTests
{
    private static HealthCheckResult Check(string component, string status, string detail = "x")
        => new(component, status, detail);

    private static readonly HealthCheckResult[] AllOk =
    [
        Check("SMTP Service", "OK", "Running"),
        Check("Config Secrets", "OK"),
        Check("TLS Certificate", "OK"),
        Check("SMTP Ports", "OK"),
        Check("Disk Space", "OK"),
        Check("Mail Queue", "OK"),
        Check("Graph API", "OK"),
        Check("Graph Permissions", "OK"),
    ];

    [Fact]
    public void AllOk_FourHealthyAreasAndNoProblems()
    {
        var r = HealthSummary.Build(AllOk);

        r.Areas.Select(a => a.Title).Should().Equal("Mail reception", "Delivery", "Configuration", "Server");
        r.Areas.Should().OnlyContain(a => a.Severity == Severity.Success && a.StateText == "Healthy");
        r.Problems.Should().BeEmpty();
        r.Passed.Should().HaveCount(8);
    }

    [Fact]
    public void Problems_ComeFirstByErrorThenArea_AndColourTheirArea()
    {
        var checks = AllOk.Select(c => c.Component switch
        {
            "TLS Certificate" => Check("TLS Certificate", "Warning", "Expires in 9 days"),
            "Graph Permissions" => Check("Graph Permissions", "Error",
                "Missing: User.Read.All — re-run the Entra setup wizard on the Graph API page"),
            _ => c,
        });

        var r = HealthSummary.Build(checks);

        r.Problems.Select(p => p.Name).Should().Equal("Graph permissions", "TLS certificate");
        r.Problems[0].Detail.Should().Be("Missing: User.Read.All", "the card has its own fix line");
        r.Problems[0].Target.Should().Be("NavGraphApi");
        r.Areas.Single(a => a.Area == HealthArea.Delivery).StateText.Should().Be("Problem");
        r.Areas.Single(a => a.Area == HealthArea.Reception).StateText.Should().Be("Attention");
        r.Passed.Should().HaveCount(6);
    }

    [Fact]
    public void EveryProblemHasAFix()
    {
        foreach (var c in AllOk)
        {
            HealthSummary.Describe(c with { Status = "Error" }).Fix.Should().NotBeNullOrEmpty(c.Component);
            HealthSummary.Describe(c with { Status = "OK" }).Fix.Should().BeNull(c.Component);
        }
    }

    [Fact]
    public void ServiceNotInstalled_PointsAtTheServiceCard()
    {
        var item = HealthSummary.Describe(Check("SMTP Service", "Error", "Not installed"));

        item.Target.Should().Be(HealthTargets.ServiceCard);
        item.Fix.Should().Contain("Install");
    }

    [Fact]
    public void OnlyUnknownChecks_AreaIsNotChecked()
    {
        var r = HealthSummary.Build([Check("Disk Space", "Unknown", "Drive not ready")]);

        r.Areas.Single(a => a.Area == HealthArea.Server).StateText.Should().Be("Not checked");
        r.Passed.Single().Severity.Should().Be(Severity.Neutral);
    }
}
