using GraphMailer.Service.Infrastructure.Config;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>One step of the first setup, as the Status page's "Get started" card shows it.</summary>
/// <param name="Title">The step, named like its page.</param>
/// <param name="Detail">What the step needs, or why it is already done.</param>
/// <param name="Done">True when nothing is left to do for this step.</param>
/// <param name="Target">Where "Set up" leads: a navigation entry or <see cref="HealthTargets.ServiceCard"/>.</param>
internal sealed record FirstSetupStep(string Title, string Detail, bool Done, string Target);

/// <summary>
/// The first setup in the order it works best: Graph API, certificate, listeners, SMTP users,
/// service. Read from the configuration as saved or edited, so a step ticks off as soon as the
/// page is filled in. Steps that the configuration does not need (no TLS listener, no listener
/// that requires sign-in) count as done and say why.
/// </summary>
internal static class FirstSetup
{
    internal static IReadOnlyList<FirstSetupStep> Build(ConfigDocument doc, bool serviceInstalled, bool serviceRunning)
    {
        var graph = doc.GraphApi;
        bool graphDone = !string.IsNullOrWhiteSpace(graph.TenantId)
                         && !string.IsNullOrWhiteSpace(graph.ClientId)
                         && (!string.IsNullOrWhiteSpace(graph.ClientSecret)
                             || !string.IsNullOrWhiteSpace(graph.ClientCertificateThumbprint)
                             || !string.IsNullOrWhiteSpace(graph.ClientCertificateSubjectName));

        var listeners = doc.Servers.Where(s => s.Enabled).ToList();
        bool needsCertificate = listeners.Any(s => !s.Mode.Equals("Plain", StringComparison.OrdinalIgnoreCase));
        bool certificateDone = !needsCertificate || !string.IsNullOrWhiteSpace(doc.Certificate.SubjectName);
        bool needsUsers = listeners.Any(s => s.AuthMode.Equals("Required", StringComparison.OrdinalIgnoreCase));
        bool usersDone = !needsUsers || doc.Access.Users.Any(u => u.Enabled);

        return
        [
            new("Graph API", graphDone
                    ? "Connected to your Microsoft 365 tenant."
                    : "Connect GraphMailer to Microsoft 365: tenant ID, client ID and a secret or certificate.",
                graphDone, "NavGraphApi"),
            new("Certificate", !needsCertificate
                    ? "Not needed: no listener uses TLS."
                    : certificateDone ? "Selected for the TLS listeners." : "Select the certificate the TLS listeners present.",
                certificateDone, "NavSmtpCertificate"),
            new("Listeners", listeners.Count > 0
                    ? $"{Plural.Of(listeners.Count, "listener", "listeners")} turned on."
                    : "Turn on at least one listener, the port your applications send to.",
                listeners.Count > 0, "NavSmtpListeners"),
            new("SMTP users", !needsUsers
                    ? "Not needed: no listener requires sign-in."
                    : usersDone ? "Accounts for sign-in are set up." : "Add an account for the listeners that require sign-in.",
                usersDone, "NavAccessUsers"),
            new("Service", serviceRunning
                    ? "Running."
                    : serviceInstalled ? "Start the service below." : "Install and start the Windows service below.",
                serviceRunning, HealthTargets.ServiceCard),
        ];
    }

    /// <summary>The card shows while any step is open.</summary>
    internal static bool AnyOpen(IReadOnlyList<FirstSetupStep> steps) => steps.Any(s => !s.Done);
}
