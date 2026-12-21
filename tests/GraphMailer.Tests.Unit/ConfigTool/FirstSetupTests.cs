using FluentAssertions;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Infrastructure.Config;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The "Get started" card on the Status page: five steps in setup order, ticked off from the
/// configuration and the service state; the card shows while one is open.
/// </summary>
public sealed class SetupStepsTests
{
    private static ConfigDocument Complete() => new()
    {
        GraphApi = { TenantId = "t", ClientId = "c", ClientSecret = "s" },
        Certificate = { SubjectName = "CN=relay.contoso.com" },
        Servers = [new() { Enabled = true, Mode = "StartTls", AuthMode = "Required" }],
        Access = { Users = [new() { Enabled = true, Username = "scanner" }] },
    };

    [Fact]
    public void Build_NewInstallation_ListsFiveOpenStepsInSetupOrder()
    {
        var steps = FirstSetup.Build(new ConfigDocument(), serviceInstalled: false, serviceRunning: false);

        steps.Select(s => s.Title).Should().Equal("Graph API", "Certificate", "Listeners", "SMTP users", "Service");
        steps.Select(s => s.Target).Should().Equal("NavGraphApi", "NavSmtpCertificate", "NavSmtpListeners", "NavAccessUsers", HealthTargets.ServiceCard);
        steps.Single(s => s.Title == "Graph API").Done.Should().BeFalse();
        steps.Single(s => s.Title == "Listeners").Done.Should().BeFalse();
        steps.Single(s => s.Title == "Service").Done.Should().BeFalse();
        FirstSetup.AnyOpen(steps).Should().BeTrue();
    }

    [Fact]
    public void Build_EverythingSetUpAndRunning_HasNoOpenStep()
    {
        var steps = FirstSetup.Build(Complete(), serviceInstalled: true, serviceRunning: true);

        steps.Should().OnlyContain(s => s.Done);
        FirstSetup.AnyOpen(steps).Should().BeFalse();
    }

    [Fact]
    public void Build_OnlyUnencryptedListenersWithoutSignIn_CertificateAndUsersAreNotNeeded()
    {
        var doc = Complete();
        doc.Certificate.SubjectName = null;
        doc.Access.Users.Clear();
        doc.Servers = [new() { Enabled = true, Mode = "Plain", AuthMode = "Optional" }];

        var steps = FirstSetup.Build(doc, serviceInstalled: true, serviceRunning: true);

        steps.Single(s => s.Title == "Certificate").Should().Match<FirstSetupStep>(s => s.Done && s.Detail.StartsWith("Not needed"));
        steps.Single(s => s.Title == "SMTP users").Should().Match<FirstSetupStep>(s => s.Done && s.Detail.StartsWith("Not needed"));
    }

    [Fact]
    public void Build_TlsListenerWithoutCertificate_CertificateStepIsOpen()
    {
        var doc = Complete();
        doc.Certificate.SubjectName = " ";

        FirstSetup.Build(doc, true, true).Single(s => s.Title == "Certificate").Done.Should().BeFalse();
    }

    [Fact]
    public void Build_SignInRequiredButOnlyDisabledUsers_UsersStepIsOpen()
    {
        var doc = Complete();
        doc.Access.Users[0].Enabled = false;

        FirstSetup.Build(doc, true, true).Single(s => s.Title == "SMTP users").Done.Should().BeFalse();
    }

    [Fact]
    public void Build_OnlyDisabledListeners_ListenersStepIsOpen()
    {
        var doc = Complete();
        doc.Servers[0].Enabled = false;

        FirstSetup.Build(doc, true, true).Single(s => s.Title == "Listeners").Done.Should().BeFalse();
    }

    [Theory]
    [InlineData("s", null, null)]
    [InlineData(null, "ABC123", null)]
    [InlineData(null, null, "CN=GraphMailer")]
    public void Build_GraphApiWithAnyCredential_GraphStepIsDone(string? secret, string? thumbprint, string? subject)
    {
        var doc = Complete();
        doc.GraphApi.ClientSecret = secret;
        doc.GraphApi.ClientCertificateThumbprint = thumbprint;
        doc.GraphApi.ClientCertificateSubjectName = subject;

        FirstSetup.Build(doc, true, true).Single(s => s.Title == "Graph API").Done.Should().BeTrue();
    }

    [Fact]
    public void Build_GraphApiWithoutCredential_GraphStepIsOpen()
    {
        var doc = Complete();
        doc.GraphApi.ClientSecret = null;

        FirstSetup.Build(doc, true, true).Single(s => s.Title == "Graph API").Done.Should().BeFalse();
    }

    [Fact]
    public void Build_ServiceInstalledButStopped_ServiceStepIsOpenAndSaysStart()
    {
        var service = FirstSetup.Build(Complete(), serviceInstalled: true, serviceRunning: false).Single(s => s.Title == "Service");

        service.Done.Should().BeFalse();
        service.Detail.Should().StartWith("Start");
    }

    [Theory]
    [InlineData("NavMessages?Failed", "NavMessages", "Failed")]
    [InlineData("NavGraphApi", "NavGraphApi", null)]
    public void HealthTargets_Split_SeparatesPageAndFilter(string target, string nav, string? filter)
        => HealthTargets.Split(target).Should().Be((nav, filter));
}
