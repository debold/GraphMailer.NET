using System.IO.Pipelines;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Infrastructure.Security;
using GraphMailer.Service.Services;
using Microsoft.Extensions.Logging;
using SmtpServer;
using SmtpServer.IO;
using SmtpServer.Net;

namespace GraphMailer.Service.Infrastructure.Smtp;

/// <summary>
/// Puts <see cref="ConnectionGate"/> in front of SmtpServer's own listener: a connection the gate
/// turns away is answered and closed here and never becomes a session. SmtpServer resolves this
/// factory from the service provider.
/// </summary>
internal sealed class GuardedEndpointListenerFactory : IEndpointListenerFactory
{
    /// <summary>Session property holding the connection's <see cref="ConnectionGate.ConnectionLease"/>.</summary>
    internal const string LeaseKey = "Gate:Lease";

    /// <summary>How long a refused client gets to take the refusal line before the socket is closed.</summary>
    private static readonly TimeSpan RefusalWriteTimeout = TimeSpan.FromSeconds(5);

    /// <summary>A refusal is logged once per address and reason in this interval; the rest is counted.</summary>
    internal static readonly TimeSpan LogInterval = TimeSpan.FromMinutes(1);

    private readonly IEndpointListenerFactory _inner;
    private readonly ConnectionGate _gate;
    private readonly PortProbeRegistry _probes;
    private readonly IMetricsService _metrics;
    private readonly ILogger<GuardedEndpointListenerFactory> _logger;
    private readonly TimeProvider _clock;

    private readonly Lock _logSync = new();
    private readonly Dictionary<(string Ip, ConnectionVerdict Verdict), (DateTimeOffset LoggedAt, int Suppressed)> _logged = [];

    public GuardedEndpointListenerFactory(
        ConnectionGate gate,
        PortProbeRegistry probes,
        IMetricsService metrics,
        ILogger<GuardedEndpointListenerFactory> logger)
        : this(new EndpointListenerFactory(), gate, probes, metrics, logger, TimeProvider.System)
    {
    }

    internal GuardedEndpointListenerFactory(
        IEndpointListenerFactory inner,
        ConnectionGate gate,
        PortProbeRegistry probes,
        IMetricsService metrics,
        ILogger<GuardedEndpointListenerFactory> logger,
        TimeProvider clock)
    {
        _inner = inner;
        _gate = gate;
        _probes = probes;
        _metrics = metrics;
        _logger = logger;
        _clock = clock;
    }

    public IEndpointListener CreateListener(IEndpointDefinition endpointDefinition) =>
        new GuardedListener(this, _inner.CreateListener(endpointDefinition), endpointDefinition);

    /// <summary>The line a refused client is sent, or null when the reason is not for the client.</summary>
    internal static string RefusalLine(ConnectionVerdict verdict) => verdict switch
    {
        ConnectionVerdict.TooManyConnections or ConnectionVerdict.TooManyConnectionsFromIp =>
            "421 4.7.0 Too many connections, try again later\r\n",
        _ => "554 5.7.1 Access denied\r\n",
    };

    internal static string RejectionReason(ConnectionVerdict verdict) => verdict switch
    {
        ConnectionVerdict.IpBlacklisted => RejectionReasons.IpBlacklist,
        ConnectionVerdict.IpNotWhitelisted => RejectionReasons.IpNotWhitelisted,
        ConnectionVerdict.IpBlocked => RejectionReasons.IpBlocked,
        ConnectionVerdict.TooManyConnectionsFromIp => RejectionReasons.ConnectionLimitPerIp,
        _ => RejectionReasons.ConnectionLimit,
    };

    private static string Describe(ConnectionVerdict verdict) => verdict switch
    {
        ConnectionVerdict.IpBlacklisted => "the address is on the IP blacklist",
        ConnectionVerdict.IpNotWhitelisted => "the address is not covered by the IP whitelist",
        ConnectionVerdict.IpBlocked => "the address is blocked after repeated failures",
        ConnectionVerdict.TooManyConnectionsFromIp => "too many simultaneous connections from this address (Smtp.MaxConnectionsPerIp)",
        _ => "too many simultaneous connections in total (Smtp.MaxConnections)",
    };

    private void Refuse(ISecurableDuplexPipe pipe, ConnectionVerdict verdict, string ip, int port, bool implicitTls)
    {
        LogRefusal(verdict, ip, port);

        // Fire-and-forget, like every other rejection metric: it must never hold up accepting.
        _ = RecordAsync(verdict, ip, port);

        // Off the accept loop: a client that does not read must not delay the next connection.
        // On an implicit-TLS port nothing readable can be sent before the handshake, so the
        // connection is only closed.
        _ = Task.Run(async () =>
        {
            try
            {
                if (!implicitTls)
                {
                    using var timeout = new CancellationTokenSource(RefusalWriteTimeout);
                    await pipe.Output.WriteAsync(Encoding.ASCII.GetBytes(RefusalLine(verdict)), timeout.Token);
                }
            }
            catch (Exception)
            {
                // The client is already gone, or does not read: either way it is being dropped.
            }
            finally
            {
                try { pipe.Dispose(); } catch (Exception) { /* already closed */ }
            }
        });
    }

