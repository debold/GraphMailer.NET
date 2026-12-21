namespace GraphMailer.Service.Infrastructure.Config;

/// <summary>
/// Thrown when <c>graphmailer.json</c> contains syntactically invalid JSON,
/// is empty, contains a non-object root, or cannot be read from disk.
/// </summary>
internal sealed class ConfigLoadException : Exception
{
    public ConfigLoadException(string message, Exception? inner = null)
        : base(message, inner) { }
}

/// <summary>
/// Thrown by <see cref="ConfigService.Save"/> when <c>graphmailer.json</c> was written by a newer
/// version (higher schema version than this build). Saving would drop nothing — unknown keys are
/// kept — but it would stamp the older schema version, and the next update would run its
/// migrations over data that is already migrated (SMTP password hashes would be hashed again).
/// </summary>
internal sealed class ConfigSchemaTooNewException : Exception
{
    public ConfigSchemaTooNewException(int found, int supported)
        : base($"graphmailer.json has schema v{found}, newer than this build (v{supported}); it is not saved by this version.")
    {
        Found = found;
        Supported = supported;
    }

    public int Found { get; }
    public int Supported { get; }
}
