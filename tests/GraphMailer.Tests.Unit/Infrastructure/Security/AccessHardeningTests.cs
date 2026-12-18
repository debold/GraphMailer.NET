using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using GraphMailer.Service.Infrastructure.Security;
using Microsoft.Win32;

namespace GraphMailer.Tests.Unit.Infrastructure.Security;

/// <summary>
/// The data directory and the key ring are created at run time and inherit permissions that let
/// every local user read them. These tests run the hardening against scratch locations.
///
/// They do not need elevation: the current user stands in for both the owner and the service
/// account, so the test keeps access to what it has to clean up. Which accounts production uses
/// is covered by the Build*Security tests.
/// </summary>
public sealed class AccessHardeningTests : IDisposable
{
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;
    private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "gm-acl-" + Guid.NewGuid().ToString("N"));
    private readonly string _regPath = @"Software\GraphMailerTests-" + Guid.NewGuid().ToString("N");

    private string DataDir => Path.Combine(_scratch, "GraphMailer");

    public AccessHardeningTests() => Directory.CreateDirectory(_scratch);

    public void Dispose()
    {
        try { Directory.Delete(_scratch, recursive: true); } catch { /* best-effort */ }

        try
        {
            // The hardened key grants the "service account" read/write but not delete: as its
            // owner, hand ourselves full control first.
            using (var key = Registry.CurrentUser.OpenSubKey(
                       _regPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions))
            {
                if (key is not null)
                {
                    var open = new RegistrySecurity();
                    open.SetAccessRuleProtection(true, false);
                    open.AddAccessRule(new RegistryAccessRule(Me, RegistryRights.FullControl,
                        InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                    key.SetAccessControl(open);
                }
            }
            Registry.CurrentUser.DeleteSubKeyTree(_regPath, throwOnMissingSubKey: false);
        }
        catch { /* best-effort */ }
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static List<FileSystemAccessRule> Rules(FileSystemSecurity security, bool inherited)
        => [.. security.GetAccessRules(true, inherited, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()];

    private static void GrantEveryone(FileSystemInfo entry)
    {
        if (entry is DirectoryInfo dir)
        {
            var s = dir.GetAccessControl();
            s.AddAccessRule(new FileSystemAccessRule(Everyone, FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            dir.SetAccessControl(s);
        }
        else
        {
            var file = (FileInfo)entry;
            var s = file.GetAccessControl();
            s.AddAccessRule(new FileSystemAccessRule(Everyone, FileSystemRights.Modify, AccessControlType.Allow));
            file.SetAccessControl(s);
        }
    }

    private static bool Grants(FileSystemSecurity security, SecurityIdentifier sid)
        => Rules(security, inherited: true).Any(r => r.AccessControlType == AccessControlType.Allow && sid.Equals(r.IdentityReference));

    /// <summary>An installation as an earlier version left it: everything inherits, some of it wide open.</summary>
    private (DirectoryInfo Root, FileInfo Config, FileInfo Queued) CreateLegacyTree()
    {
        var root = Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(Path.Combine(DataDir, "config"));
        Directory.CreateDirectory(Path.Combine(DataDir, "mail", "queue"));
        var config = new FileInfo(Path.Combine(DataDir, "config", "graphmailer.json"));
        var queued = new FileInfo(Path.Combine(DataDir, "mail", "queue", "a.eml"));
        File.WriteAllText(config.FullName, "{}");
        File.WriteAllText(queued.FullName, "mail");

        GrantEveryone(root);                 // stands in for what %ProgramData% hands down
        GrantEveryone(config);               // an explicit entry on a file somebody else created
        return (root, config, queued);
    }

    // ── directory ────────────────────────────────────────────────────────────

    [Fact]
    public void HardenDirectory_LegacyTree_LeavesOnlyTrustedAccountsEverywhere()
    {
        var (root, config, queued) = CreateLegacyTree();
        Grants(config.GetAccessControl(), Everyone).Should().BeTrue("the test setup must start out open");

        var report = AccessHardening.HardenDirectory(DataDir, serviceSid: Me, owner: Me);

        report.Problems.Should().BeEmpty();
        report.Changed.Should().BeTrue();

        var rootSecurity = root.GetAccessControl();
        rootSecurity.AreAccessRulesProtected.Should().BeTrue("nothing may be inherited from the parent any more");
        Rules(rootSecurity, inherited: true).Select(r => (SecurityIdentifier)r.IdentityReference).Distinct()
            .Should().BeEquivalentTo([System, Admins, Me]);

        foreach (var entry in new FileSystemInfo[]
                 {
                     config, queued,
                     new DirectoryInfo(Path.Combine(DataDir, "config")),
                     new DirectoryInfo(Path.Combine(DataDir, "mail", "queue")),
                 })
        {
            FileSystemSecurity security = entry is FileInfo f ? f.GetAccessControl() : ((DirectoryInfo)entry).GetAccessControl();
            Grants(security, Everyone).Should().BeFalse($"{entry.Name} must not stay open");
            Grants(security, Users).Should().BeFalse($"{entry.Name} must not stay open");
            Rules(security, inherited: true).Should().OnlyContain(r => r.IsInherited, $"{entry.Name} keeps no entries of its own");
            Grants(security, System).Should().BeTrue();
        }

        File.ReadAllText(config.FullName).Should().Be("{}", "content is never touched");
        File.ReadAllText(Path.Combine(DataDir, AccessHardening.MarkerFileName)).Should().Be(AccessHardening.MarkerVersion);
    }

    [Fact]
    public void HardenDirectory_SecondRun_ChangesNothing()
    {
        CreateLegacyTree();
        AccessHardening.HardenDirectory(DataDir, Me, Me);

        var second = AccessHardening.HardenDirectory(DataDir, Me, Me);

        second.Changed.Should().BeFalse();
        second.Problems.Should().BeEmpty();
    }

    [Fact]
    public void HardenDirectory_NewFileAfterwards_InheritsTheRestrictedPermissions()
    {
        CreateLegacyTree();
        AccessHardening.HardenDirectory(DataDir, Me, Me);

        var later = new FileInfo(Path.Combine(DataDir, "mail", "queue", "later.eml"));
        File.WriteAllText(later.FullName, "mail");

        Grants(later.GetAccessControl(), Everyone).Should().BeFalse();
        Grants(later.GetAccessControl(), Users).Should().BeFalse();
    }

    [Fact]
    public void HardenDirectory_RootTamperedWithLater_IsRepairedWithoutWalkingAgain()
    {
        var (root, _, _) = CreateLegacyTree();
        AccessHardening.HardenDirectory(DataDir, Me, Me);
        GrantEveryone(root);

        var report = AccessHardening.HardenDirectory(DataDir, Me, Me);

        report.Changed.Should().BeTrue();
        Grants(root.GetAccessControl(), Everyone).Should().BeFalse();
    }

    [Fact]
    public void HardenDirectory_MissingDirectory_IsCreatedRestricted()
    {
        var report = AccessHardening.HardenDirectory(DataDir, Me, Me);

        report.Problems.Should().BeEmpty();
        report.Changed.Should().BeTrue();
        var security = new DirectoryInfo(DataDir).GetAccessControl();
        security.AreAccessRulesProtected.Should().BeTrue();
        Grants(security, Users).Should().BeFalse();
        Grants(security, Everyone).Should().BeFalse();
    }

    [Fact]
    public void HardenDirectory_JunctionInside_IsReportedAndItsTargetKeepsItsPermissions()
    {
        CreateLegacyTree();
        var elsewhere = Directory.CreateDirectory(Path.Combine(_scratch, "elsewhere"));
        var victim = new FileInfo(Path.Combine(elsewhere.FullName, "victim.txt"));
        File.WriteAllText(victim.FullName, "x");
        GrantEveryone(victim);

        var junction = Path.Combine(DataDir, "mail", "link");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{elsewhere.FullName}\"")
               {
                   UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
               })!)
        {
            mklink.WaitForExit();
            mklink.ExitCode.Should().Be(0, "the test needs a junction");
        }

        var report = AccessHardening.HardenDirectory(DataDir, Me, Me);

        report.Problems.Should().ContainSingle().Which.Should().Contain(junction);
        Grants(victim.GetAccessControl(), Everyone).Should().BeTrue("resetting through a junction would rewrite somebody else's files");
        File.Exists(Path.Combine(DataDir, AccessHardening.MarkerFileName))
            .Should().BeFalse("an incomplete pass is tried again on the next start");

        Directory.Delete(junction);   // removes the link only
    }

    [Fact]
    public void HardenDirectory_NeverThrows_EvenForAnUnusablePath()
    {
        var report = AccessHardening.HardenDirectory(Path.Combine(_scratch, "bad\0name"), Me, Me);

        report.Succeeded.Should().BeFalse();
    }

    [Fact]
    public void FindBroadAccess_NamesTheOpenAccounts_AndNoneAfterHardening()
    {
        var (root, _, _) = CreateLegacyTree();

        AccessHardening.FindBroadAccess(DataDir).Should().NotBeEmpty();

        AccessHardening.HardenDirectory(DataDir, Me, Me);
        AccessHardening.FindBroadAccess(DataDir).Should().BeEmpty();
        AccessHardening.FindBroadAccess(Path.Combine(_scratch, "missing")).Should().BeEmpty();
        root.Exists.Should().BeTrue();
    }

    [Fact]
    public void FindBroadAccess_FolderOpenToAllApplicationPackagesOnly_IsReported()
    {
        var packages = new SecurityIdentifier("S-1-15-2-1");
        var folder = Directory.CreateDirectory(Path.Combine(_scratch, "packages-only"));
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(Me, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(packages, FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        folder.SetAccessControl(security);

        AccessHardening.FindBroadAccess(folder.FullName).Should().ContainSingle();
    }

    [Fact]
    public void BuildDirectorySecurity_Production_GrantsSystemAndAdministratorsFullAndTheServiceModify()
    {
        var service = new SecurityIdentifier("S-1-5-80-1-2-3-4-5");

        var security = AccessHardening.BuildDirectorySecurity(service, Admins);

        security.AreAccessRulesProtected.Should().BeTrue();
        security.GetOwner(typeof(SecurityIdentifier)).Should().Be(Admins);
        var rules = Rules(security, inherited: false);
        rules.Should().HaveCount(3);
        rules.Should().OnlyContain(r => r.AccessControlType == AccessControlType.Allow
            && r.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit));
        rules.Single(r => System.Equals(r.IdentityReference)).FileSystemRights.Should().Be(FileSystemRights.FullControl);
        rules.Single(r => Admins.Equals(r.IdentityReference)).FileSystemRights.Should().Be(FileSystemRights.FullControl);

        var serviceRights = rules.Single(r => service.Equals(r.IdentityReference)).FileSystemRights;
        serviceRights.HasFlag(FileSystemRights.Modify).Should().BeTrue();
        serviceRights.HasFlag(FileSystemRights.ChangePermissions).Should().BeFalse("the service must not decide who else gets in");
        serviceRights.HasFlag(FileSystemRights.TakeOwnership).Should().BeFalse();
    }

    [Fact]
    public void BuildDirectorySecurity_NoServiceAccount_GrantsOnlySystemAndAdministrators()
        => Rules(AccessHardening.BuildDirectorySecurity(null, Admins), inherited: false)
            .Select(r => (SecurityIdentifier)r.IdentityReference)
            .Should().BeEquivalentTo([System, Admins]);

    // ── registry ─────────────────────────────────────────────────────────────

    private static bool Grants(RegistrySecurity security, SecurityIdentifier sid)
        => security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>()
            .Any(r => r.AccessControlType == AccessControlType.Allow && sid.Equals(r.IdentityReference));

    [Fact]
    public void HardenRegistryKey_ExistingKeyRing_LeavesOnlyTrustedAccountsAndKeepsTheValues()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_regPath + @"\DataProtection"))
        {
            key.SetValue("key-1", "<key/>");
            var open = key.GetAccessControl();
            open.AddAccessRule(new RegistryAccessRule(Everyone, RegistryRights.ReadKey, AccessControlType.Allow));
            key.SetAccessControl(open);
        }

        var report = AccessHardening.HardenRegistryKey(Registry.CurrentUser, _regPath, serviceSid: Me, owner: Me);

        report.Problems.Should().BeEmpty();
        report.Changed.Should().BeTrue();

        using var root = Registry.CurrentUser.OpenSubKey(_regPath)!;
        var rootSecurity = root.GetAccessControl();
        rootSecurity.AreAccessRulesProtected.Should().BeTrue();
        rootSecurity.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>()
            .Select(r => (SecurityIdentifier)r.IdentityReference).Distinct()
            .Should().BeEquivalentTo([System, Admins, Me]);

        using var ring = root.OpenSubKey("DataProtection")!;
        Grants(ring.GetAccessControl(), Everyone).Should().BeFalse();
        Grants(ring.GetAccessControl(), Users).Should().BeFalse();
        ring.GetValue("key-1").Should().Be("<key/>", "the keys themselves are never touched");
    }

    [Fact]
    public void HardenRegistryKey_ServiceAccount_CanStillAddAKey()
    {
        // Data Protection rotates its keys: the service account needs to write, not just read.
        AccessHardening.HardenRegistryKey(Registry.CurrentUser, _regPath, Me, Me);

        using var ring = Registry.CurrentUser.CreateSubKey(_regPath + @"\DataProtection", writable: true);
        ring.SetValue("key-2", "<key/>");

        ring.GetValue("key-2").Should().Be("<key/>");
    }

    [Fact]
    public void HardenRegistryKey_SecondRun_ChangesNothing()
    {
        AccessHardening.HardenRegistryKey(Registry.CurrentUser, _regPath, Me, Me);

        var second = AccessHardening.HardenRegistryKey(Registry.CurrentUser, _regPath, Me, Me);

        second.Changed.Should().BeFalse();
        second.Problems.Should().BeEmpty();
    }

    [Fact]
    public void HardenRegistryKey_MissingKey_IsCreatedRestricted()
    {
        var report = AccessHardening.HardenRegistryKey(Registry.CurrentUser, _regPath, Me, Me);

        report.Changed.Should().BeTrue();
        using var root = Registry.CurrentUser.OpenSubKey(_regPath)!;
        root.GetAccessControl().AreAccessRulesProtected.Should().BeTrue();
        Grants(root.GetAccessControl(), Users).Should().BeFalse();
    }

    [Fact]
    public void BuildRegistrySecurity_Production_ServiceMayReadAndWriteButNotChangePermissions()
    {
        var service = new SecurityIdentifier("S-1-5-80-1-2-3-4-5");

        var rules = AccessHardening.BuildRegistrySecurity(service, Admins)
            .GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>().ToList();

        rules.Should().HaveCount(3);
        rules.Single(r => System.Equals(r.IdentityReference)).RegistryRights.Should().Be(RegistryRights.FullControl);
        rules.Single(r => Admins.Equals(r.IdentityReference)).RegistryRights.Should().Be(RegistryRights.FullControl);

        var serviceRights = rules.Single(r => service.Equals(r.IdentityReference)).RegistryRights;
        serviceRights.HasFlag(RegistryRights.SetValue).Should().BeTrue();
        serviceRights.HasFlag(RegistryRights.CreateSubKey).Should().BeTrue();
        serviceRights.HasFlag(RegistryRights.ChangePermissions).Should().BeFalse();
        serviceRights.HasFlag(RegistryRights.TakeOwnership).Should().BeFalse();
    }
}
