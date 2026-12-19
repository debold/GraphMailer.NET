using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Certificates;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Services;

namespace GraphMailer.Service.Infrastructure.Security;

internal enum ReadinessState
{
    /// <summary>Already as the service account needs it.</summary>
    Ok,

    /// <summary>Was not, and has just been put right.</summary>
    Fixed,

    /// <summary>Could not be checked; the switch may go ahead, and reverts itself if this matters.</summary>
    Warning,

    /// <summary>The service would not work under its own account. The switch is not offered.</summary>
    Blocked,
}

/// <param name="Name">What was checked ("Data folder", "TLS certificate").</param>
/// <param name="Detail">What was found, and for <see cref="ReadinessState.Blocked"/> what to do about it.</param>
internal sealed record ReadinessItem(string Name, ReadinessState State, string Detail);

/// <summary>
/// Everything the service reaches that LocalSystem may touch without being asked and its own
/// account may not: the data folder and the key store (permissions from <see cref="AccessHardening"/>),
/// the private keys of its certificates, and folders an administrator pointed it to. Run by the
/// ConfigTool, elevated, before it changes the account; whatever belongs to GraphMailer is put
/// right here, whatever belongs to somebody else is only reported.
/// </summary>
internal static class ServiceAccountReadiness
{
    /// <summary>True when nothing stands in the way of the switch.</summary>
    internal static bool CanSwitch(IEnumerable<ReadinessItem> items)
        => items.All(i => i.State != ReadinessState.Blocked);

    /// <summary>One line per item, for the confirmation dialog and the log.</summary>
    internal static string Format(IEnumerable<ReadinessItem> items)
        => string.Join(Environment.NewLine, items.Select(i => $"{Symbol(i.State)} {i.Name}: {i.Detail}"));

    private static string Symbol(ReadinessState state) => state switch
    {
        ReadinessState.Ok => "\u2713",
        ReadinessState.Fixed => "\u2713",
        ReadinessState.Warning => "!",
        _ => "\u2717",
    };

    /// <summary>Checks and prepares this installation. Never throws.</summary>
    internal static IReadOnlyList<ReadinessItem> Prepare(ConfigDocument doc)
    {
        if (!OperatingSystem.IsWindows())
            return [new("Windows service", ReadinessState.Blocked, "Service accounts exist on Windows only.")];

        try
        {
            return PrepareCore(doc);
        }
        catch (Exception ex)
        {
            return [new("Check", ReadinessState.Blocked, $"The installation could not be checked: {ex.Message}")];
        }
    }

    [SupportedOSPlatform("windows")]
    private static List<ReadinessItem> PrepareCore(ConfigDocument doc)
    {
        var items = new List<ReadinessItem>();

        var serviceSid = AccessHardening.TryResolveServiceSid();
        if (serviceSid is null)
        {
            items.Add(new("Windows service", ReadinessState.Blocked,
                "The service is not registered on this machine. Install it first."));
            return items;
        }

        // Data folder and key store: the same run as at every start, which grants the service
        // account its access. Anything it could not set is a reason not to switch.
        var problems = new List<string>();
        var changed = false;
        InstallationHardening.Run((severity, message) =>
        {
            if (severity == HardeningSeverity.Error) problems.Add(message);
            else if (severity == HardeningSeverity.Information) changed = true;
        });
        items.Add(problems.Count > 0
            ? new("Data folder and key store", ReadinessState.Blocked, string.Join(" ", problems))
            : new("Data folder and key store", changed ? ReadinessState.Fixed : ReadinessState.Ok,
                "The service account can read and write both."));

        foreach (var cert in SmtpCertificates(doc.Certificate))
            using (cert)
                items.Add(EnsureKeyAccess("TLS certificate", cert, serviceSid));

        var graph = new GraphApiOptions
        {
            ClientCertificateThumbprint = doc.GraphApi.ClientCertificateThumbprint,
            ClientCertificateSubjectName = doc.GraphApi.ClientCertificateSubjectName,
            ClientCertificateIssuer = doc.GraphApi.ClientCertificateIssuer,
        };
        using (var clientCert = GraphClientProvider.TryGetClientCertificate(graph))
        {
            if (clientCert is not null)
                items.Add(EnsureKeyAccess("Graph client certificate", clientCert, serviceSid));
            else if (graph.HasClientCertificate)
                items.Add(new("Graph client certificate", ReadinessState.Warning,
                    "The configured certificate was not found in the machine store."));
        }

        AddExternalDirectory(items, "Mail folder", doc.MailQueue.MailDir, serviceSid);
        AddExternalDirectory(items, "Backup folder", doc.Backup.Directory, serviceSid);

        return items;
    }

    // ── Certificates ─────────────────────────────────────────────────────────

    /// <summary>
    /// Every valid certificate the configured selector matches, not only the newest one: the
    /// service picks the newest at each start, so after a renewal it is another one.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static List<X509Certificate2> SmtpCertificates(ConfigDocument.CertSection section)
    {
        if (string.IsNullOrWhiteSpace(section.SubjectName)
            || !Enum.TryParse<StoreLocation>(section.StoreLocation, ignoreCase: true, out var location)
            || location != StoreLocation.LocalMachine
            || !Enum.TryParse<StoreName>(section.StoreName, ignoreCase: true, out var name))
            return [];

        try
        {
            using var store = new X509Store(name, location);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var now = DateTime.UtcNow;
            return [.. store.Certificates
                .Where(c => c.HasPrivateKey && c.NotAfter.ToUniversalTime() >= now)
                .Where(c => CertificateStoreService.SubjectMatches(c, section.SubjectName)
                         && (string.IsNullOrWhiteSpace(section.Issuer) || CertificateStoreService.IssuerMatches(c, section.Issuer)))];
        }
        catch (CryptographicException)
        {
            return [];
        }
    }

