using GraphMailer.ConfigTool.Controls;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>The four parts of the system that the Status page reports on.</summary>
internal enum HealthArea
{
    Reception,
    Delivery,
    Configuration,
    Server,
}

/// <summary>One raw health check as the Status page measures it ("OK", "Warning", "Error", "Unknown").</summary>
internal sealed record HealthCheckResult(string Component, string Status, string Detail);

/// <summary>Where a "Resolve" button leads: a sidebar entry, or the service card on the Status page itself.</summary>
internal static class HealthTargets
{
    /// <summary>The service card on the Status page (install/start live there).</summary>
    internal const string ServiceCard = "ServiceCard";
}

/// <summary>A check shown in a list: the "checks passed" group, or a problem card.</summary>
internal sealed record HealthItem(
    HealthArea Area,
    string Name,
    string Detail,
    Severity Severity,
    string? Fix,
    string? Target);

/// <summary>One area tile: the worst state of its checks.</summary>
internal sealed record HealthAreaState(HealthArea Area, string Title, Severity Severity, string StateText);

/// <summary>
/// Turns the raw checks of the Status page into what the page shows (design D, Marc 2026-12-12):
/// four area tiles, a card per problem with what to do about it, and the passed (or not
/// checked) checks grouped by area for the collapsed "checks passed" list.
/// Pure logic, no WPF, so the mapping is unit-tested.
/// </summary>
internal static class HealthSummary
{
    internal sealed record Result(
        IReadOnlyList<HealthAreaState> Areas,
        IReadOnlyList<HealthItem> Problems,
        IReadOnlyList<HealthItem> Passed);

    internal static string AreaTitle(HealthArea area) => area switch
    {
        HealthArea.Reception => "Mail reception",
        HealthArea.Delivery => "Delivery",
        HealthArea.Configuration => "Configuration",
        _ => "Server",
    };

    internal static Result Build(IEnumerable<HealthCheckResult> checks)
    {
        var items = checks.Select(Describe).ToList();

        var areas = Enum.GetValues<HealthArea>().Select(area =>
        {
            var own = items.Where(i => i.Area == area).ToList();
            var severity = own.Count == 0 ? Severity.Neutral
                : own.Any(i => i.Severity == Severity.Critical) ? Severity.Critical
                : own.Any(i => i.Severity == Severity.Warning) ? Severity.Warning
                : own.Any(i => i.Severity == Severity.Success) ? Severity.Success
                : Severity.Neutral;
            var text = severity switch
            {
                Severity.Critical => "Problem",
                Severity.Warning => "Attention",
                Severity.Success => "Healthy",
                _ => "Not checked",
            };
            return new HealthAreaState(area, AreaTitle(area), severity, text);
        }).ToList();

        var problems = items
            .Where(i => i.Severity is Severity.Critical or Severity.Warning)
            .OrderByDescending(i => i.Severity == Severity.Critical)
            .ThenBy(i => i.Area)
            .ToList();
        var passed = items
            .Where(i => i.Severity is not (Severity.Critical or Severity.Warning))
            .OrderBy(i => i.Area)
            .ToList();
        return new Result(areas, problems, passed);
    }

    /// <summary>Area, short name, severity and the way out for one raw check.</summary>
    internal static HealthItem Describe(HealthCheckResult c)
    {
        var severity = c.Status switch
        {
            "OK" => Severity.Success,
            "Warning" => Severity.Warning,
            "Error" => Severity.Critical,
            _ => Severity.Neutral,
        };
        // A detail may already carry an instruction after " — "; the card has its own fix line.
        var detail = c.Detail.Split(" — ")[0];
        bool problem = severity is Severity.Critical or Severity.Warning;

        return c.Component switch
        {
            "SMTP Service" => new(HealthArea.Reception, "Service", detail, severity,
                !problem ? null : c.Status == "Error" ? "Install the Windows service below." : "Start the service below.",
                problem ? HealthTargets.ServiceCard : null),

            "SMTP Ports" when detail.EndsWith("(service stopped)", StringComparison.Ordinal) =>
                new(HealthArea.Reception, "Listeners", detail, severity,
                    problem ? "The listeners open when the service runs." : null,
                    problem ? HealthTargets.ServiceCard : null),
            "SMTP Ports" => new(HealthArea.Reception, "Listeners", detail, severity,
                problem ? "Check the ports of the listeners on Servers & TLS." : null,
                problem ? "NavSmtp" : null),

            "TLS Certificate" => new(HealthArea.Reception, "TLS certificate", detail, severity,
                problem ? "Select or create a certificate on Servers & TLS." : null,
                problem ? "NavSmtp" : null),

            "Graph Permissions" => new(HealthArea.Delivery, "Graph permissions", detail, severity,
                problem ? "Re-run the Entra setup on the Graph API page." : null,
                problem ? "NavGraphApi" : null),

            "Graph API" => new(HealthArea.Delivery, "Last delivery",
                detail.StartsWith("Last delivery: ", StringComparison.Ordinal) ? detail["Last delivery: ".Length..] : detail,
                severity,
                problem ? "Check the connection settings on the Graph API page." : null,
                problem ? "NavGraphApi" : null),

            "Mail Queue" => new(HealthArea.Delivery, "Failed mails", detail, severity,
                problem ? "Check the reason and retry them on the Messages page." : null,
                problem ? "NavMessages" : null),

            "Config Secrets" => new(HealthArea.Configuration, "Secrets", detail, severity,
                problem ? "Re-enter the affected values to encrypt them with the current key." : null, null),

            "Disk Space" => new(HealthArea.Server, "Disk space", detail, severity,
                problem ? "Free up space on the drive that holds the mail and data folders." : null, null),

            _ => new(HealthArea.Server, c.Component, detail, severity, null, null),
        };
    }
}
