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

    /// <summary>The Messages page with the "Failed" filter.</summary>
    internal const string FailedMessages = "NavMessages?Failed";

    /// <summary>The Messages page with the "Queue" filter.</summary>
    internal const string QueuedMessages = "NavMessages?Queue";

    /// <summary>Splits "NavMessages?Failed" into the sidebar entry and the list filter (null when none).</summary>
    internal static (string NavName, string? Filter) Split(string target)
    {
        var i = target.IndexOf('?');
        return i < 0 ? (target, null) : (target[..i], target[(i + 1)..]);
    }
}

/// <summary>
/// A check shown in a list: the "checks passed" group, or a problem card.
/// <see cref="Headline"/> is the card title of a problem (short, one line), <see cref="Detail"/>
/// the compact measured value (no instructions, those are in <see cref="Fix"/>).
/// </summary>
internal sealed record HealthItem(
    HealthArea Area,
    string Name,
    string Detail,
    Severity Severity,
    string? Fix,
    string? Target)
{
    public string Headline { get; init; } = Name;
}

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

    /// <summary>Area, short name, headline, compact detail and the way out for one raw check.</summary>
    internal static HealthItem Describe(HealthCheckResult c)
    {
        var severity = c.Status switch
        {
            "OK" => Severity.Success,
            "Warning" => Severity.Warning,
            "Error" => Severity.Critical,
            _ => Severity.Neutral,
        };
        bool problem = severity is Severity.Critical or Severity.Warning;
        // A detail may carry an instruction after " — "; the card has its own fix line.
        // The certificate check uses " — " as a separator instead, so it is handled on its own.
        var detail = c.Component == "TLS Certificate" ? c.Detail : c.Detail.Split(" — ")[0];

        HealthItem Item(HealthArea area, string name, string text, string? fix, string? target, string? headline = null)
            => new(area, name, text, severity, problem ? fix : null, problem ? target : null)
            {
                Headline = problem ? headline ?? name : name,
            };

        switch (c.Component)
        {
            case "SMTP Service":
                // The headline already says what is wrong; the detail would repeat it.
                return Item(HealthArea.Reception, "Service", problem ? "" : detail,
                    c.Status == "Error" ? "Install the Windows service below." : "Start the service below.",
                    HealthTargets.ServiceCard,
                    c.Status == "Error" ? "Service is not installed" : "Service is not running");

            case "SMTP Ports" when detail.EndsWith(" (service stopped)", StringComparison.Ordinal):
                return Item(HealthArea.Reception, "Listeners", Ports(detail[..^" (service stopped)".Length]),
                    "The listeners open when the service runs.", HealthTargets.ServiceCard,
                    "Listeners are closed");
            case "SMTP Ports":
                return Item(HealthArea.Reception, "Listeners", Ports(detail),
                    "Check the ports under Mail reception › Listeners.", "NavSmtpListeners",
                    detail.Contains("occupied by", StringComparison.Ordinal)
                        ? "A listener port is used by another program"
                        : "A listener is not open");

            case "TLS Certificate":
            {
                string headline = "Certificate problem";
                string text = detail;
                if (detail.StartsWith("No cert found for '", StringComparison.Ordinal) && detail.EndsWith('\''))
                {
                    headline = "Certificate not found";
                    text = $"No certificate for {detail["No cert found for '".Length..^1]} in the computer store";
                }
                else if (detail.Contains(" — expires ", StringComparison.Ordinal))
                {
                    bool expired = detail.StartsWith("EXPIRED: ", StringComparison.Ordinal);
                    var parts = (expired ? detail["EXPIRED: ".Length..] : detail).Split(" — expires ");
                    var date = parts[1].Split(' ')[0];
                    text = $"{parts[0]} · expires {date}";
                    headline = expired ? "Certificate has expired" : "Certificate expires soon";
                }
                return Item(HealthArea.Reception, "TLS certificate", text,
                    "Select or create a certificate under Mail reception › Certificate.", "NavSmtpCertificate", headline);
            }

            case "Graph Permissions":
                return Item(HealthArea.Delivery, "Graph permissions", detail,
                    "Run the automatic setup again on the Graph API page.", "NavGraphApi",
                    "Graph permissions are missing");

            case "Graph API":
                return Item(HealthArea.Delivery, "Last delivery",
                    detail.StartsWith("Last delivery: ", StringComparison.Ordinal) ? detail["Last delivery: ".Length..] : detail,
                    "Check the connection settings on the Graph API page.", "NavGraphApi",
                    "Delivery through Graph fails");

            case "Mail Queue" when detail.Contains(", oldest waiting ", StringComparison.Ordinal):
                return Item(HealthArea.Delivery, "Failed messages", detail,
                    "Check the last error of the waiting messages on the Messages page.", HealthTargets.QueuedMessages,
                    "Mail is waiting in the queue");
            case "Mail Queue":
                return Item(HealthArea.Delivery, "Failed messages", detail,
                    "Check the reason and retry them on the Messages page.", HealthTargets.FailedMessages,
                    "Some messages could not be delivered");

            case "Config Secrets":
                return Item(HealthArea.Configuration, "Secrets",
                    detail.Replace(" encrypted secret(s) decryptable", " stored secrets readable", StringComparison.Ordinal),
                    "Enter the affected values again and save.", null,
                    "Some secrets cannot be read");

            case "Disk Space" when detail.EndsWith("new mail is refused", StringComparison.Ordinal):
                return Item(HealthArea.Server, "Disk space", detail,
                    "Free up space on the drive, or lower the disk space reserve on the Mail queue page.", "NavQueue",
                    "New mail is refused: disk almost full");
            case "Disk Space":
                return Item(HealthArea.Server, "Disk space", detail,
                    "Free up space on the drive that holds the mail and data folders.", null,
                    "Disk space is low");

            default:
                return Item(HealthArea.Server, c.Component, detail, null, null);
        }
    }

    /// <summary>"SMTP:25 OK, Submission:587 OK" → "SMTP :25, Submission :587" (only deviations keep their state).</summary>
    internal static string Ports(string detail) =>
        string.Join(", ", detail.Split(", ").Select(p =>
        {
            int colon = p.IndexOf(':');
            if (colon <= 0) return p;
            var name = p[..colon];
            var rest = p[(colon + 1)..];
            return rest.EndsWith(" OK", StringComparison.Ordinal) ? $"{name} :{rest[..^3]}" : $"{name} :{rest}";
        }));
}
