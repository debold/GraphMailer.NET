using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration.Json;
using System.Security.Cryptography;

namespace GraphMailer.Service.Infrastructure.Encryption;

/// <summary>
/// JSON configuration provider that transparently decrypts values in the format ENC[...].
/// Values are encrypted with ASP.NET Core Data Protection; keys are stored in the Windows
/// Registry (HKLM\SOFTWARE\GraphMailer\DataProtection) or config/keys/ as fallback.
/// </summary>
internal sealed class EncryptedJsonConfigurationProvider : JsonConfigurationProvider
{
    private const string EncPrefix = "ENC[";
    private const string EncSuffix = "]";

    private readonly IDataProtector _protector;

    public EncryptedJsonConfigurationProvider(
        EncryptedJsonConfigurationSource source,
        IDataProtector protector)
        : base(source)
    {
        _protector = protector;
    }

    public override void Load()
    {
        base.Load();
        DropLoggingPipelineKeys();
        DecryptEncryptedValues();
    }

    private const string SerilogPrefix = "Serilog:";
    private const string MinimumLevelKey = "Serilog:MinimumLevel";

    /// <summary>
    /// Top-level <c>Serilog</c> settings found in the user configuration and ignored on the last
    /// load (e.g. <c>WriteTo</c>, <c>Using</c>). Empty when there were none. Read by the service
    /// at startup to warn the operator once.
    /// </summary>
    internal IReadOnlyList<string> IgnoredSerilogSettings { get; private set; } = [];

    /// <summary>
    /// Removes everything under <c>Serilog</c> except the minimum level.
    ///
    /// The logging pipeline is assembled from this configuration (<c>ReadFrom.Configuration</c>):
    /// a <c>WriteTo</c> entry names a sink, a file path and an output format, and <c>Using</c>
    /// names assemblies to load. Taken from <c>graphmailer.json</c>, that would let whoever can
    /// write that file make a service running as SYSTEM write chosen text to a chosen path.
    /// Sinks therefore come from the bundled <c>appsettings.json</c> only; the user file can set
    /// the log level, which is all the ConfigTool ever writes there.
    /// </summary>
    private void DropLoggingPipelineKeys()
    {
        var dropped = Data.Keys
            .Where(IsLoggingPipelineKey)
            .ToList();

        foreach (var key in dropped)
            Data.Remove(key);

        IgnoredSerilogSettings = [.. dropped
            .Select(k => k[SerilogPrefix.Length..].Split(':')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)];
    }

    internal static bool IsLoggingPipelineKey(string key)
    {
        if (!key.StartsWith(SerilogPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        return !key.Equals(MinimumLevelKey, StringComparison.OrdinalIgnoreCase)
            && !key.StartsWith(MinimumLevelKey + ":", StringComparison.OrdinalIgnoreCase);
    }

    private void DecryptEncryptedValues()
    {
        var encryptedKeys = Data
            .Where(kv => kv.Value is not null
                      && kv.Value.StartsWith(EncPrefix, StringComparison.Ordinal)
                      && kv.Value.EndsWith(EncSuffix, StringComparison.Ordinal))
            .Select(kv => kv.Key)
            .ToList();

        foreach (var key in encryptedKeys)
        {
            var raw = Data[key]!;
            var cipherText = raw[EncPrefix.Length..^EncSuffix.Length];

            try
            {
                Data[key] = _protector.Unprotect(cipherText);
            }
            catch (CryptographicException ex)
            {
                if (Source.Optional)
                {
                    // When the file is optional and decryption fails (e.g. key rotation or
                    // running without access to the production key ring), leave the raw
                    // ENC[...] placeholder in place and log a warning. The service can still
                    // start; the affected value will simply be treated as unconfigured.
                    Console.Error.WriteLine(
                        $"[GraphMailer] WARNING: Cannot decrypt config value for key '{key}'. " +
                        "Running without access to the Data Protection key ring? " +
                        $"({ex.GetType().Name}: {ex.Message})");
                    Data[key] = string.Empty;
                }
                else
                {
                    throw new InvalidOperationException(
                        $"[GraphMailer] Cannot decrypt configuration value for key '{key}'. " +
                        "The Data Protection key may have changed or been rotated. " +
                        "Re-enter the value via the dashboard to re-encrypt with the current key.",
                        ex);
                }
            }
        }
    }
}
