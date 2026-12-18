using System.Security.Cryptography;
using System.Text;

namespace GraphMailer.Service.Infrastructure.Security;

/// <summary>
/// How SMTP user passwords are stored: as a salted PBKDF2 hash, never in a form the password can
/// be read back from.
/// <para>
/// Format: <c>PBKDF2$sha256$&lt;iterations&gt;$&lt;salt, base64&gt;$&lt;hash, base64&gt;</c>. The parameters
/// travel with the value, so they can be raised later without touching stored passwords.
/// </para>
/// <para>
/// Until 1.7 the password was kept as <c>ENC[…]</c>, encrypted with the machine's key ring: whoever
/// could read the configuration and the key ring had every device's password in plain text. A hash
/// only allows checking a password that is presented.
/// </para>
/// </summary>
internal static class PasswordHash
{
    internal const string Prefix = "PBKDF2$";
    private const string Algorithm = "sha256";

    /// <summary>OWASP's 2023 figure for PBKDF2-HMAC-SHA256.</summary>
    internal const int Iterations = 600_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    // Bounds for values read from a file: enough to reject nonsense, loose enough for later changes.
    private const int MinIterations = 1_000;
    private const int MaxIterations = 10_000_000;

    /// <summary>Whether <paramref name="stored"/> is a well-formed hash of this kind.</summary>
    internal static bool IsHash(string? stored) => TryParse(stored, out _, out _, out _);

    /// <summary>Hashes <paramref name="password"/> with a new random salt.</summary>
    internal static string Create(string password) => Create(password, Iterations);

    /// <summary>For tests: the same with fewer iterations.</summary>
    internal static string Create(string password, int iterations)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"{Prefix}{Algorithm}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>
    /// Whether <paramref name="password"/> is the one <paramref name="stored"/> was made from.
    /// False for anything that is not a hash of this kind.
    /// </summary>
    internal static bool Verify(string password, string? stored)
    {
        if (password is null || !TryParse(stored, out var iterations, out var salt, out var expected))
            return false;

        var actual = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static bool TryParse(string? stored, out int iterations, out byte[] salt, out byte[] hash)
    {
        iterations = 0;
        salt = [];
        hash = [];

        if (stored is null || !stored.StartsWith(Prefix, StringComparison.Ordinal))
            return false;

        var parts = stored.Split('$');
        if (parts.Length != 5 || parts[1] != Algorithm)
            return false;

        if (!int.TryParse(parts[2], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out iterations)
            || iterations < MinIterations || iterations > MaxIterations)
            return false;

        try
        {
            salt = Convert.FromBase64String(parts[3]);
            hash = Convert.FromBase64String(parts[4]);
        }
        catch (FormatException)
        {
            return false;
        }

        return salt.Length >= 8 && hash.Length >= 16;
    }
}
