namespace GraphMailer.Service.Infrastructure.Security;

/// <summary>What <see cref="ServiceAccountSwitch"/> needs from the service control manager.</summary>
internal interface IServiceAccountBackend
{
    /// <summary>True while the service is running.</summary>
    bool IsRunning();

    /// <summary>Stops the service and waits for it; true when it is stopped afterwards.</summary>
    bool Stop();

    /// <summary>Registers the service under <paramref name="kind"/>.</summary>
    (bool Succeeded, string Output) Configure(ServiceAccountKind kind);

    /// <summary>
    /// Starts the service; true only when it came up and was still running after the settle
    /// time. A service that cannot read its configuration or keys stops again within seconds.
    /// </summary>
    (bool Healthy, string Output) StartAndVerify();
}

/// <param name="Succeeded">The service now runs under the requested account.</param>
/// <param name="Reverted">The switch failed after the account had been changed, and the previous account was put back.</param>
/// <param name="RunningAgain">The service is running at the end, under whichever account.</param>
/// <param name="Message">One paragraph for the administrator.</param>
internal sealed record ServiceAccountSwitchResult(bool Succeeded, bool Reverted, bool RunningAgain, string Message);

/// <summary>
/// Changes the account of the service and puts the previous one back when the service does not
/// come up under the new one. Mail reception is down for the seconds this takes, so the order is
/// fixed: stop, change, start, check; on any failure, back to what worked before.
/// </summary>
internal static class ServiceAccountSwitch
{
    internal static ServiceAccountSwitchResult Run(
        IServiceAccountBackend backend, ServiceAccountKind target, ServiceAccountKind previous)
    {
        var targetName = ServiceAccount.Describe(target, null);
        var previousName = ServiceAccount.Describe(previous, null);

        if (backend.IsRunning() && !backend.Stop())
            return new(false, false, backend.IsRunning(),
                "The service could not be stopped, so its account was not changed.");

        var (configured, configureOutput) = backend.Configure(target);
        if (!configured)
        {
            var (back, _) = backend.StartAndVerify();
            return new(false, false, back,
                $"Windows did not accept {targetName} as the service account, so nothing was changed. {Tail(configureOutput)}".TrimEnd()
                + (back ? " The service is running again." : " The service did not start again: start it on this page."));
        }

        var (healthy, startOutput) = backend.StartAndVerify();
        if (healthy)
            return new(true, false, true, $"The service now runs as {targetName}.");

        // Not healthy under the new account: back to the one that worked.
        backend.Stop();
        var (reverted, revertOutput) = backend.Configure(previous);
        if (!reverted)
            return new(false, false, false,
                $"The service did not start as {targetName}, and the account could not be set back to {previousName}. "
                + $"{Tail(revertOutput)} Set the account in services.msc and start the service.");

        var (runningAgain, _) = backend.StartAndVerify();
        return new(false, true, runningAgain,
            $"The service did not start as {targetName}, so it was set back to {previousName}. {Tail(startOutput)}".TrimEnd()
            + (runningAgain
                ? " It is running again. The service log shows what it could not reach."
                : " It did not start again either: check the service log and start it on this page."));
    }

    /// <summary>The last line of what <c>sc.exe</c> printed: the part that names the error.</summary>
    private static string Tail(string output)
    {
        var line = output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault();
        return string.IsNullOrEmpty(line) ? string.Empty : $"({line})";
    }
}
