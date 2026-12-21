using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Infrastructure.Security;
using GraphMailer.Service.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmtpServer;
using SmtpServer.Mail;
using SmtpServer.Protocol;
using SmtpServer.Storage;

namespace GraphMailer.Service.Infrastructure.Smtp;

/// <summary>
/// SmtpServer IMailboxFilter implementation.
///
/// Applies sender and recipient filter rules from config:
///  - AllowedSenders / BlockedSenders  → checked in CanAcceptFromAsync
///  - AllowedRecipients / BlockedRecipients → checked in CanDeliverToAsync
///  - Per-user FromRestrictions (if session is authenticated)
///
/// Also records blocked-sender attempts in IpBlockingService.
/// </summary>
internal sealed class SmtpMailboxFilter : MailboxFilter
{
    private readonly IpBlockingService _ipBlocking;
    private readonly AuthHandler _authHandler;
    private readonly IOptionsMonitor<SmtpAccessOptions> _access;
    private readonly IOptionsMonitor<SmtpOptions> _smtpOptions;
    private readonly IOptionsMonitor<SenderValidationOptions> _senderValidation;
    private readonly ITenantSenderDirectory _senderDirectory;
    private readonly ISenderRouter _senderRouter;
    private readonly IMetricsService _metrics;
    private readonly QueueStorageGuard _storage;
    private readonly ILogger<SmtpMailboxFilter> _logger;

    public SmtpMailboxFilter(
        IpBlockingService ipBlocking,
        AuthHandler authHandler,
        IOptionsMonitor<SmtpAccessOptions> access,
        IOptionsMonitor<SmtpOptions> smtpOptions,
        IOptionsMonitor<SenderValidationOptions> senderValidation,
        ITenantSenderDirectory senderDirectory,
        ISenderRouter senderRouter,
        IMetricsService metrics,
        QueueStorageGuard storage,
        ILogger<SmtpMailboxFilter> logger)
    {
        _ipBlocking = ipBlocking;
        _authHandler = authHandler;
        _access = access;
        _smtpOptions = smtpOptions;
        _senderValidation = senderValidation;
        _senderDirectory = senderDirectory;
        _senderRouter = senderRouter;
        _metrics = metrics;
        _storage = storage;
        _logger = logger;

        // Log the active filter rules once at startup so operators immediately
        // know which allow/block lists are in effect without opening the config file.
        var opts = access.CurrentValue;
        _logger.LogInformation(
            "[SmtpFilter] Active rules – Users: {Users}, IpWhitelist: {IpWL}, IpBlacklist: {IpBL}, " +
            "AllowedSenders: {AS}, BlockedSenders: {BS}, AllowedRecipients: {AR}, BlockedRecipients: {BR}",
            opts.Users.Count,
            opts.IpWhitelist.Count, opts.IpBlacklist.Count,
            opts.AllowedSenders.Count, opts.BlockedSenders.Count,
            opts.AllowedRecipients.Count, opts.BlockedRecipients.Count);

        // An IP rule that does not parse matches nothing, and nothing downstream says so: the
        // rule count above still includes it, and no rejection ever names it. On the blacklist
        // that means a rule the operator believes is blocking traffic is inert. The ConfigTool
        // validates its own input, but a hand-edited or migrated config never went through it.
        WarnAboutInvalidIpRules("IpBlacklist", opts.IpBlacklist);
        WarnAboutInvalidIpRules("IpWhitelist", opts.IpWhitelist);
    }

    /// <summary>Session property set on listeners that only accept mail over TLS.</summary>
    internal const string TlsRequiredKey = "Tls:Required";

    private static bool IsSecure(ISessionContext context)
    {
        try { return context.Pipe?.IsSecure ?? false; }
        catch (ObjectDisposedException) { return false; }
    }

    private void WarnAboutInvalidIpRules(string listName, IReadOnlyList<string> entries)
    {
        var invalid = IpFilterService.FindInvalidEntries(entries);
        if (invalid.Count == 0)
            return;

        _logger.LogWarning(
            "[SmtpFilter] {Count} entr(y/ies) in {List} are not a valid IP address or CIDR range and match nothing: {Entries}. " +
            "Correct them in the ConfigTool — until then these rules have no effect.",
            invalid.Count, listName, string.Join(", ", invalid));
    }

