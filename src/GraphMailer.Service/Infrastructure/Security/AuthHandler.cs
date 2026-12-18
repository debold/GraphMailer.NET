using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Encryption;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;

namespace GraphMailer.Service.Infrastructure.Security;

/// <summary>
/// Validates SMTP user credentials.
///
/// Passwords in config may be stored as:
///  - <c>PBKDF2$…</c>: a salted hash (<see cref="PasswordHash"/>), what the service and the
///    ConfigTool write
///  - ENC[...]: the format up to 1.7, decrypted via Data Protection before comparison; converted
///    to a hash by the schema migration and by the next save
///  - Plaintext: compared directly (hand-edited file, until the next save)
/// </summary>
internal sealed class AuthHandler
{
    private readonly IOptionsMonitor<SmtpAccessOptions> _access;
    private readonly IDataProtector _protector;
    private readonly ILogger<AuthHandler> _logger;

    // A device that signs in for every message would pay the full key derivation each time.
    // After a successful check, a keyed digest of that password is remembered per stored hash,
    // so the same password is recognised again at once. The key lives only in this process, and
    // a changed password is a different stored hash, so nothing has to be invalidated.
    private readonly byte[] _recognitionKey = RandomNumberGenerator.GetBytes(32);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _recognised = new(StringComparer.Ordinal);
    private const int MaxRecognised = 2048;

    // What an unknown or disabled user's sign-in is checked against, so that it takes as long as
    // a wrong password for a real user and the response time does not reveal which names exist.
    private static readonly Lazy<string> DecoyHash = new(() => PasswordHash.Create(Guid.NewGuid().ToString("N")));

    public AuthHandler(
        IOptionsMonitor<SmtpAccessOptions> access,
        IDataProtectionProvider dpProvider,
        ILogger<AuthHandler> logger)
    {
        _access = access;
        _protector = dpProvider.CreateProtector(DataProtectionExtensions.ConfigPurpose);
        _logger = logger;
    }

    /// <summary>
    /// Returns true when the username exists, is enabled, and the password matches.
    /// Also returns true (with <paramref name="captureRequired"/> = true) when
    /// <c>CaptureNextPassword</c> is set — the caller is responsible for triggering
    /// the capture after returning success to the SMTP client.
    /// </summary>
    /// <summary>Overridable for unit tests.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    public bool ValidateUser(string username, string password, out bool captureRequired)
        => ValidateUser(username, password, out captureRequired, out _);

    /// <summary>
    /// Same as <see cref="ValidateUser(string,string,out bool)"/> but also reports
    /// why validation failed — for log messages only, never for the SMTP response
    /// (which must stay generic so clients can't probe for valid usernames).
    /// </summary>
    public bool ValidateUser(string username, string password, out bool captureRequired, out string? failureReason)
    {
        captureRequired = false;
        failureReason = null;

        var user = _access.CurrentValue.Users
            .FirstOrDefault(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase));

        if (user is null)
        {
            PasswordHash.Verify(password, DecoyHash.Value);
            failureReason = "unknown user";
            return false;
        }

        if (!user.Enabled)
        {
            PasswordHash.Verify(password, DecoyHash.Value);
            failureReason = "user is disabled";
            return false;
        }

        // Capture mode: accept any password from the correct username, trigger capture.
        // Warning, not Information: while the flag is set, ANYONE who knows the username
        // authenticates — the log is the operator's only signal that the window is open.
        if (PasswordCapturePolicy.IsOpen(user.CaptureNextPassword, user.CaptureExpiresAt, Clock.GetUtcNow()))
        {
            _logger.LogWarning(
                "[AuthHandler] Capture mode active for {Username} – accepting ANY password for this user until the capture completes " +
                "or its window ends ({Expires:u})",
                username, PasswordCapturePolicy.EndsAt(user.CaptureNextPassword, user.CaptureExpiresAt));
            captureRequired = true;
            return true;
        }

        // The window passed without a sign-in: the flag no longer opens anything, and the
        // stored password (if there is one) decides as usual.
        if (user.CaptureNextPassword)
            _logger.LogWarning(
                "[AuthHandler] The capture window for {Username} has ended – the sign-in is checked against the stored password. " +
                "Switch capture on again in the ConfigTool if the device has not signed in yet.",
                username);

        if (PasswordHash.IsHash(user.Password))
        {
            if (MatchesHash(password, user.Password!))
                return true;

            failureReason = "wrong password";
            return false;
        }

        // Formats from before the hash: an ENC[...] value the migration could not convert, or a
        // password typed into the file by hand.
        var storedPassword = Decrypt(user.Password);
        if (storedPassword is null)
        {
            failureReason = "no usable password configured";
            return false;
        }

        // Constant-time comparison: unlike ==, this does not stop at the first differing byte, so
        // response times do not reveal a matching prefix.
        var storedBytes = System.Text.Encoding.UTF8.GetBytes(storedPassword);
        var inputBytes = System.Text.Encoding.UTF8.GetBytes(password);
        if (CryptographicOperations.FixedTimeEquals(storedBytes, inputBytes))
            return true;

        failureReason = "wrong password";
        return false;
    }

    /// <summary>
    /// Returns the per-user FromRestrictions list, or null if the user
    /// has none defined (caller should fall back to global AllowedSenders).
    /// </summary>
    public IReadOnlyList<string>? GetFromRestrictions(string username)
    {
        var user = _access.CurrentValue.Users
            .FirstOrDefault(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase));

        if (user is null || user.FromRestrictions.Count == 0)
            return null;

        return user.FromRestrictions;
    }

    // -------------------------------------------------------------------------

    private bool MatchesHash(string password, string stored)
    {
        var digest = HMACSHA256.HashData(_recognitionKey, System.Text.Encoding.UTF8.GetBytes(password));
        if (_recognised.TryGetValue(stored, out var known))
        {
            if (CryptographicOperations.FixedTimeEquals(known, digest))
                return true;
            // A different password than the one seen before: fall through to the full check,
            // which costs an attacker as much as a first attempt.
        }

        if (!PasswordHash.Verify(password, stored))
            return false;

        if (_recognised.Count >= MaxRecognised)
            _recognised.Clear();
        _recognised[stored] = digest;
        return true;
    }

    private string? Decrypt(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return null;

        if (!stored.StartsWith("ENC[", StringComparison.Ordinal))
            return stored; // plaintext – accepted during initial setup

        try
        {
            var payload = stored[4..^1]; // strip ENC[ ... ]
            return _protector.Unprotect(payload);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AuthHandler] Failed to decrypt password: {Error}", ex.Message);
            return null;
        }
    }
}
