namespace GraphMailer.Service.Infrastructure.Security;

/// <summary>
/// Holds what was reported before the configured logger existed, so it can be written again once
/// it does. Until the host is built only the bootstrap logger runs, and that writes to
/// <c>startup-*.log</c> alone — the main log, the one an operator and the ConfigTool read, would
/// never show that permissions were changed or that settings were ignored.
/// </summary>
internal sealed class StartupNotices
{
    private readonly List<(HardeningSeverity Severity, string Message)> _notices = [];

    internal int Count => _notices.Count;

    internal void Add(HardeningSeverity severity, string message) => _notices.Add((severity, message));

    /// <summary>Writes every notice in the order it was added and forgets it.</summary>
    internal void Replay(Action<HardeningSeverity, string> log)
    {
        var pending = _notices.ToArray();
        _notices.Clear();
        foreach (var (severity, message) in pending)
            log(severity, message);
    }
}
