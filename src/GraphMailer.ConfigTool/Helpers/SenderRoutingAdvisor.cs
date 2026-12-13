namespace GraphMailer.ConfigTool.Helpers;

/// <summary>Colour of a status chip on the Sender Routing card.</summary>
internal enum RoutingTone { Plain, Ok, Warn, Error }

/// <summary>One line of the "how a sender is routed" summary: a bold lead and the outcome.</summary>
internal sealed record RoutingSummaryLine(string Lead, string Outcome);

/// <summary>Everything the Sender Routing card shows that depends on its settings.</summary>
internal sealed record SenderRoutingState(
    string RoutesStatus,
    RoutingTone RoutesTone,
    string RelayStatus,
    RoutingTone RelayTone,
    string? RelayError,
    bool CanRelay,
    string AcceptHint,
    IReadOnlyList<RoutingSummaryLine> Summary);

/// <summary>
/// Works out what the Sender Routing card tells the operator, from the settings alone.
///
/// The card used to suggest that the relay mailbox is always required. It is not: the service
/// (SenderRouter.Resolve) sends a routed sender through the route's own mailbox, and the relay
/// mailbox only catches senders without a route — groups found in the directory, senders Graph
/// rejected for having no mailbox, and the fallback after a direct send. Routes and the relay
/// mailbox are therefore two independent ways, and only the "accept groups as senders" option
/// depends on the relay mailbox (an accepted group without one passes MAIL FROM and then bounces).
///
/// Pure function so the wording and the dependency rules can be unit-tested without WPF.
/// </summary>
internal static class SenderRoutingAdvisor
{
    internal static SenderRoutingState Evaluate(
        bool routingOn, string? relayMailbox, int routeCount, bool validationOn, bool acceptOn)
    {
        var relay = relayMailbox?.Trim() ?? "";
        var relayValid = relay.Length > 0 && EmailValidation.IsValidRecipient(relay);
        var canRelay = routingOn && relayValid;

        var routesStatus = routeCount switch
        {
            0 => "None",
            1 => "1 route active",
            _ => $"{routeCount} routes active",
        };
        var routesTone = routeCount > 0 ? RoutingTone.Ok : RoutingTone.Plain;

        string relayStatus;
        RoutingTone relayTone;
        string? relayError = null;
        if (relay.Length > 0 && !relayValid)
        {
            relayStatus = "Not a valid address";
            relayTone = RoutingTone.Error;
            if (routingOn) relayError = "Enter a valid mailbox address, e.g. relay@contoso.com.";
        }
        else if (relayValid)
        {
            relayStatus = "Active";
            relayTone = RoutingTone.Ok;
        }
        else if (routeCount > 0)
        {
            relayStatus = "Off — routes only";
            relayTone = RoutingTone.Plain;
        }
        else
        {
            relayStatus = "Needed: no route and no relay mailbox";
            relayTone = routingOn ? RoutingTone.Warn : RoutingTone.Plain;
            if (routingOn)
                relayError = "Add a route above or a relay mailbox here — otherwise nothing can be sent as a group or public folder.";
        }

        var acceptHint = !canRelay
            ? "Needs the relay mailbox above: an accepted group would otherwise pass MAIL FROM and then bounce at Microsoft 365. Senders with a route pass sender validation without this option."
            : !validationOn
                ? "Microsoft 365 sender validation is off, so every sender is accepted anyway and this option has no effect. Routing itself works either way."
                : "Lets groups and mail users pass MAIL FROM; they are then sent through the relay mailbox. Public folders cannot be looked up, so any address in your own domains passes.";

        return new SenderRoutingState(
            routesStatus, routesTone, relayStatus, relayTone, relayError, canRelay, acceptHint,
            Summarise(routingOn, relay, canRelay, routeCount, validationOn, acceptOn && canRelay));
    }

    private static List<RoutingSummaryLine> Summarise(
        bool routingOn, string relay, bool canRelay, int routeCount, bool validationOn, bool acceptOn)
    {
        if (!routingOn)
        {
            return
            [
                new("Routing is off", validationOn
                    ? " — every sender is sent as itself. Groups and public folders are rejected at MAIL FROM."
                    : " — every sender is sent as itself. Groups and public folders are accepted and then bounced by Microsoft 365."),
            ];
        }

        var lines = new List<RoutingSummaryLine>();

        if (routeCount > 0)
            lines.Add(new("Sender matches a route", validationOn
                ? " → sent through that route's mailbox. Passes sender validation."
                : " → sent through that route's mailbox."));

        string others;
        if (canRelay)
        {
            others = !validationOn
                ? $" → sent through {relay}."
                : acceptOn
                    ? $" → accepted at MAIL FROM, then sent through {relay}."
                    : " → rejected at MAIL FROM (550). Turn on accepting them below, or add a route.";
        }
        else
        {
            others = validationOn
                ? " → rejected at MAIL FROM (550). Add a route or a relay mailbox."
                : " → accepted, then bounced by Microsoft 365. Add a route or a relay mailbox.";
        }
        lines.Add(new(routeCount > 0 ? "Other groups and public folders" : "Groups and public folders", others));

        lines.Add(new("Everyone else", canRelay
            ? $" → sent as their own mailbox, with {relay} as fallback if Microsoft 365 finds no mailbox."
            : " → sent as their own mailbox."));

        return lines;
    }
}
