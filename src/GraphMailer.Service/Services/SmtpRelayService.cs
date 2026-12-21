using System.Buffers;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Authentication;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Certificates;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Infrastructure.Security;
using GraphMailer.Service.Infrastructure.Smtp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmtpServer;
using SmtpServer.Authentication;
using SmtpServer.Protocol;
using SmtpServer.Storage;

namespace GraphMailer.Service.Services;

/// <summary>
/// Manages the lifecycle of one SmtpServer instance per configured endpoint.
///
/// Each entry in the "Servers" config list becomes one listening socket.
/// The service stops all listeners when the host shuts down.
/// </summary>
internal sealed class SmtpRelayService : BackgroundService
{
    private readonly IOptionsMonitor<List<SmtpServerEntry>> _serverEntries;
    private readonly IOptionsMonitor<SmtpOptions> _smtpOptions;
    private readonly IOptionsMonitor<CertificateOptions> _certOptions;
    private readonly ICertificateLoader _certStore;
    private readonly IServiceProvider _serviceProvider;
    private readonly PortProbeRegistry _probeRegistry;
    private readonly IMetricsService _metrics;
    private readonly ILogger<SmtpRelayService> _logger;

    public SmtpRelayService(
        IOptionsMonitor<List<SmtpServerEntry>> serverEntries,
        IOptionsMonitor<SmtpOptions> smtpOptions,
        IOptionsMonitor<CertificateOptions> certOptions,
        ICertificateLoader certStore,
        IServiceProvider serviceProvider,
        PortProbeRegistry probeRegistry,
        IMetricsService metrics,
        ILogger<SmtpRelayService> logger)
    {
        _serverEntries = serverEntries;
        _smtpOptions = smtpOptions;
        _certOptions = certOptions;
        _certStore = certStore;
        _serviceProvider = serviceProvider;
        _probeRegistry = probeRegistry;
        _metrics = metrics;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;
        var allEntries = _serverEntries.CurrentValue;
        if (allEntries.Count == 0)
        {
            _logger.LogWarning("[SmtpRelay] No server entries configured – SMTP relay is inactive.");
            return;
        }

        var entries = SelectActiveListeners(allEntries);
        var disabledCount = allEntries.Count - entries.Count;
        if (disabledCount > 0)
            _logger.LogInformation("[SmtpRelay] {Disabled} listener(s) disabled by configuration – not started.", disabledCount);

        if (entries.Count == 0)
        {
            _logger.LogWarning("[SmtpRelay] All configured listeners are disabled – SMTP relay is inactive.");
            return;
        }

        // Build each listener individually: one broken entry (invalid port, certificate
        // store failure, …) must not prevent the remaining listeners from starting —
        // and must never crash the whole service.
        var startable = SelectStartableListeners(entries, _logger);
        var servers = new List<SmtpServer.SmtpServer>(startable.Count);
        foreach (var entry in startable)
        {
            try
            {
                servers.Add(BuildServer(entry));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "[SmtpRelay] Failed to configure listener '{Name}' on port {Port} — this listener is not started.",
                    entry.Name, entry.Port);
            }
        }

        if (servers.Count == 0)
        {
            _logger.LogError(
                "[SmtpRelay] No SMTP listener could be started — the relay is inactive. Fix the Servers section in the configuration.");
            return;
        }

        _logger.LogInformation("[SmtpRelay] Starting {Count} SMTP listener(s)…", servers.Count);

