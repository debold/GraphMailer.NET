namespace GraphMailer.Service.Infrastructure;

/// <summary>
/// Centralises all fixed filesystem paths used by the service and the config tool.
///
/// Fixed paths (always under BaseDir, not user-configurable):
///   BaseDir\config\graphmailer.json  – user-writable configuration file
///   BaseDir\logs\                    – rolling log files
///   BaseDir\data\                    – SQLite metrics database
///
/// Configurable paths (user can override in graphmailer.json):
///   mail\queue\, mail\sent\, mail\failed\  – mail queue subdirectories
///   (see <see cref="MailDir"/>; individual dirs use this as their parent)
///
/// Production base: <c>%ProgramData%\GraphMailer</c>
/// Override: set the environment variable <c>GRAPHMAILER_DATA_DIR</c> to a custom path.
///           This is intended for development and integration tests only.
/// </summary>
internal static class AppPaths
{
    private static readonly string _baseDir = ResolveBaseDir();

    /// <summary>Root data directory: %ProgramData%\GraphMailer (or GRAPHMAILER_DATA_DIR).</summary>
    internal static string BaseDir => _baseDir;

    /// <summary>Directory that contains <c>graphmailer.json</c> and the DataProtection key fallback.</summary>
    internal static string ConfigDir => Path.Combine(_baseDir, "config");

    /// <summary>Full path to the user-writable configuration file.</summary>
    internal static string ConfigFilePath => Path.Combine(ConfigDir, "graphmailer.json");

    /// <summary>Directory for rolling Serilog log files.</summary>
    internal static string LogsDir => Path.Combine(_baseDir, "logs");

    /// <summary>Directory for the SQLite metrics database.</summary>
    internal static string DataDir => Path.Combine(_baseDir, "data");

    /// <summary>Default parent directory for mail queue subdirectories.</summary>
    internal static string MailDir => Path.Combine(_baseDir, "mail");

    /// <summary>Default directory for encrypted configuration backups (*.gmbak).</summary>
    internal static string BackupsDir => Path.Combine(_baseDir, "backups");

    /// <summary>
    /// The mail folder in use: <paramref name="configured"/> (<c>MailQueue.MailDir</c>) when it
    /// is set, otherwise <see cref="MailDir"/>. Every reader of the queue, sent, failed and
    /// blocked folders goes through here, so a moved mail folder is honoured everywhere.
    /// </summary>
    internal static string ResolveMailDir(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? MailDir : configured;

    /// <summary>
    /// The backup folder in use: <paramref name="configured"/> (<c>Backup.Directory</c>) when it
    /// is set, otherwise <see cref="BackupsDir"/>.
    /// </summary>
    internal static string ResolveBackupsDir(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? BackupsDir : configured;

    private static string ResolveBaseDir()
    {
        var envOverride = Environment.GetEnvironmentVariable("GRAPHMAILER_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envOverride))
            return envOverride;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "GraphMailer");
    }
}
