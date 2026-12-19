using System.Security.AccessControl;
using System.Security.Principal;
using FluentAssertions;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Security;

namespace GraphMailer.Tests.Unit.Infrastructure.Security;

/// <summary>
/// The readiness check for folders the service uses outside its data folder (a custom mail or
/// backup folder): GraphMailer never changes them, so the switch to the service's own account is
/// blocked unless that account can already write there. Runs against scratch folders without
/// elevation; a made-up service SID stands in for <c>NT SERVICE\GraphMailer</c>.
/// </summary>
public sealed class ServiceAccountReadinessTests : IDisposable
{
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;
    private static readonly SecurityIdentifier ServiceSid = new("S-1-5-80-1111111111-2222222222-3333333333-4444444444-555555555");
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "gm-ready-" + Guid.NewGuid().ToString("N"));

    public ServiceAccountReadinessTests() => Directory.CreateDirectory(_scratch);

    public void Dispose()
    {
        try { Directory.Delete(_scratch, recursive: true); } catch { /* best-effort */ }
    }

    /// <summary>A folder only the current user can reach, plus the given extra rule.</summary>
    private string Folder(FileSystemAccessRule? extra = null)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_scratch, Guid.NewGuid().ToString("N")));
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(Me, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (extra is not null) security.AddAccessRule(extra);
        dir.SetAccessControl(security);
        return dir.FullName;
    }

    private static FileSystemAccessRule Grant(SecurityIdentifier sid, FileSystemRights rights,
        PropagationFlags propagation = PropagationFlags.None)
        => new(sid, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, propagation, AccessControlType.Allow);

    private static List<ReadinessItem> Check(string? directory)
    {
        var items = new List<ReadinessItem>();
        ServiceAccountReadiness.AddExternalDirectory(items, "Mail folder", directory, ServiceSid);
        return items;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoFolderConfigured_AddsNothing(string? directory)
        => Check(directory).Should().BeEmpty();

    [Fact]
    public void FolderInsideTheDataFolder_AddsNothing_BecauseHardeningCoversIt()
        => Check(Path.Combine(AppPaths.BaseDir, "mail")).Should().BeEmpty();

    [Fact]
    public void NetworkFolder_IsAWarning_NotABlock()
    {
        var item = Check(@"\\fileserver\relay\mail").Should().ContainSingle().Subject;

        item.State.Should().Be(ReadinessState.Warning);
        item.Detail.Should().Contain("on the network");
    }

    [Fact]
    public void MissingFolder_Blocks()
    {
        var item = Check(Path.Combine(_scratch, "missing")).Should().ContainSingle().Subject;

        item.State.Should().Be(ReadinessState.Blocked);
        item.Detail.Should().Contain("does not exist").And.Contain(ServiceAccount.VirtualAccountName);
    }

    [Fact]
    public void FolderTheServiceAccountCannotWrite_Blocks_AndIsLeftAsItWas()
    {
        var folder = Folder();
        var before = new DirectoryInfo(folder).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);

        var item = Check(folder).Should().ContainSingle().Subject;

        item.State.Should().Be(ReadinessState.Blocked);
        item.Detail.Should().Contain("cannot write");
        new DirectoryInfo(folder).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access)
            .Should().Be(before, "folders outside the data folder are never changed");
    }

    [Fact]
    public void ReadOnlyGrant_Blocks()
        => Check(Folder(Grant(ServiceSid, FileSystemRights.ReadAndExecute)))
            .Should().ContainSingle().Which.State.Should().Be(ReadinessState.Blocked);

    [Fact]
    public void GrantThatOnlyReachesChildren_Blocks()
        => Check(Folder(Grant(ServiceSid, FileSystemRights.Modify, PropagationFlags.InheritOnly)))
            .Should().ContainSingle().Which.State.Should().Be(ReadinessState.Blocked);

    [Fact]
    public void ModifyForTheServiceAccount_IsOk()
        => Check(Folder(Grant(ServiceSid, FileSystemRights.Modify)))
            .Should().ContainSingle().Which.State.Should().Be(ReadinessState.Ok);

    [Fact]
    public void ModifyForAGroupTheServiceTokenCarries_IsOk()
        => Check(Folder(Grant(Users, FileSystemRights.Modify)))
            .Should().ContainSingle().Which.State.Should().Be(ReadinessState.Ok);
}
