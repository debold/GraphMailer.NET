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
    public void MailWaitingTooLong_GetsItsOwnHeadline()
    {
        var checks = AllOk.Select(c => c.Component == "Mail Queue"
            ? Check("Mail Queue", "Warning", "3 queued, 0 failed, oldest waiting 95 min")
            : c);

        var problem = HealthSummary.Build(checks).Problems.Should().ContainSingle().Subject;

        problem.Headline.Should().Be("Mail is waiting in the queue");
        problem.Target.Should().Be(HealthTargets.QueuedMessages);
    }

    [Fact]
    public void DiskBelowReserve_PointsAtTheMailQueuePage()
    {
        var checks = AllOk.Select(c => c.Component == "Disk Space"
            ? Check("Disk Space", "Error", @"0.8 GB free (2.0%) on C:\, below the reserve: new mail is refused")
            : c);

        var problem = HealthSummary.Build(checks).Problems.Should().ContainSingle().Subject;

        problem.Headline.Should().Be("New mail is refused: disk almost full");
        problem.Target.Should().Be("NavQueue");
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
        item.Headline.Should().Be("Service is not installed");
        item.Detail.Should().BeEmpty("the headline already says it");
    }

    [Fact]
    public void OnlyUnknownChecks_AreaIsNotChecked()
    {
        var r = HealthSummary.Build([Check("Disk Space", "Unknown", "Drive not ready")]);

        r.Areas.Single(a => a.Area == HealthArea.Server).StateText.Should().Be("Not checked");
        r.Passed.Single().Severity.Should().Be(Severity.Neutral);
    }

    [Fact]
    public void CertificateNotFound_ShortHeadlineAndPlainDetail()
    {
        var item = HealthSummary.Describe(Check("TLS Certificate", "Error", "No cert found for 'CN=relay.contoso.local'"));

        item.Headline.Should().Be("Certificate not found");
        item.Detail.Should().Be("No certificate for CN=relay.contoso.local in the computer store");
    }

    [Fact]
    public void CertificateOk_KeepsTheExpiryDate()
    {
        var item = HealthSummary.Describe(Check("TLS Certificate", "OK", "relay.contoso.local — expires 2027-05-01 (140d)"));

        item.Headline.Should().Be("TLS certificate");
        item.Detail.Should().Be("relay.contoso.local · expires 2027-05-01");
    }

    [Fact]
    public void CertificateExpired_SaysSo()
    {
        var item = HealthSummary.Describe(Check("TLS Certificate", "Error", "EXPIRED: relay — expires 2026-01-01 (-3d)"));

        item.Headline.Should().Be("Certificate has expired");
        item.Detail.Should().Be("relay · expires 2026-01-01");
    }

    [Fact]
    public void Ports_DropOkButKeepDeviations()
    {
        HealthSummary.Describe(Check("SMTP Ports", "OK", "SMTP:25 OK, Submission:587 OK")).Detail
            .Should().Be("SMTP :25, Submission :587");
        var stopped = HealthSummary.Describe(Check("SMTP Ports", "Warning", "SMTP:25 not listening (service stopped)"));
        stopped.Detail.Should().Be("SMTP :25 not listening");
        stopped.Headline.Should().Be("Listeners are closed");
    }

    [Fact]
    public void EveryProblemHasAShortHeadline()
    {
        foreach (var c in AllOk)
            HealthSummary.Describe(c with { Status = "Error" }).Headline.Length.Should().BeLessThan(45, c.Component);
    }
}
