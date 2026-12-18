using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace GraphMailer.Service.Infrastructure.Security;

/// <summary>What one hardening pass did, for the caller to log.</summary>
/// <param name="Target">The directory or registry key that was examined.</param>
/// <param name="Changed">True when permissions were (re)written; false when they were already in place.</param>
/// <param name="ForeignOwners">
/// Existing entries that belonged to an account other than SYSTEM, Administrators or the service
/// account before the pass — "path (owner)". Capped at <see cref="AccessHardening.MaxReportedEntries"/>.
/// </param>
/// <param name="ForeignOwnerCount">Total number of such entries, beyond the cap.</param>
/// <param name="Problems">Everything that could not be done. Empty on full success.</param>
internal sealed record HardeningReport(
    string Target,
    bool Changed,
    IReadOnlyList<string> ForeignOwners,
    int ForeignOwnerCount,
    IReadOnlyList<string> Problems)
{
    internal bool Succeeded => Problems.Count == 0;
}

/// <summary>
/// Restricts the data directory and the Data Protection key ring to SYSTEM, Administrators and
/// the service account.
///
/// Both locations are created at run time and would otherwise keep what they inherit:
/// <c>%ProgramData%</c> lets every local user read all files and add new ones in any folder, and
/// <c>HKLM\SOFTWARE</c> lets every local user read. With the key ring protected by machine-wide
/// DPAPI, read access to both is all it takes to decrypt every <c>ENC[...]</c> value, and write
/// access to the folders is enough to drop mail into the queue or to become the owner of the
/// next <c>graphmailer.json</c>.
///
/// Design rules:
/// <list type="bullet">
///   <item>Never throws. A relay that cannot tighten its permissions still has to relay; every
///   failure is returned in <see cref="HardeningReport.Problems"/> for the caller to log.</item>
///   <item>Existing content is reset too, including its owner: an account that created a file
///   keeps control over it through ownership, whatever the folder's permissions say later.</item>
///   <item>The expensive walk over existing content runs once. A marker file records that it
///   finished; from then on nobody but the trusted accounts can create anything below the root,
///   so new entries can only inherit the right permissions.</item>
///   <item>Reparse points (junctions, symlinks) are never followed and never changed — resetting
///   "through" one would rewrite the permissions of whatever it points at.</item>
/// </list>
///
/// The service account <c>NT SERVICE\GraphMailer</c> is granted access already, although the
/// service still runs as LocalSystem: no process carries that identity until the service is
/// switched to it, so the entry is inert today and saves a second permission migration later.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class AccessHardening
{
    internal const string ServiceAccountDomain = "NT SERVICE";
    internal const string ServiceAccountName = "GraphMailer";

    /// <summary>Registry key that holds the key ring (and the installer's own values).</summary>
    internal const string RegistryRootPath = @"SOFTWARE\GraphMailer";

    /// <summary>Written into the data directory once the walk over existing content is complete.</summary>
    internal const string MarkerFileName = ".permissions";

    /// <summary>Bump when the permission layout changes, so existing installations are walked again.</summary>
    internal const string MarkerVersion = "1";

    internal const int MaxReportedEntries = 25;

    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier AdministratorsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>Accounts whose access to the data directory makes it readable by ordinary users.</summary>
    private static readonly SecurityIdentifier[] BroadSids =
    [
        new(WellKnownSidType.BuiltinUsersSid, null),
        new(WellKnownSidType.AuthenticatedUserSid, null),
        new(WellKnownSidType.WorldSid, null),
        new(WellKnownSidType.InteractiveSid, null),
        new(WellKnownSidType.AnonymousSid, null),
        // Every packaged (Store, sandboxed) app of every user; Windows grants these on many
        // system locations, the registry among them.
        new("S-1-15-2-1"),  // ALL APPLICATION PACKAGES
        new("S-1-15-2-2"),  // ALL RESTRICTED APPLICATION PACKAGES
    ];

    /// <summary>
    /// The service's own identity, or null while the service is not registered on this machine
    /// (development runs, tests) — the name only resolves once the service exists.
    /// </summary>
    internal static SecurityIdentifier? TryResolveServiceSid()
    {
        try
        {
            return (SecurityIdentifier)new NTAccount(ServiceAccountDomain, ServiceAccountName)
                .Translate(typeof(SecurityIdentifier));
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            return null;
        }
    }

    // ── Data directory ───────────────────────────────────────────────────────

    /// <summary>
    /// Restricts <paramref name="directory"/> and everything in it. Creates the directory, already
    /// restricted, when it does not exist yet.
    /// </summary>
    /// <param name="serviceSid">Additional account to grant Modify; null grants none.</param>
    /// <param name="owner">New owner of the tree. Defaults to Administrators; overridable for tests.</param>
    internal static HardeningReport HardenDirectory(
        string directory, SecurityIdentifier? serviceSid, SecurityIdentifier? owner = null)
    {
        var problems = new List<string>();
        var foreign = new List<string>();
        var foreignCount = 0;
        var changed = false;
        owner ??= AdministratorsSid;

        try
        {
            var root = new DirectoryInfo(directory);
            var desired = BuildDirectorySecurity(serviceSid, owner);

            if (!root.Exists)
            {
                // Born restricted: there is no moment in which the folder exists with the
                // permissions it would inherit from %ProgramData%.
                Directory.CreateDirectory(Path.GetDirectoryName(root.FullName.TrimEnd(Path.DirectorySeparatorChar))!);
                root.Create(desired);
                WriteMarker(root.FullName);
                return new HardeningReport(directory, true, foreign, 0, problems);
            }

            if (root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                problems.Add(
                    $"'{directory}' is a junction or symbolic link. Its permissions were left alone — replace it with a real folder.");
                return new HardeningReport(directory, false, foreign, 0, problems);
            }

            var current = root.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            var trusted = TrustedSids(serviceSid, owner);
            var rootInPlace = IsRestricted(current, trusted) && GrantsAccess(current, serviceSid);
            var walked = MarkerIsCurrent(root.FullName);

            if (rootInPlace && walked)
                return new HardeningReport(directory, false, foreign, 0, problems);

            // Root first: from here on nobody else can add anything below it, so the walk that
            // follows cannot be raced by new files appearing behind it.
            if (!rootInPlace)
            {
                NoteForeignOwner(root.FullName, current, trusted, foreign, ref foreignCount);
                root.SetAccessControl(desired);
                changed = true;
            }

            if (!walked)
            {
                ResetChildren(root, trusted, owner, foreign, ref foreignCount, problems);
                changed = true;

                // Only a complete walk is recorded: with problems the next start tries again.
                if (problems.Count == 0)
                    WriteMarker(root.FullName);
            }
        }
        catch (Exception ex) when (IsAccessProblem(ex))
        {
            problems.Add($"'{directory}': {ex.Message}");
        }

        return new HardeningReport(directory, changed, foreign, foreignCount, problems);
    }

    /// <summary>
    /// The broad accounts (Users, Authenticated Users, Everyone, Interactive) that have any access
    /// to <paramref name="directory"/>. Empty when there are none, the directory does not exist or
    /// its permissions cannot be read. For folders the service uses but does not own — a custom
    /// mail or backup directory — which are reported, never changed.
    /// </summary>
    internal static IReadOnlyList<string> FindBroadAccess(string directory)
    {
        try
        {
            var info = new DirectoryInfo(directory);
            if (!info.Exists) return [];

            var rules = info.GetAccessControl(AccessControlSections.Access)
                .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));

            return [.. rules.Cast<FileSystemAccessRule>()
                .Where(r => r.AccessControlType == AccessControlType.Allow)
                .Select(r => (SecurityIdentifier)r.IdentityReference)
                .Where(sid => BroadSids.Contains(sid))
                .Distinct()
                .Select(DisplayName)];
        }
        catch (Exception ex) when (IsAccessProblem(ex))
        {
            return [];
        }
    }

    internal static DirectorySecurity BuildDirectorySecurity(SecurityIdentifier? serviceSid, SecurityIdentifier owner)
    {
        const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(owner);
        security.AddAccessRule(new FileSystemAccessRule(
            SystemSid, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            AdministratorsSid, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));

        // Modify, not FullControl: the service account has to read and write its data, not to
        // change who else may.
        if (serviceSid is not null)
            security.AddAccessRule(new FileSystemAccessRule(
                serviceSid, FileSystemRights.Modify, Inherit, PropagationFlags.None, AccessControlType.Allow));

        return security;
    }

    private static void ResetChildren(
        DirectoryInfo directory, HashSet<SecurityIdentifier> trusted, SecurityIdentifier owner,
        List<string> foreign, ref int foreignCount, List<string> problems)
    {
        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = directory.EnumerateFileSystemInfos().ToList();
        }
        catch (Exception ex) when (IsAccessProblem(ex))
        {
            problems.Add($"'{directory.FullName}' could not be listed: {ex.Message}");
            return;
        }

        foreach (var entry in entries)
        {
            if (entry.Name.Equals(MarkerFileName, StringComparison.OrdinalIgnoreCase) && entry is FileInfo)
                continue;

            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                problems.Add(
                    $"'{entry.FullName}' is a junction or symbolic link and was left alone. " +
                    "GraphMailer never creates one here — check where it points and remove it.");
                continue;
            }

            try
            {
                ResetEntry(entry, trusted, owner, foreign, ref foreignCount);
            }
            catch (Exception ex) when (IsAccessProblem(ex))
            {
                problems.Add($"'{entry.FullName}': {ex.Message}");
                continue;
            }

            if (entry is DirectoryInfo child)
                ResetChildren(child, trusted, owner, foreign, ref foreignCount, problems);
        }
    }

    /// <summary>
    /// Leaves the entry with inherited permissions only and the trusted owner. An empty,
    /// unprotected access list is exactly that: every explicit entry gone, inheritance on.
    /// </summary>
    private static void ResetEntry(
        FileSystemInfo entry, HashSet<SecurityIdentifier> trusted, SecurityIdentifier owner,
        List<string> foreign, ref int foreignCount)
    {
        if (entry is DirectoryInfo dir)
        {
            NoteForeignOwner(dir.FullName, dir.GetAccessControl(AccessControlSections.Owner), trusted, foreign, ref foreignCount);
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            security.SetOwner(owner);
            dir.SetAccessControl(security);
        }
        else if (entry is FileInfo file)
        {
            NoteForeignOwner(file.FullName, file.GetAccessControl(AccessControlSections.Owner), trusted, foreign, ref foreignCount);
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            security.SetOwner(owner);
            file.SetAccessControl(security);
        }
    }

    private static void NoteForeignOwner(
        string path, ObjectSecurity security, HashSet<SecurityIdentifier> trusted,
        List<string> foreign, ref int foreignCount)
    {
        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier ownerSid || trusted.Contains(ownerSid))
            return;

        foreignCount++;
        if (foreign.Count < MaxReportedEntries)
            foreign.Add($"{path} ({DisplayName(ownerSid)})");
    }

    private static bool MarkerIsCurrent(string directory)
    {
        try
        {
            var marker = Path.Combine(directory, MarkerFileName);
            return File.Exists(marker) && File.ReadAllText(marker).Trim() == MarkerVersion;
        }
        catch (Exception ex) when (IsAccessProblem(ex))
        {
            return false;
        }
    }

    private static void WriteMarker(string directory)
        => AtomicFile.WriteAllText(Path.Combine(directory, MarkerFileName), MarkerVersion);

    // ── Registry ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Restricts <c>HKLM\SOFTWARE\GraphMailer</c> (key ring included) and creates it when missing.
    /// </summary>
    internal static HardeningReport HardenRegistry(SecurityIdentifier? serviceSid)
        => HardenRegistryKey(Registry.LocalMachine, RegistryRootPath, serviceSid);

    /// <param name="hive">Hive to work in — tests pass a scratch key instead of HKLM.</param>
    /// <param name="owner">New owner of the key tree. Defaults to Administrators; overridable for tests.</param>
    internal static HardeningReport HardenRegistryKey(
        RegistryKey hive, string path, SecurityIdentifier? serviceSid, SecurityIdentifier? owner = null)
    {
        var target = $@"{hive.Name}\{path}";
        var problems = new List<string>();
        var foreign = new List<string>();
        var foreignCount = 0;
        var changed = false;
        owner ??= AdministratorsSid;

        try
        {
            var trusted = TrustedSids(serviceSid, owner);
            var desired = BuildRegistrySecurity(serviceSid, owner);

            using (var probe = hive.OpenSubKey(path, writable: false))
            {
                if (probe is null)
                {
                    // Born restricted, like the directory.
                    using var created = hive.CreateSubKey(
                        path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.None, desired);
                    return new HardeningReport(target, true, foreign, 0, problems);
                }

                var current = probe.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
                if (IsRestricted(current, trusted) && GrantsAccess(current, serviceSid))
                    return new HardeningReport(target, false, foreign, 0, problems);

                NoteForeignOwner(target, current, trusted, foreign, ref foreignCount);
            }

            const RegistryRights Needed =
                RegistryRights.ReadKey | RegistryRights.ChangePermissions | RegistryRights.TakeOwnership;

            using var root = hive.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, Needed)
                ?? throw new IOException("The key disappeared while its permissions were being set.");
            root.SetAccessControl(desired);
            changed = true;

            ResetSubKeys(root, target, trusted, owner, foreign, ref foreignCount, problems);
        }
        catch (Exception ex) when (IsAccessProblem(ex))
        {
            problems.Add($"'{target}': {ex.Message}");
        }

        return new HardeningReport(target, changed, foreign, foreignCount, problems);
    }

    internal static RegistrySecurity BuildRegistrySecurity(SecurityIdentifier? serviceSid, SecurityIdentifier owner)
    {
        var security = new RegistrySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(owner);
        security.AddAccessRule(new RegistryAccessRule(
            SystemSid, RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new RegistryAccessRule(
            AdministratorsSid, RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));

        // Read and write: Data Protection rotates its keys, so the service has to add values.
        if (serviceSid is not null)
            security.AddAccessRule(new RegistryAccessRule(
                serviceSid, RegistryRights.ReadKey | RegistryRights.WriteKey,
                InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));

        return security;
    }

    private static void ResetSubKeys(
        RegistryKey parent, string parentName, HashSet<SecurityIdentifier> trusted, SecurityIdentifier owner,
        List<string> foreign, ref int foreignCount, List<string> problems)
    {
        const RegistryRights Needed =
            RegistryRights.ReadKey | RegistryRights.ChangePermissions | RegistryRights.TakeOwnership;

        foreach (var name in parent.GetSubKeyNames())
        {
            var childName = $@"{parentName}\{name}";
            try
            {
                using var child = parent.OpenSubKey(name, RegistryKeyPermissionCheck.ReadWriteSubTree, Needed);
                if (child is null) continue;

                NoteForeignOwner(childName, child.GetAccessControl(AccessControlSections.Owner), trusted, foreign, ref foreignCount);

                var security = new RegistrySecurity();
                security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                security.SetOwner(owner);
                child.SetAccessControl(security);

                ResetSubKeys(child, childName, trusted, owner, foreign, ref foreignCount, problems);
            }
            catch (Exception ex) when (IsAccessProblem(ex))
            {
                problems.Add($"'{childName}': {ex.Message}");
            }
        }
    }

    // ── Shared ───────────────────────────────────────────────────────────────

    private static HashSet<SecurityIdentifier> TrustedSids(SecurityIdentifier? serviceSid, SecurityIdentifier owner)
    {
        var trusted = new HashSet<SecurityIdentifier> { SystemSid, AdministratorsSid, owner };
        if (serviceSid is not null) trusted.Add(serviceSid);
        return trusted;
    }

    /// <summary>
    /// True when the object inherits nothing, grants access to trusted accounts only and belongs
    /// to one of them.
    /// </summary>
    internal static bool IsRestricted(CommonObjectSecurity security, HashSet<SecurityIdentifier> trusted)
    {
        if (!security.AreAccessRulesProtected)
            return false;

        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier ownerSid || !trusted.Contains(ownerSid))
            return false;

        return security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<AccessRule>()
            .All(rule => rule.AccessControlType == AccessControlType.Deny
                      || trusted.Contains((SecurityIdentifier)rule.IdentityReference));
    }

    /// <summary>True when <paramref name="sid"/> has an allow entry — or there is no such account to grant.</summary>
    private static bool GrantsAccess(CommonObjectSecurity security, SecurityIdentifier? sid)
        => sid is null
        || security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<AccessRule>()
            .Any(rule => rule.AccessControlType == AccessControlType.Allow
                      && sid.Equals(rule.IdentityReference));

    private static string DisplayName(SecurityIdentifier sid)
    {
        try
        {
            return sid.Translate(typeof(NTAccount)).Value;
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            return sid.Value;
        }
    }

    /// <summary>
    /// Everything a permission change can fail with: no rights, the object in use or gone, an
    /// owner this process may not assign, a privilege it does not hold.
    /// </summary>
    private static bool IsAccessProblem(Exception ex)
        => ex is UnauthorizedAccessException
              or IOException
              or System.Security.SecurityException
              or InvalidOperationException
              or PrivilegeNotHeldException
              or ArgumentException;
}