    private async Task RecordAsync(ConnectionVerdict verdict, string ip, int port)
    {
        try
        {
            await _metrics.RecordRejectionAsync(RejectionReason(verdict), ip, port);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[SmtpGate] Failed to record rejection metric");
        }
    }

    /// <summary>
    /// A refused address tends to come back many times a second. One line per address and reason
    /// a minute keeps the log usable; the next line says how many were left out.
    /// </summary>
    private void LogRefusal(ConnectionVerdict verdict, string ip, int port)
    {
        var now = _clock.GetUtcNow();
        int suppressed;
        lock (_logSync)
        {
            var key = (ip, verdict);
            if (_logged.TryGetValue(key, out var last) && now - last.LoggedAt < LogInterval)
            {
                _logged[key] = (last.LoggedAt, last.Suppressed + 1);
                return;
            }

            suppressed = last.Suppressed;
            _logged[key] = (now, 0);

            // Bounded: forget addresses that have been quiet for a while.
            if (_logged.Count > 2048)
                foreach (var stale in _logged.Where(e => now - e.Value.LoggedAt >= LogInterval).Select(e => e.Key).ToList())
                    _logged.Remove(stale);
        }

        if (suppressed > 0)
            _logger.LogWarning(
                "[SmtpGate] Connection from {Ip} on port {Port} refused: {Reason} ({Suppressed} more refused since the last entry)",
                ip, port, Describe(verdict), suppressed);
        else
            _logger.LogWarning(
                "[SmtpGate] Connection from {Ip} on port {Port} refused: {Reason}",
                ip, port, Describe(verdict));
    }

    private sealed class GuardedListener : IEndpointListener
    {
        private readonly GuardedEndpointListenerFactory _owner;
        private readonly IEndpointListener _inner;
        private readonly IEndpointDefinition _endpoint;

        internal GuardedListener(GuardedEndpointListenerFactory owner, IEndpointListener inner, IEndpointDefinition endpoint)
        {
            _owner = owner;
            _inner = inner;
            _endpoint = endpoint;
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
            Justification = "Ownership of the lease passes to the returned pipe, which releases it when the session's pipe is disposed.")]
        public async Task<ISecurableDuplexPipe> GetPipeAsync(ISessionContext context, CancellationToken cancellationToken)
        {
            while (true)
            {
                var pipe = await _inner.GetPipeAsync(context, cancellationToken).ConfigureAwait(false);
                var ip = IpFilterService.GetRemoteIp(context);
                var port = _endpoint.Endpoint.Port;

                // The local port monitor only checks that the port answers; it is neither
                // filtered nor counted.
                if (_owner._probes.IsProbeConnection(port, ip))
                    return pipe;

                var verdict = _owner._gate.TryAdmit(ip, out var lease);
                if (verdict == ConnectionVerdict.Admitted)
                {
                    context.Properties[LeaseKey] = lease!;
                    return new LeasedPipe(pipe, lease!);
                }

                _owner.Refuse(pipe, verdict, ip ?? "unknown", port, _endpoint.IsSecure);

                // The same context is offered to the next connection.
                context.Properties.Remove(EndpointListener.RemoteEndPointKey);
                context.Properties.Remove(EndpointListener.LocalEndPointKey);
            }
        }

        public void Dispose() => _inner.Dispose();
    }

    /// <summary>The session's pipe; closing it gives the connection's slot back.</summary>
    private sealed class LeasedPipe : ISecurableDuplexPipe
    {
        private readonly ISecurableDuplexPipe _inner;
        private readonly ConnectionGate.ConnectionLease _lease;

        internal LeasedPipe(ISecurableDuplexPipe inner, ConnectionGate.ConnectionLease lease)
        {
            _inner = inner;
            _lease = lease;
        }

        public PipeReader Input => _inner.Input;
        public PipeWriter Output => _inner.Output;
        public bool IsSecure => _inner.IsSecure;
        public SslProtocols SslProtocol => _inner.SslProtocol;

        public Task UpgradeAsync(X509Certificate certificate, SslProtocols protocols, CancellationToken cancellationToken = default) =>
            _inner.UpgradeAsync(certificate, protocols, cancellationToken);

        public void Dispose()
        {
            try { _inner.Dispose(); }
            finally { _lease.Dispose(); }
        }
    }
}
