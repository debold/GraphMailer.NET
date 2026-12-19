using System.Security.AccessControl;
using System.Security.Principal;
using FluentAssertions;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Security;

namespace GraphMailer.Tests.Unit.Infrastructure.Security;

/// <summary>
/// What the hardening pass tells the operator: the warning about items that belonged to other
/// accounts (the hint to change the stored secrets), errors for what could not be set, and the
/// notice that access was restricted. Plus the warning for folders outside the data folder that
/// ordinary users can reach, which are reported and never changed.
/// </summary>
public sealed class InstallationHardeningTests : IDisposable
{
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "gm-harden-" + Guid.NewGuid().ToString("N"));
    private readonly List<(HardeningSeverity Severity, string Message)> _log = [];

    public InstallationHardeningTests() => Directory.CreateDirectory(_scratch);

    public void Dispose()
    {
        try { Directory.Delete(_scratch, recursive: true); } catch { /* best-effort */ }
    }

    private void Log(HardeningSeverity severity, string message) => _log.Add((severity, message));

    private static HardeningReport ReportOf(bool changed = false, string[]? foreign = null, int? foreignCount = null,
        string[]? problems = null)
        => new(@"C:\ProgramData\GraphMailer", changed, foreign ?? [], foreignCount ?? foreign?.Length ?? 0, problems ?? []);

    // ── Report ───────────────────────────────────────────────────────────────

    [Fact]
    public void NothingChanged_LogsNothing()
    {
        InstallationHardening.Report(ReportOf(), Log);

        _log.Should().BeEmpty();
    }

    [Fact]
    public void Restricted_IsOneInformationLine()
    {
        InstallationHardening.Report(ReportOf(changed: true), Log);

        _log.Should().ContainSingle().Which.Should().Match<(HardeningSeverity Severity, string Message)>(l =>
            l.Severity == HardeningSeverity.Information
            && l.Message.Contains(@"'C:\ProgramData\GraphMailer' is now restricted to SYSTEM, Administrators and the service account"));
    }

    [Fact]
    public void Problems_AreErrors_AndNoSuccessNotice()
    {
        InstallationHardening.Report(ReportOf(changed: true, problems: ["queue: access denied", "logs: in use"]), Log);

        _log.Should().HaveCount(2).And.OnlyContain(l => l.Severity == HardeningSeverity.Error);
        _log.Select(l => l.Message).Should().Contain(m => m.Contains("queue: access denied"))
            .And.Contain(m => m.Contains("logs: in use"));
    }

    [Fact]
    public void ForeignOwners_AreAWarning_ThatAsksToChangeTheSecrets()
    {
        InstallationHardening.Report(ReportOf(changed: true, foreign: [@"config\graphmailer.json (PC\alice)"]), Log);

        var warning = _log.Should().ContainSingle(l => l.Severity == HardeningSeverity.Warning).Subject.Message;
        warning.Should().Contain("1 item(s)")
            .And.Contain("belonged to an account other than SYSTEM or Administrators")
            .And.Contain(@"config\graphmailer.json (PC\alice)")
            .And.Contain("change the stored secrets")
            .And.NotContain("more)");
    }

    [Fact]
    public void ForeignOwners_BeyondTheCap_AreCounted()
    {
        InstallationHardening.Report(ReportOf(foreign: ["a (PC\\bob)", "b (PC\\bob)"], foreignCount: 7), Log);

        _log.Should().ContainSingle().Which.Message.Should().Contain("7 item(s)").And.Contain("(and 5 more)");
    }

    // ── Folders outside the data folder ──────────────────────────────────────

    private string Folder(SecurityIdentifier? extra)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_scratch, Guid.NewGuid().ToString("N")));
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(Me, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (extra is not null)
            security.AddAccessRule(new FileSystemAccessRule(extra, FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        dir.SetAccessControl(security);
        return dir.FullName;
    }

    [Fact]
    public void ExternalFolderOpenToUsers_IsAWarning_AndIsNotChanged()
    {
        var folder = Folder(Users);
        var before = new DirectoryInfo(folder).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);

        InstallationHardening.WarnAboutExternalDirectory("MailQueue.MailDir", folder, Log);

        _log.Should().ContainSingle().Which.Should().Match<(HardeningSeverity Severity, string Message)>(l =>
            l.Severity == HardeningSeverity.Warning
            && l.Message.Contains("MailQueue.MailDir")
            && l.Message.Contains(folder)
            && l.Message.Contains("restrict this one to SYSTEM and Administrators"));
        new DirectoryInfo(folder).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access)
            .Should().Be(before);
    }

    [Fact]
    public void ExternalFolderWithoutBroadAccess_IsQuiet()
    {
        InstallationHardening.WarnAboutExternalDirectory("Backup.Directory", Folder(extra: null), Log);

        _log.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoFolderConfigured_IsQuiet(string? directory)
    {
        InstallationHardening.WarnAboutExternalDirectory("Backup.Directory", directory, Log);

        _log.Should().BeEmpty();
    }

    [Fact]
    public void FolderInsideTheDataFolder_IsLeftToTheHardening()
    {
        InstallationHardening.WarnAboutExternalDirectory("MailQueue.MailDir", Path.Combine(AppPaths.BaseDir, "mail"), Log);

        _log.Should().BeEmpty();
    }
}
