using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace GraphMailer.Service.Infrastructure.Smtp;

/// <summary>Why a new connection was let in or turned away.</summary>
internal enum ConnectionVerdict
{
    Admitted,
    IpBlacklisted,
    IpNotWhitelisted,
    IpBlocked,
    TooManyConnections,
    TooManyConnectionsFromIp,
}

/// <summary>
/// Decides, the moment a client connects, whether it gets an SMTP session at all.
///
/// <para>
/// Until 1.8.0 the IP whitelist, the blacklist and the automatic block were only consulted at
/// MAIL FROM. An address that was never going to be allowed to send could still open any number
/// of sessions, negotiate TLS, try passwords and hold each connection for the full session
/// timeout. The same lists are now applied before the greeting, and the number of simultaneous
/// connections is bounded — in total and per client address.
/// </para>
///
/// <para>
/// The checks at MAIL FROM stay in place: the lists can change while a session is open.
/// </para>
/// </summary>
internal sealed class ConnectionGate
{
    private readonly IOptionsMonitor<SmtpOptions> _smtp;
    private readonly IOptionsMonitor<SmtpAccessOptions> _access;
    private readonly IpBlockingService _ipBlocking;

    private readonly Lock _sync = new();
    private readonly Dictionary<string, int> _perIp = new(StringComparer.Ordinal);
    private int _total;

    public ConnectionGate(
        IOptionsMonitor<SmtpOptions> smtp,
        IOptionsMonitor<SmtpAccessOptions> access,
        IpBlockingService ipBlocking)
    {
        _smtp = smtp;
        _access = access;
        _ipBlocking = ipBlocking;
    }

    /// <summary>Connections currently holding a lease.</summary>
    internal int ActiveConnections
    {
        get { lock (_sync) return _total; }
    }

    /// <summary>Connections currently open from <paramref name="ip"/>.</summary>
    internal int ActiveConnectionsFrom(string ip)
    {
        lock (_sync) return _perIp.GetValueOrDefault(ip);
    }

    /// <summary>
    /// Admits the connection and hands out the lease that frees its slot again, or says why not.
    /// A connection whose address is unknown is admitted and counted towards the total only:
    /// it cannot be matched against a list here, and MAIL FROM refuses it as before.
    /// </summary>
    internal ConnectionVerdict TryAdmit(string? ip, out ConnectionLease? lease)
    {
        lease = null;

        if (ip is not null)
        {
            var access = _access.CurrentValue;
            if (!IpFilterService.IsAllowed(ip, access.IpWhitelist, access.IpBlacklist))
                return IpFilterService.IsBlacklisted(ip, access.IpBlacklist)
                    ? ConnectionVerdict.IpBlacklisted
                    : ConnectionVerdict.IpNotWhitelisted;

            if (_ipBlocking.IsBlocked(ip, out _))
                return ConnectionVerdict.IpBlocked;
        }

        var options = _smtp.CurrentValue;
        lock (_sync)
        {
            if (options.MaxConnections > 0 && _total >= options.MaxConnections)
                return ConnectionVerdict.TooManyConnections;

            if (ip is not null)
            {
                var fromIp = _perIp.GetValueOrDefault(ip);
                if (options.MaxConnectionsPerIp > 0 && fromIp >= options.MaxConnectionsPerIp)
                    return ConnectionVerdict.TooManyConnectionsFromIp;
                _perIp[ip] = fromIp + 1;
            }

            _total++;
        }

        lease = new ConnectionLease(this, ip);
        return ConnectionVerdict.Admitted;
    }

    private void Release(string? ip)
    {
        lock (_sync)
        {
            if (_total > 0)
                _total--;

            if (ip is not null && _perIp.TryGetValue(ip, out var fromIp))
            {
                if (fromIp <= 1)
                    _perIp.Remove(ip);
                else
                    _perIp[ip] = fromIp - 1;
            }
        }
    }

    /// <summary>
    /// One admitted connection's slot. Releasing twice is harmless: the session's pipe and the
    /// session-end events both release, so that no way a session can end leaves a slot taken.
    /// </summary>
    internal sealed class ConnectionLease : IDisposable
    {
        private readonly ConnectionGate _gate;
        private readonly string? _ip;
        private int _released;

        internal ConnectionLease(ConnectionGate gate, string? ip)
        {
            _gate = gate;
            _ip = ip;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                _gate.Release(_ip);
        }
    }
}