    public override async Task<bool> CanAcceptFromAsync(
        ISessionContext context,
        IMailbox from,
        int size,
        CancellationToken cancellationToken)
    {
        using var sessionScope = SmtpSessionLog.Begin(_logger, context);
        var opts = _access.CurrentValue;
        var remoteIp = IpFilterService.GetRemoteIp(context) ?? "unknown";
        var listenerPort = SmtpMessageStore.GetListenerPort(context);
        var address = $"{from.User}@{from.Host}";

        _logger.LogDebug("[SmtpFilter] MAIL FROM: <{Address}> from {Ip} (declared size: {Size} bytes)",
            address, remoteIp, size);

        // Warn early when the client declares a size that exceeds our limit.
        // SmtpServer will ultimately reject the DATA transfer itself, but without
        // this Warning there would be no log entry at all for a size rejection –
        // SaveAsync is not called when SmtpServer enforces MaxMessageSize internally.
        var maxSizeBytes = _smtpOptions.CurrentValue.MaxSizeBytes;
        if (size > 0 && size > maxSizeBytes)
        {
            _logger.LogWarning(
                "[SmtpFilter] MAIL FROM: declared size {DeclaredSize:N0} bytes from {Ip} exceeds " +
                "MaxSizeBytes limit ({Limit:N0} bytes); server will reject the message",
                size, remoteIp, maxSizeBytes);
            await RecordRejectionSafeAsync(RejectionReasons.SizeExceeded, remoteIp, listenerPort);
        }

        // IP whitelist / blacklist – network-level gate, evaluated before any
        // application logic so blacklisted IPs are rejected as early as possible.
        if (!IpFilterService.IsAllowed(remoteIp, opts.IpWhitelist, opts.IpBlacklist))
        {
            _logger.LogWarning(
                "[SmtpFilter] MAIL FROM rejected from {Ip}: {Reason}",
                remoteIp,
                IpFilterService.GetDenyReason(remoteIp, opts.IpWhitelist, opts.IpBlacklist));
            await RecordRejectionSafeAsync(
                IpFilterService.IsBlacklisted(remoteIp, opts.IpBlacklist)
                    ? RejectionReasons.IpBlacklist
                    : RejectionReasons.IpNotWhitelisted,
                remoteIp, listenerPort);
            return false;
        }

        // Dynamic IP blocking – reject at MAIL FROM rather than waiting until DATA.
        // Without this check a blocked IP would be allowed to send the full message
        // body before being rejected in SmtpMessageStore, wasting bandwidth and CPU.
        if (_ipBlocking.IsBlocked(remoteIp, out var blockedUntil))
        {
            _logger.LogWarning(
                "[SmtpFilter] MAIL FROM rejected from {Ip}: IP is blocked after repeated failures (until {Expires:HH:mm:ss} UTC)",
                remoteIp, blockedUntil);
            await RecordRejectionSafeAsync(RejectionReasons.IpBlocked, remoteIp, listenerPort);
            return false;
        }

        // "STARTTLS required": the listener offers STARTTLS, and this is where a client that
        // did not take it is stopped — before its sender, recipients or message are sent in
        // the clear. 530 with the text clients know from other servers, so they can react.
        if (context.Properties.ContainsKey(TlsRequiredKey) && !IsSecure(context))
        {
            _logger.LogWarning(
                "[SmtpFilter] MAIL FROM rejected from {Ip}: this listener requires STARTTLS and the connection is not encrypted",
                remoteIp);
            await RecordRejectionSafeAsync(RejectionReasons.TlsRequired, remoteIp, listenerPort);
            throw new SmtpResponseException(new SmtpResponse(
                SmtpReplyCode.AuthenticationRequired, "5.7.0 Must issue a STARTTLS command first"));
        }

        // Enforce authentication requirement: sessions on auth-required endpoints
        // must be authenticated before being allowed to send mail.
        if (context.Properties.TryGetValue("Auth:Required", out _) &&
            !context.Authentication.IsAuthenticated)
        {
            _logger.LogWarning(
                "[SmtpFilter] MAIL FROM rejected from {Ip}: authentication required but session is unauthenticated",
                remoteIp);
            await RecordRejectionSafeAsync(RejectionReasons.AuthRequired, remoteIp, listenerPort);
            return false;
        }

        // Reject sessions that attempted authentication but provided wrong credentials.
        // Applies even when AuthRequired = false: if you tried to authenticate and failed,
        // you must not be allowed to send.
        if (context.Properties.TryGetValue("Auth:Failed", out var failedUser))
        {
            _logger.LogWarning(
                "[SmtpFilter] MAIL FROM rejected from {Ip}: prior auth attempt failed (user: {User})",
                remoteIp, failedUser);
            await RecordRejectionSafeAsync(RejectionReasons.PriorAuthFailed, remoteIp, listenerPort);
            return false;
        }

        // Per-user from-restrictions (authenticated sessions only)
        if (context.Authentication.IsAuthenticated)
        {
            var username = context.Authentication.User;
            if (username is not null)
            {
                var restrictions = _authHandler.GetFromRestrictions(username);
                if (restrictions is not null && !MailAddressFilter.IsAllowed(address, restrictions, []))
                {
                    _ipBlocking.RecordFailure(remoteIp, "blockedSender");
                    _logger.LogWarning(
                        "[SmtpFilter] User {User} not allowed to send from {Address}",
                        username, address);
                    await RecordRejectionSafeAsync(RejectionReasons.FromRestriction, remoteIp, listenerPort);
                    return false;
                }
            }
        }

        if (!MailAddressFilter.IsAllowed(address, opts.AllowedSenders, opts.BlockedSenders))
        {
            _ipBlocking.RecordFailure(remoteIp, "blockedSender");
            _logger.LogWarning("[SmtpFilter] Sender {Address} rejected from {Ip}: {Reason}",
                address, remoteIp,
                MailAddressFilter.GetDenyReason(address, opts.AllowedSenders, opts.BlockedSenders));
            await RecordRejectionSafeAsync(RejectionReasons.BlockedSender, remoteIp, listenerPort);
            return false;
        }

        // Tenant sender validation: reject senders unknown to the Microsoft 365 tenant
        // so doomed messages fail here with a 550 instead of after 3 Graph retries.
        // The null reverse path ("@", NDRs) is exempt.
        var validation = _senderValidation.CurrentValue;
        if (validation.Enabled && address != "@" && !_senderRouter.HasExplicitRoute(address))
        {
            var result = await _senderDirectory.ValidateAsync(address, cancellationToken);

            // Not a directory entry, but inside one of our own mail domains — that is what a
            // mail-enabled public folder or a dynamic distribution group looks like, since
            // Graph cannot enumerate either. Accept only when the operator opted in.
            if (result == SenderLookupResult.KnownDomain && validation.AcceptMailboxlessSenders)
            {
                _logger.LogDebug(
                    "[SmtpFilter] Sender {Address} accepted from {Ip}: not in the directory but in a verified tenant domain",
                    address, remoteIp);
            }
            else if (result is SenderLookupResult.Unknown or SenderLookupResult.KnownDomain)
            {
                _ipBlocking.RecordFailure(remoteIp, "unknownSender");
                _logger.LogWarning(
                    "[SmtpFilter] Sender {Address} rejected from {Ip}: not found in Microsoft 365 tenant",
                    address, remoteIp);
                await RecordRejectionSafeAsync(RejectionReasons.UnknownSender, remoteIp, listenerPort);
                return false;
            }

            if (result == SenderLookupResult.Indeterminate && validation.FailClosed)
            {
                _logger.LogWarning(
                    "[SmtpFilter] Sender {Address} rejected from {Ip}: tenant validation unavailable and FailClosed is enabled",
                    address, remoteIp);
                await RecordRejectionSafeAsync(RejectionReasons.SenderValidationUnavailable, remoteIp, listenerPort);
                return false;
            }
        }

        // Last, so only a sender that passed every rule learns about the disk. 452 is temporary:
        // the client keeps the message and tries again, while the queue keeps the space it needs
        // to write retry times, move failed mail and send notifications.
        if (!_storage.HasRoom(out var freeMb))
        {
            _logger.LogWarning(
                "[SmtpFilter] MAIL FROM from {Ip} refused with 452: only {FreeMb} MB free disk space for the mail folder",
                remoteIp, freeMb);
            await RecordRejectionSafeAsync(RejectionReasons.InsufficientStorage, remoteIp, listenerPort);
            throw new SmtpResponseException(new SmtpResponse(
                SmtpReplyCode.InsufficientStorage, "4.3.1 Insufficient system storage, try again later"));
        }

        _logger.LogDebug("[SmtpFilter] Sender {Address} accepted from {Ip}", address, remoteIp);
        return true;
    }

