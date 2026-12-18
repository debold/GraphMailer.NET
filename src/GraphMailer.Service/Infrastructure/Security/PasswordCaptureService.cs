using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Infrastructure.Encryption;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GraphMailer.Service.Infrastructure.Security;

/// <summary>
/// Reads the per-user <c>CaptureNextPassword</c> flag from the current options snapshot,
/// and — when triggered — writes the encrypted password back to <c>graphmailer.json</c>
/// via <see cref="ConfigService"/>.
///
/// Design notes:
/// - Uses <see cref="IOptionsMonitor{T}"/> so the flag is always current without a restart.
/// - <see cref="CaptureAsync"/> is intentionally fire-and-forget from the SMTP pipeline:
///   the AUTH response is already sent before this writes to disk; any I/O error is logged
///   but never propagated to the caller.
/// - Writing is serialised through a <see cref="SemaphoreSlim"/> to avoid concurrent edits
///   when two captures arrive at nearly the same time (unlikely but possible in theory).
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "The only disposable field is a SemaphoreSlim that never allocates a wait handle; disposing it would only add ObjectDisposedException races during shutdown.")]
internal sealed class PasswordCaptureService : IPasswordCaptureService
{
    private readonly IOptionsMonitor<SmtpAccessOptions> _access;
    private readonly IDataProtector _protector;
    private readonly ILogger<PasswordCaptureService> _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    // Overridable for unit tests (AppPaths is fixed per process).
    internal string ConfigPath { get; set; } = AppPaths.ConfigFilePath;

    public PasswordCaptureService(
        IOptionsMonitor<SmtpAccessOptions> access,
        IDataProtectionProvider dpProvider,
        ILogger<PasswordCaptureService> logger)
    {
        _access = access;
        _protector = dpProvider.CreateProtector(DataProtectionExtensions.ConfigPurpose);
        _logger = logger;
    }

    /// <summary>Overridable for unit tests.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    public bool IsCaptureEnabled(string username)
        => _access.CurrentValue.Users
            .Any(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase)
                   && PasswordCapturePolicy.IsOpen(u.CaptureNextPassword, u.CaptureExpiresAt, Clock.GetUtcNow()));

    public async Task ExpireStaleAsync(DateTimeOffset now)
    {
        // Cheap check on the options snapshot first: the file is only opened when there is
        // something to clear.
        if (!_access.CurrentValue.Users.Any(u => PasswordCapturePolicy.IsExpired(u.CaptureNextPassword, u.CaptureExpiresAt, now)))
            return;

        await _writeLock.WaitAsync();
        try
        {
            var svc = new ConfigService(ConfigPath, _protector);
            var doc = svc.Load();

            var expired = doc.Access.Users
                .Where(u => PasswordCapturePolicy.IsExpired(u.CaptureNextPassword, u.CaptureExpiresAt, now))
                .ToList();
            if (expired.Count == 0)
                return;

            foreach (var user in expired)
            {
                user.CaptureNextPassword = false;
                user.CaptureExpiresAt = null;
            }

            svc.Save(doc);

            foreach (var user in expired)
                _logger.LogWarning(
                    "[PasswordCapture] The capture window for user {Username} ended without a sign-in – capture was switched off. " +
                    "Switch it on again in the ConfigTool when the device is ready to sign in.",
                    user.Username);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PasswordCapture] Failed to switch off expired password captures: {Error}", ex.Message);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task CaptureAsync(string username, string password)
    {
        await _writeLock.WaitAsync();
        try
        {
            _logger.LogInformation("[PasswordCapture] Capturing password for user {Username}", username);

            var svc = new ConfigService(ConfigPath, _protector);
            var doc = svc.Load();

            var user = doc.Access.Users
                .FirstOrDefault(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase));

            if (user is null)
            {
                _logger.LogWarning("[PasswordCapture] User {Username} not found in config – skipping capture", username);
                return;
            }

            if (PasswordCapturePolicy.IsExpired(user.CaptureNextPassword, user.CaptureExpiresAt, Clock.GetUtcNow()))
            {
                _logger.LogWarning("[PasswordCapture] The capture window for {Username} has ended – password not stored", username);
                return;
            }

            if (!user.CaptureNextPassword)
            {
                // Race: another thread already captured and cleared the flag
                _logger.LogDebug("[PasswordCapture] CaptureNextPassword already cleared for {Username}", username);
                return;
            }

            user.Password = password;          // ConfigService.Save() encrypts it as ENC[...]
            user.CaptureNextPassword = false;
            user.CaptureExpiresAt = null;

            svc.Save(doc);

            _logger.LogInformation("[PasswordCapture] Password captured and persisted for user {Username}", username);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PasswordCapture] Failed to persist captured password for {Username}: {Error}",
                username, ex.Message);
        }
        finally
        {
            _writeLock.Release();
        }
    }
}
