using System.Runtime.Versioning;
using Microsoft.Win32;

namespace GraphMailer.Service.Infrastructure.Security;

/// <summary>The kind of account the Windows service is registered to run under.</summary>
internal enum ServiceAccountKind
{
    /// <summary>The service is not registered, or its registration could not be read.</summary>
    Unknown,

    /// <summary>LocalSystem: full control over the machine. What every installation starts with.</summary>
    LocalSystem,

    /// <summary>
    /// <c>NT SERVICE\GraphMailer</c>, the service's own virtual account: no password, no profile
    /// to manage, and no rights beyond what is granted to it by name.
    /// </summary>
    Virtual,

    /// <summary>Anything else an administrator configured by hand (a domain or managed account).</summary>
    Other,
}

/// <summary>
/// Which account the GraphMailer service runs under, and the <c>sc.exe</c> arguments that change
/// it. Reading goes through the service's registration in the registry rather than through
/// <c>sc qc</c>, whose output would have to be parsed.
/// </summary>
internal static class ServiceAccount
{
    internal const string ServiceName = ServiceRegistration.Name;
    internal const string LocalSystemName = "LocalSystem";
    /// <summary>Same account <see cref="AccessHardening"/> grants access to; "NT SERVICE" is not translated by Windows.</summary>
    internal const string VirtualAccountName = @"NT SERVICE\GraphMailer";

    private const string ServiceKeyPath = @"SYSTEM\CurrentControlSet\Services\" + ServiceName;

    internal static ServiceAccountKind Classify(string? objectName)
    {
        var name = objectName?.Trim();
        if (string.IsNullOrEmpty(name))
            return ServiceAccountKind.Unknown;

        if (name.Equals(LocalSystemName, StringComparison.OrdinalIgnoreCase)
            || name.Equals(@".\LocalSystem", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(@"\SYSTEM", StringComparison.OrdinalIgnoreCase))
            return ServiceAccountKind.LocalSystem;

        return name.Equals(VirtualAccountName, StringComparison.OrdinalIgnoreCase)
            ? ServiceAccountKind.Virtual
            : ServiceAccountKind.Other;
    }

    /// <summary>The account name as registered, or null when the service is not registered.</summary>
    internal static string? ReadObjectName()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            return ReadObjectNameCore();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    internal static ServiceAccountKind Read() => Classify(ReadObjectName());

    /// <summary>
    /// Arguments for <c>sc.exe</c> that register the service under <paramref name="kind"/>. A
    /// virtual account has no password, and none may be passed: with <c>password= ""</c> Windows
    /// refuses the change with error 1057 (seen on Windows 11), without it the change succeeds.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Only LocalSystem and the virtual account can be set.</exception>
    internal static string ConfigArguments(ServiceAccountKind kind) => kind switch
    {
        ServiceAccountKind.Virtual => $"config \"{ServiceName}\" obj= \"{VirtualAccountName}\"",
        ServiceAccountKind.LocalSystem => $"config \"{ServiceName}\" obj= {LocalSystemName}",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The service can only be switched to LocalSystem or to its own account."),
    };

    /// <summary>How the account is named in the ConfigTool.</summary>
    internal static string Describe(ServiceAccountKind kind, string? objectName) => kind switch
    {
        ServiceAccountKind.LocalSystem => "LocalSystem",
        ServiceAccountKind.Virtual => VirtualAccountName,
        ServiceAccountKind.Other => objectName ?? "another account",
        _ => "unknown",
    };

    [SupportedOSPlatform("windows")]
    private static string? ReadObjectNameCore()
    {
        using var key = Registry.LocalMachine.OpenSubKey(ServiceKeyPath);
        return key?.GetValue("ObjectName") as string;
    }
}
