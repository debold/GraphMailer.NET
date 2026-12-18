using FluentAssertions;
using GraphMailer.Service.Infrastructure.Security;

namespace GraphMailer.Tests.Unit.Infrastructure.Security;

/// <summary>
/// Naming the service's account, the switch between LocalSystem and the service's own account
/// with its way back, and the verdict over the readiness checks. The service control manager
/// and the checks themselves need an installed service and are exercised on a real machine.
/// </summary>
public sealed class ServiceAccountTests
{
    [Theory]
    [InlineData("LocalSystem", "LocalSystem")]
    [InlineData("localsystem", "LocalSystem")]
    [InlineData(@".\LocalSystem", "LocalSystem")]
    [InlineData(@"NT AUTHORITY\SYSTEM", "LocalSystem")]
    [InlineData(@"NT-AUTORITÄT\SYSTEM", "LocalSystem")]
    [InlineData(@"NT SERVICE\GraphMailer", "Virtual")]
    [InlineData(@"nt service\graphmailer", "Virtual")]
    [InlineData(@"NT SERVICE\Other", "Other")]
    [InlineData(@"CONTOSO\svc-mail", "Other")]
    [InlineData(@"NT AUTHORITY\NetworkService", "Other")]
    [InlineData("", "Unknown")]
    [InlineData(null, "Unknown")]
    public void Classify_NamesTheKindOfAccount(string? objectName, string expected)
        => ServiceAccount.Classify(objectName).ToString().Should().Be(expected);

    [Fact]
    public void ConfigArguments_VirtualAccount_PassesNoPassword()
        // An empty password= makes ChangeServiceConfig fail with 1057 for a virtual account.
        => ServiceAccount.ConfigArguments(ServiceAccountKind.Virtual)
            .Should().Be("config \"GraphMailer\" obj= \"NT SERVICE\\GraphMailer\"");

    [Fact]
    public void ConfigArguments_LocalSystem_NeedsNoPassword()
        => ServiceAccount.ConfigArguments(ServiceAccountKind.LocalSystem)
            .Should().Be("config \"GraphMailer\" obj= LocalSystem");

    [Theory]
    [InlineData("Other")]
    [InlineData("Unknown")]
    public void ConfigArguments_AnyOtherAccount_IsRefused(string kind)
        => FluentActions.Invoking(() => ServiceAccount.ConfigArguments(Enum.Parse<ServiceAccountKind>(kind)))
            .Should().Throw<ArgumentOutOfRangeException>();

    // ── Switch ───────────────────────────────────────────────────────────────

    [Fact]
    public void Switch_ServiceComesUp_KeepsTheNewAccount()
    {
        var backend = new FakeBackend();

        var result = ServiceAccountSwitch.Run(backend, ServiceAccountKind.Virtual, ServiceAccountKind.LocalSystem);

        result.Succeeded.Should().BeTrue();
        result.Reverted.Should().BeFalse();
        result.RunningAgain.Should().BeTrue();
        backend.Account.Should().Be(ServiceAccountKind.Virtual);
        backend.Calls.Should().Equal("stop", "config Virtual", "start");
    }

    [Fact]
    public void Switch_ServiceDoesNotComeUp_GoesBackToThePreviousAccount()
    {
        var backend = new FakeBackend { HealthyUnder = k => k == ServiceAccountKind.LocalSystem };

        var result = ServiceAccountSwitch.Run(backend, ServiceAccountKind.Virtual, ServiceAccountKind.LocalSystem);

        result.Succeeded.Should().BeFalse();
        result.Reverted.Should().BeTrue();
        result.RunningAgain.Should().BeTrue();
        backend.Account.Should().Be(ServiceAccountKind.LocalSystem);
        backend.Calls.Should().Equal("stop", "config Virtual", "start", "stop", "config LocalSystem", "start");
        result.Message.Should().Contain("set back to LocalSystem");
    }

    [Fact]
    public void Switch_ServiceCannotBeStopped_ChangesNothing()
    {
        var backend = new FakeBackend { StopWorks = false };

        var result = ServiceAccountSwitch.Run(backend, ServiceAccountKind.Virtual, ServiceAccountKind.LocalSystem);

        result.Succeeded.Should().BeFalse();
        result.Reverted.Should().BeFalse();
        result.RunningAgain.Should().BeTrue();
        backend.Account.Should().Be(ServiceAccountKind.LocalSystem);
        backend.Calls.Should().Equal("stop");
    }