    public override async Task<bool> CanDeliverToAsync(
        ISessionContext context,
        IMailbox to,
        IMailbox from,
        CancellationToken cancellationToken)
    {
        using var sessionScope = SmtpSessionLog.Begin(_logger, context);
        var opts = _access.CurrentValue;
        var address = $"{to.User}@{to.Host}";
        var remoteIp = IpFilterService.GetRemoteIp(context) ?? "unknown";

        _logger.LogDebug("[SmtpFilter] RCPT TO: <{Address}> from {Ip}", address, remoteIp);

        var allowed = MailAddressFilter.IsAllowed(address, opts.AllowedRecipients, opts.BlockedRecipients);
        if (!allowed)
        {
            _logger.LogWarning("[SmtpFilter] Recipient {Address} rejected: {Reason}",
                address,
                MailAddressFilter.GetDenyReason(address, opts.AllowedRecipients, opts.BlockedRecipients));
            await RecordRejectionSafeAsync(
                RejectionReasons.BlockedRecipient, remoteIp, SmtpMessageStore.GetListenerPort(context));
        }
        else
        {
            _logger.LogDebug("[SmtpFilter] Recipient {Address} accepted", address);
        }

        return allowed;
    }

    /// <summary>Rejection metrics must never influence the SMTP response — swallow all errors.</summary>
    private async Task RecordRejectionSafeAsync(string reason, string clientIp, int listenerPort)
    {
        try
        {
            await _metrics.RecordRejectionAsync(reason, clientIp, listenerPort);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[SmtpFilter] Failed to record rejection metric {Reason}", reason);
        }
    }
}