        var tasks = servers.Select(s => s.StartAsync(stoppingToken)).ToArray();

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown – not an error
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[SmtpRelay] One or more listeners stopped unexpectedly");
        }
        finally
        {
            _logger.LogInformation("[SmtpRelay] All SMTP listeners stopped.");
        }
    }

    // -------------------------------------------------------------------------

    /// <summary>Returns only the listeners that are enabled — disabled entries are never started.</summary>
    internal static List<SmtpServerEntry> SelectActiveListeners(IReadOnlyList<SmtpServerEntry> entries)
        => entries.Where(e => e.Enabled).ToList();

    /// <summary>
    /// Filters out listeners that can never start: out-of-range ports and duplicate
    /// ports (the first entry wins). Each skipped entry is logged as an error — the
    /// log is the operator's only signal that a configured listener is missing.
    /// </summary>
    internal static List<SmtpServerEntry> SelectStartableListeners(
        IReadOnlyList<SmtpServerEntry> entries, ILogger logger)
    {
        var result = new List<SmtpServerEntry>(entries.Count);
        var usedPorts = new HashSet<int>();

        foreach (var entry in entries)
        {
            if (entry.Port is < 1 or > 65535)
            {
                logger.LogError(
                    "[SmtpRelay] Listener '{Name}' has an invalid port {Port} (valid: 1-65535) — this listener is not started.",
                    entry.Name, entry.Port);
                continue;
            }

            if (!usedPorts.Add(entry.Port))
            {
                logger.LogError(
                    "[SmtpRelay] Listener '{Name}' uses port {Port}, which is already assigned to another listener — this listener is not started.",
                    entry.Name, entry.Port);
                continue;
            }

            result.Add(entry);
        }

        return result;
    }

    private SmtpServer.SmtpServer BuildServer(SmtpServerEntry entry)
    {
        var smtpOpts = _smtpOptions.CurrentValue;
        var mode = entry.Mode ?? "Plain";
        var timeouts = new SessionTimeouts(smtpOpts.IdleTimeoutSeconds, smtpOpts.SessionTimeoutSeconds);

        var builder = new SmtpServerOptionsBuilder()
            .ServerName(smtpOpts.Banner)
            .MaxMessageSize(EffectiveMaxMessageSize(smtpOpts.MaxSizeBytes, _logger))
            // Both timeouts are enforced by SessionWatchdog, which answers 421 as RFC 5321 asks.
            // The library's own limits only stay as a backstop, a minute later: left at their
            // defaults they would cut in first — the session limit is two minutes, however active
            // the client still is, and it ends the session without any reply.
            .CommandWaitTimeout(timeouts.Backstop)
            .Endpoint(ep =>
            {
                ep.Port(entry.Port);
                ep.SessionTimeout(timeouts.Backstop);

                // Plain-mode endpoints must explicitly allow authentication without TLS;
                // otherwise SmtpServer does not advertise AUTH in EHLO and clients
                // cannot authenticate at all. TLS/StartTLS endpoints are secure by
                // default and do not need this flag.
                if (!mode.Equals("Tls", StringComparison.OrdinalIgnoreCase) &&
                    !mode.Equals("StartTls", StringComparison.OrdinalIgnoreCase))
                {
                    ep.AllowUnsecureAuthentication();
                }

                // AuthenticationRequired tells SmtpServer to enforce auth at the
                // protocol level where possible. Our SmtpMailboxFilter additionally
                // enforces it by checking the "Auth:Required" session property.
                if (entry.AuthRequired)
                    ep.AuthenticationRequired(true);

                if (mode.Equals("Tls", StringComparison.OrdinalIgnoreCase) ||
                    mode.Equals("StartTls", StringComparison.OrdinalIgnoreCase))
                {
                    var cert = _certStore.LoadCertificate();
                    if (cert is not null)
                    {
                        ep.Certificate(cert);
                        ep.SupportedSslProtocols(EffectiveSslProtocols());
                        if (mode.Equals("Tls", StringComparison.OrdinalIgnoreCase))
                            ep.IsSecure(true);
                        _logger.LogInformation(
                            "[SmtpRelay] Port {Port}: TLS certificate loaded for SMTP – Subject={Subject}, Thumbprint={Thumbprint}, Expires={Expires:yyyy-MM-dd}",
                            entry.Port, cert.Subject, cert.Thumbprint, cert.NotAfter);
                    }
                    else if (_certOptions.CurrentValue.FailClosed)
                    {
                        // Fail-closed mode (Certificate.FailClosed = true): refuse to
                        // start this listener rather than expose credentials and mail
                        // content in cleartext. The per-listener catch in ExecuteAsync
                        // logs the error and starts the remaining listeners.
                        throw new InvalidOperationException(
                            $"TLS mode '{mode}' is configured but no certificate was found in the " +
                            "Windows Certificate Store, and Certificate.FailClosed is enabled — " +
                            "this listener is not started as plain SMTP. Install/select a certificate " +
                            "or disable FailClosed to restore the plain fallback.");
                    }
                    else
                    {
                        // SECURITY TRADE-OFF: no certificate found → endpoint starts
                        // as plain SMTP instead of failing.
                        //
                        // Consequences:
                        //  • Implicit TLS (mode=Tls):   TLS clients fail to connect
                        //    (TLS handshake against a plain-text server).
                        //  • StartTLS (mode=StartTls):  STARTTLS is not advertised in
                        //    EHLO. Clients requiring STARTTLS cannot connect; clients
                        //    using StartTlsWhenAvailable silently send data in plaintext.
                        //
                        // This design keeps the service operational when a cert is
                        // temporarily missing (e.g. after rotation). The Error log
                        // below ensures the operator is alerted immediately.
                        // Configure Certificate.SubjectName in graphmailer.json to fix.
                        _logger.LogError(
                            "[SmtpRelay] Port {Port}: TLS mode '{Mode}' is configured but " +
                            "no certificate was found in the Windows Certificate Store. " +
                            "The endpoint has started as plain SMTP – credentials and mail " +
                            "content are transmitted unencrypted. " +
                            "Set Certificate.SubjectName in config/graphmailer.json.",
                            entry.Port, mode);
                    }
                }
            });

        var options = builder.Build();

        _logger.LogInformation(
            "[SmtpRelay] Configured listener on port {Port} (mode: {Mode}, TLS: {Tls}, auth: {Auth}, idle timeout: {IdleTimeout}s, session timeout: {SessionTimeout}s)",
            entry.Port, mode,
            entry.EnforcesStartTls ? "required" : entry.IsPlaintext ? "none" : mode.Equals("StartTls", StringComparison.OrdinalIgnoreCase) ? "optional" : "always",
            entry.AuthRequired ? "required" : "optional",
            timeouts.IdleSeconds, timeouts.SessionSeconds);

        var server = new SmtpServer.SmtpServer(options, _serviceProvider);
        AttachSessionLogging(server, entry, timeouts, smtpOpts.Banner);
        return server;
    }

    /// <summary>
    /// The SmtpServer library takes the max message size as an int. A configured value
    /// above int.MaxValue (~2 GB) is clamped — with a warning, so the operator knows the
    /// advertised EHLO SIZE differs from the configured value instead of a silent cap.
    /// </summary>
    internal static int EffectiveMaxMessageSize(long configuredBytes, ILogger logger)
    {
        if (configuredBytes <= int.MaxValue)
            return (int)configuredBytes;

        logger.LogWarning(
            "[SmtpRelay] Smtp.MaxSizeBytes ({Configured:N0} bytes) exceeds the supported maximum of {Max:N0} bytes — the advertised SIZE is clamped.",
            configuredBytes, int.MaxValue);
        return int.MaxValue;
    }

    /// <summary>
    /// TLS versions offered on a TLS/StartTLS listener.
    ///
    /// SmtpServer's endpoint default is <see cref="SslProtocols.Tls12"/> alone, which locks the
    /// listener out of TLS 1.3 forever. We deliberately do NOT hand over to the OS default
    /// (<see cref="SslProtocols.None"/>) either: on a machine whose Schannel registry still has
    /// TLS 1.0/1.1 enabled — not unusual on the legacy servers this relay exists for — that would
    /// silently lower the floor. So: keep 1.2 as the floor, add 1.3 on top.
    ///
    /// TLS 1.3 reaches Schannel with Windows 11 / Server 2022 (build 20348); older builds are
    /// offered 1.2 only rather than a protocol flag their Schannel does not know.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5397",
        Justification = "False positive: the analyzer reads the Windows build check (10, 0, 20348) as protocol versions.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5398",
        Justification = "Deliberate pin: TLS 1.2 floor + 1.3, so a legacy Schannel config cannot lower it (see summary).")]
    internal static SslProtocols EffectiveSslProtocols() =>
        EffectiveSslProtocols(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348));

    /// <param name="tls13Supported">Split out from the OS probe so both branches are testable.</param>
    /// <inheritdoc cref="EffectiveSslProtocols()"/>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5398",
        Justification = "Deliberate pin: TLS 1.2 floor + 1.3, so a legacy Schannel config cannot lower it (see summary).")]
    internal static SslProtocols EffectiveSslProtocols(bool tls13Supported) =>
        tls13Supported
            ? SslProtocols.Tls12 | SslProtocols.Tls13
            : SslProtocols.Tls12;

    // -------------------------------------------------------------------------
    // Session tracking: per-session progress for the statistics store and the
    // end-of-session summary log line (identifies clients that connect and
    // disconnect without QUIT, e.g. monitoring probes).
    // -------------------------------------------------------------------------

    private const string TrackerKey = "Metrics:SessionTracker";
    private const int MaxLoggedCommands = 20;

    /// <summary>The HELO/EHLO argument is client-controlled — cap it so a client cannot
    /// pad the summary line arbitrarily. RFC 5321 limits a domain to 255 characters.</summary>
    private const int MaxLoggedGreetingName = 255;

    /// <summary>The timeouts a listener was started with.</summary>
    internal readonly record struct SessionTimeouts(int IdleSeconds, int SessionSeconds)
    {
        public TimeSpan Idle => TimeSpan.FromSeconds(IdleSeconds);
        public TimeSpan Session => TimeSpan.FromSeconds(SessionSeconds);

        /// <summary>When the library's own limits would act — only if the watchdog failed.</summary>
        public TimeSpan Backstop => TimeSpan.FromSeconds(SessionSeconds + 60);
    }

    private CancellationToken _stoppingToken;

    private static bool IsImplicitTls(SmtpServerEntry entry) =>
        (entry.Mode ?? "Plain").Equals("Tls", StringComparison.OrdinalIgnoreCase);

    private sealed class SessionTracker
    {
        /// <summary>Why the server ended the session, when it did (a timeout); null otherwise.
        /// Set on the watchdog's timer thread before it closes the session.</summary>
        public volatile string? EndReason;
        public SessionWatchdog? Watchdog;
        /// <summary>The last error reply sent to the client (e.g. "501 …"), for sessions that end
        /// without QUIT after the client got an error.</summary>
        public string? LastError;
        public readonly Stopwatch Stopwatch = Stopwatch.StartNew();
        public string LastStage = SessionStages.Connect;
        public bool QuitSeen;
        public bool Finalized;
        public int TotalCommands;
        public readonly List<string> Commands = [];
        /// <summary>Name the client announced in HELO/EHLO; empty until it greets.</summary>
        public string GreetingName = "";
    }

    /// <summary>Advances the tracker after a command has executed. RSET/NOOP/PROXY are
    /// listed in the command trace but never advance the stage — "aborted after AUTH"
    /// must survive a trailing NOOP.</summary>
    private static void OnCommandExecuted(SessionTracker tracker, SmtpCommandEventArgs e)
    {
        var name = e.Command?.Name?.ToUpperInvariant() ?? "?";

        tracker.TotalCommands++;
        if (tracker.Commands.Count < MaxLoggedCommands)
            tracker.Commands.Add(name);

        var stage = name switch
        {
            "HELO" => SessionStages.Helo,
            "EHLO" => SessionStages.Ehlo,
            "STARTTLS" => SessionStages.StartTls,
            "AUTH" => SessionStages.Auth,
            "MAIL" => SessionStages.Mail,
            "RCPT" => SessionStages.Rcpt,
            "DATA" => SessionStages.Data,
            "QUIT" => SessionStages.Quit,
            _ => null,
        };
        if (stage is not null)
            tracker.LastStage = stage;
        if (name == "QUIT")
            tracker.QuitSeen = true;

        // Remember the announced client name — a second EHLO (after STARTTLS) overwrites
        // the first, which is what an operator wants to see.
        var greeting = e.Command switch
        {
            EhloCommand ehlo => ehlo.DomainOrAddress,
            HeloCommand helo => helo.DomainOrAddress,
            _ => null,
        };
        if (!string.IsNullOrWhiteSpace(greeting))
            tracker.GreetingName = greeting.Length > MaxLoggedGreetingName
                ? greeting[..MaxLoggedGreetingName]
                : greeting;
    }

    /// <summary>Remembers the last error reply, so the summary line can say why a session ended
    /// without QUIT.</summary>
    private static void OnResponseException(SessionTracker tracker, SmtpResponseExceptionEventArgs e)
    {
        var response = e.Exception?.Response;
        if (response is not null)
            tracker.LastError = $"{(int)response.ReplyCode} {response.Message}";
    }

    /// <summary>
    /// The reply sent before the server closes a session on one of its timeouts. <c>421</c> with
    /// the enhanced code <c>4.4.2</c> ("bad connection") is what RFC 5321 (3.8, 4.5.3.2) and
    /// RFC 3463 prescribe; a client treats it as a temporary failure and retries the message.
    /// </summary>
    internal static string ClosingReply(SessionLimit limit, string banner, SessionTimeouts timeouts) =>
        limit == SessionLimit.Idle
            ? $"421 4.4.2 {banner} Timeout: no command for {timeouts.IdleSeconds} seconds, closing connection"
            : $"421 4.4.2 {banner} Session time limit of {timeouts.SessionSeconds} seconds reached, closing connection";

    /// <summary>
    /// Ends a session the watchdog found over a limit. Between commands, the 421 reply is sent and
    /// the pending read is cancelled, which lets the library finish the session normally. While a
    /// command runs (a message upload) the client cannot read a reply, and the library may be
    /// writing one itself, so the connection is closed without one.
    /// </summary>
    private void OnSessionLimit(ISessionContext context, SessionTracker tracker, SessionLimit limit, bool busy,
        SessionTimeouts timeouts, string banner)
    {
        using var sessionScope = SmtpSessionLog.Begin(_logger, context);
        tracker.EndReason = limit == SessionLimit.Idle
            ? DescribeIdleTimeout(timeouts.IdleSeconds)
            : DescribeCancellation(serviceStopping: false, timeouts.SessionSeconds);

        try
        {
            var pipe = context.Pipe;
            if (pipe is null)
                return;

            if (busy)
            {
                pipe.Dispose();
                return;
            }

            pipe.Output.Write(System.Text.Encoding.ASCII.GetBytes(ClosingReply(limit, banner, timeouts) + "\r\n"));
            pipe.Output.FlushAsync(CancellationToken.None).AsTask().Wait(TimeSpan.FromSeconds(5));
            pipe.Input.CancelPendingRead();
        }
        catch (Exception ex)
        {
            // The client may have gone in the same moment. Closing hard is still the right end.
            _logger.LogDebug(ex, "[SmtpRelay] Could not send the timeout reply — closing the connection");
            try { context.Pipe?.Dispose(); } catch { /* already gone */ }
        }
    }

    internal static string DescribeIdleTimeout(int idleSeconds) =>
        $"idle timeout: no command from the client for {idleSeconds} s (Smtp.IdleTimeoutSeconds)";

    /// <summary>
    /// Names the cause of a session the server ended: the service is stopping, or the session
    /// reached its total time limit.
    /// </summary>
    internal static string DescribeCancellation(bool serviceStopping, int sessionSeconds) =>
        serviceStopping
            ? "service stopping"
            : $"session time limit of {sessionSeconds} s reached (Smtp.SessionTimeoutSeconds)";

    /// <summary>
    /// Records the finished session into the hourly statistics bucket and optionally logs
    /// the one-line summary. Idempotent per session: SmtpServer can raise Faulted and
    /// Completed for the same session — only the first call counts.
    /// </summary>
    private void FinalizeSession(ISessionContext context, SmtpServerEntry entry, string ip,
        SessionOutcome outcome, bool logSummary, SessionTimeouts timeouts, string? reason = null)
    {
        // Whatever way the session ended, its connection slot is free again. The pipe releases
        // it too when SmtpServer disposes it; this is the second path, so none is ever lost.
        if (context.Properties.TryGetValue(GuardedEndpointListenerFactory.LeaseKey, out var lease))
            (lease as IDisposable)?.Dispose();

        if (!context.Properties.TryGetValue(TrackerKey, out var value) || value is not SessionTracker tracker)
            return;   // probe connection or tracking not attached
        if (tracker.Finalized)
            return;
        tracker.Finalized = true;
        tracker.Stopwatch.Stop();
        tracker.Watchdog?.Dispose();

        // A "completed" session that never said QUIT was dropped by the client — unless the
        // server ended it on a timeout.
        if (tracker.EndReason is not null)
            outcome = SessionOutcome.Cancelled;
        else if (outcome == SessionOutcome.Clean && !tracker.QuitSeen)
            outcome = SessionOutcome.Aborted;

        // The pipe/auth context may already be torn down on faulted sessions.
        var tls = false;
        var authenticated = false;
        string authUser = "";
        try { tls = context.Pipe?.IsSecure ?? false; } catch { /* disposed */ }
        try
        {
            authenticated = context.Authentication?.IsAuthenticated ?? false;
            authUser = context.Authentication?.User ?? "";
        }
        catch { /* disposed */ }

        // A server-side end (timeout) outranks everything. The last error reply is added in any
        // case: a refused command — e.g. a RCPT TO the library could not parse, which never
        // reaches the filters and is logged nowhere else — is often why the client stalled.
        reason ??= tracker.EndReason;
        if (tracker.LastError is not null)
            reason = reason is null
                ? $"last error sent: {tracker.LastError}"
                : $"{reason}; last error sent: {tracker.LastError}";

        if (logSummary)
        {
            var commands = tracker.TotalCommands > MaxLoggedCommands
                ? $"{string.Join(",", tracker.Commands)},+{tracker.TotalCommands - MaxLoggedCommands} more"
                : tracker.Commands.Count > 0 ? string.Join(",", tracker.Commands) : "(none)";
            var greeting = tracker.GreetingName.Length > 0 ? tracker.GreetingName : "(none)";
            if (reason is null)
                _logger.LogInformation(
                    "[SmtpRelay] Session ended for {Ip} on port {Port}: outcome={Outcome}, helo={Greeting}, last stage={Stage}, tls={Tls}, auth={AuthUser}, commands={Commands}, messages={Messages}, duration={DurationMs}ms",
                    ip, entry.Port,
                    outcome.ToString().ToLowerInvariant(),
                    greeting,
                    tracker.LastStage,
                    tls ? "yes" : "no",
                    authenticated ? authUser : "no",
                    commands, SmtpSessionLog.QueuedMessages(context), tracker.Stopwatch.ElapsedMilliseconds);
            else
                _logger.LogInformation(
                    "[SmtpRelay] Session ended for {Ip} on port {Port}: outcome={Outcome}, helo={Greeting}, last stage={Stage}, tls={Tls}, auth={AuthUser}, commands={Commands}, messages={Messages}, duration={DurationMs}ms, reason={Reason}",
                    ip, entry.Port,
                    outcome.ToString().ToLowerInvariant(),
                    greeting,
                    tracker.LastStage,
                    tls ? "yes" : "no",
                    authenticated ? authUser : "no",
                    commands, SmtpSessionLog.QueuedMessages(context), tracker.Stopwatch.ElapsedMilliseconds, reason);
        }

        // Fire-and-forget: metrics must never block or fault the SMTP event pipeline
        // (RecordSmtpSessionAsync catches and logs all its own errors).
        _ = _metrics.RecordSmtpSessionAsync(new SmtpSessionRecord
        {
            ClientIp = ip,
            ListenerPort = entry.Port,
            Outcome = outcome,
            LastStage = tracker.LastStage,
            Tls = tls,
            Authenticated = authenticated,
            DurationMs = tracker.Stopwatch.ElapsedMilliseconds,
        });
    }

    private void AttachSessionLogging(SmtpServer.SmtpServer server, SmtpServerEntry entry, SessionTimeouts timeouts,
        string banner)
    {
        server.SessionCreated += (_, e) =>
        {
            using var sessionScope = SmtpSessionLog.Begin(_logger, e.Context);
            var ip = IpFilterService.GetRemoteIp(e.Context)?.ToString() ?? "unknown";

            // Local health-check probes (PortMonitor) announce themselves —
            // keep them out of the Information log and out of the statistics.
            if (_probeRegistry.IsProbeConnection(entry.Port, ip))
            {
                _logger.LogDebug("[SmtpRelay] Health-probe connection from {Ip} on port {Port}", ip, entry.Port);
            }
            else
            {
                _logger.LogInformation("[SmtpRelay] Connection accepted from {Ip} on port {Port}", ip, entry.Port);

                var tracker = new SessionTracker();
                e.Context.Properties[TrackerKey] = tracker;
                // Until the TLS handshake of an implicit-TLS listener is done, a plaintext reply
                // cannot be sent — only the session limit applies (closing without a reply).
                var context = e.Context;
                var watchdog = new SessionWatchdog(timeouts.Idle, timeouts.Session,
                    (limit, busy) => OnSessionLimit(context, tracker, limit, busy, timeouts, banner),
                    startBusy: IsImplicitTls(entry));
                tracker.Watchdog = watchdog;

                e.Context.CommandExecuting += (_, _) => watchdog.CommandStarted();
                e.Context.CommandExecuted += (_, ce) =>
                {
                    watchdog.CommandFinished();
                    OnCommandExecuted(tracker, ce);
                };
                e.Context.ResponseException += (_, re) =>
                {
                    watchdog.CommandFinished();
                    OnResponseException(tracker, re);
                };
            }

            // Tag sessions on auth-required endpoints so SmtpMailboxFilter can
            // reject unauthenticated MAIL FROM even when SmtpServer itself does not.
            if (entry.AuthRequired)
                e.Context.Properties["Auth:Required"] = true;

            // Same idea for "STARTTLS required": SmtpServer only offers STARTTLS, the filter
            // refuses MAIL FROM on a connection that did not take it.
            if (entry.EnforcesStartTls)
                e.Context.Properties[SmtpMailboxFilter.TlsRequiredKey] = true;
        };

        server.SessionCompleted += (_, e) =>
        {
            using var sessionScope = SmtpSessionLog.Begin(_logger, e.Context);
            var ip = IpFilterService.GetRemoteIp(e.Context)?.ToString() ?? "unknown";
            if (_probeRegistry.IsProbeConnection(entry.Port, ip))
                _logger.LogDebug("[SmtpRelay] Health-probe session ended for {Ip} on port {Port}", ip, entry.Port);
            else
                FinalizeSession(e.Context, entry, ip, SessionOutcome.Clean, logSummary: true, timeouts);
        };

        server.SessionFaulted += (_, e) =>
        {
            using var sessionScope = SmtpSessionLog.Begin(_logger, e.Context);
            var ip = IpFilterService.GetRemoteIp(e.Context)?.ToString() ?? "unknown";

            // A health probe connects and drops without TLS/SMTP — the resulting
            // fault (failed handshake, EOF, reset) is expected, not a client error.
            if (_probeRegistry.IsProbeConnection(entry.Port, ip))
            {
                _logger.LogDebug(
                    "[SmtpRelay] Health-probe session faulted (expected) for {Ip} on port {Port}: {Reason}",
                    ip, entry.Port, e.Exception?.Message ?? "unknown");
                return;
            }

            // The watchdog closed the connection mid-command: an expected end, logged as such.
            if (e.Context.Properties.TryGetValue(TrackerKey, out var t) && t is SessionTracker { EndReason: not null })
            {
                FinalizeSession(e.Context, entry, ip, SessionOutcome.Cancelled, logSummary: true, timeouts);
                return;
            }

            FinalizeSession(e.Context, entry, ip, SessionOutcome.Faulted, logSummary: false, timeouts);

            // IOException "unexpected EOF / 0 bytes" happens when a plain-text client
            // connects to an Implicit-TLS port (port 465) or the client drops the
            // connection before the TLS handshake completes. This is a normal client
            // error, not a service defect — log the reason at Info without stack trace.
            if (e.Exception is System.IO.IOException ioEx &&
                (ioEx.Message.Contains("EOF", StringComparison.OrdinalIgnoreCase) ||
                 ioEx.Message.Contains("0 bytes", StringComparison.OrdinalIgnoreCase)))
            {
                _logger.LogInformation(
                    "[SmtpRelay] Session faulted for {Ip} on port {Port}: TLS handshake incomplete " +
                    "(client disconnected or connected without TLS to an Implicit-TLS port).",
                    ip, entry.Port);
                return;
            }

            // SocketException 10053/10054 (ConnectionAborted/ConnectionReset) wrapped in
            // IOException: the remote host closed the TCP connection before sending any
            // SMTP commands. This is the normal outcome of a TCP health-check probe
            // (e.g. PortMonitor) or a scanning tool that connects and immediately drops.
            // Log at Debug to suppress the per-check noise; the stack trace adds nothing.
            if (e.Exception is System.IO.IOException { InnerException: SocketException sockEx } &&
                sockEx.SocketErrorCode is SocketError.ConnectionAborted or SocketError.ConnectionReset)
            {
                _logger.LogDebug(
                    "[SmtpRelay] Session closed by remote host for {Ip} on port {Port} ({Error})",
                    ip, entry.Port, sockEx.SocketErrorCode);
                return;
            }

            _logger.LogWarning(e.Exception,
                "[SmtpRelay] Session faulted for {Ip} on port {Port}: {Reason}",
                ip, entry.Port, e.Exception?.Message ?? "unknown error");
        };

        server.SessionCancelled += (_, e) =>
        {
            using var sessionScope = SmtpSessionLog.Begin(_logger, e.Context);
            var ip = IpFilterService.GetRemoteIp(e.Context)?.ToString() ?? "unknown";
            if (_probeRegistry.IsProbeConnection(entry.Port, ip))
            {
                _logger.LogDebug("[SmtpRelay] Health-probe session cancelled for {Ip} on port {Port}", ip, entry.Port);
                return;
            }

            // Logged at Information with the full summary: a session the server ends is exactly
            // what an operator needs to see when a client claims it sent a message that never
            // arrived. Before 1.6.1 this line was Debug only. Without the service stopping, this
            // is the library's backstop limit, which the watchdog should have pre-empted.
            FinalizeSession(e.Context, entry, ip, SessionOutcome.Cancelled, logSummary: true, timeouts,
                _stoppingToken.IsCancellationRequested
                    ? DescribeCancellation(serviceStopping: true, timeouts.SessionSeconds)
                    : $"session time limit of {(int)timeouts.Backstop.TotalSeconds} s reached (library backstop)");
        };
    }
}
