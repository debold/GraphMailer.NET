using GraphMailer.Service.Infrastructure.Security;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// <see cref="IServiceAccountBackend"/> over <c>sc.exe</c>, the same way every other service
/// control of the ConfigTool works. Each step goes to the ConfigTool log, because a switch that
/// ends with the service down has to leave something to go on.
/// </summary>
internal sealed class ScServiceAccountBackend : IServiceAccountBackend
{
    /// <summary>How long the service must stay up after a start to count as healthy.</summary>
    internal static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan StateTimeout = TimeSpan.FromSeconds(30);

    public bool IsRunning() => ServiceControl.Query().State is "RUNNING" or "START_PENDING";

    public bool Stop()
    {
        var (output, exit) = ServiceControl.RunSc($"stop \"{ServiceControl.ServiceName}\"");
        Log($"sc stop: exit {exit}; {Condense(output)}");
        if (!ServiceControl.IsStopAccepted(exit))
            return ServiceControl.Query().State == "STOPPED";

        var state = WaitFor(StateTimeout, s => s == "STOPPED");
        Log($"waited for stop: {state}");
        // The process needs a moment after the SCM reports STOPPED; a start right away can be
        // refused as "already running".
        Thread.Sleep(1500);
        return state == "STOPPED";
    }

    public (bool Succeeded, string Output) Configure(ServiceAccountKind kind)
    {
        var (output, exit) = ServiceControl.RunSc(ServiceAccount.ConfigArguments(kind));
        Log($"sc config to {kind}: exit {exit}; {Condense(output)}");
        return (exit == 0, output);
    }

    public (bool Healthy, string Output) StartAndVerify()
    {
        var (output, exit) = ServiceControl.RunSc($"start \"{ServiceControl.ServiceName}\"");
        Log($"sc start: exit {exit}; {Condense(output)}");
        if (!ServiceControl.IsStartAccepted(exit))
            return (false, output);

        var state = WaitFor(StateTimeout, s => s is "RUNNING" or "STOPPED");
        Log($"waited for start: {state}");
        if (state != "RUNNING")
            return (false, output);

        // A service that cannot open its configuration, key store or database reports RUNNING
        // first and stops a few seconds later. Same process still running after the settle time
        // is what counts.
        var pid = ServiceControl.Query().Pid;
        var deadline = DateTime.UtcNow + SettleTime;
        while (DateTime.UtcNow < deadline)
        {
            Thread.Sleep(1000);
            var now = ServiceControl.Query();
            if (now.State != "RUNNING" || now.Pid != pid)
            {
                Log($"did not stay up: state {now.State}, pid {pid} \u2192 {now.Pid}");
                return (false, output);
            }
        }

        Log("still running after the settle time");
        return (true, output);
    }

    private static string WaitFor(TimeSpan timeout, Func<string, bool> reached)
    {
        var deadline = DateTime.UtcNow + timeout;
        var state = ServiceControl.Query().State;
        while (!reached(state) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(500);
            state = ServiceControl.Query().State;
        }
        return state;
    }

    private static void Log(string text) => ConfigToolLog.Info("ServiceAccount", text);

    private static string Condense(string output)
        => string.Join(" ", output.Split('\n', '\r').Select(l => l.Trim()).Where(l => l.Length > 0));
}