    [Fact]
    public void Switch_WindowsRefusesTheAccount_StartsTheServiceAgainAsItWas()
    {
        var backend = new FakeBackend { ConfigureWorks = _ => false };

        var result = ServiceAccountSwitch.Run(backend, ServiceAccountKind.Virtual, ServiceAccountKind.LocalSystem);

        result.Succeeded.Should().BeFalse();
        result.Reverted.Should().BeFalse();
        result.RunningAgain.Should().BeTrue();
        backend.Account.Should().Be(ServiceAccountKind.LocalSystem);
        backend.Calls.Should().Equal("stop", "config Virtual", "start");
        result.Message.Should().Contain("(refused)");
    }

    [Fact]
    public void Switch_WayBackFailsToo_SaysSoAndLeavesTheServiceDown()
    {
        var backend = new FakeBackend
        {
            HealthyUnder = _ => false,
            ConfigureWorks = k => k == ServiceAccountKind.Virtual,
        };

        var result = ServiceAccountSwitch.Run(backend, ServiceAccountKind.Virtual, ServiceAccountKind.LocalSystem);

        result.Succeeded.Should().BeFalse();
        result.Reverted.Should().BeFalse();
        result.RunningAgain.Should().BeFalse();
        result.Message.Should().Contain("services.msc");
    }

    [Fact]
    public void Switch_StoppedService_IsNotStoppedFirst_AndIsStartedToCheckIt()
    {
        var backend = new FakeBackend { Running = false };

        var result = ServiceAccountSwitch.Run(backend, ServiceAccountKind.LocalSystem, ServiceAccountKind.Virtual);

        result.Succeeded.Should().BeTrue();
        backend.Calls.Should().Equal("config LocalSystem", "start");
    }

    // ── Readiness ────────────────────────────────────────────────────────────

    [Fact]
    public void CanSwitch_WarningsAndFixes_DoNotStandInTheWay()
        => ServiceAccountReadiness.CanSwitch(
            [
                new("Data folder and key store", ReadinessState.Ok, "fine"),
                new("TLS certificate", ReadinessState.Fixed, "granted"),
                new("Backup folder", ReadinessState.Warning, "on the network"),
            ]).Should().BeTrue();

    [Fact]
    public void CanSwitch_OneBlockedItem_Does()
        => ServiceAccountReadiness.CanSwitch(
            [
                new("Data folder and key store", ReadinessState.Ok, "fine"),
                new("Mail folder", ReadinessState.Blocked, "cannot write"),
            ]).Should().BeFalse();

    [Fact]
    public void Format_OneLinePerItem_MarksWhatBlocks()
    {
        var text = ServiceAccountReadiness.Format(
            [
                new("TLS certificate", ReadinessState.Fixed, "granted"),
                new("Backup folder", ReadinessState.Warning, "on the network"),
                new("Mail folder", ReadinessState.Blocked, "cannot write"),
            ]);

        text.Split(Environment.NewLine).Should().Equal(
            "\u2713 TLS certificate: granted",
            "! Backup folder: on the network",
            "\u2717 Mail folder: cannot write");
    }

    private sealed class FakeBackend : IServiceAccountBackend
    {
        public bool Running { get; set; } = true;
        public bool StopWorks { get; init; } = true;
        public Func<ServiceAccountKind, bool> ConfigureWorks { get; init; } = _ => true;
        public Func<ServiceAccountKind, bool> HealthyUnder { get; init; } = _ => true;
        public ServiceAccountKind Account { get; private set; } = ServiceAccountKind.LocalSystem;
        public List<string> Calls { get; } = [];

        public bool IsRunning() => Running;

        public bool Stop()
        {
            Calls.Add("stop");
            if (StopWorks) Running = false;
            return StopWorks;
        }

        public (bool Succeeded, string Output) Configure(ServiceAccountKind kind)
        {
            Calls.Add($"config {kind}");
            if (!ConfigureWorks(kind)) return (false, "[SC] ChangeServiceConfig FAILED 1057:\n\nrefused\n");
            Account = kind;
            return (true, "[SC] ChangeServiceConfig SUCCESS");
        }

        public (bool Healthy, string Output) StartAndVerify()
        {
            Calls.Add("start");
            Running = HealthyUnder(Account);
            return (Running, Running ? "" : "[SC] StartService FAILED 1069:\n\nlogon failure\n");
        }
    }
}
