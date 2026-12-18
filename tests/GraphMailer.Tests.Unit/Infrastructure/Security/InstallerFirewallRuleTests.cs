using FluentAssertions;
using GraphMailer.Service.Infrastructure.Security;

namespace GraphMailer.Tests.Unit.Infrastructure.Security;

/// <summary>
/// How readings of the installer's Windows Firewall rule are combined and judged. The COM call
/// itself is not exercised here: it would report whatever the build machine happens to hold.
/// </summary>
public sealed class InstallerFirewallRuleTests
{
    private const int All = int.MaxValue;

    [Fact]
    public void Combine_NoRule_IsNull()
        => InstallerFirewallRule.Combine([]).Should().BeNull();

    [Fact]
    public void Combine_RuleForAllProfiles_CoversPublic()
    {
        var state = InstallerFirewallRule.Combine([(true, All)]);

        state!.Enabled.Should().BeTrue();
        state.CoversPublic.Should().BeTrue();
        state.Describe().Should().Be("Domain, Private, Public");
    }

    [Fact]
    public void Combine_RuleForDomainAndPrivate_DoesNotCoverPublic()
    {
        var state = InstallerFirewallRule.Combine([(true, FirewallRuleState.DomainAndPrivate)]);

        state!.CoversPublic.Should().BeFalse();
        state.Describe().Should().Be("Domain, Private");
    }

    [Fact]
    public void Combine_SeveralRulesOfTheName_AddsUpTheEnabledOnes()
    {
        // A leftover rule from an older setup next to the current one: what counts is what is open.
        var state = InstallerFirewallRule.Combine(
        [
            (true, FirewallRuleState.Domain),
            (true, FirewallRuleState.Private),
            (false, All),
        ]);

        state!.Profiles.Should().Be(FirewallRuleState.DomainAndPrivate);
        state.CoversPublic.Should().BeFalse();
    }

    [Fact]
    public void Combine_OnlyDisabledRules_IsSwitchedOffAndCoversNothing()
    {
        var state = InstallerFirewallRule.Combine([(false, All)]);

        state!.Enabled.Should().BeFalse();
        state.CoversPublic.Should().BeFalse();
        state.Describe().Should().Be("switched off");
    }

    [Fact]
    public void RememberedValue_MatchesWhatSetupWritesForANewInstallation()
    {
        // Package.wxs sets FWPROFILES to 3 for a new installation; the tool writes the same.
        FirewallRuleState.DomainAndPrivate.Should().Be(3);
        InstallerFirewallRule.RuleName.Should().Be("GraphMailer SMTP Relay");
    }
}
