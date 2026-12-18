using GraphMailer.Service.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GraphMailer.Service.Infrastructure.Validation;

/// <summary>
/// Validates SMTP options at startup.
///
/// Exchange Online / Graph API size constraints:
///   • Exchange Online hard maximum per message: 150 MB (organisational default ~35 MB)
///   • Graph API /me/sendMail endpoint: 4 MB total request body (≈ 3 MB raw message)
///   • Graph API createUploadSession: up to 150 MB
///
/// The Phase 3 queue processor will route messages automatically:
///   ≤ ~3 MB raw → sendMail (single POST)
///   > ~3 MB raw → createUploadSession + streaming upload
///
/// Validation rules:
///   • MaxSizeBytes ≤ 0 → startup failure (misconfiguration)
///   • MaxSizeBytes > 150 MB → startup warning (messages will be undeliverable)
///   • MaxRecipients outside 1–1000 → startup failure (outside Microsoft's range)
///   • IdleTimeoutSeconds outside 30–3600 → startup failure
///   • SessionTimeoutSeconds outside 60–7200, or below IdleTimeoutSeconds → startup failure
/// </summary>
internal sealed class SmtpOptionsValidator : IValidateOptions<SmtpOptions>
{
    /// <summary>Exchange Online absolute hard maximum (150 MB).</summary>
    internal const long ExchangeOnlineMaxBytes = 150L * 1024 * 1024; // 157,286,400

    /// <summary>Smallest recipient limit Exchange Online accepts for a mailbox.</summary>
    internal const int MinRecipients = 1;

    /// <summary>Largest recipient limit Exchange Online accepts for a mailbox.</summary>
    internal const int MaxRecipients = 1000;

    /// <summary>Allowed range of <see cref="SmtpOptions.IdleTimeoutSeconds"/>.</summary>
    internal const int MinIdleTimeoutSeconds = 30, MaxIdleTimeoutSeconds = 3600;

    /// <summary>Allowed range of <see cref="SmtpOptions.SessionTimeoutSeconds"/>.</summary>
    internal const int MinSessionTimeoutSeconds = 60, MaxSessionTimeoutSeconds = 7200;

    /// <summary>Upper bound of <see cref="SmtpOptions.MaxConnections"/> and <see cref="SmtpOptions.MaxConnectionsPerIp"/>.</summary>
    internal const int MaxConnectionLimit = 10_000;

    private readonly ILogger<SmtpOptionsValidator> _logger;

    public SmtpOptionsValidator(ILogger<SmtpOptionsValidator> logger)
    {
        _logger = logger;
    }

    public ValidateOptionsResult Validate(string? name, SmtpOptions options)
    {
        if (options.MaxSizeBytes <= 0)
            return ValidateOptionsResult.Fail(
                $"Smtp.MaxSizeBytes must be a positive value (configured: {options.MaxSizeBytes} bytes). " +
                "Set it to at least 1 024 bytes.");

        if (options.MaxSizeBytes > ExchangeOnlineMaxBytes)
            _logger.LogWarning(
                "[Smtp] MaxSizeBytes ({Configured:N0} B, {ConfiguredMb:F0} MB) exceeds Exchange Online's " +
                "hard limit of {Limit:N0} B (150 MB). Messages larger than 150 MB cannot be " +
                "delivered via Microsoft Graph API and will remain stuck in the queue indefinitely.",
                options.MaxSizeBytes, options.MaxSizeBytes / 1_048_576.0, ExchangeOnlineMaxBytes);

        // Hard failure rather than a clamp: a value outside Microsoft's range means the
        // operator misread their tenant setting, and silently substituting 500 would hide
        // that — either rejecting mail Exchange accepts or accepting mail it rejects.
        if (options.MaxRecipients is < MinRecipients or > MaxRecipients)
            return ValidateOptionsResult.Fail(
                $"Smtp.MaxRecipients must be between {MinRecipients} and {MaxRecipients} " +
                $"(configured: {options.MaxRecipients}). Exchange Online allows a mailbox's " +
                "RecipientLimits only within that range; the default is 500.");

        if (options.IdleTimeoutSeconds is < MinIdleTimeoutSeconds or > MaxIdleTimeoutSeconds)
            return ValidateOptionsResult.Fail(
                $"Smtp.IdleTimeoutSeconds must be between {MinIdleTimeoutSeconds} and {MaxIdleTimeoutSeconds} " +
                $"(configured: {options.IdleTimeoutSeconds}). The default is 300, the five minutes RFC 5321 asks for.");

        if (options.SessionTimeoutSeconds is < MinSessionTimeoutSeconds or > MaxSessionTimeoutSeconds)
            return ValidateOptionsResult.Fail(
                $"Smtp.SessionTimeoutSeconds must be between {MinSessionTimeoutSeconds} and {MaxSessionTimeoutSeconds} " +
                $"(configured: {options.SessionTimeoutSeconds}). The default is 600.");

        // A session limit below the idle limit would make the idle setting meaningless: every
        // waiting client would hit the session limit first.
        if (options.SessionTimeoutSeconds < options.IdleTimeoutSeconds)
            return ValidateOptionsResult.Fail(
                $"Smtp.SessionTimeoutSeconds ({options.SessionTimeoutSeconds}) must not be lower than " +
                $"Smtp.IdleTimeoutSeconds ({options.IdleTimeoutSeconds}).");

        if (options.MaxConnections is < 0 or > MaxConnectionLimit)
            return ValidateOptionsResult.Fail(
                $"Smtp.MaxConnections must be between 0 and {MaxConnectionLimit} (configured: {options.MaxConnections}). " +
                "The default is 200; 0 switches the limit off.");

        if (options.MaxConnectionsPerIp is < 0 or > MaxConnectionLimit)
            return ValidateOptionsResult.Fail(
                $"Smtp.MaxConnectionsPerIp must be between 0 and {MaxConnectionLimit} (configured: {options.MaxConnectionsPerIp}). " +
                "The default is 50; 0 switches the limit off.");

        return ValidateOptionsResult.Success;
    }
}
