using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// What the Sender Routing card says about its own settings. The service sends a routed sender
/// through the route's mailbox and uses the relay mailbox only for senders without a route, so
/// the card must not demand a relay mailbox once a route exists — that was exactly what made the
/// old layout misleading.
/// </summary>
public sealed class SenderRoutingAdvisorTests
{
    private const string Relay = "relay@corp.com";

    [Fact]
    public void RoutesOnly_RelayMailboxIsNotRequired()
    {
        var state = SenderRoutingAdvisor.Evaluate(
            routingOn: true, relayMailbox: "", routeCount: 1, validationOn: true, acceptOn: false);

        state.RelayError.Should().BeNull("a route sends through its own mailbox");
        state.RelayStatus.Should().Be("Off — routes only");
        state.RelayTone.Should().Be(RoutingTone.Plain);
        state.RoutesStatus.Should().Be("1 route active");
        state.RoutesTone.Should().Be(RoutingTone.Ok);
    }

    [Fact]
    public void NoRouteAndNoRelay_AsksForOneOfThem()
    {
        var state = SenderRoutingAdvisor.Evaluate(
            routingOn: true, relayMailbox: "  ", routeCount: 0, validationOn: true, acceptOn: false);

        state.RelayError.Should().Contain("route").And.Contain("relay mailbox");
        state.RelayTone.Should().Be(RoutingTone.Warn);
        state.RoutesStatus.Should().Be("None");
    }

    [Fact]
    public void RoutingOff_RaisesNoError()
    {
        var state = SenderRoutingAdvisor.Evaluate(
            routingOn: false, relayMailbox: "", routeCount: 0, validationOn: true, acceptOn: false);

        state.RelayError.Should().BeNull();
        state.CanRelay.Should().BeFalse();
        state.Summary.Should().ContainSingle().Which.Lead.Should().Be("Routing is off");
    }

    [Fact]
    public void InvalidRelayMailbox_IsAnErrorEvenWithRoutes()
    {
        var state = SenderRoutingAdvisor.Evaluate(
            routingOn: true, relayMailbox: "not-an-address", routeCount: 2, validationOn: true, acceptOn: false);

        state.RelayError.Should().Contain("valid mailbox address");
        state.RelayTone.Should().Be(RoutingTone.Error);
        state.CanRelay.Should().BeFalse();
        state.RoutesStatus.Should().Be("2 routes active");
    }

    [Fact]
    public void AcceptOption_NeedsAUsableRelayMailbox()
    {
        SenderRoutingAdvisor.Evaluate(true, "", 3, true, false).CanRelay.Should().BeFalse();
        SenderRoutingAdvisor.Evaluate(false, Relay, 0, true, false).CanRelay.Should().BeFalse();
        SenderRoutingAdvisor.Evaluate(true, Relay, 0, true, false).CanRelay.Should().BeTrue();
    }

    [Fact]
    public void AcceptHint_SaysWhenValidationIsOff()
    {
        var state = SenderRoutingAdvisor.Evaluate(true, Relay, 0, validationOn: false, acceptOn: true);

        state.AcceptHint.Should().Contain("sender validation is off");
    }

    [Fact]
    public void Summary_RoutesAndRelayWithAcceptance_DescribesAllThreeWays()
    {
        var state = SenderRoutingAdvisor.Evaluate(true, Relay, 1, validationOn: true, acceptOn: true);

        state.Summary.Select(l => l.Lead).Should().Equal(
            "Sender matches a route", "Other groups and public folders", "Everyone else");
        state.Summary[0].Outcome.Should().Contain("Passes sender validation");
        state.Summary[1].Outcome.Should().Contain("accepted at MAIL FROM").And.Contain(Relay);
        state.Summary[2].Outcome.Should().Contain(Relay).And.Contain("fallback");
    }

    [Fact]
    public void Summary_RoutesOnly_GroupsWithoutRouteAreRejectedAtMailFrom()
    {
        var state = SenderRoutingAdvisor.Evaluate(true, "", 1, validationOn: true, acceptOn: false);

        state.Summary[1].Outcome.Should().Contain("rejected at MAIL FROM");
        state.Summary[2].Outcome.Should().NotContain("fallback");
    }

    [Fact]
    public void Summary_AcceptRequestedWithoutRelay_IsTreatedAsOff()
    {
        // The card clears the option when the relay goes away; the summary must not claim otherwise
        // in the moment before that happens.
        var state = SenderRoutingAdvisor.Evaluate(true, "", 0, validationOn: true, acceptOn: true);

        state.Summary.Should().NotContain(l => l.Outcome.Contains("accepted at MAIL FROM"));
    }
}