    /// <summary>
    /// Grants <paramref name="account"/> read access to the private key of <paramref name="cert"/>
    /// when it does not have it. Windows keeps a machine key as a file whose permissions decide
    /// who may use the key; that file is found by the key's unique name.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static ReadinessItem EnsureKeyAccess(string name, X509Certificate2 cert, SecurityIdentifier account)
    {
        var label = $"{cert.GetNameInfo(X509NameType.SimpleName, false)} (expires {cert.NotAfter:yyyy-MM-dd})";
        try
        {
            var file = FindKeyFile(cert);
            if (file is null)
                return new(name, ReadinessState.Warning,
                    $"{label}: the private key is not kept as a file on this machine (smart card, TPM or another key store), "
                    + "so its permissions could not be checked.");

            var info = new FileInfo(file);
            var security = info.GetAccessControl(AccessControlSections.Access);
            var hasRead = security
                .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Any(r => r.AccessControlType == AccessControlType.Allow
                       && r.IdentityReference.Equals(account)
                       && (r.FileSystemRights & FileSystemRights.Read) == FileSystemRights.Read);
            if (hasRead)
                return new(name, ReadinessState.Ok, $"{label}: the service account can use the private key.");

            security.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.Read, AccessControlType.Allow));
            info.SetAccessControl(security);
            return new(name, ReadinessState.Fixed, $"{label}: the service account was given read access to the private key.");
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new(name, ReadinessState.Blocked,
                $"{label}: the service account could not be given access to the private key ({ex.Message}). "
                + "In certlm.msc, use All Tasks, Manage Private Keys on the certificate and grant "
                + $"{ServiceAccount.VirtualAccountName} read access.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? FindKeyFile(X509Certificate2 cert)
    {
        string? uniqueName = null;
        using (var rsa = cert.GetRSAPrivateKey())
        {
            if (rsa is RSACng rsaCng) uniqueName = rsaCng.Key.UniqueName;
        }
        if (uniqueName is null)
        {
            using var ecdsa = cert.GetECDsaPrivateKey();
            if (ecdsa is ECDsaCng ecdsaCng) uniqueName = ecdsaCng.Key.UniqueName;
        }
        if (string.IsNullOrEmpty(uniqueName) || uniqueName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;

        var crypto = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Crypto");
        string[] folders =
        [
            Path.Combine(crypto, "Keys"),                 // CNG
            Path.Combine(crypto, "RSA", "MachineKeys"),   // CryptoAPI, RSA
            Path.Combine(crypto, "DSS", "MachineKeys"),
        ];
        return folders.Select(f => Path.Combine(f, uniqueName)).FirstOrDefault(File.Exists);
    }

    // ── Folders outside the data folder ──────────────────────────────────────

    [SupportedOSPlatform("windows")]
    internal static void AddExternalDirectory(List<ReadinessItem> items, string name, string? directory, SecurityIdentifier serviceSid)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return;

        string full;
        try
        {
            full = Path.GetFullPath(directory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return; // An unusable path is reported where it is configured.
        }

        var baseDir = Path.GetFullPath(AppPaths.BaseDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if ((full + Path.DirectorySeparatorChar).StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
            return;

        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            items.Add(new(name, ReadinessState.Warning,
                $"'{full}' is on the network. Under its own account the service reaches it as this computer's "
                + "account, exactly as it does as LocalSystem; its permissions were not checked."));
            return;
        }

        try
        {
            var info = new DirectoryInfo(full);
            if (!info.Exists)
            {
                items.Add(new(name, ReadinessState.Blocked,
                    $"'{full}' does not exist. Create it and grant {ServiceAccount.VirtualAccountName} Modify, or choose another folder."));
                return;
            }

            // The accounts the service's token carries besides its own name.
            HashSet<SecurityIdentifier> held =
            [
                serviceSid,
                new(WellKnownSidType.WorldSid, null),
                new(WellKnownSidType.AuthenticatedUserSid, null),
                new(WellKnownSidType.BuiltinUsersSid, null),
                new(WellKnownSidType.ServiceSid, null),
            ];
            var canModify = info.GetAccessControl(AccessControlSections.Access)
                .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Any(r => r.AccessControlType == AccessControlType.Allow
                       && held.Contains((SecurityIdentifier)r.IdentityReference)
                       && (r.FileSystemRights & FileSystemRights.Modify) == FileSystemRights.Modify
                       && (r.PropagationFlags & PropagationFlags.InheritOnly) == 0);

            items.Add(canModify
                ? new(name, ReadinessState.Ok, $"The service account can write to '{full}'.")
                : new(name, ReadinessState.Blocked,
                    $"The service account cannot write to '{full}'. GraphMailer does not change folders outside its data folder: "
                    + $"grant {ServiceAccount.VirtualAccountName} Modify on it (Properties, Security), then check again."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            items.Add(new(name, ReadinessState.Warning, $"The permissions of '{full}' could not be read ({ex.Message})."));
        }
    }
}
